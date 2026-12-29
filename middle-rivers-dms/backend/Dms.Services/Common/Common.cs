using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Dms.Services;

public class DmsOptions
{
    /// <summary>المجلد الجذر للمرفقات والنسخ والخرائط على الخادم.</summary>
    public string DataDir { get; set; } = "data";
    /// <summary>عبارة تشفير النسخ الاحتياطية. تُولَّد عند التثبيت ويجب حفظها خارج الخادم.</summary>
    public string BackupPassphrase { get; set; } = "";
    /// <summary>مجلد أدوات PostgreSQL (pg_dump / pg_restore). يُكتشف تلقائياً إن تُرك فارغاً.</summary>
    public string? PostgresBin { get; set; }
    /// <summary>مجلد النسخة المنفصلة الذي حُدد عند التثبيت؛ يُعتمد مرة واحدة ثم يُدار من شاشة الإعدادات.</summary>
    public string SecondaryBackupDir { get; set; } = "";
    public string TimeZone { get; set; } = "Asia/Baghdad";
    /// <summary>الشبكات المسموح لها بالاتصال بصيغة CIDR.</summary>
    public string[] AllowedNetworks { get; set; } = ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fe80::/10", "fc00::/7"];
    /// <summary>كلمة مرور ابتدائية لمدير النظام؛ إن تُركت فارغة تُولَّد عشوائياً وتُكتب في initial-admin.txt.</summary>
    public string? InitialAdminPassword { get; set; }

    /// <summary>انتهاء شهادة HTTPS؛ يُقرأ عند بدء الخادم ليُنبَّه المدير قبل أن ترفضها المتصفحات.</summary>
    public DateTime? CertificateExpires { get; set; }
    public bool CertificateExpiring => CertificateExpires < DateTime.UtcNow.AddDays(60);

    /// <summary>يحمل كلمة مرور المدير المؤقتة، ويُحذف عند تغييرها.</summary>
    public string InitialAdminFile => Path.Combine(Path.GetFullPath(DataDir), "initial-admin.txt");

    public string Sub(string name)
    {
        var p = Path.Combine(Path.GetFullPath(DataDir), name);
        Directory.CreateDirectory(p);
        return p;
    }

    public DateTime LocalNow => ToLocal(DateTime.UtcNow);
    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(TimeZone));
    public DateTime ToUtc(DateOnly d) => TimeZoneInfo.ConvertTimeToUtc(d.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById(TimeZone));
}

/// <summary>هوية الطلب الحالي: القسم والجهاز وعنوان IP والصلاحيات.</summary>
public class RequestContext
{
    public int AccountId { get; set; }
    public int UnitId { get; set; }
    public string UnitName { get; set; } = "";
    public Confidentiality Clearance { get; set; }
    public Guid SessionId { get; set; }
    public int DeviceId { get; set; }
    public string Ip { get; set; } = "";
    public string CsrfToken { get; set; } = "";
    public bool MustChangePassword { get; set; }
    public HashSet<string> Permissions { get; set; } = [];
    public bool IsAuthenticated => AccountId != 0;

    public bool Has(string perm) => Permissions.Contains(perm);
    public void Require(string perm) { if (!Has(perm)) throw AppException.Forbidden(); }

    public void CopyFrom(RequestContext o)
    {
        (AccountId, UnitId, UnitName, Clearance, SessionId, DeviceId, Ip, CsrfToken, MustChangePassword, Permissions) =
            (o.AccountId, o.UnitId, o.UnitName, o.Clearance, o.SessionId, o.DeviceId, o.Ip, o.CsrfToken, o.MustChangePassword, o.Permissions);
    }
}

/// <summary>قناة البث الفوري. تنفيذها في طبقة الـ API عبر SignalR.</summary>
public interface IRealtime
{
    Task ToUnit(int unitId, string evt, object payload);
    Task ToAdmins(string evt, object payload);
    Task ToAll(string evt, object payload);
    /// <summary>يُنهي اتصالات الجلسات المحددة فوراً.</summary>
    Task RevokeSessions(IEnumerable<Guid> sessionIds, string reason);
    int[] OnlineUnits();
    int ConnectionCount { get; }
    bool IsSessionOnline(Guid sessionId);
}

