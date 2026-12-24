using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using InternalWorkflow.Application;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Serilog.Core;
using Serilog.Events;

namespace InternalWorkflow.Server;

public sealed class DiscoveryResponder(ServerOptions options, ServerIdentity identity, IServiceScopeFactory scopes, ILogger<DiscoveryResponder> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.DiscoveryEnabled) return;
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        // Windows reports "port unreachable" from an earlier reply as an error on the next receive; ignore it.
        if (OperatingSystem.IsWindows()) udp.Client.IOControl(unchecked((int)0x9800000C), [0], null);
        try { udp.Client.Bind(new IPEndPoint(IPAddress.Any, options.DiscoveryPort)); }
        catch (SocketException e) { log.LogError(e, "Discovery port {Port} is not available; clients must use the server address", options.DiscoveryPort); return; }
        log.LogInformation("Answering discovery requests on UDP {Port}", options.DiscoveryPort);
        var (second, sent) = (0L, 0);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var request = await udp.ReceiveAsync(stop);
                if (Discovery.ParseRequest(request.Buffer) is not { } nonce) continue;
                var now = Environment.TickCount64 / 1000;
                if (now != second) (second, sent) = (now, 0);
                if (++sent > 100) continue;
                await using var scope = scopes.CreateAsyncScope();
                var name = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetAsync(SettingsService.ServerName);
                await udp.SendAsync(Discovery.Response(nonce, options.ServerId, name, identity.Version, options.HttpsPort, identity.Fingerprint), request.RemoteEndPoint, stop);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { log.LogWarning(e, "Discovery request failed"); }
        }
    }
}

/// <summary>Once a minute: deadline notices, expired sessions and locks, abandoned uploads and the daily backup.</summary>
public sealed class Scheduler(IServiceScopeFactory scopes, ServerOptions options, ServerIdentity identity, FileStorage storage, ILogger<Scheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try { do { await TickAsync(stop); } while (await timer.WaitForNextTickAsync(stop)); }
        catch (OperationCanceledException) { }
    }

    public async Task TickAsync(CancellationToken stop)
    {
        await StepAsync("deadlines", async s => await s.GetRequiredService<NotificationService>().SendDeadlineNoticesAsync(await s.GetRequiredService<SettingsService>().IntAsync(SettingsService.DueSoonHours)));
        await StepAsync("sessions", ExpireAsync);
        await StepAsync("uploads", _ => { storage.CleanIncoming(TimeSpan.FromHours(24)); return Task.CompletedTask; });
        await StepAsync("backup", s => BackupIfDueAsync(s, stop));
    }

    // One failing job must not stop the others or the service.
    async Task StepAsync(string name, Func<IServiceProvider, Task> job)
    {
        try { await using var scope = scopes.CreateAsyncScope(); await job(scope.ServiceProvider); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { log.LogError(e, "Scheduled job {Job} failed", name); }
    }

    static async Task ExpireAsync(IServiceProvider s)
    {
        var db = s.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        await db.FileLocks.Where(l => l.ExpiresAt < now).ExecuteDeleteAsync();
        var idle = now.AddMinutes(-await s.GetRequiredService<SettingsService>().IntAsync(SettingsService.IdleMinutes));
        var ended = await db.Sessions.Where(x => x.RevokedAt == null && (x.ExpiresAt < now || x.LastActivityAt < idle)).Select(x => x.Id).ToListAsync();
        if (ended.Count == 0) return;
        await db.Sessions.Where(x => ended.Contains(x.Id)).ExecuteUpdateAsync(x => x.SetProperty(y => y.RevokedAt, now));
        await s.GetRequiredService<IRealtime>().EndSessionsAsync(ended);
    }

    async Task BackupIfDueAsync(IServiceProvider s, CancellationToken stop)
    {
        var settings = s.GetRequiredService<SettingsService>();
        if (await settings.GetAsync(SettingsService.BackupEnabled) != "true") return;
        // The last time the clock passed the configured hour. If the PC was off then, the backup runs after it starts.
        var due = DateTime.Today + TimeOnly.ParseExact(await settings.GetAsync(SettingsService.BackupTime), "HH:mm").ToTimeSpan();
        if (due > DateTime.Now) due = due.AddDays(-1);
        var dueUtc = due.ToUniversalTime();
        var db = s.GetRequiredService<AppDbContext>();
        var last = await db.BackupLogs.OrderByDescending(b => b.StartedAt).FirstOrDefaultAsync(stop);
        if (last is null && !await db.Transactions.AnyAsync(stop)) return; // nothing to protect right after installation
        if (last?.StartedAt >= dueUtc && (last.Success || last.StartedAt > DateTime.UtcNow.AddHours(-1))) return; // retry a failure hourly
        await s.GetRequiredService<BackupService>().RunAsync(options.BackupDir, identity.Version, stop);
    }
}

public sealed record ServerIdentity(string Version, string Fingerprint, DateTime StartedAt);

/// <summary>Keeps the latest warnings and errors for the administration page; the complete log is in the rolling files.</summary>
public sealed class RecentErrors : ILogEventSink
{
    readonly ConcurrentQueue<ErrorLogEntry> _items = new();
    public void Emit(LogEvent e)
    {
        if (e.Level < LogEventLevel.Warning) return;
        _items.Enqueue(new(e.Timestamp.UtcDateTime, e.Level.ToString(), e.RenderMessage() + (e.Exception is { } x ? $" | {x.GetType().Name}: {x.Message}" : "")));
        while (_items.Count > 300) _items.TryDequeue(out _);
    }
    public IReadOnlyList<ErrorLogEntry> Items => [.. _items.Reverse()];
}
