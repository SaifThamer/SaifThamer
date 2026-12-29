using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public record ReportColumn(string Title, string Type = "text");
public record ReportResult(string Key, string Title, string Period, ReportColumn[] Columns, List<object?[]> Rows, Dictionary<string, object> Summary, bool Truncated);

/// <summary>التقارير العشرة. من لا يملك صلاحية «تقارير جميع الأقسام» يرى ما يخص قسمه فقط.</summary>
public class ReportService(DmsDb db, RequestContext ctx, Access access, DmsOptions options)
{
    const int MaxRows = 5000;

    public static readonly (string Key, string Title, string? Perm)[] Catalog =
    [
        ("incoming", "تقرير الكتب الواردة", null), ("outgoing", "تقرير الكتب الصادرة", null), ("referrals", "تقرير الإحالات بين الأقسام", null), ("completed", "تقرير المعاملات المكتملة", null),
        ("late", "تقرير المعاملات المتأخرة", null), ("performance", "تقرير أداء الأقسام", null), ("duration", "تقرير متوسط زمن الإنجاز", null), ("movement", "تقرير حركة الكتب حسب الفترة", null),
        ("devices", "تقرير الأجهزة المتصلة", Perm.Devices), ("activity", "تقرير نشاط النظام", Perm.Audit)
    ];

    public IEnumerable<object> Available() => Catalog.Where(c => c.Perm == null || ctx.Has(c.Perm)).Select(c => new { c.Key, c.Title });

