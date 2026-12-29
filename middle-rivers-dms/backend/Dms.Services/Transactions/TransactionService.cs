using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public record CoordinateInput(string? Label, string? Crs, double X, double Y);

public record IncomingInput(string? Number, DateOnly BookDate, DateOnly? ReceivedDate, string? Party, string? Subject, string? Category, string? Keywords, string? Notes,
    Priority Priority, Confidentiality Confidentiality, DateTime? Deadline, bool NeedsReferral, Guid[]? AttachmentIds, CoordinateInput[]? Coordinates, Guid? ClientKey);

public record OutgoingInput(string? Number, DateOnly BookDate, string? Party, string? Subject, string? Notes, string? Category, Priority Priority, Confidentiality Confidentiality,
    long? TransactionId, Guid[]? AttachmentIds, Guid? ClientKey);

public record TxEdit(string? Subject, string? Category, string? Keywords, string? Notes, Priority Priority, Confidentiality Confidentiality, DateTime? Deadline,
    string? BookNumber, DateOnly? BookDate, DateOnly? ReceivedDate, string? Party, uint Version);

public class TransactionService(DmsDb db, RequestContext ctx, Work work, Access access, HistoryWriter history, Audit audit, Notifier notifier, FileService files, GisService gis)
{
    // ───── الإنشاء ─────

