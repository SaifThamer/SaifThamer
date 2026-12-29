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
    /// <summary>الإحالة تمنح حق الاطلاع متى أُرسلت فعلاً؛ لا قبل دورها، ولا بعد إلغائها قبل الاستلام.</summary>
    static Expression<Func<ReferralRecipient, bool>> Grants(int unit) =>
        r => r.UnitId == unit && r.Status != RecipientStatus.Queued && !(r.Status == RecipientStatus.Cancelled && r.ReceivedAt == null);

    /// <summary>قاعدة الاطلاع الوحيدة في النظام: الجهة المالكة أو المحال إليها، وضمن مستوى التخويل.</summary>
    public static Expression<Func<Transaction, bool>> VisibleTo(int unit, Confidentiality clearance)
    {
        var grants = Grants(unit);
        return t => t.Confidentiality <= clearance && (t.OwnerUnitId == unit || t.Recipients.AsQueryable().Any(grants));
    }

    /// <summary>للاستعلامات التي تنتهي بصفوف قليلة: صفحة من قائمة أو المعاملات المفتوحة.</summary>
    public IQueryable<Transaction> VisibleFew() => db.Transactions.Where(VisibleTo(ctx.UnitId, ctx.Clearance));

    /// <summary>الإحالات الواردة إلى الجهة ضمن القاعدة نفسها.</summary>
    public IQueryable<ReferralRecipient> Received()
    {
        var clearance = ctx.Clearance;
        return db.Recipients.Where(Grants(ctx.UnitId)).Where(r => r.SentAt != null && r.Transaction.Confidentiality <= clearance);
    }

    /// <summary>القاعدة نفسها بصيغة تقرأ إحالات الجهة مرة واحدة؛ أسرع بكثير للقوائم والإحصاءات على مئات آلاف المعاملات.</summary>
    public IQueryable<Transaction> Visible()
    {
        var (unit, clearance) = (ctx.UnitId, ctx.Clearance);
        var granted = db.Recipients.Where(Grants(unit)).Select(r => r.TransactionId);
        return db.Transactions.Where(t => t.Confidentiality <= clearance && (t.OwnerUnitId == unit || granted.Contains(t.Id)));
    }

    public Task<bool> CanSee(long txId) => VisibleFew().AnyAsync(t => t.Id == txId);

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

/// <summary>
/// يحفظ الأعداد الإجمالية لكل جهة ثواني معدودة، ويبطلها فور أي تغيير يخصها؛
/// فلا يعيد كل جهاز في القسم عدّ أرشيف السنوات كلما فُتحت القائمة.
/// </summary>
public class TotalsCache(Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<int, long> _versions = new();
    long _all;

    public void Changed(int unitId) => _versions.AddOrUpdate(unitId, 1, (_, v) => v + 1);
    public void Clear() => Interlocked.Increment(ref _all);

    public async Task<T> Get<T>(RequestContext ctx, string key, Func<Task<T>> count)
    {
        var k = (ctx.UnitId, ctx.Clearance, _versions.GetValueOrDefault(ctx.UnitId), Interlocked.Read(ref _all), key);
        if (cache.TryGetValue(k, out var hit)) return (T)hit!;
        var value = await count();
        using var e = cache.CreateEntry(k);
        (e.Value, e.AbsoluteExpirationRelativeToNow) = (value, TimeSpan.FromSeconds(20));
        return value;
    }
}
