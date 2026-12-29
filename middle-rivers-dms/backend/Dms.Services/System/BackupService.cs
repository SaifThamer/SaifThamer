using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Dms.Services;

/// <summary>وضع الصيانة: يوقف كل الطلبات والمهام أثناء الاستعادة.</summary>
public class Maintenance { public volatile bool Active; public volatile string? Reason; }

public class ConnectionInfo(string connectionString) { public string ConnectionString { get; } = connectionString; }

public class BackupService(IServiceScopeFactory scopes, DmsOptions options, SettingsStore settings, ConnectionInfo conn, Maintenance maintenance, ILogger<BackupService> log)
{
    readonly SemaphoreSlim _gate = new(1, 1);
    const string Ext = ".dmsbak";
    record FileHash(string Name, long Size, string Sha256);
    record Manifest(int Format, DateTime CreatedAt, string PostgresDump, List<FileHash> Files);

    public bool Busy => _gate.CurrentCount == 0;
    string Dir { get { var d = settings.Get("backup.dir"); if (d == "") return options.Sub("backups"); Directory.CreateDirectory(d); return d; } }

    async Task<T> Scoped<T>(Func<DmsDb, IServiceProvider, Task<T>> f)
    {
        await using var s = scopes.CreateAsyncScope();
        return await f(s.ServiceProvider.GetRequiredService<DmsDb>(), s.ServiceProvider);
    }

    async Task<T> Exclusive<T>(Func<Task<T>> f)
    {
        if (!await _gate.WaitAsync(0)) throw AppException.Conflict("توجد عملية نسخ أو استعادة جارية. انتظروا اكتمالها.");
        try { return await f(); }
        finally { _gate.Release(); }
    }

    // ───── أدوات PostgreSQL ─────

