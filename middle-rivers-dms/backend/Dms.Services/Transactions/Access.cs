using System.Linq.Expressions;
using System.Text.Json;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

/// <summary>
/// المرجع الوحيد لقاعدة الاطلاع: الجهة ترى المعاملة إذا كانت مالكتها أو أُحيلت إليها فعلاً، وكان تخويلها يغطي درجة السرية.
/// كل استعلام عن المعاملات أو الكتب أو المرفقات أو البحث أو التقارير يمر من هنا.
/// </summary>
public class Access(DmsDb db, RequestContext ctx, Audit audit)
{
    public static Expression<Func<Transaction, bool>> VisibleTo(int unit, Confidentiality clearance) =>
        t => t.Confidentiality <= clearance && (t.OwnerUnitId == unit || t.Recipients.Any(r =>
            r.UnitId == unit && r.Status != RecipientStatus.Queued && !(r.Status == RecipientStatus.Cancelled && r.ReceivedAt == null)));

    public IQueryable<Transaction> Visible() => db.Transactions.Where(VisibleTo(ctx.UnitId, ctx.Clearance));

    public Task<bool> CanSee(long txId) => Visible().AnyAsync(t => t.Id == txId);

    /// <summary>يتحقق من حق الاطلاع، ويسجل كل محاولة وصول إلى المعاملات السرية نجحت أم رُفضت.</summary>
    public async Task Check(long txId, string what)
    {
        var t = await db.Transactions.Where(x => x.Id == txId).Select(x => new { x.Number, x.Confidentiality }).FirstOrDefaultAsync();
        var ok = t != null && await CanSee(txId);
        if (t != null && (t.Confidentiality >= Confidentiality.Secret || !ok))
            await audit.Write(ok ? "secret.access" : "access.denied", "Transaction", txId, $"{what} — {t.Number}", ok);
        if (!ok) throw AppException.NotFound("المعاملة");
    }

    /// <summary>يقفل صف المعاملة حتى نهاية العملية لمنع تضارب التحديثات بين الأجهزة.</summary>
    public async Task<Transaction> Lock(long txId)
    {
        await Check(txId, "إجراء");
        var t = (await db.Transactions.FromSql($"SELECT t.*, t.xmin FROM transactions t WHERE id = {txId} FOR UPDATE").ToListAsync()).Single();
        return t;
    }
}

public class HistoryWriter(DmsDb db, RequestContext ctx)
{
    public static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Add(long txId, string action, string summary, long? recipientId = null, object? changes = null) =>
        db.History.Add(new TransactionHistory
        {
            TransactionId = txId, RecipientId = recipientId, UnitId = ctx.UnitId == 0 ? null : ctx.UnitId, DeviceId = ctx.DeviceId == 0 ? null : ctx.DeviceId, Ip = ctx.Ip == "" ? null : ctx.Ip,
            Action = action, Summary = summary, Changes = changes == null ? null : JsonSerializer.Serialize(changes, Json), At = DateTime.UtcNow
        });
}