/// <summary>
/// وحدة العمل: تنفذ التغييرات ضمن معاملة قاعدة بيانات واحدة، ولا تبث أي حدث فوري إلا بعد نجاح الحفظ،
/// حتى لا يصل إشعار عن إجراء لم يُسجَّل.
/// </summary>
public class Work(DmsDb db, IRealtime realtime, TotalsCache totals)
{
    readonly List<Func<Task>> _after = [];
    int _depth;

    public void Push(int unitId, string evt, object payload) => _after.Add(() => { if (evt == "tx") totals.Changed(unitId); return realtime.ToUnit(unitId, evt, payload); });
    public void PushAdmins(string evt, object payload) => _after.Add(() => realtime.ToAdmins(evt, payload));
    /// <summary>بث مباشر، يُستخدم بعد الحفظ أو خارج المعاملات.</summary>
    public Task Send(int unitId, string evt, object payload) => realtime.ToUnit(unitId, evt, payload);
    public void After(Func<Task> action) => _after.Add(action);

    public async Task<T> Run<T>(Func<Task<T>> body)
    {
        if (_depth > 0) return await body();
        _depth++;
        try
        {
            await using IDbContextTransaction t = await db.Database.BeginTransactionAsync();
            var result = await body();
            await db.SaveChangesAsync();
            await t.CommitAsync();
            foreach (var a in _after) await a();
            return result;
        }
        finally { _depth--; _after.Clear(); }
    }

    public Task Run(Func<Task> body) => Run(async () => { await body(); return 0; });
}

public class Audit(DmsDb db, RequestContext ctx, IServiceScopeFactory scopes)
{
    /// <summary>يضيف سجل تدقيق إلى التغييرات المعلقة (يُحفظ مع العملية نفسها).</summary>
    public void Add(string action, string? entity = null, object? id = null, string? details = null, bool success = true) =>
        db.AuditLogs.Add(new AuditLog
        {
            At = DateTime.UtcNow, AccountId = ctx.AccountId == 0 ? null : ctx.AccountId, UnitId = ctx.UnitId == 0 ? null : ctx.UnitId,
            DeviceId = ctx.DeviceId == 0 ? null : ctx.DeviceId, Ip = ctx.Ip, Action = action, Entity = entity, EntityId = id?.ToString(),
            Details = details, Success = success
        });

    /// <summary>يكتب السجل عبر اتصال مستقل كي يبقى حتى لو أُلغيت العملية الأصلية (كالمحاولات المرفوضة).</summary>
    public async Task Write(string action, string? entity = null, object? id = null, string? details = null, bool success = true)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RequestContext>().CopyFrom(ctx);
        scope.ServiceProvider.GetRequiredService<Audit>().Add(action, entity, id, details, success);
        await scope.ServiceProvider.GetRequiredService<DmsDb>().SaveChangesAsync();
    }
}

public record PageResult<T>(IReadOnlyList<T> Items, int Total, int Page, int Size);

public static class QueryExtensions
{
    public static async Task<PageResult<T>> ToPage<T>(this IQueryable<T> q, int page, int size, Func<Task<int>>? count = null)
    {
        page = Math.Max(1, page);
        size = Math.Clamp(size == 0 ? 25 : size, 1, 200);
        var total = count == null ? await q.CountAsync() : await count();
        return new(await q.Skip((page - 1) * size).Take(size).ToListAsync(), total, page, size);
    }

    public static string LikePattern(string term) => "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
}

public static class Text
{
    public static string Required(string? s, string field, int max = 500)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) throw AppException.Invalid($"الحقل «{field}» مطلوب");
        return s.Length > max ? throw AppException.Invalid($"الحقل «{field}» يتجاوز الحد المسموح ({max} حرفاً)") : s;
    }

    public static string? Optional(string? s, string field, int max = 4000)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > max ? throw AppException.Invalid($"الحقل «{field}» يتجاوز الحد المسموح ({max} حرفاً)") : s;
    }
}
