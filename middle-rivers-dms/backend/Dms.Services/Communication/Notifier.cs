using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

/// <summary>ينشئ الإشعارات ضمن معاملة الحفظ نفسها ثم يبثها بعد نجاحها. الإشعار محفوظ دائماً ولا يضيع بانقطاع الاتصال.</summary>
public class Notifier(DmsDb db, Work work)
{
    public void ToUnit(int unitId, string type, string title, string body, Priority priority = Priority.Normal, int? from = null, long? tx = null, long? recipient = null)
    {
        var n = new Notification
        {
            UnitId = unitId, Type = type, Title = title, Body = body, Priority = priority, FromUnitId = from, TransactionId = tx, RecipientId = recipient, CreatedAt = DateTime.UtcNow
        };
        db.Notifications.Add(n);
        work.After(async () =>
        {
            var fromName = n.FromUnitId == null ? null : await db.Units.Where(u => u.Id == n.FromUnitId).Select(u => u.Name).FirstOrDefaultAsync();
            var number = n.TransactionId == null ? null : await db.Transactions.Where(t => t.Id == n.TransactionId).Select(t => t.Number).FirstOrDefaultAsync();
            await work.Send(n.UnitId, "notification", new NotificationView(n.Id, n.Type, n.Title, n.Body, n.Priority, fromName, n.TransactionId, number, n.RecipientId, n.CreatedAt, null));
        });
    }

    /// <summary>إشعار إلى جهات إدارة النظام.</summary>
    public async Task ToAdmins(string type, string title, string body, Priority priority = Priority.High)
    {
        var units = await db.Accounts.Where(a => a.IsActive && a.Roles.Any(r => r.Permissions.Any(p => p.Code == Perm.Monitor))).Select(a => a.UnitId).Distinct().ToListAsync();
        foreach (var u in units) ToUnit(u, type, title, body, priority);
    }
}

public record NotificationView(long Id, string Type, string Title, string Body, Priority Priority, string? FromUnit, long? TransactionId, string? TransactionNumber,
    long? RecipientId, DateTime CreatedAt, DateTime? ReadAt);

public class NotificationService(DmsDb db, RequestContext ctx, Work work)
{
    public async Task<object> List(bool unreadOnly, int page, int size)
    {
        var q = db.Notifications.AsNoTracking().Where(n => n.UnitId == ctx.UnitId);
        var unread = await q.CountAsync(n => n.ReadAt == null);
        if (unreadOnly) q = q.Where(n => n.ReadAt == null);
        var items = await q.OrderByDescending(n => n.Id)
            .Select(n => new NotificationView(n.Id, n.Type, n.Title, n.Body, n.Priority, n.FromUnit!.Name, n.TransactionId,
                db.Transactions.Where(t => t.Id == n.TransactionId).Select(t => t.Number).FirstOrDefault(), n.RecipientId, n.CreatedAt, n.ReadAt))
            .ToPage(page, size);
        return new { items.Items, items.Total, items.Page, items.Size, unread };
    }

    /// <summary>
    /// يؤكد الجهاز وصول الإشعارات إليه فعلياً. وصول الإشعار ليس استلاماً رسمياً للمعاملة.
    /// يشمل كل ما سبق upTo كي تُغطى فترات الانقطاع.
    /// </summary>
    public Task Delivered(long upTo) => work.Run(async () =>
    {
        var pending = await db.Notifications.Where(n => n.UnitId == ctx.UnitId && n.Id <= upTo && !db.NotificationReceipts.Any(r => r.NotificationId == n.Id && r.DeviceId == ctx.DeviceId))
            .OrderByDescending(n => n.Id).Take(500).Select(n => new { n.Id, n.Type, n.RecipientId }).ToListAsync();
        if (pending.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var n in pending)
            await db.Database.ExecuteSqlAsync($"INSERT INTO notification_receipts (notification_id, device_id, delivered_at) VALUES ({n.Id}, {ctx.DeviceId}, {now}) ON CONFLICT DO NOTHING");
        var ids = pending.Where(n => n.Type == "ReferralNew" && n.RecipientId != null).Select(n => n.RecipientId!.Value).ToList();
        if (ids.Count == 0) return;
        var hit = await db.Recipients.Where(r => ids.Contains(r.Id) && r.DeliveredAt == null && r.SentAt != null).Select(r => new { r.Id, r.TransactionId, r.Referral.FromUnitId }).ToListAsync();
        await db.Recipients.Where(r => ids.Contains(r.Id) && r.DeliveredAt == null && r.SentAt != null).ExecuteUpdateAsync(u => u.SetProperty(r => r.DeliveredAt, now));
        foreach (var h in hit) work.Push(h.FromUnitId, "tx", new { id = h.TransactionId });
    });

    public async Task Read(long? id)
    {
        var now = DateTime.UtcNow;
        await db.Notifications.Where(n => n.UnitId == ctx.UnitId && n.ReadAt == null && (id == null || n.Id == id)).ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now));
        await work.Send(ctx.UnitId, "notificationsRead", new { id });
    }
}
