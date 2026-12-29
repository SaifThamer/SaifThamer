using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public record RecipientInput(int UnitId, string? Requirement, Priority Priority, DateTime? Deadline, bool Mandatory = true);
public record ReferralInput(ReferralMode Mode, string? Note, long? ParentRecipientId, RecipientInput[]? Recipients, Guid[]? AttachmentIds, CoordinateInput[]? Coordinates, Guid? ClientKey);
public record ActionInput(RecipientAction Action, string? Text, Guid[]? AttachmentIds, DateTime? Deadline, CoordinateInput[]? Coordinates);

/// <summary>محرك الإحالات: الإرسال المتوازي والمتسلسل والفرعي، وانتقالات حالة كل جهة مستلمة.</summary>
public class ReferralService(DmsDb db, RequestContext ctx, Work work, Access access, HistoryWriter history, Notifier notifier, FileService files, GisService gis, TransactionService transactions)
{
    public Task<object> Create(long txId, ReferralInput i) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.TxRefer);
        if (i.ClientKey != null && await db.Referrals.Where(r => r.ClientKey == i.ClientKey && r.FromUnitId == ctx.UnitId).Select(r => (long?)r.Id).FirstOrDefaultAsync() is { } dup) return new { Id = dup };
        var t = await access.Lock(txId);
        if (Workflow.IsClosed(t.Status)) throw AppException.Conflict("المعاملة مغلقة");
        if (i.Recipients is not { Length: > 0 and <= 30 }) throw AppException.Invalid("حددوا جهة مستلمة واحدة على الأقل");
        if (i.Recipients.Select(r => r.UnitId).Distinct().Count() != i.Recipients.Length) throw AppException.Invalid("تكررت الجهة نفسها في الإحالة");

        if (i.ParentRecipientId is { } pid)
        {
            var parent = await db.Recipients.FirstOrDefaultAsync(r => r.Id == pid && r.TransactionId == txId && r.UnitId == ctx.UnitId) ?? throw AppException.NotFound("الإحالة الأصلية");
            if (parent.Status is not (RecipientStatus.Received or RecipientStatus.InProgress)) throw AppException.Conflict("يجب تأكيد استلام الإحالة قبل إنشاء إحالة فرعية منها");
        }
        else if (t.OwnerUnitId != ctx.UnitId) throw AppException.Forbidden("الإحالة المباشرة من صلاحية القسم المسؤول؛ يمكنكم إنشاء إحالة فرعية من مهمتكم");

        var ids = i.Recipients.Select(r => r.UnitId).ToList();
        var units = await db.Units.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        var busy = await db.Recipients.Where(r => r.TransactionId == txId && ids.Contains(r.UnitId) && r.Status != RecipientStatus.Completed && r.Status != RecipientStatus.Cancelled).Select(r => r.UnitId).ToListAsync();
        var now = DateTime.UtcNow;
        foreach (var r in i.Recipients)
        {
            if (!units.TryGetValue(r.UnitId, out var u) || !u.IsActive) throw AppException.Invalid("إحدى الجهات المستلمة غير موجودة أو معطلة");
            if (u.Id == ctx.UnitId || u.Id == t.OwnerUnitId) throw AppException.Invalid($"لا يمكن الإحالة إلى {u.Name}: الجهة نفسها أو القسم المسؤول عن المعاملة");
            if (u.Clearance < t.Confidentiality) throw AppException.Forbidden($"«{u.Name}» غير مخولة بالاطلاع على درجة سرية هذه المعاملة");
            if (busy.Contains(u.Id)) throw AppException.Conflict($"لدى «{u.Name}» إحالة مفتوحة على هذه المعاملة");
            if (r.Deadline < now) throw AppException.Invalid($"موعد إنجاز «{u.Name}» يجب أن يكون في المستقبل");
            if (!Enum.IsDefined(r.Priority)) throw AppException.Invalid("قيمة الأولوية غير صحيحة");
        }
        var mode = i.Recipients.Length == 1 ? ReferralMode.Single : i.Mode == ReferralMode.Sequential ? ReferralMode.Sequential : ReferralMode.Parallel;
        var referral = new Referral
        {
            TransactionId = txId, FromUnitId = ctx.UnitId, ParentRecipientId = i.ParentRecipientId, Mode = mode, Note = Text.Optional(i.Note, "الملاحظات"), CreatedAt = now, ClientKey = i.ClientKey,
            Recipients = i.Recipients.Select((r, n) => new ReferralRecipient
            {
                TransactionId = txId, UnitId = r.UnitId, Step = n + 1, Requirement = Text.Required(r.Requirement, "المطلوب من " + units[r.UnitId].Name, 4000), Priority = r.Priority,
                Deadline = r.Deadline?.ToUniversalTime(), Mandatory = r.Mandatory, CreatedAt = now, Status = RecipientStatus.Queued
            }).ToList()
        };
        db.Referrals.Add(referral);
        await db.SaveChangesAsync();
        await files.Attach(i.AttachmentIds, a => (a.TransactionId, a.ReferralId) = (txId, referral.Id));
        gis.Add(i.Coordinates, c => (c.TransactionId, c.ReferralId) = (txId, referral.Id));
        foreach (var r in referral.Recipients.OrderBy(r => r.Step))
        {
            r.Unit = units[r.UnitId];
            if (mode != ReferralMode.Sequential || r.Step == 1) Send(t, r, ctx.UnitId, ctx.UnitName);
            else history.Add(txId, "ReferralQueued", $"إدراج {r.Unit.Name} في الخطوة {r.Step} من الإحالة المتسلسلة", r.Id);
        }
        await Finish(t);
        return new { referral.Id };
    });

    void Send(Transaction t, ReferralRecipient r, int fromUnit, string fromName)
    {
        r.Status = RecipientStatus.Sent;
        r.SentAt = DateTime.UtcNow;
        history.Add(t.Id, "Referred", $"إحالة من {fromName} إلى {r.Unit.Name}: {r.Requirement}", r.Id);
        notifier.ToUnit(r.UnitId, "ReferralNew", $"إحالة جديدة من {fromName}", $"{t.Number} — {t.Subject}", r.Priority, fromUnit, t.Id, r.Id);
    }

    public Task Act(long recipientId, ActionInput i) => work.Run(async () =>
    {
        ctx.Require(Perm.TxRefer);
        if (!Enum.IsDefined(i.Action)) throw AppException.Invalid("إجراء غير معروف");
        var txId = await db.Recipients.Where(r => r.Id == recipientId).Select(r => (long?)r.TransactionId).FirstOrDefaultAsync() ?? throw AppException.NotFound("الإحالة");
        var t = await access.Lock(txId);
        // تُقرأ الإحالة بعد قفل المعاملة كي تُبنى القرارات على آخر حالة
        var r = await db.Recipients.Include(x => x.Unit).Include(x => x.Referral).ThenInclude(x => x.FromUnit).FirstAsync(x => x.Id == recipientId);
        if (Workflow.IsClosed(t.Status)) throw AppException.Conflict("المعاملة مغلقة");
        var rule = Workflow.Rule(i.Action);
        if (rule.ByRecipient ? r.UnitId != ctx.UnitId : r.Referral.FromUnitId != ctx.UnitId)
            throw AppException.Forbidden(rule.ByRecipient ? "هذا الإجراء من صلاحية الجهة المستلمة" : "هذا الإجراء من صلاحية القسم المحيل");
        if (!Workflow.CanApply(i.Action, r.Status)) throw AppException.Conflict("تغيرت حالة الإحالة ولم يعد هذا الإجراء متاحاً. حدّثوا الصفحة.");
        var text = rule.TextRequired ? Text.Required(i.Text, i.Action is RecipientAction.Reject or RecipientAction.Return or RecipientAction.Cancel ? "السبب" : "التوضيح", 4000) : Text.Optional(i.Text, "الملاحظة");

        if (i.Action is RecipientAction.Complete or RecipientAction.Return &&
            await db.Recipients.AnyAsync(x => x.Referral.ParentRecipientId == r.Id && x.Mandatory && x.Status != RecipientStatus.Completed && x.Status != RecipientStatus.Cancelled))
            throw AppException.Conflict("توجد إحالات فرعية إلزامية لم تنجز بعد. أكملوها أو ألغوها أولاً.");

        var now = DateTime.UtcNow;
        var from = r.Referral.FromUnitId;
        var next = Workflow.NextStatus(i.Action, r);
        var kind = i.Action switch
        {
            RecipientAction.Complete => ResponseKind.Answer, RecipientAction.Reject => ResponseKind.Rejection, RecipientAction.RequestInfo => ResponseKind.InfoRequest,
            RecipientAction.ProvideInfo => ResponseKind.InfoReply, RecipientAction.Return => ResponseKind.Return, RecipientAction.Cancel => ResponseKind.Cancellation,
            RecipientAction.Reissue => ResponseKind.Reissue, _ => (ResponseKind?)null
        };
        ReferralResponse? response = null;
        if (kind != null)
        {
            response = new ReferralResponse { RecipientId = r.Id, UnitId = ctx.UnitId, Kind = kind.Value, Body = text!, CreatedAt = now };
            db.Responses.Add(response);
            await db.SaveChangesAsync();
            await files.Attach(i.AttachmentIds, a => (a.TransactionId, a.ResponseId) = (txId, response.Id));
            gis.Add(i.Coordinates, c => c.TransactionId = txId);
        }
        else if (i.AttachmentIds is { Length: > 0 }) throw AppException.Invalid("لا يقبل هذا الإجراء مرفقات");

        r.Status = next;
        string me = ctx.UnitName, target = r.Unit.Name, info = $"{t.Number} — {t.Subject}";
        void Tell(int unit, string type, string title, Priority? p = null) => notifier.ToUnit(unit, type, title, info + (text == null ? "" : $"\n{text}"), p ?? r.Priority, ctx.UnitId, txId, r.Id);
        switch (i.Action)
        {
            case RecipientAction.Receive:
                (r.ReceivedAt, r.OpenedAt, r.DeliveredAt) = (now, r.OpenedAt ?? now, r.DeliveredAt ?? now);
                history.Add(txId, "Received", $"أكدت {me} استلام المعاملة رسمياً", r.Id);
                Tell(from, "ReferralReceived", $"استلمت {me} المعاملة");
                break;
            case RecipientAction.Start:
                r.StartedAt = now;
                history.Add(txId, "Started", $"بدأت {me} العمل", r.Id);
                Tell(from, "ReferralStarted", $"بدأت {me} العمل على المعاملة");
                break;
            case RecipientAction.Reject:
                r.FinishedAt = now;
                history.Add(txId, "Rejected", $"رفضت {me} الاستلام: {text}", r.Id);
                Tell(from, "ReferralRejected", $"رفضت {me} استلام المعاملة", Priority.High);
                break;
            case RecipientAction.RequestInfo:
                history.Add(txId, "InfoRequested", $"طلبت {me} معلومات إضافية: {text}", r.Id);
                Tell(from, "InfoRequested", $"تطلب {me} معلومات إضافية", Priority.High);
                break;
            case RecipientAction.ProvideInfo:
                history.Add(txId, "InfoProvided", $"زودت {me} الجهة {target} بالمعلومات: {text}", r.Id);
                Tell(r.UnitId, "InfoProvided", $"وصلت المعلومات المطلوبة من {me}");
                break;
            case RecipientAction.Complete:
                (r.StartedAt, r.FinishedAt) = (r.StartedAt ?? now, now);
                history.Add(txId, "Answered", $"أنجزت {me} المطلوب: {text}", r.Id);
                Tell(from, "ReferralCompleted", $"أنجزت {me} المطلوب");
                break;
            case RecipientAction.Return:
                r.FinishedAt = now;
                history.Add(txId, "Returned", $"أعادت {me} المعاملة دون إنجاز: {text}", r.Id);
                Tell(from, "ReferralReturned", $"أعادت {me} المعاملة", Priority.High);
                break;
            case RecipientAction.Cancel:
                r.FinishedAt = now;
                history.Add(txId, "ReferralCancelled", $"ألغت {me} الإحالة إلى {target}: {text}", r.Id);
                if (r.SentAt != null) Tell(r.UnitId, "ReferralCancelled", $"ألغت {me} الإحالة");
                await CancelChildren(t, r.Id, text!);
                break;
            case RecipientAction.Reissue:
                if (i.Deadline < now) throw AppException.Invalid("موعد الإنجاز يجب أن يكون في المستقبل");
                history.Add(txId, "ReferralReissued", $"أعادت {me} الإحالة إلى {target} (المحاولة {r.Attempt + 1}): {text}", r.Id,
                    new { السابق = new { r.Requirement, r.SentAt, r.ReceivedAt, r.StartedAt, r.FinishedAt } });
                r.Attempt++;
                if (i.Deadline != null) r.Deadline = i.Deadline.Value.ToUniversalTime();
                (r.SentAt, r.DeliveredAt, r.OpenedAt, r.ReceivedAt, r.StartedAt, r.FinishedAt, r.DueSoonNotifiedAt, r.OverdueNotifiedAt) = (now, null, null, null, null, null, null, null);
                Tell(r.UnitId, "ReferralNew", $"إعادة إحالة من {me}");
                break;
        }
        if (Workflow.IsResolved(next)) await AdvanceSequence(t, r);
        await Finish(t);
    });

    async Task AdvanceSequence(Transaction t, ReferralRecipient changed)
    {
        if (changed.Referral.Mode != ReferralMode.Sequential) return;
        var all = await db.Recipients.Include(r => r.Unit).Where(r => r.ReferralId == changed.ReferralId).ToListAsync();
        if (Workflow.NextInSequence(all) is { } n) Send(t, n, changed.Referral.FromUnitId, changed.Referral.FromUnit.Name);
    }

    async Task CancelChildren(Transaction t, long parentId, string reason)
    {
        var kids = await db.Recipients.Include(r => r.Unit).Where(r => r.Referral.ParentRecipientId == parentId && r.Status != RecipientStatus.Completed && r.Status != RecipientStatus.Cancelled).ToListAsync();
        foreach (var k in kids)
        {
            (k.Status, k.FinishedAt) = (RecipientStatus.Cancelled, DateTime.UtcNow);
            history.Add(t.Id, "ReferralCancelled", $"إلغاء الإحالة الفرعية إلى {k.Unit.Name} تبعاً لإلغاء الإحالة الأصلية", k.Id);
            if (k.SentAt != null) notifier.ToUnit(k.UnitId, "ReferralCancelled", "أُلغيت الإحالة", $"{t.Number} — {reason}", k.Priority, ctx.UnitId, t.Id, k.Id);
            await CancelChildren(t, k.Id, reason);
        }
    }

    public Task Extend(long recipientId, DateTime deadline, string? reason) => work.Run(async () =>
    {
        ctx.Require(Perm.TxRefer);
        var txId = await db.Recipients.Where(r => r.Id == recipientId).Select(r => (long?)r.TransactionId).FirstOrDefaultAsync() ?? throw AppException.NotFound("الإحالة");
        var t = await access.Lock(txId);
        var r = await db.Recipients.Include(x => x.Unit).Include(x => x.Referral).FirstAsync(x => x.Id == recipientId);
        if (r.Referral.FromUnitId != ctx.UnitId) throw AppException.Forbidden("تمديد الموعد من صلاحية القسم المحيل");
        if (Workflow.IsClosed(t.Status) || Workflow.IsResolved(r.Status)) throw AppException.Conflict("الإحالة منتهية");
        if (deadline < DateTime.UtcNow) throw AppException.Invalid("الموعد الجديد يجب أن يكون في المستقبل");
        reason = Text.Required(reason, "سبب التمديد", 1000);
        var old = r.Deadline;
        (r.Deadline, r.DueSoonNotifiedAt, r.OverdueNotifiedAt) = (deadline.ToUniversalTime(), null, null);
        history.Add(txId, "DeadlineExtended", $"تمديد موعد {r.Unit.Name}: {reason}", r.Id, new Dictionary<string, object?[]> { ["الموعد النهائي"] = [old, r.Deadline] });
        if (r.SentAt != null) notifier.ToUnit(r.UnitId, "DeadlineExtended", "عُدّل موعد الإنجاز", $"{t.Number} — {reason}", r.Priority, ctx.UnitId, txId, r.Id);
        await Finish(t);
    });

    async Task Finish(Transaction t)
    {
        await db.SaveChangesAsync();
        var statuses = await db.Recipients.Where(r => r.TransactionId == t.Id).Select(r => r.Status).ToListAsync();
        t.Status = Workflow.Derive(t.Status, statuses);
        t.UpdatedAt = DateTime.UtcNow;
        await transactions.RefreshSearch(t.Id);
        await transactions.PushParticipants(t.Id);
    }

    public async Task<object> List(string box, string? status, bool late, string? q, int page, int size)
    {
        var now = DateTime.UtcNow;
        var visible = access.Visible();
        var query = db.Recipients.AsNoTracking().Where(r => visible.Any(t => t.Id == r.TransactionId));
        query = box == "out" ? query.Where(r => r.Referral.FromUnitId == ctx.UnitId) : query.Where(r => r.UnitId == ctx.UnitId && r.SentAt != null);
        if (status == "open") query = query.Where(r => r.FinishedAt == null);
        else if (Enum.TryParse<RecipientStatus>(status, out var s)) query = query.Where(r => r.Status == s);
        if (late) query = query.Where(r => r.FinishedAt == null && r.Deadline < now);
        foreach (var term in ArabicText.Terms(q)) { var p = QueryExtensions.LikePattern(term); query = query.Where(r => EF.Functions.Like(r.Transaction.SearchText, p)); }
        return await query.OrderByDescending(r => r.FinishedAt == null).ThenByDescending(r => r.Priority).ThenByDescending(r => r.SentAt).Select(r => new
        {
            r.Id, TxId = r.TransactionId, r.Transaction.Number, r.Transaction.Subject, r.Transaction.Confidentiality, FromUnit = r.Referral.FromUnit.Name, ToUnit = r.Unit.Name, r.Requirement, r.Priority, r.Status,
            r.Deadline, r.Mandatory, r.Referral.Mode, r.Step, SubReferral = r.Referral.ParentRecipientId != null, r.SentAt, r.DeliveredAt, r.OpenedAt, r.ReceivedAt, r.StartedAt, r.FinishedAt,
            Late = r.FinishedAt == null && r.Deadline < now
        }).ToPage(page, size);
    }
}
