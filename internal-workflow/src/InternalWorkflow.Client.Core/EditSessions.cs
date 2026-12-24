using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client.Core;

/// <summary>One document checked out to this computer. Saved to disk, so unsent work survives a crash or a power cut.</summary>
public sealed class EditSession
{
    public Guid FileId { get; set; }
    public Guid TransactionId { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
    public Guid Token { get; set; }
    public int BaseVersion { get; set; }
    /// <summary>What the person opens: the document, or the .shp inside an unpacked shapefile.</summary>
    public string LocalPath { get; set; } = "";
    public string SavedHash { get; set; } = "";
    /// <summary>Id of the version being uploaded. Kept across retries so a lost reply cannot create the version twice.</summary>
    public Guid PendingVersion { get; set; }
    public string PendingHash { get; set; } = "";
    public bool LockLost { get; set; }
}

/// <summary>Lock, download, edit in the installed program, upload, release.</summary>
public sealed class EditSessions(string root)
{
    readonly ConcurrentDictionary<Guid, EditSession> _open = new();
    public IReadOnlyCollection<EditSession> Open => [.. _open.Values];
    public event Action? Changed;
    string Folder(Guid user, Guid file) => Path.Combine(root, user.ToString("N"), file.ToString("N"));
    string StatePath(EditSession s) => Path.Combine(Folder(s.UserId, s.FileId), "session.json");
    void Store(EditSession s) => File.WriteAllText(StatePath(s), JsonSerializer.Serialize(s));

    /// <summary>Loads sessions left from the last run. Another person who signs in on the same computer does not see them.</summary>
    public void Load(Guid user)
    {
        _open.Clear();
        var folder = Path.Combine(root, user.ToString("N"));
        if (Directory.Exists(folder))
            foreach (var f in Directory.EnumerateFiles(folder, "session.json", SearchOption.AllDirectories))
                try { if (JsonSerializer.Deserialize<EditSession>(File.ReadAllText(f)) is { } s && File.Exists(s.LocalPath)) _open[s.FileId] = s; } catch (JsonException) { /* cut off while writing; the document itself stays in the folder */ }
        Changed?.Invoke();
    }

    public async Task<EditSession> BeginAsync(ApiClient api, Guid user, FileDto file, IProgress<double>? progress = null)
    {
        if (_open.TryGetValue(file.Id, out var existing)) { await ReacquireAsync(api, existing); return existing; }
        var grant = await api.PostAsync<LockGrant>($"files/{file.Id}/lock", null);
        try
        {
            var folder = Folder(user, file.Id);
            // A leftover folder can hold somebody's unsent work, so it is moved aside, never overwritten.
            if (Directory.Exists(folder)) Directory.Move(folder, folder + "_old_" + DateTime.Now.ToString("yyyyMMddHHmmss"));
            Directory.CreateDirectory(folder);
            var work = Directory.CreateDirectory(Path.Combine(folder, "work")).FullName;
            var package = Shapefile.IsPackage(file.Name);
            var target = Path.Combine(package ? folder : work, file.Name);
            await api.DownloadAsync($"files/{file.Id}/content?version={grant.CurrentVersion}", target, progress);
            var session = new EditSession { FileId = file.Id, TransactionId = file.TransactionId, UserId = user, Name = file.Name, Token = grant.Token, BaseVersion = grant.CurrentVersion, LocalPath = package ? Shapefile.Unpack(target, work) : target };
            session.SavedHash = HashOf(session);
            Store(session);
            _open[file.Id] = session;
            Changed?.Invoke();
            return session;
        }
        catch { await TryUnlockAsync(api, file.Id, grant.Token); throw; }
    }

    static string HashOf(EditSession s)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in Shapefile.IsPackage(s.Name) ? Shapefile.Components(s.LocalPath) : [s.LocalPath])
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public bool HasChanges(EditSession s) { try { return HashOf(s) != s.SavedHash; } catch (IOException) { return true; } }

    /// <summary>Gets the lock back after it expired. Fails with version_conflict if somebody saved a newer version meanwhile.</summary>
    public async Task ReacquireAsync(ApiClient api, EditSession s)
    {
        var grant = await api.PostAsync<LockGrant>($"files/{s.FileId}/lock", null);
        if (grant.CurrentVersion != s.BaseVersion)
        {
            s.LockLost = true; Store(s);
            await TryUnlockAsync(api, s.FileId, grant.Token);
            throw new ApiException("version_conflict", $"The server already has version {grant.CurrentVersion}; this copy started from version {s.BaseVersion}.");
        }
        (s.Token, s.LockLost) = (grant.Token, false);
        Store(s);
    }

