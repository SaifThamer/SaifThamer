using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dms.Services;

/// <summary>المهام الدورية: تنبيهات المواعيد، النسخ التلقائي، المراقبة، والتنظيف.</summary>
public class Scheduler(IServiceScopeFactory scopes, BackupService backups, SettingsStore settings, DmsOptions options, JobStatus jobs, Maintenance maintenance, ILogger<Scheduler> log) : BackgroundService
{
    bool _diskAlerted;
    DateOnly _certificateAlerted;
    DateOnly _lastOrphanRun;
    Dictionary<int, string> _online = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await backups.MarkInterrupted();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        do
        {
            if (maintenance.Active) continue;
            await Run("تنبيهات المواعيد", Deadlines);
            await Run("مراقبة الخادم", Monitor);
            await Run("النسخ الاحتياطي التلقائي", Backup);
            await Run("تنظيف الملفات غير المرتبطة", Orphans);
        } while (await WaitNext(timer, stop));
    }

    static async Task<bool> WaitNext(PeriodicTimer t, CancellationToken stop) { try { return await t.WaitForNextTickAsync(stop); } catch (OperationCanceledException) { return false; } }

    async Task Run(string name, Func<IServiceProvider, Task> job)
    {
        try
        {
            await using var s = scopes.CreateAsyncScope();
            await job(s.ServiceProvider);
            jobs.Report(name, null);
        }
        catch (Exception e) { log.LogError(e, "فشلت المهمة الدورية {Job}", name); jobs.Report(name, e.Message); }
    }

    public Task Deadlines(IServiceProvider sp)
    {
        var db = sp.GetRequiredService<DmsDb>();
        var notifier = sp.GetRequiredService<Notifier>();
        return sp.GetRequiredService<Work>().Run(async () =>
        {
            var now = DateTime.UtcNow;
            var soon = now.AddHours(settings.Int("deadline.soon_hours"));
            var recs = await db.Recipients.Include(r => r.Transaction).Include(r => r.Unit).Include(r => r.Referral)
                .Where(r => r.SentAt != null && r.FinishedAt == null && ((r.Deadline < now && r.OverdueNotifiedAt == null) || (r.Deadline >= now && r.Deadline < soon && r.DueSoonNotifiedAt == null))).Take(500).ToListAsync();
            foreach (var r in recs)
            {
                var info = $"{r.Transaction.Number} — {r.Transaction.Subject}";
                if (r.Deadline < now)
                {
                    r.OverdueNotifiedAt = now;
                    notifier.ToUnit(r.UnitId, "Overdue", "تجاوزتم موعد إنجاز إحالة", info, Priority.Urgent, r.Referral.FromUnitId, r.TransactionId, r.Id);
                    notifier.ToUnit(r.Referral.FromUnitId, "Overdue", $"تأخرت {r.Unit.Name} عن موعد الإنجاز", info, Priority.High, r.UnitId, r.TransactionId, r.Id);
                }
                else
                {
                    r.DueSoonNotifiedAt = now;
                    notifier.ToUnit(r.UnitId, "DueSoon", "اقترب موعد إنجاز إحالة", info, Priority.High, r.Referral.FromUnitId, r.TransactionId, r.Id);
                }
            }
            var txs = await db.Transactions.Where(t => t.CompletedAt == null && ((t.Deadline < now && t.OverdueNotifiedAt == null) || (t.Deadline >= now && t.Deadline < soon && t.DueSoonNotifiedAt == null))).Take(500).ToListAsync();
            foreach (var t in txs)
            {
                var late = t.Deadline < now;
                if (late) t.OverdueNotifiedAt = now; else t.DueSoonNotifiedAt = now;
                notifier.ToUnit(t.OwnerUnitId, late ? "Overdue" : "DueSoon", late ? "معاملة تجاوزت موعدها النهائي" : "اقترب الموعد النهائي لمعاملة", $"{t.Number} — {t.Subject}", late ? Priority.Urgent : Priority.High, null, t.Id);
            }
        });
    }

    async Task Monitor(IServiceProvider sp)
    {
        var db = sp.GetRequiredService<DmsDb>();
        var work = sp.GetRequiredService<Work>();
        var notifier = sp.GetRequiredService<Notifier>();
        var free = HealthService.FreeGb(options.DataDir);
        var low = free < settings.Int("monitor.disk_min_gb");
        if (low && !_diskAlerted) await work.Run(() => notifier.ToAdmins("System", "مساحة التخزين منخفضة", $"المتبقي {free:0.#} غيغابايت على قرص بيانات الخادم", Priority.Urgent));
        _diskAlerted = low;
        var day = DateOnly.FromDateTime(options.LocalNow);
        if (options.CertificateExpiring && _certificateAlerted.AddDays(7) <= day)
        {
            _certificateAlerted = day;
            await work.Run(() => notifier.ToAdmins("System", "شهادة الخادم تقترب من الانتهاء", $"تنتهي في {options.CertificateExpires:yyyy-MM-dd}. شغّلوا ملف التثبيت DMS-Setup على الخادم لتجديدها قبل ذلك.", Priority.Urgent));
        }

        var rt = sp.GetRequiredService<IRealtime>();
        var now = DateTime.UtcNow;
        var active = await db.Sessions.Where(s => s.EndedAt == null && s.ExpiresAt > now).Select(s => new { s.Id, s.DeviceId, s.Device.Name, Unit = s.Account.Unit.Name }).ToListAsync();
        var online = active.Where(s => rt.IsSessionOnline(s.Id)).DistinctBy(s => s.DeviceId).ToDictionary(s => s.DeviceId, s => $"{s.Name} — {s.Unit}");
        if (settings.Bool("monitor.device_offline"))
        {
            // خروج المستخدم نظامياً ينهي الجلسة فلا يُعد انقطاعاً
            var lost = _online.Where(o => !online.ContainsKey(o.Key) && active.Any(a => a.DeviceId == o.Key)).Select(o => o.Value).ToList();
            if (lost.Count > 0) await work.Run(() => notifier.ToAdmins("System", "انقطع اتصال جهاز", string.Join("، ", lost), Priority.Normal));
        }
        _online = online;
    }

    async Task Backup(IServiceProvider sp)
    {
        if (!settings.Bool("backup.enabled") || backups.Busy) return;
        var local = options.LocalNow;
        var due = local.Date + TimeOnly.ParseExact(settings.Get("backup.time"), "HH:mm").ToTimeSpan();
        if (local < due) return;
        var dueUtc = options.ToUtc(DateOnly.FromDateTime(local)) + due.TimeOfDay;
        var db = sp.GetRequiredService<DmsDb>();
        // محاولة واحدة لكل موعد؛ إن كان الخادم متوقفاً وقتها تُنفذ عند عودته
        if (await db.Backups.AnyAsync(b => b.Kind == BackupKind.Scheduled && b.StartedAt >= dueUtc)) return;
        // تثبيت جديد: لا داعي لنسخة قبل أول موعد فعلي
        if (!await db.Transactions.AnyAsync()) return;
        await backups.Create(BackupKind.Scheduled);
    }

    async Task Orphans(IServiceProvider sp)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (_lastOrphanRun == today) return;
        _lastOrphanRun = today;
        await sp.GetRequiredService<FileService>().CleanOrphans();
    }
}
