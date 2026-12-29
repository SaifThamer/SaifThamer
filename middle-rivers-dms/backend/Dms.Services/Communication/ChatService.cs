using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public record MessageInput(string? Body, long? ReplyToId, Guid[]? AttachmentIds, CoordinateInput? Coordinate, Guid ClientKey);

public class ChatService(DmsDb db, RequestContext ctx, Work work, Access access, FileService files, GisService gis, HistoryWriter history)
{
    async Task<Conversation> Member(long id)
    {
        ctx.Require(Perm.Chat);
        var c = await db.Conversations.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == id && x.Members.Any(m => m.UnitId == ctx.UnitId)) ?? throw AppException.NotFound("المحادثة");
        if (c.TransactionId is { } tx && !await access.CanSee(tx)) throw AppException.NotFound("المحادثة");
        return c;
    }

    public async Task<object> List()
    {
        ctx.Require(Perm.Chat);
        var visible = access.VisibleFew();
        return await db.ConversationMembers.AsNoTracking().Where(m => m.UnitId == ctx.UnitId && (m.Conversation.TransactionId == null || visible.Any(t => t.Id == m.Conversation.TransactionId)))
            .OrderByDescending(m => m.Conversation.LastMessageAt).Select(m => new
            {
                m.Conversation.Id, m.Conversation.Kind, m.Conversation.Title, m.Conversation.TransactionId, TransactionNumber = m.Conversation.Transaction!.Number, TransactionSubject = m.Conversation.Transaction!.Subject,
                m.Conversation.CreatedByUnitId, m.Conversation.LastMessageAt,
                Members = m.Conversation.Members.Select(x => new { x.UnitId, x.Unit.Name, x.LastDeliveredId, x.LastReadId }),
                Last = db.Messages.Where(x => x.ConversationId == m.ConversationId).OrderByDescending(x => x.Id).Select(x => new { x.Id, x.UnitId, Unit = x.Unit.Name, x.Body, x.CreatedAt }).FirstOrDefault(),
                Unread = db.Messages.Count(x => x.ConversationId == m.ConversationId && x.Id > m.LastReadId && x.UnitId != ctx.UnitId)
            }).ToListAsync();
    }

    public Task<object> OpenDirect(int unitId) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Chat);
        if (unitId == ctx.UnitId || !await db.Units.AnyAsync(u => u.Id == unitId && u.IsActive)) throw AppException.Invalid("الجهة غير متاحة للمحادثة");
        var key = $"{Math.Min(unitId, ctx.UnitId)}:{Math.Max(unitId, ctx.UnitId)}";
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlAsync($"INSERT INTO conversations (kind, direct_key, created_by_unit_id, created_at, last_message_at) VALUES ('Direct', {key}, {ctx.UnitId}, {now}, {now}) ON CONFLICT (direct_key) DO NOTHING");
        var id = await db.Conversations.Where(c => c.DirectKey == key).Select(c => c.Id).FirstAsync();
        await AddMembers(id, [unitId, ctx.UnitId]);
        return new { id };
    });

    public Task<object> CreateGroup(string? title, int[]? unitIds) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Chat);
        var ids = await db.Units.Where(u => (unitIds ?? Array.Empty<int>()).Contains(u.Id) && u.IsActive && u.Id != ctx.UnitId).Select(u => u.Id).ToListAsync();
        if (ids.Count == 0) throw AppException.Invalid("اختاروا جهة واحدة على الأقل");
        var c = new Conversation { Kind = ConversationKind.Group, Title = Text.Required(title, "اسم المجموعة", 100), CreatedByUnitId = ctx.UnitId, CreatedAt = DateTime.UtcNow, LastMessageAt = DateTime.UtcNow };
        db.Conversations.Add(c);
        await db.SaveChangesAsync();
        await AddMembers(c.Id, [.. ids, ctx.UnitId]);
        foreach (var u in ids) work.Push(u, "conversation", new { c.Id });
        return new { c.Id };
    });

    public Task AddToGroup(long id, int[]? unitIds) => work.Run(async () =>
    {
        var c = await Member(id);
        if (c.Kind != ConversationKind.Group || c.CreatedByUnitId != ctx.UnitId) throw AppException.Forbidden("إضافة الأعضاء من صلاحية منشئ المجموعة");
        var ids = await db.Units.Where(u => (unitIds ?? Array.Empty<int>()).Contains(u.Id) && u.IsActive).Select(u => u.Id).ToListAsync();
        await AddMembers(id, ids);
        foreach (var u in ids.Concat(c.Members.Select(m => m.UnitId)).Distinct()) work.Push(u, "conversation", new { id });
    });

    async Task AddMembers(long id, IEnumerable<int> units)
    {
        var now = DateTime.UtcNow;
        foreach (var u in units)
            await db.Database.ExecuteSqlAsync($"INSERT INTO conversation_members (conversation_id, unit_id, last_delivered_id, last_read_id, joined_at) VALUES ({id}, {u}, 0, 0, {now}) ON CONFLICT DO NOTHING");
    }

    /// <summary>محادثة واحدة لكل معاملة، وأعضاؤها هم الجهات المشاركة في المعاملة فقط.</summary>
    public Task<object> ForTransaction(long txId) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Chat);
        await access.Check(txId, "محادثة المعاملة");
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlAsync($"INSERT INTO conversations (kind, transaction_id, created_by_unit_id, created_at, last_message_at) VALUES ('Transaction', {txId}, {ctx.UnitId}, {now}, {now}) ON CONFLICT (transaction_id) DO NOTHING");
        var id = await db.Conversations.Where(c => c.TransactionId == txId).Select(c => c.Id).FirstAsync();
        await SyncTransactionMembers(id, txId);
        return new { id };
    });

    async Task SyncTransactionMembers(long id, long txId)
    {
        var units = await db.Recipients.Where(r => r.TransactionId == txId && r.Status != RecipientStatus.Queued && !(r.Status == RecipientStatus.Cancelled && r.ReceivedAt == null)).Select(r => r.UnitId)
            .Union(db.Transactions.Where(t => t.Id == txId).Select(t => t.OwnerUnitId)).ToListAsync();
        await AddMembers(id, units);
    }

    IQueryable<object> Project(IQueryable<Message> q) => q.Select(m => new
    {
        m.Id, m.ConversationId, m.UnitId, Unit = m.Unit.Name, m.Body, m.CreatedAt, m.PinnedAt, m.ClientKey,
        ReplyTo = m.ReplyTo == null ? null : new { m.ReplyTo.Id, Unit = m.ReplyTo.Unit.Name, m.ReplyTo.Body },
        Attachments = db.Attachments.Where(a => a.MessageId == m.Id).Select(a => new { a.Id, a.FileName, a.Extension, a.ContentType, a.Size }).ToList(),
        Coordinate = db.Coordinates.Where(c => c.MessageId == m.Id).Select(c => new { c.Label, c.Crs, c.X, c.Y, c.Lat, c.Lon }).FirstOrDefault()
    });

    public async Task<object> Messages(long id, long? before, long? after, string? q, bool pinned)
    {
        await Member(id);
        var query = db.Messages.AsNoTracking().Where(m => m.ConversationId == id);
        if (before != null) query = query.Where(m => m.Id < before);
        if (after != null) query = query.Where(m => m.Id > after);
        if (pinned) query = query.Where(m => m.PinnedAt != null);
        foreach (var t in ArabicText.Terms(q)) { var p = QueryExtensions.LikePattern(t); query = query.Where(m => EF.Functions.Like(m.SearchText, p)); }
        var list = await Project(query.OrderByDescending(m => m.Id).Take(50)).ToListAsync();
        list.Reverse();
        return list;
    }

    public async Task<object> SearchAll(string? q)
    {
        ctx.Require(Perm.Chat);
        var terms = ArabicText.Terms(q);
        if (terms.Length == 0) return Array.Empty<object>();
        var visible = access.VisibleFew();
        var query = db.Messages.AsNoTracking().Where(m => m.Conversation.Members.Any(x => x.UnitId == ctx.UnitId) && (m.Conversation.TransactionId == null || visible.Any(t => t.Id == m.Conversation.TransactionId)));
        foreach (var t in terms) { var p = QueryExtensions.LikePattern(t); query = query.Where(m => EF.Functions.Like(m.SearchText, p)); }
        return await Project(query.OrderByDescending(m => m.Id).Take(50)).ToListAsync();
    }

    public Task<object> Send(long id, MessageInput i) => work.Run<object>(async () =>
    {
        var c = await Member(id);
        if (i.ClientKey == Guid.Empty) throw AppException.Invalid("معرّف الرسالة مفقود");
        // إعادة المحاولة بعد انقطاع الشبكة لا تنشئ رسالة مكررة
        var dup = await Project(db.Messages.Where(m => m.UnitId == ctx.UnitId && m.ClientKey == i.ClientKey)).FirstOrDefaultAsync();
        if (dup != null) return dup;
        var body = Text.Optional(i.Body, "الرسالة", 8000) ?? "";
        if (body == "" && i.AttachmentIds is not { Length: > 0 } && i.Coordinate == null) throw AppException.Invalid("الرسالة فارغة");
        if (i.ReplyToId != null && !await db.Messages.AnyAsync(m => m.Id == i.ReplyToId && m.ConversationId == id)) throw AppException.NotFound("الرسالة المردود عليها");
        var m = new Message { ConversationId = id, UnitId = ctx.UnitId, Body = body, ReplyToId = i.ReplyToId, ClientKey = i.ClientKey, CreatedAt = DateTime.UtcNow };
        db.Messages.Add(m);
        await db.SaveChangesAsync();
        var att = await files.Attach(i.AttachmentIds, a => a.MessageId = m.Id);
        if (i.Coordinate != null) gis.Add([i.Coordinate], x => x.MessageId = m.Id);
        m.SearchText = ArabicText.Normalize(string.Join(' ', att.Select(a => a.FileName).Prepend(body)));
        c.LastMessageAt = m.CreatedAt;
        var mine = c.Members.First(x => x.UnitId == ctx.UnitId);
        mine.LastDeliveredId = mine.LastReadId = m.Id;
        if (c.TransactionId is { } tx) await SyncTransactionMembers(id, tx);
        await db.SaveChangesAsync();
        var view = await Project(db.Messages.Where(x => x.Id == m.Id)).FirstAsync();
        var members = await db.ConversationMembers.Where(x => x.ConversationId == id).Select(x => x.UnitId).ToListAsync();
        foreach (var u in members) work.Push(u, "message", view);
        return view;
    });

    public async Task Mark(long id, long messageId, bool read)
    {
        var c = await Member(id);
        var max = await db.Messages.Where(m => m.ConversationId == id && m.Id <= messageId).MaxAsync(m => (long?)m.Id) ?? 0;
        var changed = read
            ? await db.ConversationMembers.Where(m => m.ConversationId == id && m.UnitId == ctx.UnitId && m.LastReadId < max)
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.LastReadId, max).SetProperty(m => m.LastDeliveredId, m => m.LastDeliveredId > max ? m.LastDeliveredId : max))
            : await db.ConversationMembers.Where(m => m.ConversationId == id && m.UnitId == ctx.UnitId && m.LastDeliveredId < max).ExecuteUpdateAsync(u => u.SetProperty(m => m.LastDeliveredId, max));
        if (changed > 0) foreach (var m in c.Members) await work.Send(m.UnitId, "messageStatus", new { conversationId = id, unitId = ctx.UnitId, upTo = max, read });
    }

    /// <summary>عند الاتصال يؤكد الجهاز وصول كل الرسائل السابقة دفعة واحدة.</summary>
    public async Task DeliveredAll()
    {
        if (!ctx.Has(Perm.Chat)) return;
        var list = await db.ConversationMembers.Where(m => m.UnitId == ctx.UnitId)
            .Select(m => new { m.ConversationId, m.LastDeliveredId, Max = db.Messages.Where(x => x.ConversationId == m.ConversationId).Max(x => (long?)x.Id) ?? 0 }).Where(x => x.Max > x.LastDeliveredId).ToListAsync();
        foreach (var x in list)
            try { await Mark(x.ConversationId, x.Max, false); } catch (AppException) { /* محادثة لم تعد مرئية */ }
    }

    public async Task Pin(long messageId, bool pin)
    {
        var m = await db.Messages.FirstOrDefaultAsync(x => x.Id == messageId) ?? throw AppException.NotFound("الرسالة");
        var c = await Member(m.ConversationId);
        m.PinnedAt = pin ? DateTime.UtcNow : null;
        if (c.TransactionId is { } tx && pin) history.Add(tx, "MessagePinned", "تثبيت رسالة في محادثة المعاملة: " + (m.Body.Length > 120 ? m.Body[..120] + "…" : m.Body));
        await db.SaveChangesAsync();
        foreach (var x in c.Members) await work.Send(x.UnitId, "conversation", new { c.Id });
    }
}