    string Tool(string name)
    {
        if (OperatingSystem.IsWindows()) name += ".exe";
        if (!string.IsNullOrEmpty(options.PostgresBin)) return Path.Combine(options.PostgresBin, name);
        if (OperatingSystem.IsWindows())
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PostgreSQL");
            if (Directory.Exists(root))
                foreach (var d in Directory.GetDirectories(root).OrderByDescending(d => int.TryParse(Path.GetFileName(d), out var v) ? v : 0))
                    if (File.Exists(Path.Combine(d, "bin", name))) return Path.Combine(d, "bin", name);
        }
        return name;
    }

    async Task<string> RunTool(string tool, string? database, params string[] args)
    {
        var c = new NpgsqlConnectionStringBuilder(conn.ConnectionString);
        var psi = new ProcessStartInfo(Tool(tool)) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PGHOST"] = c.Host;
        psi.Environment["PGPORT"] = c.Port.ToString();
        psi.Environment["PGUSER"] = c.Username;
        psi.Environment["PGPASSWORD"] = c.Password;
        if (database != null) psi.Environment["PGDATABASE"] = database;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"تعذر تشغيل {tool}");
        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{tool} ({p.ExitCode}): {(await se).Trim()}");
        return await so;
    }

    string DbName => new NpgsqlConnectionStringBuilder(conn.ConnectionString).Database!;

    async Task Admin(params string[] sql)
    {
        var cs = new NpgsqlConnectionStringBuilder(conn.ConnectionString) { Database = "postgres", Pooling = false }.ToString();
        await using var c = new NpgsqlConnection(cs);
        await c.OpenAsync();
        foreach (var s in sql) { await using var cmd = new NpgsqlCommand(s, c) { CommandTimeout = 120 }; await cmd.ExecuteNonQueryAsync(); }
    }

    /// <summary>
    /// ينهي اتصالات البرنامج بالقاعدتين قبل تبديلهما. عمليات PostgreSQL الداخلية (autovacuum) تُستثنى:
    /// حسابنا لا يملك إنهاءها، وRENAME يوقفها بنفسه.
    /// </summary>
    Task Detach(params string[] names) => Admin($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname IN ({string.Join(", ", names.Select(n => $"'{n}'"))}) AND backend_type = 'client backend' AND usename = current_user AND pid <> pg_backend_pid()");

    /// <summary>بلا FORCE للسبب نفسه: يرفضه PostgreSQL لغير المدير إن كان autovacuum يعمل في القاعدة.</summary>
    async Task Drop(string name) { await Detach(name); await Admin($"DROP DATABASE IF EXISTS \"{name}\""); }

    // ───── النسخ ─────

    public Task<BackupRecord> Create(BackupKind kind) => Exclusive(() => CreateCore(kind));

    async Task<BackupRecord> CreateCore(BackupKind kind)
    {
        if (options.BackupPassphrase.Length < 12) throw AppException.Conflict("لم تُضبط عبارة تشفير النسخ الاحتياطية (Dms:BackupPassphrase) في إعدادات الخادم");
        var rec = new BackupRecord { Id = Guid.NewGuid(), Kind = kind, Status = BackupStatus.Running, StartedAt = DateTime.UtcNow };
        var stamp = options.LocalNow.ToString("yyyy-MM-dd_HHmmss");
        rec.FileName = $"dms_{stamp}_{kind.ToString().ToLowerInvariant()}{Ext}";
        rec.Path = Path.Combine(Dir, rec.FileName);
        await Scoped(async (db, _) => { db.Backups.Add(rec); return await db.SaveChangesAsync(); });
        var tmp = Path.Combine(options.Sub("tmp"), rec.Id.ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var dump = Path.Combine(tmp, "database.dump");
            await RunTool("pg_dump", DbName, "--format=custom", "--no-owner", "--no-privileges", "--file=" + dump);
            // الملفات تُنسخ بعد قاعدة البيانات: كل ملف يشير إليه السجل يكون موجوداً حتماً
            var part = rec.Path + ".part";
            await Task.Run(() => Pack(part, dump, rec));
            File.Move(part, rec.Path);
            rec.Size = new FileInfo(rec.Path).Length;
            rec.Sha256 = await HashFile(rec.Path);
            var second = settings.Get("backup.secondary_dir");
            if (second != "")
            {
                Directory.CreateDirectory(second);
                var copy = Path.Combine(second, rec.FileName);
                await Task.Run(() => File.Copy(rec.Path, copy, true));
                if (await HashFile(copy) != rec.Sha256) throw new IOException("النسخة المنفصلة لا تطابق الأصل");
                rec.SecondaryPath = copy;
            }
            rec.Status = BackupStatus.Succeeded;
        }
        catch (Exception e)
        {
            log.LogError(e, "فشل النسخ الاحتياطي");
            rec.Status = BackupStatus.Failed;
            rec.Error = e.Message;
            File.Delete(rec.Path + ".part");
        }
        finally { Directory.Delete(tmp, true); }
        rec.FinishedAt = DateTime.UtcNow;
        await Scoped(async (db, sp) =>
        {
            db.Backups.Update(rec);
            if (rec.Status == BackupStatus.Failed)
                await sp.GetRequiredService<Work>().Run(() => sp.GetRequiredService<Notifier>().ToAdmins("BackupFailed", "فشل النسخ الاحتياطي", rec.Error ?? "", Priority.Urgent));
            return await db.SaveChangesAsync();
        });
        if (kind == BackupKind.Scheduled && rec.Status == BackupStatus.Succeeded) await Prune();
        return rec;
    }

    void Pack(string target, string dump, BackupRecord rec)
    {
        var root = options.Sub("storage");
        using var f = new FileStream(target, FileMode.Create, FileAccess.Write);
        using var sealedOut = new Sealed.Writer(f, options.BackupPassphrase);
        var files = new List<FileHash>();
        using (var tar = new TarWriter(sealedOut, TarEntryFormat.Pax, true))
        {
            void Add(string path, string name)
            {
                using var s = File.OpenRead(path);
                var size = s.Length;
                files.Add(new(name, size, Convert.ToHexString(SHA256.HashData(s))));
                s.Position = 0;
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = s });
            }
            Add(dump, "database.dump");
            foreach (var p in Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories)) Add(p, "storage/" + Path.GetRelativePath(root, p).Replace('\\', '/'));
            using var m = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, rec.StartedAt, "database.dump", files)));
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "manifest.json") { DataStream = m });
        }
        sealedOut.Complete();
        f.Flush(true);
        rec.FileCount = files.Count - 1;
    }

    static async Task<string> HashFile(string path) { await using var s = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(s)); }

    async Task Prune()
    {
        var keep = settings.Int("backup.keep");
        await Scoped(async (db, _) =>
        {
            foreach (var b in await db.Backups.Where(b => b.Kind == BackupKind.Scheduled && b.Status == BackupStatus.Succeeded && b.PrunedAt == null).OrderByDescending(b => b.StartedAt).Skip(keep).ToListAsync())
            {
                try { File.Delete(b.Path); if (b.SecondaryPath != null) File.Delete(b.SecondaryPath); b.PrunedAt = DateTime.UtcNow; }
                catch (IOException e) { log.LogWarning(e, "تعذر حذف نسخة قديمة {File}", b.FileName); }
            }
            return await db.SaveChangesAsync();
        });
    }

    // ───── التحقق والاستعادة ─────

    /// <summary>يفك التشفير ويطابق بصمة كل ملف مع البيان. يستخرج إلى مجلد عند تمريره.</summary>
    void Unpack(string path, string pass, string? extractTo)
    {
        using var f = File.OpenRead(path);
        using var plain = new Sealed.Reader(f, pass);
        using var tar = new TarReader(plain, true);
        var seen = new Dictionary<string, FileHash>();
        Manifest? manifest = null;
        while (tar.GetNextEntry() is { } e)
        {
            if (e.Name == "manifest.json") { manifest = JsonSerializer.Deserialize<Manifest>(e.DataStream!); continue; }
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            FileStream? o = null;
            try
            {
                if (extractTo != null)
                {
                    var full = Path.GetFullPath(Path.Combine(extractTo, e.Name));
                    if (!full.StartsWith(Path.GetFullPath(extractTo) + Path.DirectorySeparatorChar)) throw new InvalidDataException("مسار غير صالح داخل النسخة");
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    o = File.Create(full);
                }
                var buf = new byte[81920];
                long size = 0;
                int n;
                while (e.DataStream != null && (n = e.DataStream.Read(buf)) > 0) { hash.AppendData(buf, 0, n); o?.Write(buf, 0, n); size += n; }
                seen[e.Name] = new(e.Name, size, Convert.ToHexString(hash.GetHashAndReset()));
            }
            finally { o?.Dispose(); }
        }
        // متابعة القراءة حتى الكتلة الأخيرة الموثقة لكشف أي اقتطاع
        plain.CopyTo(Stream.Null);
        if (manifest == null) throw new InvalidDataException("بيان النسخة مفقود");
        foreach (var m in manifest.Files) if (!seen.TryGetValue(m.Name, out var s) || s != m) throw new InvalidDataException($"الملف {m.Name} لا يطابق البيان");
    }

    string ResolvePass(string? pass) => string.IsNullOrEmpty(pass) ? options.BackupPassphrase : pass;

    /// <summary>النسخة إما من السجل أو ملف موجود في أحد مجلدي النسخ (بعد نقل الخادم مثلاً).</summary>
    async Task<(BackupRecord? Rec, string Path)> Find(string fileName)
    {
        if (fileName != Path.GetFileName(fileName) || !fileName.EndsWith(Ext)) throw AppException.Invalid("اسم النسخة غير صالح");
        var rec = await Scoped((db, _) => db.Backups.AsNoTracking().FirstOrDefaultAsync(b => b.FileName == fileName));
        foreach (var p in new[] { rec?.Path, rec?.SecondaryPath, Path.Combine(Dir, fileName), settings.Get("backup.secondary_dir") is { Length: > 0 } s ? Path.Combine(s, fileName) : null })
            if (p != null && File.Exists(p)) return (rec, p);
        throw AppException.NotFound("ملف النسخة");
    }

    async Task Mark(string file, Action<BackupRecord> set) => await Scoped(async (db, _) =>
    {
        foreach (var b in await db.Backups.Where(b => b.FileName == file).ToListAsync()) set(b);
        return await db.SaveChangesAsync();
    });

    public Task<object> Verify(string fileName, string? pass) => Exclusive<object>(async () =>
    {
        var (rec, path) = await Find(fileName);
        string? error = null;
        try
        {
            if (rec?.Sha256 != null && await HashFile(path) != rec.Sha256) throw new InvalidDataException("بصمة الملف تغيرت منذ إنشائه");
            await Task.Run(() => Unpack(path, ResolvePass(pass), null));
        }
        catch (Exception e) when (e is InvalidDataException or IOException) { error = e.Message; }
        await Mark(fileName, b => (b.VerifiedAt, b.VerifiedOk) = (DateTime.UtcNow, error == null));
        return new { ok = error == null, error };
    });

    async Task<(string Tmp, string Db, int Transactions, int Files)> RestoreToNewDatabase(string path, string? pass)
    {
        var tmp = Path.Combine(options.Sub("tmp"), "restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        var name = $"{DbName}_r{DateTime.UtcNow:yyMMddHHmmss}";
        try
        {
            await Task.Run(() => Unpack(path, ResolvePass(pass), tmp));
            await Admin($"CREATE DATABASE \"{name}\" TEMPLATE template0 ENCODING 'UTF8'");
            await RunTool("pg_restore", name, "--exit-on-error", "--no-owner", "--no-privileges", "--dbname=" + name, Path.Combine(tmp, "database.dump"));
            // تحقق فعلي: كل مرفق مسجل في القاعدة المستعادة موجود ضمن الملفات المستخرجة
            var cs = new NpgsqlConnectionStringBuilder(conn.ConnectionString) { Database = name, Pooling = false }.ToString();
            await using var c = new NpgsqlConnection(cs);
            await c.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT storage_key FROM attachments", c);
            var files = 0;
            await using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync())
                {
                    files++;
                    if (!File.Exists(Path.Combine(tmp, "storage", r.GetString(0)))) throw new InvalidDataException("النسخة تفتقد المرفق " + r.GetString(0));
                }
            await using var count = new NpgsqlCommand("SELECT count(*)::int FROM transactions", c);
            return (tmp, name, (int)(await count.ExecuteScalarAsync())!, files);
        }
        catch
        {
            Directory.Delete(tmp, true);
            await Drop(name);
            throw;
        }
    }

    /// <summary>اختبار استعادة فعلي في قاعدة مؤقتة دون المساس بالنظام العامل.</summary>
    public Task<object> Drill(string fileName, string? pass) => Exclusive<object>(async () =>
    {
        var (_, path) = await Find(fileName);
        try
        {
            var (tmp, name, tx, files) = await RestoreToNewDatabase(path, pass);
            Directory.Delete(tmp, true);
            await Drop(name);
            await Mark(fileName, b => (b.DrillAt, b.DrillOk, b.VerifiedAt, b.VerifiedOk) = (DateTime.UtcNow, true, DateTime.UtcNow, true));
            return new { ok = true, transactions = tx, files };
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or PostgresException)
        {
            log.LogError(e, "فشل اختبار الاستعادة");
            await Mark(fileName, b => (b.DrillAt, b.DrillOk) = (DateTime.UtcNow, false));
            return new { ok = false, error = e.Message };
        }
    });

    /// <summary>
    /// الاستعادة: تُبنى قاعدة جديدة كاملة وتُفحص أولاً، ثم تُستبدل القاعدة العاملة بتغيير الاسم.
    /// أي فشل قبل الاستبدال يترك النظام على حاله.
    /// </summary>
    public Task<object> Restore(string fileName, string? pass, RequestContext by) => Exclusive<object>(async () =>
    {
        var (_, path) = await Find(fileName);
        string tmp, fresh;
        try { (tmp, fresh, _, _) = await RestoreToNewDatabase(path, pass); }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or PostgresException)
        {
            log.LogError(e, "فشل تجهيز الاستعادة");
            throw AppException.Conflict("لم تُنفذ الاستعادة ولم يتغير شيء: " + e.Message);
        }
        BackupRecord safety;
        List<BackupRecord> records;
        maintenance.Reason = "تجري استعادة نسخة احتياطية";
        maintenance.Active = true;
        try
        {
            // مهلة قصيرة لإتمام الطلبات الجارية قبل أخذ نسخة الأمان
            await Task.Delay(1500);
            safety = await CreateCore(BackupKind.Safety);
            if (safety.Status != BackupStatus.Succeeded)
            {
                Directory.Delete(tmp, true);
                await Drop(fresh);
                throw AppException.Conflict("أُلغيت الاستعادة لفشل إنشاء نسخة الأمان: " + safety.Error);
            }
            records = await Scoped((db, _) => db.Backups.AsNoTracking().ToListAsync());
            var device = await Scoped((db, _) => db.Devices.AsNoTracking().FirstAsync(d => d.Id == by.DeviceId));
            string live = DbName, old = fresh + "_old", storage = options.Sub("storage"), oldStorage = storage + ".old-" + fresh[^12..];
            NpgsqlConnection.ClearAllPools();
            await Detach(live, fresh);
            await Admin($"ALTER DATABASE \"{live}\" RENAME TO \"{old}\"");
            try { await Admin($"ALTER DATABASE \"{fresh}\" RENAME TO \"{live}\""); }
            catch { await Admin($"ALTER DATABASE \"{old}\" RENAME TO \"{live}\""); throw; }
            Directory.Move(storage, oldStorage);
            var extracted = Path.Combine(tmp, "storage");
            if (Directory.Exists(extracted)) Directory.Move(extracted, storage);
            else Directory.CreateDirectory(storage);
            NpgsqlConnection.ClearAllPools();
            settings.Invalidate();
            await Scoped(async (db, sp) =>
            {
                await db.Database.MigrateAsync();
                var known = await db.Backups.Select(b => b.Id).ToListAsync();
                // النسخة نفسها سُجلت «قيد التنفيذ» داخل محتواها؛ تُستبدل بحالتها النهائية
                foreach (var r in records) if (known.Contains(r.Id)) db.Backups.Update(r); else db.Backups.Add(r);
                await db.SaveChangesAsync();
                // على خادم بديل لا تعرف البيانات القديمة جهاز المدير؛ يبقى معتمداً كي لا يُقفل النظام في وجهه
                var same = await db.Devices.FirstOrDefaultAsync(d => d.TokenHash == device.TokenHash);
                if (same == null) { (device.Id, device.UnitId) = (0, null); db.Devices.Add(device); }
                else if (same.Status != DeviceStatus.Allowed) (same.Status, same.UnitId, same.StatusChangedAt) = (DeviceStatus.Allowed, null, DateTime.UtcNow);
                await db.SaveChangesAsync();
                await db.Sessions.Where(s => s.EndedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.EndedAt, DateTime.UtcNow).SetProperty(s => s.EndReason, "استعادة نسخة احتياطية"));
                var account = await db.Accounts.AnyAsync(a => a.Id == by.AccountId) ? by.AccountId : (int?)null;
                db.AuditLogs.Add(new AuditLog { At = DateTime.UtcNow, AccountId = account, UnitId = account == null ? null : by.UnitId, Ip = by.Ip, Action = "backup.restore", Entity = "Backup", EntityId = fileName, Details = $"استعادة {fileName} — نسخة الأمان: {safety.FileName}" });
                return await db.SaveChangesAsync();
            });
            await Drop(old);
            Directory.Delete(oldStorage, true);
            Directory.Delete(tmp, true);
        }
        finally { maintenance.Active = false; }
        await Scoped(async (_, sp) =>
        {
            sp.GetRequiredService<SessionCache>().Clear();
            await sp.GetRequiredService<IRealtime>().ToAll("restored", new { });
            return 0;
        });
        return new { ok = true, safety = safety.FileName };
    });

    public async Task<object> List()
    {
        var items = await Scoped((db, _) => db.Backups.AsNoTracking().OrderByDescending(b => b.StartedAt).Take(200).ToListAsync());
        var known = items.Select(i => i.FileName).ToHashSet();
        var second = settings.Get("backup.secondary_dir");
        var foreign = new[] { Dir, second }.Where(d => d != "" && Directory.Exists(d)).SelectMany(d => new DirectoryInfo(d).GetFiles("*" + Ext)).Where(f => !known.Contains(f.Name)).DistinctBy(f => f.Name)
            .Select(f => new { fileName = f.Name, size = f.Length, at = f.LastWriteTimeUtc });
        return new { items = items.Select(b => new { b.Id, b.Kind, b.Status, b.FileName, b.Size, b.FileCount, b.StartedAt, b.FinishedAt, b.VerifiedAt, b.VerifiedOk, b.DrillAt, b.DrillOk, b.Error, b.PrunedAt, HasSecondary = b.SecondaryPath != null, Exists = b.Status == BackupStatus.Succeeded && (File.Exists(b.Path) || File.Exists(b.SecondaryPath)) }), foreign, dir = Dir, secondaryDir = second, busy = Busy };
    }

    /// <summary>نسخ بقيت «قيد التنفيذ» بسبب توقف الخادم أثناءها.</summary>
    public Task MarkInterrupted() => Scoped((db, _) => db.Backups.Where(b => b.Status == BackupStatus.Running)
        .ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, BackupStatus.Failed).SetProperty(b => b.Error, "توقف الخادم أثناء العملية").SetProperty(b => b.FinishedAt, DateTime.UtcNow)));
}
