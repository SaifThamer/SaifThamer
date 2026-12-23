using System.IO.Compression;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed record FileDownload(Stream Content, string Name, string Sha256, long Size);

public sealed class FileService(IAppDb db, UnitOfWork uow, IActorAccessor accessor, IFileStorage storage, IMalwareScanner scanner, SettingsService settings)
{
    Actor Me => accessor.Current;

    // --- reading ---
    public async Task<WorkspaceDto> ListAsync(Guid transactionId)
    {
        var t = await Access.LoadAsync(db, Me, transactionId);
        var folders = await db.TransactionFolders.Where(f => f.TransactionId == transactionId).OrderBy(f => f.Name).Select(f => new FolderDto(f.Id, f.ParentId, f.Name)).ToListAsync();
        var files = await db.TransactionFiles.AsNoTracking().VisibleTo(db, Me).Where(f => f.TransactionId == transactionId).Include(f => f.CreatedBy).Include(f => f.UpdatedBy).Include(f => f.Grants)
            .Include(f => f.Lock).ThenInclude(l => l!.User).Include(f => f.Versions).OrderBy(f => f.Name).AsSplitQuery().ToListAsync();
        return new(folders, files.Select(f => new FileDto(f.Id, transactionId, f.FolderId, f.TaskId, f.Name, f.Extension, f.Versions.First(v => v.Number == f.CurrentVersion).Size, f.CurrentVersion,
            f.CreatedBy.FullName, f.CreatedAt, f.UpdatedBy.FullName, f.UpdatedAt, f.IsRestricted,
            f.Lock is { } l && l.ExpiresAt > uow.Now ? new LockDto(l.UserId, l.User.FullName, l.Machine, l.AcquiredAt, l.ExpiresAt) : null,
            Access.CanEditFile(Me, t, f), CanDelete(t, f))).ToList());
    }

    async Task<(TransactionFile File, Transaction Transaction)> LoadAsync(Guid fileId)
    {
        var f = await db.TransactionFiles.VisibleTo(db, Me).Include(x => x.Grants).Include(x => x.Lock).ThenInclude(l => l!.User).FirstOrDefaultAsync(x => x.Id == fileId) ?? throw AppException.NotFound("File");
        return (f, await Access.LoadAsync(db, Me, f.TransactionId));
    }

    Task<Guid> TransactionOfAsync(Guid fileId) => db.TransactionFiles.Where(f => f.Id == fileId).Select(f => f.TransactionId).FirstOrDefaultAsync();

    public async Task<IReadOnlyList<FileVersionDto>> VersionsAsync(Guid fileId)
    {
        await LoadAsync(fileId);
        return await db.FileVersions.Where(v => v.FileId == fileId).OrderByDescending(v => v.Number)
            .Select(v => new FileVersionDto(v.Number, v.Size, v.Sha256, v.UploadedBy.FullName, v.UploadedAt, v.Comment, v.RestoredFrom)).ToListAsync();
    }

    public async Task<FileDownload> DownloadAsync(Guid fileId, int? version)
    {
        var (f, _) = await LoadAsync(fileId);
        var v = await db.FileVersions.FirstOrDefaultAsync(x => x.FileId == fileId && x.Number == (version ?? f.CurrentVersion)) ?? throw AppException.NotFound("Version");
        await uow.RunAsync(null, () => { uow.Audit(f.IsRestricted ? "file.open" : "file.download", f.TransactionId, $"{f.Name} v{v.Number}"); return Task.CompletedTask; });
        return new(storage.OpenRead(v.StoragePath), f.Name, v.Sha256, v.Size);
    }