    public Task<object> CreateIncoming(IncomingInput i) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.TxCreate);
        if (await Existing(i.ClientKey) is { } dup) return dup;
        if (i.BookDate > Today().AddDays(1)) throw AppException.Invalid("تاريخ الكتاب في المستقبل");
        var t = await NewTransaction(BookDirection.Incoming, Text.Required(i.Subject, "موضوع الكتاب"), i.Category, i.Keywords, i.Notes, i.Priority, i.Confidentiality, i.Deadline, i.ClientKey);
        t.Status = i.NeedsReferral ? TxStatus.AwaitingReferral : TxStatus.New;
        var b = new Book
        {
            Transaction = t, Direction = BookDirection.Incoming, Number = Text.Required(i.Number, "رقم الكتاب", 60), BookDate = i.BookDate, ReceivedDate = i.ReceivedDate ?? Today(),
            Party = Text.Required(i.Party, "الجهة المرسلة", 200), Subject = t.Subject, Notes = t.Notes, UnitId = ctx.UnitId, CreatedAt = t.CreatedAt
        };
        db.Books.Add(b);
        await db.SaveChangesAsync();
        await files.Attach(i.AttachmentIds, a => (a.TransactionId, a.BookId) = (t.Id, b.Id));
        gis.Add(i.Coordinates, c => c.TransactionId = t.Id);
        history.Add(t.Id, "Created", $"تسجيل كتاب وارد رقم {b.Number} من {b.Party}");
        await db.SaveChangesAsync();
        await RefreshSearch(t.Id);
        work.Push(ctx.UnitId, "tx", new { id = t.Id });
        return new { t.Id, t.Number };
    });

    public Task<object> CreateOutgoing(OutgoingInput i) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.BookOutgoing);
        if (await Existing(i.ClientKey) is { } dup) return dup;
        var subject = Text.Required(i.Subject, "موضوع الكتاب");
        Transaction t;
        if (i.TransactionId is { } id)
        {
            t = await access.Lock(id);
            if (Workflow.IsClosed(t.Status)) throw AppException.Conflict("المعاملة مغلقة؛ أعيدوا فتحها قبل ربط كتاب صادر بها");
            t.UpdatedAt = DateTime.UtcNow;
        }
        else t = await NewTransaction(BookDirection.Outgoing, subject, i.Category, null, i.Notes, i.Priority, i.Confidentiality, null, null);
        var b = new Book
        {
            Transaction = t, Direction = BookDirection.Outgoing, Number = Text.Required(i.Number, "رقم الكتاب", 60), BookDate = i.BookDate, Party = Text.Required(i.Party, "الجهة الموجه إليها", 200),
            Subject = subject, Notes = Text.Optional(i.Notes, "الملاحظات"), UnitId = ctx.UnitId, CreatedAt = DateTime.UtcNow, ClientKey = i.ClientKey
        };
        db.Books.Add(b);
        await db.SaveChangesAsync();
        await files.Attach(i.AttachmentIds, a => (a.TransactionId, a.BookId) = (t.Id, b.Id));
        history.Add(t.Id, "OutgoingCreated", $"إنشاء كتاب صادر رقم {b.Number} إلى {b.Party}");
        await db.SaveChangesAsync();
        await RefreshSearch(t.Id);
        await PushParticipants(t.Id);
        return new { t.Id, t.Number };
    });

    async Task<object?> Existing(Guid? key)
    {
        if (key == null) return null;
        // إعادة إرسال الطلب نفسه بعد انقطاع الشبكة تعيد السجل الأصلي بدل تكراره
        var t = await db.Transactions.Where(x => x.OwnerUnitId == ctx.UnitId && (x.ClientKey == key || x.Books.Any(b => b.ClientKey == key))).Select(x => new { x.Id, x.Number }).FirstOrDefaultAsync();
        return t;
    }

    async Task<Transaction> NewTransaction(BookDirection origin, string subject, string? category, string? keywords, string? notes, Priority p, Confidentiality c, DateTime? deadline, Guid? key)
    {
        if (!Enum.IsDefined(p) || !Enum.IsDefined(c)) throw AppException.Invalid("قيمة الأهمية أو السرية غير صحيحة");
        if (c > ctx.Clearance) throw AppException.Forbidden("درجة السرية المختارة أعلى من تخويل قسمكم");
        var now = DateTime.UtcNow;
        if (deadline < now) throw AppException.Invalid("الموعد النهائي يجب أن يكون في المستقبل");
        var year = Today().Year;
        var seq = (await db.Database.SqlQuery<int>($"INSERT INTO number_sequences (year, last_value) VALUES ({year}, 1) ON CONFLICT (year) DO UPDATE SET last_value = number_sequences.last_value + 1 RETURNING last_value").ToListAsync()).Single();
        var t = new Transaction
        {
            Number = $"{year}-{seq:D6}", Origin = origin, OwnerUnitId = ctx.UnitId, Subject = subject, Category = Text.Optional(category, "التصنيف", 100), Keywords = Text.Optional(keywords, "الكلمات المفتاحية", 500),
            Notes = Text.Optional(notes, "الملاحظات"), Priority = p, Confidentiality = c, Status = TxStatus.New, Deadline = deadline?.ToUniversalTime(), CreatedAt = now, UpdatedAt = now, ClientKey = key
        };
        db.Transactions.Add(t);
        return t;
    }

    static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    public async Task RefreshSearch(long txId)
    {
        await db.SaveChangesAsync();
        var t = await db.Transactions.Where(x => x.Id == txId).Select(x => new { x.Number, x.Subject, x.Category, x.Keywords, x.Notes, Books = x.Books.Select(b => b.Number + " " + b.Party + " " + b.Subject), Files = x.Attachments.Select(a => a.FileName) }).FirstAsync();
        var text = ArabicText.Normalize(string.Join(' ', new[] { t.Number, t.Subject, t.Category, t.Keywords, t.Notes }.Concat(t.Books).Concat(t.Files)));
        var entry = db.Transactions.Local.FirstOrDefault(x => x.Id == txId);
        if (entry != null) entry.SearchText = text;
        else await db.Transactions.Where(x => x.Id == txId).ExecuteUpdateAsync(u => u.SetProperty(x => x.SearchText, text));
        await db.SaveChangesAsync();
    }

    public async Task PushParticipants(long txId)
    {
        var units = await db.Recipients.Where(r => r.TransactionId == txId && r.Status != RecipientStatus.Queued).Select(r => r.UnitId)
            .Union(db.Transactions.Where(t => t.Id == txId).Select(t => t.OwnerUnitId)).ToListAsync();
        foreach (var u in units) work.Push(u, "tx", new { id = txId });
    }

    // ───── التفاصيل ─────

    public async Task<object> Detail(long id)
    {
        await access.Check(id, "فتح المعاملة");
        await MarkOpened(id);
        var t = await db.Transactions.AsNoTracking().Include(x => x.OwnerUnit).FirstAsync(x => x.Id == id);
        var books = await db.Books.AsNoTracking().Where(b => b.TransactionId == id).OrderBy(b => b.Id)
            .Select(b => new { b.Id, b.Direction, b.Number, b.BookDate, b.ReceivedDate, b.Party, b.Subject, b.Notes, Unit = b.Unit.Name, b.CreatedAt, b.ArchivedAt }).ToListAsync();
        var recipients = await db.Recipients.AsNoTracking().Where(r => r.TransactionId == id).OrderBy(r => r.ReferralId).ThenBy(r => r.Step).ThenBy(r => r.Id)
            .Select(r => new
            {
                r.Id, r.ReferralId, r.UnitId, Unit = r.Unit.Name, r.Step, r.Requirement, r.Priority, r.Deadline, r.Mandatory, r.Status, r.Attempt, r.CreatedAt, r.SentAt, r.DeliveredAt, r.OpenedAt, r.ReceivedAt,
                r.StartedAt, r.FinishedAt,
                Responses = r.Responses.OrderBy(x => x.Id).Select(x => new { x.Id, Unit = x.Unit.Name, x.Kind, x.Body, x.CreatedAt })
            }).ToListAsync();
        var referrals = await db.Referrals.AsNoTracking().Where(r => r.TransactionId == id).OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.FromUnitId, FromUnit = r.FromUnit.Name, r.ParentRecipientId, r.Mode, r.Note, r.CreatedAt }).ToListAsync();
        var attachments = await db.Attachments.AsNoTracking().Where(a => a.TransactionId == id).OrderBy(a => a.CreatedAt).Select(FileService.View).ToListAsync();
        var coords = await db.Coordinates.AsNoTracking().Where(c => c.TransactionId == id).OrderBy(c => c.Id).Select(GisService.View).ToListAsync();
        var log = await db.History.AsNoTracking().Where(h => h.TransactionId == id).OrderBy(h => h.Id)
            .Select(h => new { h.Id, h.Action, h.Summary, h.Changes, h.At, Unit = h.Unit!.Name, Device = h.Device!.Name, h.Ip, h.RecipientId }).ToListAsync();
        var isOwner = t.OwnerUnitId == ctx.UnitId;
        var closed = Workflow.IsClosed(t.Status);
        var blocking = recipients.Count(r => r.Mandatory && !Workflow.IsResolved(r.Status));
        return new
        {
            t.Id, t.Number, t.Origin, t.OwnerUnitId, OwnerUnit = t.OwnerUnit.Name, t.Subject, t.Category, t.Keywords, t.Notes, t.Priority, t.Confidentiality, t.Status, t.Deadline, t.CreatedAt, t.UpdatedAt,
            t.CompletedAt, t.ArchivedAt, t.IsDemo, t.Version, Late = !closed && t.Deadline < DateTime.UtcNow,
            books, referrals, recipients, attachments, coordinates = coords, history = log, blocking,
            can = new
            {
                edit = isOwner && !closed && ctx.Has(Perm.TxCreate),
                refer = !closed && ctx.Has(Perm.TxRefer) && isOwner,
                close = isOwner && !closed && ctx.Has(Perm.TxClose),
                reopen = isOwner && closed && ctx.Has(Perm.TxReopen),
                archive = isOwner && t.Status == TxStatus.Completed && ctx.Has(Perm.TxArchive),
                attach = !closed,
                outgoing = !closed && ctx.Has(Perm.BookOutgoing)
            }
        };
    }

    async Task MarkOpened(long id)
    {
        var now = DateTime.UtcNow;
        var opened = await db.Recipients.Where(r => r.TransactionId == id && r.UnitId == ctx.UnitId && r.OpenedAt == null && r.SentAt != null).Select(r => new { r.Id, r.Referral.FromUnitId }).ToListAsync();
        if (opened.Count == 0) return;
        await work.Run(async () =>
        {
            foreach (var r in opened)
            {
                var n = await db.Recipients.Where(x => x.Id == r.Id && x.OpenedAt == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.OpenedAt, now).SetProperty(x => x.DeliveredAt, x => x.DeliveredAt ?? now));
                if (n == 0) continue;
                history.Add(id, "Opened", $"فتحت {ctx.UnitName} الإحالة واطلعت عليها", r.Id);
                work.Push(r.FromUnitId, "tx", new { id });
            }
        });
    }

    // ───── إجراءات المالك ─────

    async Task<Transaction> LockOwned(long id, string perm)
    {
        ctx.Require(perm);
        var t = await access.Lock(id);
        if (t.OwnerUnitId != ctx.UnitId) throw AppException.Forbidden("هذا الإجراء من صلاحية القسم المسؤول عن المعاملة");
        return t;
    }

    public Task Edit(long id, TxEdit i) => work.Run(async () =>
    {
        var t = await LockOwned(id, Perm.TxCreate);
        if (Workflow.IsClosed(t.Status)) throw AppException.Conflict("لا يمكن تعديل معاملة مغلقة");
        if (t.Version != i.Version) throw AppException.Conflict("عُدّلت المعاملة من جهاز آخر بعد فتحكم لها. حدّثوا الصفحة ثم أعيدوا التعديل.");
        if (!Enum.IsDefined(i.Priority) || !Enum.IsDefined(i.Confidentiality)) throw AppException.Invalid("قيمة الأهمية أو السرية غير صحيحة");
        if (i.Confidentiality > ctx.Clearance) throw AppException.Forbidden("درجة السرية المختارة أعلى من تخويل قسمكم");
        if (i.Confidentiality > t.Confidentiality && await db.Recipients.AnyAsync(r => r.TransactionId == id && r.Status != RecipientStatus.Cancelled && r.Unit.Clearance < i.Confidentiality))
            throw AppException.Conflict("توجد جهات محال إليها لا يغطي تخويلها درجة السرية الجديدة. ألغوا إحالاتها أولاً.");
        var deadline = i.Deadline?.ToUniversalTime();
        if (deadline != t.Deadline && deadline < DateTime.UtcNow) throw AppException.Invalid("الموعد النهائي يجب أن يكون في المستقبل");
        var changes = new Dictionary<string, object?[]>();
        T Set<T>(string label, T old, T next) { if (!Equals(old, next)) changes[label] = [old is Enum ? old.ToString() : old, next is Enum ? next.ToString() : next]; return next; }
        t.Subject = Set("الموضوع", t.Subject, Text.Required(i.Subject, "موضوع الكتاب"));
        t.Category = Set("التصنيف", t.Category, Text.Optional(i.Category, "التصنيف", 100));
        t.Keywords = Set("الكلمات المفتاحية", t.Keywords, Text.Optional(i.Keywords, "الكلمات المفتاحية", 500));
        t.Notes = Set("الملاحظات", t.Notes, Text.Optional(i.Notes, "الملاحظات"));
        t.Priority = Set("الأهمية", t.Priority, i.Priority);
        t.Confidentiality = Set("السرية", t.Confidentiality, i.Confidentiality);
        var b = await db.Books.Where(x => x.TransactionId == id && x.UnitId == ctx.UnitId).OrderBy(x => x.Id).FirstAsync();
        b.Number = Set("رقم الكتاب", b.Number, Text.Required(i.BookNumber, "رقم الكتاب", 60));
        b.BookDate = Set("تاريخ الكتاب", b.BookDate, i.BookDate ?? b.BookDate);
        b.ReceivedDate = Set("تاريخ الاستلام", b.ReceivedDate, i.ReceivedDate ?? b.ReceivedDate);
        b.Party = Set("الجهة", b.Party, Text.Required(i.Party, "الجهة", 200));
        b.Subject = t.Subject;
        if (deadline != t.Deadline)
        {
            t.Deadline = Set("الموعد النهائي", t.Deadline, deadline);
            (t.DueSoonNotifiedAt, t.OverdueNotifiedAt) = (null, null);
        }
        if (changes.Count == 0) return;
        t.UpdatedAt = DateTime.UtcNow;
        history.Add(id, "Edited", "تعديل: " + string.Join("، ", changes.Keys), changes: changes);
        await RefreshSearch(id);
        await PushParticipants(id);
    });

    public Task Close(long id, string? note) => work.Run(async () =>
    {
        var t = await LockOwned(id, Perm.TxClose);
        if (Workflow.IsClosed(t.Status)) throw AppException.Conflict("المعاملة مغلقة مسبقاً");
        var open = await db.Recipients.Where(r => r.TransactionId == id && r.Mandatory && r.Status != RecipientStatus.Completed && r.Status != RecipientStatus.Cancelled).Select(r => r.Unit.Name).ToListAsync();
        if (open.Count > 0) throw AppException.Conflict("لا يمكن إغلاق المعاملة قبل إنجاز الإحالات الإلزامية لدى: " + string.Join("، ", open.Distinct()));
        // الإحالات غير الإلزامية المفتوحة تُلغى صراحةً حتى لا تبقى معلقة على معاملة مغلقة
        foreach (var r in await db.Recipients.Include(r => r.Unit).Where(r => r.TransactionId == id && r.Status != RecipientStatus.Completed && r.Status != RecipientStatus.Cancelled).ToListAsync())
        {
            var wasQueued = r.Status == RecipientStatus.Queued;
            (r.Status, r.FinishedAt) = (RecipientStatus.Cancelled, DateTime.UtcNow);
            history.Add(id, "ReferralCancelled", $"إلغاء الإحالة غير الإلزامية إلى {r.Unit.Name} لإغلاق المعاملة", r.Id);
            if (!wasQueued) notifier.ToUnit(r.UnitId, "ReferralCancelled", "أُلغيت الإحالة", $"{t.Number} — أغلق القسم المسؤول المعاملة", t.Priority, ctx.UnitId, id, r.Id);
        }
        (t.Status, t.CompletedAt, t.UpdatedAt) = (TxStatus.Completed, DateTime.UtcNow, DateTime.UtcNow);
        note = Text.Optional(note, "ملاحظة الإغلاق");
        history.Add(id, "Closed", "إغلاق المعاملة" + (note == null ? "" : ": " + note));
        foreach (var u in await db.Recipients.Where(r => r.TransactionId == id && r.Status == RecipientStatus.Completed).Select(r => r.UnitId).Distinct().ToListAsync())
            notifier.ToUnit(u, "TxClosed", "أُغلقت المعاملة", $"{t.Number} — {t.Subject}", t.Priority, ctx.UnitId, id);
        await PushParticipants(id);
    });

    public Task Reopen(long id, string? reason) => work.Run(async () =>
    {
        var t = await LockOwned(id, Perm.TxReopen);
        if (!Workflow.IsClosed(t.Status)) throw AppException.Conflict("المعاملة مفتوحة أصلاً");
        reason = Text.Required(reason, "سبب إعادة الفتح", 1000);
        var statuses = await db.Recipients.Where(r => r.TransactionId == id).Select(r => r.Status).ToListAsync();
        (t.Status, t.CompletedAt, t.ArchivedAt, t.UpdatedAt) = (Workflow.Derive(TxStatus.New, statuses), null, null, DateTime.UtcNow);
        await db.Books.Where(b => b.TransactionId == id).ExecuteUpdateAsync(u => u.SetProperty(b => b.ArchivedAt, (DateTime?)null));
        history.Add(id, "Reopened", "إعادة فتح المعاملة: " + reason);
        audit.Add("tx.reopen", "Transaction", id, $"{t.Number}: {reason}");
        await PushParticipants(id);
    });

    public Task Archive(long id) => work.Run(async () =>
    {
        var t = await LockOwned(id, Perm.TxArchive);
        if (t.Status != TxStatus.Completed) throw AppException.Conflict("تؤرشف المعاملات المكتملة فقط");
        var now = DateTime.UtcNow;
        (t.Status, t.ArchivedAt, t.UpdatedAt) = (TxStatus.Archived, now, now);
        await db.Books.Where(b => b.TransactionId == id).ExecuteUpdateAsync(u => u.SetProperty(b => b.ArchivedAt, now));
        history.Add(id, "Archived", "أرشفة المعاملة وكتبها");
        await PushParticipants(id);
    });

    public Task AddNote(long id, string? text, Guid[]? attachments, Guid? previousVersion, CoordinateInput[]? coordinates) => work.Run(async () =>
    {
        var t = await access.Lock(id);
        if (Workflow.IsClosed(t.Status)) throw AppException.Conflict("المعاملة مغلقة");
        text = Text.Optional(text, "الملاحظة");
        if (text == null && attachments is not { Length: > 0 } && coordinates is not { Length: > 0 }) throw AppException.Invalid("أدخلوا ملاحظة أو أرفقوا ملفاً");
        if (previousVersion != null)
        {
            if (attachments is not { Length: 1 }) throw AppException.Invalid("أرفقوا ملفاً واحداً كنسخة معدلة");
            if (!await db.Attachments.AnyAsync(a => a.Id == previousVersion && a.TransactionId == id)) throw AppException.NotFound("الملف الأصلي");
        }
        var added = await files.Attach(attachments, a => (a.TransactionId, a.PreviousVersionId) = (id, previousVersion));
        gis.Add(coordinates, c => c.TransactionId = id);
        t.UpdatedAt = DateTime.UtcNow;
        var parts = new List<string>();
        if (text != null) parts.Add("ملاحظة: " + text);
        if (added.Count > 0) parts.Add((previousVersion == null ? "إرفاق: " : "نسخة معدلة: ") + string.Join("، ", added.Select(a => a.FileName)));
        if (coordinates is { Length: > 0 }) parts.Add($"إضافة إحداثيات ({coordinates.Length})");
        history.Add(id, text != null ? "Note" : "Attached", string.Join(" — ", parts));
        await RefreshSearch(id);
        await PushParticipants(id);
    });
}