    /// <summary>Uploads the edited document as a new version. Returns the version number, or null when nothing changed.</summary>
    public async Task<int?> SaveAsync(ApiClient api, EditSession s, bool finish, string? comment = null, IProgress<double>? progress = null)
    {
        int? version = null;
        var hash = HashOf(s);
        if (hash != s.SavedHash)
        {
            if (s.PendingHash != hash) { (s.PendingVersion, s.PendingHash) = (Guid.CreateVersion7(), hash); Store(s); }
            // Upload a snapshot: the editing program may write to the document at any moment.
            var snapshot = Path.Combine(Folder(s.UserId, s.FileId), "upload-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                if (Shapefile.IsPackage(s.Name)) Shapefile.Pack(s.LocalPath, snapshot);
                else await using (var from = new FileStream(s.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    await using (var to = File.Create(snapshot)) await from.CopyToAsync(to);
                string Url() => $"files/{s.FileId}/versions?versionId={s.PendingVersion}&token={s.Token}&baseVersion={s.BaseVersion}&release={(finish ? "true" : "false")}{(comment is null ? "" : "&comment=" + Uri.EscapeDataString(comment))}";
                try { version = await api.UploadAsync<int>(Url(), snapshot, progress); }
                catch (ApiException e) when (e.Code == "lock_lost") { await ReacquireAsync(api, s); version = await api.UploadAsync<int>(Url(), snapshot, progress); }
            }
            finally { if (File.Exists(snapshot)) File.Delete(snapshot); }
            (s.BaseVersion, s.SavedHash, s.PendingVersion, s.PendingHash) = (version.Value, hash, Guid.Empty, "");
            Store(s);
        }
        if (finish)
        {
            if (version is null) await TryUnlockAsync(api, s.FileId, s.Token);
            Remove(s, keepCopy: false);
        }
        return version;
    }

    /// <summary>After a conflict: stores the edited copy as a separate file, so both people's work survives.</summary>
    public async Task SaveAsCopyAsync(ApiClient api, EditSession s, Guid? folderId)
    {
        var package = Shapefile.IsPackage(s.Name);
        var extension = package ? Shapefile.PackageSuffix : Path.GetExtension(s.Name);
        var name = $"{s.Name[..^extension.Length]} ({Environment.UserName} {DateTime.Now:yyyy-MM-dd HH-mm}){extension}";
        var source = s.LocalPath;
        if (package) Shapefile.Pack(s.LocalPath, source = Path.Combine(Folder(s.UserId, s.FileId), "copy-" + Guid.NewGuid().ToString("N")[..8]));
        await api.UploadAsync<Guid>($"transactions/{s.TransactionId}/files?fileId={Guid.CreateVersion7()}&name={Uri.EscapeDataString(name)}{(folderId is null ? "" : $"&folderId={folderId}")}", source);
        Remove(s, keepCopy: false);
    }

    /// <summary>Gives up the edit. A changed document is kept in the local folder rather than deleted.</summary>
    public async Task DiscardAsync(ApiClient api, EditSession s)
    {
        await TryUnlockAsync(api, s.FileId, s.Token);
        Remove(s, keepCopy: HasChanges(s));
    }

    void Remove(EditSession s, bool keepCopy)
    {
        _open.TryRemove(s.FileId, out _);
        var folder = Folder(s.UserId, s.FileId);
        try
        {
            File.Delete(StatePath(s));
            if (keepCopy) Directory.Move(folder, folder + "_discarded_" + DateTime.Now.ToString("yyyyMMddHHmmss"));
            else Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); /* still open in an editor; removed next time */ }
        Changed?.Invoke();
    }

    static async Task TryUnlockAsync(ApiClient api, Guid file, Guid token) { try { await api.DeleteAsync($"files/{file}/lock?token={token}"); } catch (ApiException) { /* it expires by itself */ } }

    /// <summary>Called every couple of minutes while signed in.</summary>
    public async Task RenewAllAsync(ApiClient api)
    {
        foreach (var s in _open.Values)
        {
            try { await api.PutAsync($"files/{s.FileId}/lock?token={s.Token}", null, background: true); }
            catch (ApiException e) when (e.Code == "lock_lost") { try { await ReacquireAsync(api, s); } catch (ApiException) { s.LockLost = true; Changed?.Invoke(); } }
            catch (ApiException) { /* offline: try again next time; saving checks the version anyway */ }
        }
    }
}
