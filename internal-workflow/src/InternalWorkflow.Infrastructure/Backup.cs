using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using InternalWorkflow.Application;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace InternalWorkflow.Infrastructure;

public sealed record BackupOptions(string ConnectionString, string PgBin, string FilesRoot, IReadOnlyList<string> ConfigFiles);
public sealed record BackupManifest(DateTime CreatedAt, string Version, string DumpSha256, long TotalBytes, IReadOnlyList<BackupFile> Files, IReadOnlyDictionary<string, long> RowCounts);
public sealed record BackupFile(string Path, long Size, string Sha256);

/// <summary>
/// Layout of a backup folder:
///   files/                    every stored blob once; blobs never change, so each run copies only the new ones
///   sets/yyyyMMdd-HHmmss/     database.dump, manifest.json and config/ for one point in time
/// A set is complete only when its manifest exists; it is written last.
/// </summary>
public sealed class BackupEngine(BackupOptions options, ILogger<BackupEngine> log)
{
    const string Dump = "database.dump", Manifest = "manifest.json";
    static readonly string[] CountedTables = ["Transactions", "Tasks", "TransactionFiles", "FileVersions", "Messages", "Users", "AuditLogs"];
    NpgsqlConnectionStringBuilder Connection => new(options.ConnectionString);

    public static IReadOnlyList<string> Sets(string target) => Directory.Exists(Path.Combine(target, "sets"))
        ? Directory.EnumerateDirectories(Path.Combine(target, "sets")).Where(d => File.Exists(Path.Combine(d, Manifest))).Order().ToList() : [];