    // --- folders ---
    public Task SaveFolderAsync(Guid transactionId, SaveFolder r) => ContributeAsync(transactionId, Permissions.FilesAdd, async _ =>
    {
        Check.Id(r.Id);
        var name = CleanName(r.Name);
        var folder = await db.TransactionFolders.FirstOrDefaultAsync(f => f.Id == r.Id);
        if (folder is not null && folder.TransactionId != transactionId) throw AppException.NotFound("Folder");
        // Walk up from the new parent: reaching this folder again would detach the whole branch from the tree.
        for (var p = r.ParentId; p is not null;)
        {
            if (p == r.Id) throw AppException.Invalid("folder_cycle", "A folder cannot be moved into itself.");
            var parent = await db.TransactionFolders.FirstOrDefaultAsync(f => f.Id == p && f.TransactionId == transactionId) ?? throw AppException.NotFound("Folder");
            p = parent.ParentId;
        }
        if (await db.TransactionFolders.AnyAsync(f => f.TransactionId == transactionId && f.ParentId == r.ParentId && f.Id != r.Id && f.Name == name)) throw AppException.Conflict("duplicate", "A folder with this name already exists.");
        if (folder is null) db.TransactionFolders.Add(new TransactionFolder { Id = r.Id, TransactionId = transactionId, ParentId = r.ParentId, Name = name });
        else (folder.Name, folder.ParentId) = (name, r.ParentId);
        uow.Audit("folder.save", transactionId, name);
    });

    public Task DeleteFolderAsync(Guid transactionId, Guid id) => ContributeAsync(transactionId, Permissions.FilesAdd, async _ =>
    {
        var folder = await db.TransactionFolders.FirstOrDefaultAsync(f => f.Id == id && f.TransactionId == transactionId) ?? throw AppException.NotFound("Folder");
        // Also counts files the caller cannot see, without naming them.
        if (await db.TransactionFolders.AnyAsync(f => f.ParentId == id) || await db.TransactionFiles.AnyAsync(f => f.FolderId == id && !f.IsDeleted)) throw AppException.Conflict("folder_not_empty", "The folder is not empty.");
        await db.TransactionFiles.Where(f => f.FolderId == id).ExecuteUpdateAsync(x => x.SetProperty(f => f.FolderId, (Guid?)null));
        db.TransactionFolders.Remove(folder);
        uow.Audit("folder.delete", transactionId, folder.Name);
    });

    Task ContributeAsync(Guid transactionId, string permission, Func<Transaction, Task> body) => uow.RunAsync(transactionId, async () =>
    {
        var t = await Access.LoadAsync(db, Me, transactionId);
        Me.Demand(permission);
        Access.DemandOpen(t);
        if (!Access.CanContribute(Me, t)) throw AppException.Forbidden();
        await body(t);
        await db.SaveChangesAsync();
        await uow.PushChangedAsync(t);
    });

