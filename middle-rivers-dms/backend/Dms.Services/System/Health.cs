using System.Diagnostics;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public class JobStatus
{
    readonly Dictionary<string, (DateTime At, string? Error)> _jobs = [];
    public void Report(string job, string? error) { lock (_jobs) _jobs[job] = (DateTime.UtcNow, error); }
    public object[] Snapshot() { lock (_jobs) return [.. _jobs.Select(j => new { name = j.Key, lastRun = j.Value.At, ok = j.Value.Error == null, error = j.Value.Error })]; }
}

public class HealthService(DmsDb db, DmsOptions options, SettingsStore settings, IRealtime realtime, JobStatus jobs)
{
    public static double FreeGb(string dir) => new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(dir))! : Path.GetFullPath(dir)).AvailableFreeSpace / 1e9;

    public async Task<object> Report()
    {
        var sw = Stopwatch.StartNew();
        string? dbError = null;
        long dbSize = 0;
        int dbConns = 0;
        string version = "";
        try
        {
            dbSize = (await db.Database.SqlQuery<long>($"SELECT pg_database_size(current_database())").ToListAsync())[0];
            dbConns = (await db.Database.SqlQuery<int>($"SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database()").ToListAsync())[0];
            version = (await db.Database.SqlQuery<string>($"SELECT current_setting('server_version')").ToListAsync())[0];
        }
        catch (Exception e) { dbError = e.Message; }
        var latency = sw.Elapsed.TotalMilliseconds;
        var p = Process.GetCurrentProcess();
        var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(options.DataDir))! : Path.GetFullPath(options.DataDir));
        var last = await db.Backups.Where(b => b.Status == BackupStatus.Succeeded).OrderByDescending(b => b.StartedAt).Select(b => new { b.FileName, b.StartedAt }).FirstOrDefaultAsync();
        var minGb = settings.Int("monitor.disk_min_gb");
        return new
        {
            at = DateTime.UtcNow, startedAt = p.StartTime.ToUniversalTime(), memoryMb = p.WorkingSet64 / 1048576, machine = Environment.MachineName,
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, connections = realtime.ConnectionCount, onlineUnits = realtime.OnlineUnits().Length,
            database = new { ok = dbError == null, error = dbError, latencyMs = Math.Round(latency / 3, 1), sizeMb = dbSize / 1048576, connections = dbConns, version },
            disk = new { freeGb = Math.Round(drive.AvailableFreeSpace / 1e9, 1), totalGb = Math.Round(drive.TotalSize / 1e9, 1), minGb, ok = drive.AvailableFreeSpace / 1e9 >= minGb },
            storage = new { files = await db.Attachments.CountAsync(), sizeMb = (await db.Attachments.SumAsync(a => (long?)a.Size) ?? 0) / 1048576 },
            backup = new { last?.FileName, at = last?.StartedAt, ok = last != null && last.StartedAt > DateTime.UtcNow.AddHours(-49), secondary = settings.Get("backup.secondary_dir") != "" },
            certificate = new { expires = options.CertificateExpires, ok = !options.CertificateExpiring },
            jobs = jobs.Snapshot()
        };
    }
}