    public async Task<(string Path, BackupManifest Manifest)> RunAsync(string target, int keep, string version, CancellationToken ct)
    {
        var files = Path.GetFullPath(options.FilesRoot);
        var full = Path.GetFullPath(target);
        if ((full + Path.DirectorySeparatorChar).StartsWith(files + Path.DirectorySeparatorChar)) throw new InvalidOperationException("The backup folder must not be inside the file store.");
        var set = Path.Combine(full, "sets", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(Path.Combine(set, "config"));
        var dump = Path.Combine(set, Dump);

        // Database first, files second: a blob is always on disk before the row that names it is committed,
        // so everything the dump refers to exists by the time the files are copied.
        await RunToolAsync("pg_dump", ["-Fc", "-Z", "6", "--no-owner", "-f", dump, Connection.Database!], Connection.Database!, ct);
        await RunToolAsync("pg_restore", ["--list", dump], null, ct);

        // Read after the dump, so this list covers at least everything the dump mentions; extra files are harmless.
        var copied = new List<BackupFile>();
        long total = new FileInfo(dump).Length;
        var expected = await StoredFilesAsync(Connection.ConnectionString, ct);
        foreach (var f in expected)
        {
            var destination = Path.Combine(full, "files", f.Path);
            if (!File.Exists(destination) || new FileInfo(destination).Length != f.Size)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(files, f.Path), destination + ".part", overwrite: true);
                if (await HashAsync(destination + ".part", ct) != f.Sha256) throw new InvalidDataException($"The stored file {f.Path} is damaged: its checksum does not match the database.");
                File.Move(destination + ".part", destination, overwrite: true);
            }
            copied.Add(f); total += f.Size;
        }
        foreach (var c in options.ConfigFiles.Where(File.Exists)) File.Copy(c, Path.Combine(set, "config", Path.GetFileName(c)), true);
        var manifest = new BackupManifest(DateTime.UtcNow, version, await HashAsync(dump, ct), total, copied, await CountRowsAsync(Connection.ConnectionString, ct));
        await File.WriteAllTextAsync(Path.Combine(set, Manifest), JsonSerializer.Serialize(manifest), ct);
        Prune(full, keep);
        return (set, manifest);
    }

    /// <summary>Drops old sets, then blobs that no remaining set mentions. Never touches the newest sets.</summary>
    void Prune(string target, int keep)
    {
        var sets = Sets(target);
        foreach (var old in sets.Take(Math.Max(0, sets.Count - keep))) Directory.Delete(old, true);
        var used = Sets(target).SelectMany(s => ReadManifest(s).Files).Select(f => Path.GetFullPath(Path.Combine(target, "files", f.Path))).ToHashSet();
        var store = Path.Combine(target, "files");
        if (Directory.Exists(store)) foreach (var f in Directory.EnumerateFiles(store, "*.bin", SearchOption.AllDirectories).Where(f => !used.Contains(Path.GetFullPath(f)))) File.Delete(f);
    }

    public static BackupManifest ReadManifest(string set) => JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(Path.Combine(set, Manifest)))!;

    static async Task<List<BackupFile>> StoredFilesAsync(string connection, CancellationToken ct)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT DISTINCT "StoragePath", "Size", "Sha256" FROM (SELECT "StoragePath","Size","Sha256" FROM "FileVersions" UNION SELECT "StoragePath","Size","Sha256" FROM "Attachments") x ORDER BY 1""", c);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<BackupFile>();
        while (await r.ReadAsync(ct)) list.Add(new(r.GetString(0), r.GetInt64(1), r.GetString(2)));
        return list;
    }

    static async Task<Dictionary<string, long>> CountRowsAsync(string connection, CancellationToken ct)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(ct);
        var counts = new Dictionary<string, long>();
        foreach (var t in CountedTables) { await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM \"{t}\"", c); counts[t] = (long)(await cmd.ExecuteScalarAsync(ct))!; }
        return counts;
    }

    /// <summary>
    /// Proves a set can be restored: checks every checksum, restores the dump into a scratch database, and confirms that each
    /// file the restored database refers to is present. The live system is not touched.
    /// </summary>
    public async Task<string> VerifyAsync(string set, CancellationToken ct)
    {
        var scratch = "iw_verify_" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var manifest = await RestoreDatabaseAsync(set, scratch, ct);
            var store = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(set)))!, "files");
            var restored = await StoredFilesAsync(new NpgsqlConnectionStringBuilder(Connection.ConnectionString) { Database = scratch }.ConnectionString, ct);
            foreach (var f in restored)
                if (!File.Exists(Path.Combine(store, f.Path)) || await HashAsync(Path.Combine(store, f.Path), ct) != f.Sha256) throw new InvalidDataException($"File {f.Path} is missing or damaged in the backup.");
            var counts = await CountRowsAsync(new NpgsqlConnectionStringBuilder(Connection.ConnectionString) { Database = scratch }.ConnectionString, ct);
            return $"{restored.Count} files, {string.Join(", ", counts.Select(c => $"{c.Key}={c.Value}"))}, taken {manifest.CreatedAt:u}";
        }
        finally { await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{scratch}\" WITH (FORCE)", CancellationToken.None); }
    }

    /// <summary>
    /// Replaces the live database and brings back every file. The server must be stopped. The previous database is kept under
    /// another name, so a wrong choice can be undone.
    /// </summary>
    public async Task<string> RestoreAsync(string set, CancellationToken ct)
    {
        var live = Connection.Database!;
        var incoming = live + "_incoming";
        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{incoming}\" WITH (FORCE)", ct);
        var manifest = await RestoreDatabaseAsync(set, incoming, ct);
        var store = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(set)))!, "files");
        foreach (var f in manifest.Files)
        {
            var source = Path.Combine(store, f.Path);
            var destination = Path.Combine(options.FilesRoot, f.Path);
            if (File.Exists(destination) && await HashAsync(destination, ct) == f.Sha256) continue;
            if (await HashAsync(source, ct) != f.Sha256) throw new InvalidDataException($"File {f.Path} is damaged in the backup.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination + ".part", true);
            File.Move(destination + ".part", destination, true);
        }
        NpgsqlConnection.ClearAllPools();
        var previous = $"{live}_before_{DateTime.Now:yyyyMMddHHmmss}";
        if (await DatabaseExistsAsync(live, ct)) await ExecuteAdminAsync($"ALTER DATABASE \"{live}\" RENAME TO \"{previous}\"", ct);
        await ExecuteAdminAsync($"ALTER DATABASE \"{incoming}\" RENAME TO \"{live}\"", ct);
        log.LogWarning("Restored {Set}; the previous database is kept as {Previous}", set, previous);
        return previous;
    }

    async Task<BackupManifest> RestoreDatabaseAsync(string set, string database, CancellationToken ct)
    {
        var manifest = ReadManifest(set);
        var dump = Path.Combine(set, Dump);
        if (await HashAsync(dump, ct) != manifest.DumpSha256) throw new InvalidDataException("The database dump is damaged: its checksum does not match.");
        await ExecuteAdminAsync($"CREATE DATABASE \"{database}\" TEMPLATE template0 ENCODING 'UTF8'", ct);
        await RunToolAsync("pg_restore", ["--no-owner", "--exit-on-error", "-d", database, dump], database, ct);
        return manifest;
    }

    async Task<bool> DatabaseExistsAsync(string name, CancellationToken ct)
    {
        await using var c = await AdminAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", c) { Parameters = { new() { Value = name } } };
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }
    async Task<NpgsqlConnection> AdminAsync(CancellationToken ct)
    {
        var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(options.ConnectionString) { Database = "postgres", Pooling = false }.ConnectionString);
        await c.OpenAsync(ct);
        return c;
    }
    async Task ExecuteAdminAsync(string sql, CancellationToken ct)
    {
        await using var c = await AdminAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var s = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct));
    }

    async Task RunToolAsync(string tool, string[] args, string? database, CancellationToken ct)
    {
        var exe = Path.Combine(options.PgBin, OperatingSystem.IsWindows() ? tool + ".exe" : tool);
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        // The password goes through the environment, never the command line, where other processes could read it.
        var c = Connection;
        (info.Environment["PGHOST"], info.Environment["PGPORT"], info.Environment["PGUSER"], info.Environment["PGPASSWORD"]) = (c.Host, c.Port.ToString(), c.Username, c.Password);
        if (database is not null) info.Environment["PGDATABASE"] = database;
        using var p = Process.Start(info) ?? throw new InvalidOperationException($"{tool} did not start.");
        var error = p.StandardError.ReadToEndAsync(ct);
        await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new InvalidOperationException($"{tool} failed: {(await error).Trim()}");
    }
}

/// <summary>Runs backups for the scheduler and the administrator, one at a time, and records every outcome.</summary>
public sealed class BackupService(IAppDb db, UnitOfWork uow, IActorAccessor accessor, SettingsService settings, BackupEngine engine, ILogger<BackupService> log)
{
    static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<BackupLog> RunAsync(string defaultPath, string version, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) throw AppException.Conflict("backup_running", "A backup is already running.");
        try
        {
            var entry = new BackupLog { StartedAt = uow.Now, TriggeredBy = accessor.Current.UserName };
            var keep = await settings.IntAsync(SettingsService.BackupKeep);
            var primary = await settings.GetAsync(SettingsService.BackupPath) is { Length: > 0 } p ? p : defaultPath;
            var second = await settings.GetAsync(SettingsService.BackupSecondPath);
            try
            {
                var (path, manifest) = await engine.RunAsync(primary, keep, version, ct);
                (entry.Path, entry.SizeBytes, entry.FileCount) = (path, manifest.TotalBytes, manifest.Files.Count);
                if (second is { Length: > 0 }) await engine.RunAsync(second, keep, version, ct);
                entry.Success = true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Backup failed");
                entry.Error = e.Message.Length > 1000 ? e.Message[..1000] : e.Message;
            }
            entry.FinishedAt = DateTime.UtcNow;
            await uow.RunAsync(null, async () =>
            {
                db.BackupLogs.Add(entry);
                uow.Audit("backup.run", details: entry.Error ?? entry.Path, success: entry.Success);
                if (entry.Success) return;
                var admins = await db.Users.Where(u => u.IsActive && u.Roles.Any(r => r.Role.IsSystem || r.Role.Permissions.Any(x => x.PermissionCode == Permissions.AdminServer))).Select(u => u.Id).ToListAsync(ct);
                uow.Notify(admins, NotificationType.BackupFailed, entry.Error ?? "");
            });
            return entry;
        }
        finally { Gate.Release(); }
    }
}