    public async Task<ReportResult> Run(string key, DateOnly from, DateOnly to, int? unitId)
    {
        var item = Catalog.FirstOrDefault(c => c.Key == key);
        if (item.Key == null) throw AppException.NotFound("التقرير");
        if (item.Perm != null) ctx.Require(item.Perm);
        else if (!ctx.Has(Perm.ReportsAll)) ctx.Require(Perm.Reports);
        if (to < from || to.DayNumber - from.DayNumber > 3660) throw AppException.Invalid("الفترة الزمنية غير صحيحة");
        var all = ctx.Has(Perm.ReportsAll);
        if (!all) unitId = ctx.UnitId;
        DateTime a = options.ToUtc(from), b = options.ToUtc(to.AddDays(1)), now = DateTime.UtcNow;

        // التقارير التفصيلية تحترم السرية: بلا صلاحية شاملة لا يظهر إلا المرئي، ومعها لا يتجاوز درجة تخويل الجهة
        var tx = all ? db.Transactions.Where(t => t.Confidentiality <= ctx.Clearance) : access.Visible();
        var books = db.Books.AsNoTracking().Where(x => tx.Any(t => t.Id == x.TransactionId));
        var recs = db.Recipients.AsNoTracking().Where(x => x.SentAt >= a && x.SentAt < b && tx.Any(t => t.Id == x.TransactionId));
        if (unitId != null) recs = recs.Where(r => r.UnitId == unitId || r.Referral.FromUnitId == unitId);
        ReportColumn[] cols;
        List<object?[]> rows;
        var summary = new Dictionary<string, object>();

        switch (key)
        {
            case "incoming" or "outgoing":
            {
                var dir = key == "incoming" ? BookDirection.Incoming : BookDirection.Outgoing;
                var q = books.Where(x => x.Direction == dir && x.BookDate >= from && x.BookDate <= to);
                if (unitId != null && all) q = q.Where(x => x.UnitId == unitId);
                cols = [new("رقم المعاملة"), new("رقم الكتاب"), new("تاريخ الكتاب", "date"), new(key == "incoming" ? "الجهة المرسلة" : "الجهة الموجه إليها"), new("الموضوع"), new("القسم"), new("الأهمية"), new("الحالة")];
                summary["عدد الكتب"] = await q.CountAsync();
                rows = (await q.OrderBy(x => x.BookDate).ThenBy(x => x.Id).Take(MaxRows).Select(x => new { Tx = x.Transaction.Number, x.Number, x.BookDate, x.Party, x.Subject, Unit = x.Unit.Name, x.Transaction.Priority, x.Transaction.Status }).ToListAsync())
                    .Select(x => new object?[] { x.Tx, x.Number, x.BookDate, x.Party, x.Subject, x.Unit, Labels.Of(x.Priority), Labels.Of(x.Status) }).ToList();
                break;
            }
            case "referrals":
                cols = [new("رقم المعاملة"), new("الموضوع"), new("القسم المحيل"), new("الجهة المستلمة"), new("تاريخ الإرسال", "datetime"), new("تاريخ الاستلام", "datetime"), new("تاريخ الإنجاز", "datetime"), new("الموعد", "datetime"), new("الحالة")];
                summary["عدد الإحالات"] = await recs.CountAsync();
                summary["المنجزة"] = await recs.CountAsync(r => r.Status == RecipientStatus.Completed);
                rows = (await recs.OrderBy(r => r.SentAt).Take(MaxRows).Select(r => new { r.Transaction.Number, r.Transaction.Subject, From = r.Referral.FromUnit.Name, To = r.Unit.Name, r.SentAt, r.ReceivedAt, r.FinishedAt, r.Deadline, r.Status }).ToListAsync())
                    .Select(r => new object?[] { r.Number, r.Subject, r.From, r.To, r.SentAt, r.ReceivedAt, r.FinishedAt, r.Deadline, Labels.Of(r.Status) }).ToList();
                break;
            case "completed":
            {
                var q = tx.AsNoTracking().Where(t => t.CompletedAt >= a && t.CompletedAt < b);
                if (unitId != null && all) q = q.Where(t => t.OwnerUnitId == unitId);
                cols = [new("رقم المعاملة"), new("الموضوع"), new("القسم المسؤول"), new("تاريخ التسجيل", "datetime"), new("تاريخ الإغلاق", "datetime"), new("مدة الإنجاز", "duration"), new("ضمن الموعد")];
                var list = await q.OrderBy(t => t.CompletedAt).Take(MaxRows).Select(t => new { t.Number, t.Subject, Unit = t.OwnerUnit.Name, t.CreatedAt, t.CompletedAt, t.Deadline }).ToListAsync();
                summary["المعاملات المكتملة"] = await q.CountAsync();
                rows = list.Select(t => new object?[] { t.Number, t.Subject, t.Unit, t.CreatedAt, t.CompletedAt, Hours(t.CompletedAt - t.CreatedAt), t.Deadline == null ? "—" : t.CompletedAt <= t.Deadline ? "نعم" : "لا" }).ToList();
                break;
            }
            case "late":
            {
                // المتأخرات هي حالة راهنة: كل إحالة أو معاملة تجاوزت موعدها ضمن الفترة ولم تُنجز
                cols = [new("رقم المعاملة"), new("الموضوع"), new("النوع"), new("الجهة المتأخرة"), new("الموعد النهائي", "datetime"), new("مدة التأخير", "duration"), new("الحالة")];
                var q = tx.AsNoTracking().Where(t => t.CompletedAt == null && t.Deadline < now && t.Deadline >= a && t.Deadline < b);
                if (unitId != null) q = q.Where(t => t.OwnerUnitId == unitId);
                var t1 = await q.Take(MaxRows).Select(t => new { t.Number, t.Subject, Unit = t.OwnerUnit.Name, t.Deadline, t.Status }).ToListAsync();
                var rq = db.Recipients.AsNoTracking().Where(r => r.SentAt != null && r.FinishedAt == null && r.Deadline < now && r.Deadline >= a && r.Deadline < b && tx.Any(t => t.Id == r.TransactionId));
                if (unitId != null) rq = rq.Where(r => r.UnitId == unitId || r.Referral.FromUnitId == unitId);
                var t2 = await rq.Take(MaxRows).Select(r => new { r.Transaction.Number, r.Transaction.Subject, Unit = r.Unit.Name, r.Deadline, r.Status }).ToListAsync();
                rows = t1.Select(t => (t.Deadline, Row: new object?[] { t.Number, t.Subject, "معاملة", t.Unit, t.Deadline, Hours(now - t.Deadline), Labels.Of(t.Status) }))
                    .Concat(t2.Select(t => (t.Deadline, Row: new object?[] { t.Number, t.Subject, "إحالة", t.Unit, t.Deadline, Hours(now - t.Deadline), Labels.Of(t.Status) }))).OrderBy(x => x.Deadline).Select(x => x.Row).ToList();
                summary["معاملات متأخرة"] = t1.Count;
                summary["إحالات متأخرة"] = t2.Count;
                break;
            }
            case "performance":
            {
                // مقاييس مجمعة لا تكشف محتوى أي كتاب
                cols = [new("الجهة"), new("الإحالات المستلمة", "number"), new("المنجزة", "number"), new("قيد الإنجاز", "number"), new("المتأخرة", "number"), new("المعادة والمرفوضة", "number"), new("متوسط زمن الاستلام", "duration"), new("متوسط زمن الإنجاز", "duration"), new("الالتزام بالموعد %", "number")];
                var list = await db.Database.SqlQuery<PerfRow>($"""
                    SELECT u.name AS "Unit", count(*)::int AS "Total",
                        count(*) FILTER (WHERE r.status = 'Completed')::int AS "Done",
                        count(*) FILTER (WHERE r.finished_at IS NULL)::int AS "Open",
                        count(*) FILTER (WHERE r.finished_at IS NULL AND r.deadline < now())::int AS "Late",
                        count(*) FILTER (WHERE r.status IN ('Returned','Rejected'))::int AS "Back",
                        (extract(epoch FROM avg(r.received_at - r.sent_at)) / 3600)::float8 AS "Receive",
                        (extract(epoch FROM avg(r.finished_at - r.sent_at) FILTER (WHERE r.status = 'Completed')) / 3600)::float8 AS "Finish",
                        (100.0 * count(*) FILTER (WHERE r.status = 'Completed' AND r.finished_at <= r.deadline) / nullif(count(*) FILTER (WHERE r.deadline IS NOT NULL AND (r.status = 'Completed' OR (r.finished_at IS NULL AND r.deadline < now()))), 0))::float8 AS "OnTime"
                    FROM referral_recipients r JOIN units u ON u.id = r.unit_id
                    WHERE r.sent_at >= {a} AND r.sent_at < {b} AND r.status <> 'Cancelled' AND ({unitId}::int IS NULL OR r.unit_id = {unitId})
                    GROUP BY u.name ORDER BY avg(r.finished_at - r.sent_at) DESC NULLS LAST, u.name
                    """).ToListAsync();
                rows = list.Select(r => new object?[] { r.Unit, r.Total, r.Done, r.Open, r.Late, r.Back, Round(r.Receive), Round(r.Finish), Round(r.OnTime) }).ToList();
                if (list.Where(r => r.Finish != null).MaxBy(r => r.Finish) is { } slow && list.Count > 1) summary["نقطة الاختناق (أطول زمن إنجاز)"] = slow.Unit;
                if (list.MaxBy(r => r.Open) is { Open: > 0 } load) summary["أكثر الجهات حملاً حالياً"] = $"{load.Unit} ({load.Open})";
                break;
            }
            case "duration":
            {
                cols = [new("القسم المحيل"), new("الجهة المستلمة"), new("عدد الإحالات المنجزة", "number"), new("من الإرسال إلى الاستلام", "duration"), new("من الاستلام إلى بدء العمل", "duration"), new("من البدء إلى الإنجاز", "duration"), new("المتوسط الكلي", "duration")];
                var list = await db.Database.SqlQuery<DurRow>($"""
                    SELECT f.name AS "From", u.name AS "To", count(*)::int AS "Total",
                        (extract(epoch FROM avg(r.received_at - r.sent_at)) / 3600)::float8 AS "A",
                        (extract(epoch FROM avg(r.started_at - r.received_at)) / 3600)::float8 AS "B",
                        (extract(epoch FROM avg(r.finished_at - r.started_at)) / 3600)::float8 AS "C",
                        (extract(epoch FROM avg(r.finished_at - r.sent_at)) / 3600)::float8 AS "All"
                    FROM referral_recipients r JOIN referrals x ON x.id = r.referral_id JOIN units f ON f.id = x.from_unit_id JOIN units u ON u.id = r.unit_id
                    WHERE r.status = 'Completed' AND r.finished_at >= {a} AND r.finished_at < {b} AND ({unitId}::int IS NULL OR r.unit_id = {unitId} OR x.from_unit_id = {unitId})
                    GROUP BY f.name, u.name ORDER BY 7 DESC
                    """).ToListAsync();
                rows = list.Select(r => new object?[] { r.From, r.To, r.Total, Round(r.A), Round(r.B), Round(r.C), Round(r.All) }).ToList();
                if (list.Count > 0) summary["المتوسط العام (ساعة)"] = Math.Round(list.Sum(r => (r.All ?? 0) * r.Total) / list.Sum(r => r.Total), 1);
                break;
            }
            case "movement":
            {
                var monthly = to.DayNumber - from.DayNumber > 92;
                cols = [new(monthly ? "الشهر" : "اليوم"), new("الوارد", "number"), new("الصادر", "number"), new("الإحالات", "number"), new("المكتمل", "number")];
                string K(DateOnly d) => monthly ? d.ToString("yyyy-MM") : d.ToString("yyyy-MM-dd");
                string Kt(DateTime d) => K(DateOnly.FromDateTime(options.ToLocal(d)));
                var bq = books.Where(x => x.CreatedAt >= a && x.CreatedAt < b);
                var tq = tx.Where(t => t.CompletedAt >= a && t.CompletedAt < b);
                if (unitId != null && all) { bq = bq.Where(x => x.UnitId == unitId); tq = tq.Where(t => t.OwnerUnitId == unitId); }
                var bs = (await bq.Select(x => new { x.CreatedAt, x.Direction }).ToListAsync()).ToLookup(x => (Kt(x.CreatedAt), x.Direction));
                var rs = (await recs.Select(r => r.SentAt!.Value).ToListAsync()).ToLookup(Kt);
                var cs = (await tq.Select(t => t.CompletedAt!.Value).ToListAsync()).ToLookup(Kt);
                rows = [];
                for (var d = from; d <= to; d = monthly ? new DateOnly(d.Year, d.Month, 1).AddMonths(1) : d.AddDays(1))
                    rows.Add([K(d), bs[(K(d), BookDirection.Incoming)].Count(), bs[(K(d), BookDirection.Outgoing)].Count(), rs[K(d)].Count(), cs[K(d)].Count()]);
                for (var i = 1; i < 5; i++) summary[cols[i].Title] = rows.Sum(r => (int)r[i]!);
                break;
            }
            case "devices":
                cols = [new("الجهاز"), new("عنوان IP"), new("الجهة"), new("الحالة"), new("أول اتصال", "datetime"), new("آخر نشاط", "datetime"), new("عدد الجلسات في الفترة", "number")];
                rows = (await db.Devices.AsNoTracking().Where(d => unitId == null || d.UnitId == unitId).OrderByDescending(d => d.LastSeenAt).Take(MaxRows)
                        .Select(d => new { d.Name, d.LastIp, Unit = d.Unit!.Name, d.Status, d.FirstSeenAt, d.LastSeenAt, N = db.Sessions.Count(s => s.DeviceId == d.Id && s.CreatedAt >= a && s.CreatedAt < b) }).ToListAsync())
                    .Select(d => new object?[] { d.Name, d.LastIp, d.Unit ?? "—", d.Status switch { DeviceStatus.Allowed => "مسموح", DeviceStatus.Blocked => "محظور", _ => "بانتظار الموافقة" }, d.FirstSeenAt, d.LastSeenAt, d.N }).ToList();
                summary["عدد الأجهزة"] = rows.Count;
                break;
            default:
                cols = [new("الجهة"), new("عمليات الدخول", "number"), new("إجراءات المعاملات", "number"), new("الرسائل", "number"), new("المكالمات", "number"), new("وصول إلى وثائق سرية", "number"), new("محاولات مرفوضة", "number")];
                rows = (await db.Units.AsNoTracking().Where(u => unitId == null || u.Id == unitId).OrderBy(u => u.Name).Select(u => new
                {
                    u.Name, L = db.AuditLogs.Count(x => x.UnitId == u.Id && x.Action == "auth.login" && x.At >= a && x.At < b), H = db.History.Count(x => x.UnitId == u.Id && x.At >= a && x.At < b),
                    M = db.Messages.Count(x => x.UnitId == u.Id && x.CreatedAt >= a && x.CreatedAt < b), C = db.Calls.Count(x => x.CallerUnitId == u.Id && x.StartedAt >= a && x.StartedAt < b),
                    S = db.AuditLogs.Count(x => x.UnitId == u.Id && x.Action == "secret.access" && x.At >= a && x.At < b), D = db.AuditLogs.Count(x => x.UnitId == u.Id && !x.Success && x.At >= a && x.At < b)
                }).ToListAsync()).Select(u => new object?[] { u.Name, u.L, u.H, u.M, u.C, u.S, u.D }).ToList();
                summary["محاولات دخول فاشلة"] = await db.LoginAttempts.CountAsync(x => !x.Success && x.At >= a && x.At < b);
                break;
        }
        return new(key, item.Title, $"{from:yyyy-MM-dd} — {to:yyyy-MM-dd}", cols, rows, summary, rows.Count >= MaxRows);
    }

    static double? Hours(TimeSpan? t) => t == null ? null : Math.Round(t.Value.TotalHours, 1);
    static double? Round(double? d) => d == null ? null : Math.Round(d.Value, 1);

    sealed class PerfRow { public string Unit { get; set; } = ""; public int Total { get; set; } public int Done { get; set; } public int Open { get; set; } public int Late { get; set; } public int Back { get; set; } public double? Receive { get; set; } public double? Finish { get; set; } public double? OnTime { get; set; } }
    sealed class DurRow { public string From { get; set; } = ""; public string To { get; set; } = ""; public int Total { get; set; } public double? A { get; set; } public double? B { get; set; } public double? C { get; set; } public double? All { get; set; } }
}
