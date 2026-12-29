using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public class BookFilter
{
    public BookDirection? Direction { get; set; }
    /// <summary>own = سجلها قسمنا، referred = محالة إلينا.</summary>
    public string? Scope { get; set; }
    public string? Q { get; set; }
    public string? Number { get; set; }
    public string? TxNumber { get; set; }
    public string? Party { get; set; }
    public string? Subject { get; set; }
    public string? Keywords { get; set; }
    public string? Category { get; set; }
    /// <summary>open = كل غير المغلقة، أو اسم حالة محددة.</summary>
    public string? Status { get; set; }
    public bool? Late { get; set; }
    public Priority? Priority { get; set; }
    public Confidentiality? Confidentiality { get; set; }
    public int? FromUnit { get; set; }
    public int? ToUnit { get; set; }
    public string? Attachment { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Sort { get; set; }
    public bool? Asc { get; set; }
    public int? Page { get; set; }
    public int? Size { get; set; }
}

/// <summary>قوائم الوارد والصادر والبحث المركزي. النتائج محصورة دائماً بما يحق للجهة رؤيته.</summary>
public class BookQueries(DmsDb db, RequestContext ctx, Access access, TotalsCache totals)
{
    public async Task<object> List(BookFilter f)
    {
        var now = DateTime.UtcNow;
        var q = Filter(VisibleBooks(access.VisibleFew()), f, now);
        IOrderedQueryable<Book> o = (f.Sort, f.Asc == true) switch
        {
            ("date", true) => q.OrderBy(b => b.BookDate), ("date", _) => q.OrderByDescending(b => b.BookDate),
            ("received", true) => q.OrderBy(b => b.ReceivedDate), ("received", _) => q.OrderByDescending(b => b.ReceivedDate),
            ("priority", true) => q.OrderBy(b => b.Transaction.Priority), ("priority", _) => q.OrderByDescending(b => b.Transaction.Priority),
            ("deadline", true) => q.OrderBy(b => b.Transaction.Deadline), ("deadline", _) => q.OrderByDescending(b => b.Transaction.Deadline),
            ("party", true) => q.OrderBy(b => b.Party), ("party", _) => q.OrderByDescending(b => b.Party),
            ("number", true) => q.OrderBy(b => b.Transaction.Number), ("number", _) => q.OrderByDescending(b => b.Transaction.Number),
            (_, true) => q.OrderBy(b => b.Transaction.UpdatedAt), _ => q.OrderByDescending(b => b.Transaction.UpdatedAt)
        };
        return await o.ThenByDescending(b => b.Id).Select(b => new
        {
            BookId = b.Id, b.TransactionId, TxNumber = b.Transaction.Number, b.Direction, b.Number, b.BookDate, b.ReceivedDate, b.Party, b.Subject, Owner = b.Transaction.OwnerUnit.Name,
            IsOwner = b.Transaction.OwnerUnitId == ctx.UnitId, b.Transaction.Status, b.Transaction.Priority, b.Transaction.Confidentiality, b.Transaction.Deadline, b.Transaction.UpdatedAt,
            Late = b.Transaction.CompletedAt == null && b.Transaction.Deadline < now, Attachments = b.Transaction.Attachments.Count(),
            Referred = b.Transaction.Recipients.Where(r => r.Status != RecipientStatus.Queued && r.Status != RecipientStatus.Cancelled).Select(r => r.Unit.Name).ToList(),
            Mine = b.Transaction.Recipients.Where(r => r.UnitId == ctx.UnitId && r.SentAt != null).OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.Status, FromUnit = r.Referral.FromUnit.Name, r.SentAt, r.ReceivedAt, r.Deadline }).FirstOrDefault()
        }).ToPage(f.Page ?? 1, f.Size ?? 25, () => totals.Get(ctx, CountKey(f), () => Filter(VisibleBooks(access.Visible()), f, now).CountAsync()));
    }

    static string CountKey(BookFilter f)
    {
        var j = System.Text.Json.JsonSerializer.SerializeToNode(f)!.AsObject();
        foreach (var k in new[] { nameof(f.Page), nameof(f.Size), nameof(f.Sort), nameof(f.Asc) }) j.Remove(k);
        return j.ToJsonString();
    }

    IQueryable<Book> Filter(IQueryable<Book> q, BookFilter f, DateTime now)
    {
        if (f.Direction != null) q = q.Where(b => b.Direction == f.Direction);
        if (f.Scope == "own") q = q.Where(b => b.Transaction.OwnerUnitId == ctx.UnitId);
        if (f.Scope == "referred") q = q.Where(b => b.Transaction.OwnerUnitId != ctx.UnitId);
        foreach (var term in ArabicText.Terms(f.Q)) { var p = QueryExtensions.LikePattern(term); q = q.Where(b => EF.Functions.Like(b.Transaction.SearchText, p)); }
        // الحقول النصية تُطابق ضمن النص الموحد (فهرس trigram) لتتجاوز اختلاف الهمزات والأرقام الهندية
        foreach (var term in ArabicText.Terms(f.Keywords)) { var p = QueryExtensions.LikePattern(term); q = q.Where(b => EF.Functions.Like(b.Transaction.SearchText, p)); }
        if (Like(f.Number) is { } n) q = q.Where(b => EF.Functions.ILike(b.Number, n));
        if (Like(f.TxNumber) is { } tn) q = q.Where(b => EF.Functions.ILike(b.Transaction.Number, tn));
        if (Like(f.Party) is { } party) q = q.Where(b => EF.Functions.ILike(b.Party, party));
        if (Like(f.Subject) is { } sub) q = q.Where(b => EF.Functions.ILike(b.Subject, sub));
        if (!string.IsNullOrWhiteSpace(f.Category)) q = q.Where(b => b.Transaction.Category == f.Category);
        if (f.Status == "open") q = q.Where(b => b.Transaction.Status != TxStatus.Completed && b.Transaction.Status != TxStatus.Archived);
        else if (Enum.TryParse<TxStatus>(f.Status, out var s)) q = q.Where(b => b.Transaction.Status == s);
        if (f.Late == true) q = q.Where(b => b.Transaction.CompletedAt == null && b.Transaction.Deadline < now);
        if (f.Priority != null) q = q.Where(b => b.Transaction.Priority == f.Priority);
        if (f.Confidentiality != null) q = q.Where(b => b.Transaction.Confidentiality == f.Confidentiality);
        if (f.FromUnit != null) q = q.Where(b => b.Transaction.Referrals.Any(r => r.FromUnitId == f.FromUnit));
        if (f.ToUnit != null) q = q.Where(b => b.Transaction.Recipients.Any(r => r.UnitId == f.ToUnit && r.Status != RecipientStatus.Queued));
        if (!string.IsNullOrWhiteSpace(f.Attachment))
        {
            var ext = f.Attachment switch { "image" => new[] { "jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff" }, "word" => ["doc", "docx"], "excel" => ["xls", "xlsx", "csv"], "gis" => ["kml", "kmz", "geojson", "csv"], var x => [x] };
            q = q.Where(b => b.Transaction.Attachments.Any(a => ext.Contains(a.Extension)));
        }
        if (f.From != null) q = q.Where(b => b.BookDate >= f.From);
        if (f.To != null) q = q.Where(b => b.BookDate <= f.To);
        return q;
    }

    IQueryable<Book> VisibleBooks(IQueryable<Transaction> visible) => db.Books.AsNoTracking().Join(visible, b => b.TransactionId, t => t.Id, (b, t) => b);

    static string? Like(string? s) => string.IsNullOrWhiteSpace(s) ? null : QueryExtensions.LikePattern(s.Trim());

    public async Task<object> Lookups()
    {
        var visible = access.Visible();
        return new
        {
            categories = await visible.Where(t => t.Category != null).Select(t => t.Category!).Distinct().OrderBy(c => c).Take(200).ToListAsync(),
            parties = await VisibleBooks(visible).Select(b => b.Party).Distinct().OrderBy(p => p).Take(300).ToListAsync()
        };
    }

    /// <summary>بحث سريع عن المعاملات المفتوحة لربط كتاب صادر بها.</summary>
    public async Task<object> Suggest(string? text)
    {
        var q = access.VisibleFew().Where(t => t.CompletedAt == null);
        foreach (var term in ArabicText.Terms(text)) { var p = QueryExtensions.LikePattern(term); q = q.Where(t => EF.Functions.Like(t.SearchText, p)); }
        return await q.OrderByDescending(t => t.UpdatedAt).Take(15).Select(t => new { t.Id, t.Number, t.Subject }).ToListAsync();
    }

    public async Task<object> Dashboard()
    {
        var now = DateTime.UtcNow;
        var unit = ctx.UnitId;
        var visible = access.Visible();
        var tx = access.VisibleFew().Where(t => t.CompletedAt == null);
        var books = VisibleBooks(visible);
        var mine = access.Received();
        var few = access.VisibleFew();
        var since = DateTime.UtcNow.Date.AddDays(-29);
        var received = await totals.Get(ctx, "daily", () => books.Where(b => b.CreatedAt >= since).GroupBy(b => new { Day = b.CreatedAt.AddHours(3).Date, b.Direction }).Select(g => new { g.Key.Day, g.Key.Direction, Count = g.Count() }).ToListAsync());
        var directions = await totals.Get(ctx, "directions", () => books.GroupBy(b => b.Direction).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count));
        var statuses = await totals.Get(ctx, "statuses", () => visible.GroupBy(t => t.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync());
        bool Closed(TxStatus s) => s is TxStatus.Completed or TxStatus.Archived;
        return new
        {
            incoming = directions.GetValueOrDefault(BookDirection.Incoming),
            outgoing = directions.GetValueOrDefault(BookDirection.Outgoing),
            inProgress = statuses.Where(s => !Closed(s.Status)).Sum(s => s.Count),
            referredOut = await tx.CountAsync(t => t.Recipients.Any(r => r.Referral.FromUnitId == unit && r.FinishedAt == null)),
            awaitingReceipt = await mine.CountAsync(r => r.Status == RecipientStatus.Sent),
            myTasks = await mine.CountAsync(r => r.FinishedAt == null),
            late = await tx.CountAsync(t => t.Deadline < now || t.Recipients.Any(r => r.UnitId == unit && r.FinishedAt == null && r.Deadline < now)),
            completed = statuses.Where(s => Closed(s.Status)).Sum(s => s.Count),
            byStatus = statuses.Where(s => s.Status != TxStatus.Archived),
            daily = Enumerable.Range(0, 30).Select(i => since.AddDays(i)).Select(d => new
            {
                day = DateOnly.FromDateTime(d), incoming = received.FirstOrDefault(r => r.Day.Date == d && r.Direction == BookDirection.Incoming)?.Count ?? 0,
                outgoing = received.FirstOrDefault(r => r.Day.Date == d && r.Direction == BookDirection.Outgoing)?.Count ?? 0
            }),
            urgent = await mine.Where(r => r.FinishedAt == null).OrderBy(r => r.Deadline == null).ThenBy(r => r.Deadline).ThenByDescending(r => r.Priority).Take(6)
                .Select(r => new { r.Id, TxId = r.TransactionId, r.Transaction.Number, r.Transaction.Subject, FromUnit = r.Referral.FromUnit.Name, r.Requirement, r.Priority, r.Status, r.Deadline, Late = r.Deadline < now }).ToListAsync(),
            lateReferrals = await db.Recipients.Where(r => r.Referral.FromUnitId == unit && r.SentAt != null && r.FinishedAt == null && r.Deadline < now && few.Any(t => t.Id == r.TransactionId)).OrderBy(r => r.Deadline).Take(6)
                .Select(r => new { r.Id, TxId = r.TransactionId, r.Transaction.Number, r.Transaction.Subject, ToUnit = r.Unit.Name, r.Status, r.Deadline }).ToListAsync()
        };
    }

    // ───── عمليات البحث المحفوظة ─────

    public async Task<object> Saved() => await db.SavedSearches.Where(s => s.UnitId == ctx.UnitId).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.Query }).ToListAsync();

    public async Task Save(string? name, string? query)
    {
        if (await db.SavedSearches.CountAsync(s => s.UnitId == ctx.UnitId) >= 50) throw AppException.Invalid("بلغتم الحد الأقصى لعمليات البحث المحفوظة (50)");
        db.SavedSearches.Add(new SavedSearch { UnitId = ctx.UnitId, Name = Text.Required(name, "اسم البحث", 100), Query = Text.Required(query, "معايير البحث", 2000), CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    public Task Delete(int id) => db.SavedSearches.Where(s => s.Id == id && s.UnitId == ctx.UnitId).ExecuteDeleteAsync();
}