    // --- uploading ---
    static string CleanName(string? name)
    {
        var n = Check.Text(name, "name", 200);
        if (n.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c)) || n.EndsWith('.') || n is "." or ".."
            || n.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')) // direction overrides can disguise an extension
            throw AppException.Invalid("invalid_name", "The name contains characters that are not allowed.");
        return n;
    }

    static string ExtensionOf(string name) => Shapefile.IsPackage(name) ? "shp.zip" : Path.GetExtension(name).TrimStart('.').ToLowerInvariant();

    async Task<string> CheckTypeAsync(string name)
    {
        var ext = ExtensionOf(name);
        if (ext == "shp") throw AppException.Invalid("shp_incomplete", "Upload a shapefile as one package with its .shx and .dbf files.");
        var allowed = (await settings.GetAsync(SettingsService.Extensions)).Split(',').Select(e => e.Trim());
        if (!allowed.Contains(ext)) throw AppException.Invalid("type_not_allowed", $"Files of type '.{ext}' are not allowed.");
        return ext;
    }

    /// <summary>Receives, size-limits, identifies and scans an upload before anything is recorded about it.</summary>
    public async Task<StoredBlob> ReceiveAsync(Stream content, string extension, CancellationToken ct)
    {
        var blob = await storage.ReceiveAsync(content, await settings.IntAsync(SettingsService.MaxFileMb) * 1024L * 1024L, ct);
        try
        {
            if (!await ContentMatchesAsync(blob.TempPath, extension)) throw AppException.Invalid("content_mismatch", "The content does not match the file type.");
            if (extension == "shp.zip")
            {
                using var zip = await ZipFile.OpenReadAsync(blob.TempPath, ct);
                if (zip.Entries.Any(e => e.FullName != e.Name)) throw AppException.Invalid("shp_incomplete", "A shapefile package must not contain folders.");
                if (Shapefile.MissingParts(zip.Entries.Select(e => e.Name)) is { Count: > 0 } missing) throw AppException.Invalid("shp_incomplete", $"Missing parts: {string.Join(", ", missing)}");
            }
            var mode = await settings.GetAsync(SettingsService.ScanMode);
            if (mode != "off")
            {
                var result = await scanner.ScanAsync(blob.TempPath, ct);
                if (result == ScanResult.Infected)
                {
                    await uow.RunAsync(null, () => { uow.Audit("file.infected", details: $"sha256={blob.Sha256}", success: false); return Task.CompletedTask; });
                    throw AppException.Invalid("infected", "The malware scanner rejected this file.");
                }
                if (result == ScanResult.Unavailable && mode == "required") throw new AppException(503, "scanner_unavailable", "Uploads are blocked because the malware scanner is not available.");
            }
            return blob;
        }
        catch { storage.Discard(blob); throw; }
    }

    static async Task<bool> ContentMatchesAsync(string path, string ext)
    {
        var head = new byte[8];
        await using (var s = File.OpenRead(path)) { if (await s.ReadAtLeastAsync(head, 8, throwOnEndOfStream: false) == 0) return false; }
        bool Starts(params byte[] magic) => head.AsSpan().StartsWith(magic);
        if (Starts((byte)'M', (byte)'Z')) return false; // a Windows program under any name
        return ext switch
        {
            "pdf" => Starts("%PDF"u8.ToArray()),
            "docx" or "xlsx" or "pptx" or "zip" or "kmz" or "shp.zip" => Starts((byte)'P', (byte)'K'),
            "doc" or "xls" or "ppt" => Starts(0xD0, 0xCF, 0x11, 0xE0),
            "png" => Starts(0x89, (byte)'P', (byte)'N', (byte)'G'),
            "jpg" or "jpeg" => Starts(0xFF, 0xD8),
            "tif" or "tiff" => Starts((byte)'I', (byte)'I') || Starts((byte)'M', (byte)'M'),
            "dwg" => Starts((byte)'A', (byte)'C'),
            _ => true
        };
    }

    async Task<string> PathForAsync(Transaction t, Guid fileId, string ext, int version, Guid versionId)
    {
        var code = await db.Departments.Where(d => d.Id == t.DepartmentId).Select(d => d.Code).FirstAsync();
        // year/number/department/type/file_vN; the version id keeps a rolled-back attempt from ever colliding with a later one.
        return string.Join('/', t.CreatedAt.ToString("yyyy"), t.Number, code, ext.Replace('.', '-'), $"{fileId:N}_v{version}_{versionId.ToString("N")[^8..]}.bin");
    }

    public async Task<Guid> UploadAsync(Guid transactionId, Guid id, string name, Guid? folderId, Guid? taskId, Stream content, CancellationToken ct)
    {
        Check.Id(id);
        // Refuse before reading the body, so an unauthorised caller cannot fill the disk.
        var t0 = await Access.LoadAsync(db, Me, transactionId);
        Me.Demand(Permissions.FilesAdd);
        Access.DemandOpen(t0);
        if (!Access.CanContribute(Me, t0)) throw AppException.Forbidden();
        if (await db.TransactionFiles.AnyAsync(f => f.Id == id && f.CreatedById == Me.Id)) return id;
        name = CleanName(name);
        var ext = await CheckTypeAsync(name);
        db.ChangeTracker.Clear();
        var blob = await ReceiveAsync(content, ext, ct);
        string? committed = null;
        try
        {
            await ContributeAsync(transactionId, Permissions.FilesAdd, async t =>
            {
                if (folderId is not null && !await db.TransactionFolders.AnyAsync(f => f.Id == folderId && f.TransactionId == transactionId)) throw AppException.NotFound("Folder");
                if (taskId is not null && !await db.Tasks.VisibleTo(db, Me).AnyAsync(k => k.Id == taskId && k.TransactionId == transactionId)) throw AppException.NotFound("Task");
                await RequireFreeNameAsync(transactionId, folderId, name, id);
                var version = new FileVersion { Id = Guid.CreateVersion7(), FileId = id, Number = 1, Size = blob.Size, Sha256 = blob.Sha256, UploadedById = Me.Id, UploadedAt = uow.Now };
                version.StoragePath = await PathForAsync(t, id, ext, 1, version.Id);
                db.TransactionFiles.Add(new TransactionFile
                {
                    Id = id, TransactionId = transactionId, FolderId = folderId, TaskId = taskId, Name = name, Extension = ext, CurrentVersion = 1, CreatedById = Me.Id, UpdatedById = Me.Id,
                    DepartmentId = Me.DepartmentId ?? t.DepartmentId, CreatedAt = uow.Now, UpdatedAt = uow.Now, Versions = [version]
                });
                t.UpdatedAt = uow.Now;
                uow.Audit("file.upload", transactionId, name);
                uow.Notify(await uow.AudienceAsync(t), NotificationType.FileAdded, $"{t.Number} - {name}", transactionId);
                storage.Commit(blob, version.StoragePath);
                committed = version.StoragePath;
            });
        }
        catch
        {
            if (committed is not null) storage.DeleteCommitted(committed); else storage.Discard(blob);
            throw;
        }
        return id;
    }

    async Task RequireFreeNameAsync(Guid transactionId, Guid? folderId, string name, Guid except)
    {
        var lower = name.ToLowerInvariant();
        if (await db.TransactionFiles.AnyAsync(f => f.TransactionId == transactionId && f.FolderId == folderId && !f.IsDeleted && f.Id != except && f.Name.ToLower() == lower))
            throw AppException.Conflict("file_exists", "A file with this name already exists here.");
    }

    // --- editing under a lock ---
    public async Task<LockGrant> LockAsync(Guid fileId)
    {
        var minutes = await settings.IntAsync(SettingsService.LockMinutes);
        return await uow.RunAsync(await TransactionOfAsync(fileId), async () =>
        {
            var (f, t) = await LoadAsync(fileId);
            Access.DemandOpen(t);
            if (!Access.CanEditFile(Me, t, f)) throw AppException.Forbidden();
            if (f.Lock is { } held && held.ExpiresAt > uow.Now && (held.UserId != Me.Id || held.Machine != Me.Machine))
                throw AppException.Conflict("file_locked", $"{held.User.FullName} ({held.Machine}) is editing this file.");
            // Same person and machine: continue after a client restart. The token stays, so an open editor remains valid.
            var token = f.Lock is { } mine && mine.ExpiresAt > uow.Now ? mine.Token : Guid.NewGuid();
            if (f.Lock is null) db.FileLocks.Add(f.Lock = new FileLock { FileId = fileId });
            (f.Lock.Token, f.Lock.UserId, f.Lock.Machine, f.Lock.AcquiredAt, f.Lock.ExpiresAt) = (token, Me.Id, Me.Machine, uow.Now, uow.Now.AddMinutes(minutes));
            uow.Audit("file.lock", t.Id, f.Name);
            await uow.PushChangedAsync(t);
            return new LockGrant(token, f.Lock.ExpiresAt, f.CurrentVersion);
        });
    }

    public async Task<LockGrant> RenewAsync(Guid fileId, Guid token)
    {
        var minutes = await settings.IntAsync(SettingsService.LockMinutes);
        return await uow.RunAsync(await TransactionOfAsync(fileId), async () =>
        {
            var (f, _) = await LoadAsync(fileId);
            RequireLock(f, token);
            f.Lock!.ExpiresAt = uow.Now.AddMinutes(minutes);
            return new LockGrant(token, f.Lock.ExpiresAt, f.CurrentVersion);
        });
    }

    public async Task UnlockAsync(Guid fileId, Guid? token) => await uow.RunAsync(await TransactionOfAsync(fileId), async () =>
    {
        var (f, t) = await LoadAsync(fileId);
        if (f.Lock is null) return;
        var mine = f.Lock.UserId == Me.Id && (token is null || f.Lock.Token == token);
        // A manager of the file's department can break a lock somebody left behind.
        var breaks = token is null && Me.Has(Permissions.FilesDelete) && (Access.Owns(Me, t) || f.DepartmentId == Me.DepartmentKey);
        if (!mine && !breaks) throw AppException.Forbidden("Someone else holds this lock.");
        uow.Audit(mine ? "file.unlock" : "file.unlock.forced", t.Id, mine ? f.Name : $"{f.Name}: {f.Lock.User.FullName}");
        db.FileLocks.Remove(f.Lock);
        await uow.PushChangedAsync(t);
    });

    void RequireLock(TransactionFile f, Guid token)
    {
        if (f.Lock is not { } l || l.Token != token || l.UserId != Me.Id || l.ExpiresAt <= uow.Now) throw AppException.Conflict("lock_lost", "Your edit lock has expired or was released.");
    }

    /// <summary>Saves an edited copy. Requires a live lock and that the edit started from the current version.</summary>
    public async Task<int> SaveVersionAsync(Guid fileId, Guid versionId, Guid token, int baseVersion, bool release, string? comment, Stream content, CancellationToken ct)
    {
        Check.Id(versionId);
        var (f0, _) = await LoadAsync(fileId);
        if (await db.FileVersions.FirstOrDefaultAsync(v => v.Id == versionId && v.FileId == fileId && v.UploadedById == Me.Id) is { } done) return done.Number;
        RequireLock(f0, token);
        var ext = f0.Extension;
        db.ChangeTracker.Clear();
        var blob = await ReceiveAsync(content, ext, ct);
        string? committed = null;
        try
        {
            var number = 0;
            await ContributeAsync(f0.TransactionId, Permissions.FilesEdit, async t =>
            {
                var (f, _) = await LoadAsync(fileId);
                if (!Access.CanEditFile(Me, t, f)) throw AppException.Forbidden();
                RequireLock(f, token);
                if (f.CurrentVersion != baseVersion) throw AppException.Conflict("version_conflict", $"The server already has version {f.CurrentVersion}.");
                var v = new FileVersion { Id = versionId, FileId = fileId, Number = number = baseVersion + 1, Size = blob.Size, Sha256 = blob.Sha256, UploadedById = Me.Id, UploadedAt = uow.Now, Comment = Check.Optional(comment, "comment", 500) };
                v.StoragePath = await PathForAsync(t, fileId, ext, v.Number, versionId);
                db.FileVersions.Add(v);
                (f.CurrentVersion, f.UpdatedById, f.UpdatedAt, t.UpdatedAt) = (v.Number, Me.Id, uow.Now, uow.Now);
                if (release) db.FileLocks.Remove(f.Lock!);
                uow.Audit("file.version", t.Id, $"{f.Name} v{v.Number}");
                uow.Notify(await FileAudienceAsync(t, f), NotificationType.FileUpdated, $"{t.Number} - {f.Name}", t.Id);
                storage.Commit(blob, v.StoragePath);
                committed = v.StoragePath;
            });
            return number;
        }
        catch
        {
            if (committed is not null) storage.DeleteCommitted(committed); else storage.Discard(blob);
            throw;
        }
    }

    async Task<List<Guid>> FileAudienceAsync(Transaction t, TransactionFile f)
    {
        var users = await uow.AudienceAsync(t);
        if (!f.IsRestricted) return users;
        var departments = f.Grants.Where(g => g.DepartmentId != null).Select(g => g.DepartmentId).Append(f.DepartmentId).ToList();
        var named = f.Grants.Where(g => g.UserId != null).Select(g => g.UserId!.Value).Append(f.CreatedById).ToList();
        return await db.Users.Where(u => users.Contains(u.Id) && (named.Contains(u.Id) || departments.Contains(u.DepartmentId))).Select(u => u.Id).ToListAsync();
    }

    /// <summary>Brings an old version back as a new one, so nothing in the history is lost.</summary>
    public Task<int> RestoreAsync(Guid fileId, int number) => EditAsync(fileId, async (f, t) =>
    {
        if (!Access.CanEditFile(Me, t, f)) throw AppException.Forbidden();
        RequireNotLockedByOthers(f);
        var old = await db.FileVersions.FirstOrDefaultAsync(v => v.FileId == fileId && v.Number == number) ?? throw AppException.NotFound("Version");
        if (number == f.CurrentVersion) throw AppException.Conflict("already_current", "This is already the current version.");
        db.FileVersions.Add(new FileVersion { Id = Guid.CreateVersion7(), FileId = fileId, Number = ++f.CurrentVersion, Size = old.Size, Sha256 = old.Sha256, StoragePath = old.StoragePath, UploadedById = Me.Id, UploadedAt = uow.Now, RestoredFrom = number });
        (f.UpdatedById, f.UpdatedAt) = (Me.Id, uow.Now);
        uow.Audit("file.restore", t.Id, $"{f.Name} v{number} -> v{f.CurrentVersion}");
        uow.Notify(await FileAudienceAsync(t, f), NotificationType.FileUpdated, $"{t.Number} - {f.Name}", t.Id);
        return f.CurrentVersion;
    });

    async Task<T> EditAsync<T>(Guid fileId, Func<TransactionFile, Transaction, Task<T>> body) => await uow.RunAsync(await TransactionOfAsync(fileId), async () =>
    {
        var (f, t) = await LoadAsync(fileId);
        Access.DemandOpen(t);
        var result = await body(f, t);
        await db.SaveChangesAsync();
        await uow.PushChangedAsync(t);
        return result;
    });

    void RequireNotLockedByOthers(TransactionFile f)
    {
        if (f.Lock is { } l && l.ExpiresAt > uow.Now && l.UserId != Me.Id) throw AppException.Conflict("file_locked", $"{l.User.FullName} ({l.Machine}) is editing this file.");
    }

    public Task MoveAsync(Guid fileId, MoveFile r) => EditAsync(fileId, async (f, t) =>
    {
        if (!Access.CanEditFile(Me, t, f)) throw AppException.Forbidden();
        RequireNotLockedByOthers(f);
        var name = CleanName(r.Name);
        if (ExtensionOf(name) != f.Extension) throw AppException.Invalid("extension_change", "The file type cannot be changed by renaming.");
        if (r.FolderId is not null && !await db.TransactionFolders.AnyAsync(x => x.Id == r.FolderId && x.TransactionId == t.Id)) throw AppException.NotFound("Folder");
        await RequireFreeNameAsync(t.Id, r.FolderId, name, fileId);
        uow.Audit("file.rename", t.Id, $"{f.Name} -> {name}");
        (f.Name, f.FolderId) = (name, r.FolderId);
        return true;
    });

    bool CanDelete(Transaction t, TransactionFile f) => !t.IsFinal && Access.CanContribute(Me, t)
        && ((f.CreatedById == Me.Id && f.CurrentVersion == 1 && f.CreatedAt > uow.Now.AddHours(-24)) // undo a wrong upload
            || (Me.Has(Permissions.FilesDelete) && (f.DepartmentId == Me.DepartmentKey || Access.Owns(Me, t))));

    public Task DeleteAsync(Guid fileId) => EditAsync(fileId, (f, t) =>
    {
        if (!CanDelete(t, f)) throw AppException.Forbidden();
        RequireNotLockedByOthers(f);
        f.IsDeleted = true;
        if (f.Lock is not null) db.FileLocks.Remove(f.Lock);
        uow.Audit("file.delete", t.Id, f.Name);
        return Task.FromResult(true);
    });

    public async Task<FileAccessDto> GetAccessAsync(Guid fileId)
    {
        var (f, _) = await LoadAsync(fileId);
        return new(f.IsRestricted, f.Grants.Select(g => new FileGrantDto(g.DepartmentId, g.UserId, g.CanEdit)).ToList());
    }

    public Task SetAccessAsync(Guid fileId, FileAccessDto r) => EditAsync(fileId, (f, t) =>
    {
        if (f.CreatedById != Me.Id && !(f.DepartmentId == Me.DepartmentKey && Me.Has(Permissions.FilesDelete))) throw AppException.Forbidden("Only the uploader or their manager can restrict a file.");
        if (r.Grants.Any(g => g.DepartmentId is null == g.UserId is null)) throw AppException.Invalid("participant", "Give either a department or a user.");
        f.IsRestricted = r.IsRestricted;
        db.FileGrants.RemoveRange(f.Grants);
        if (r.IsRestricted) db.FileGrants.AddRange(r.Grants.Distinct().Select(g => new FileGrant { FileId = fileId, DepartmentId = g.DepartmentId, UserId = g.UserId, CanEdit = g.CanEdit }));
        uow.Audit("file.access", t.Id, $"{f.Name}: restricted={r.IsRestricted}, grants={r.Grants.Count}");
        return Task.FromResult(true);
    });
}
