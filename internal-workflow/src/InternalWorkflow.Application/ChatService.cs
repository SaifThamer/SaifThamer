using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed class ChatService(IAppDb db, UnitOfWork uow, IActorAccessor accessor, FileService files, IFileStorage storage, SettingsService settings)
{
    Actor Me => accessor.Current;

    IQueryable<Conversation> Visible()
    {
        Guid me = Me.Id, dept = Me.DepartmentKey;
        var transactions = db.Transactions.VisibleTo(Me).Select(t => t.Id);
        return db.Conversations.Where(c =>
            ((c.Type == ConversationType.Direct || c.Type == ConversationType.Group) && c.Members.Any(m => m.UserId == me))
            || (c.Type == ConversationType.Departments && (c.DepartmentAId == dept || c.DepartmentBId == dept))
            || (c.Type == ConversationType.Transaction && transactions.Contains(c.TransactionId!.Value)));
    }

    async Task<Conversation> LoadAsync(Guid id) => await Visible().Include(c => c.Members).FirstOrDefaultAsync(c => c.Id == id) ?? throw AppException.NotFound("Conversation");

    async Task<List<Guid>> AudienceAsync(Conversation c) => c.Type switch
    {
        ConversationType.Direct or ConversationType.Group => await db.ConversationMembers.Where(m => m.ConversationId == c.Id && m.User.IsActive).Select(m => m.UserId).ToListAsync(),
        ConversationType.Departments => await db.Users.Where(u => u.IsActive && u.DepartmentId != null && (u.DepartmentId == c.DepartmentAId || u.DepartmentId == c.DepartmentBId)).Select(u => u.Id).ToListAsync(),
        _ => await uow.AudienceAsync(await db.Transactions.AsNoTracking().FirstAsync(t => t.Id == c.TransactionId))
    };

    public async Task<IReadOnlyList<ConversationDto>> ListAsync()
    {
        var me = Me.Id;
        var rows = await Visible().AsNoTracking().OrderByDescending(c => c.LastMessageAt).Take(300).Select(c => new
        {
            c.Id, c.Type, c.Title, c.TransactionId, c.LastMessageAt, A = c.DepartmentA!.Name, B = c.DepartmentB!.Name, Number = c.Transaction!.Number, Subject = c.Transaction.Title,
            Last = c.Messages.OrderByDescending(m => m.SentAt).Select(m => m.Text).FirstOrDefault(),
            Unread = c.Messages.Count(m => m.SenderId != me && m.SentAt > (c.Members.Where(x => x.UserId == me).Select(x => (DateTime?)x.LastReadAt).FirstOrDefault() ?? DateTime.MinValue)),
            Members = c.Members.Select(m => new { m.UserId, m.User.FullName }).ToList()
        }).ToListAsync();
        return rows.Select(c => new ConversationDto(c.Id, c.Type, c.Type switch
        {
            ConversationType.Direct => c.Members.FirstOrDefault(m => m.UserId != me)?.FullName ?? Me.FullName,
            ConversationType.Departments => $"{c.A} - {c.B}",
            ConversationType.Transaction => $"{c.Number} - {c.Subject}",
            _ => c.Title ?? ""
        }, c.TransactionId, c.LastMessageAt, c.Last, c.Unread,
            c.Type is ConversationType.Direct or ConversationType.Group ? c.Members.Select(m => new Ref(m.UserId, m.FullName)).ToList() : [])).ToList();
    }

    /// <summary>Opens a conversation, returning the existing one when these parties already have it.</summary>
    public async Task<Guid> StartAsync(StartConversation r)
    {
        Me.Demand(Permissions.MessagesSend);
        Check.Id(r.Id);
        var c = new Conversation { Id = r.Id, Type = r.Type, CreatedAt = uow.Now, LastMessageAt = uow.Now };
        var members = (r.UserIds ?? []).Append(Me.Id).Distinct().ToList();
        switch (r.Type)
        {
            case ConversationType.Direct:
                if (members.Count != 2) throw AppException.Invalid("members", "Choose one other person.");
                c.UniqueKey = "u:" + string.Join(':', members.Order()); break;
            case ConversationType.Group:
                if (members.Count is < 2 or > 200) throw AppException.Invalid("members", "Choose the members of the group.");
                c.Title = Check.Text(r.Title, "title", 200); break;
            case ConversationType.Departments:
                if (Me.DepartmentId is not { } mine || r.DepartmentId is not { } other || mine == other) throw AppException.Invalid("members", "Choose another department.");
                if (!await db.Departments.AnyAsync(d => d.Id == other && d.IsActive)) throw AppException.NotFound("Department");
                (c.DepartmentAId, c.DepartmentBId, c.UniqueKey) = (mine, other, "d:" + string.Join(':', new[] { mine, other }.Order())); break;
            case ConversationType.Transaction:
                if (r.TransactionId is not { } tid) throw AppException.Invalid("required", "'transactionId' is required.");
                await Access.LoadAsync(db, Me, tid);
                (c.TransactionId, c.UniqueKey) = (tid, "t:" + tid); break;
        }
        async Task<Guid?> ExistingAsync() => await db.Conversations.AsNoTracking().Where(x => (x.Id == r.Id && x.Members.Any(m => m.UserId == Me.Id)) || (c.UniqueKey != null && x.UniqueKey == c.UniqueKey)).Select(x => (Guid?)x.Id).FirstOrDefaultAsync();
        if (await ExistingAsync() is { } id) return id;
        if (r.Type is ConversationType.Direct or ConversationType.Group)
        {
            if (await db.Users.CountAsync(u => members.Contains(u.Id) && u.IsActive) != members.Count) throw AppException.NotFound("User");
            c.Members = members.Select(m => new ConversationMember { ConversationId = c.Id, UserId = m, LastReadAt = uow.Now }).ToList();
        }
        try { await uow.RunAsync(null, () => { db.Conversations.Add(c); return Task.CompletedTask; }); }
        catch (DbUpdateException) when (c.UniqueKey != null) { return await ExistingAsync() ?? throw AppException.Conflict("concurrency", "Please try again."); }
        return c.Id;
    }

    public async Task<IReadOnlyList<MessageDto>> MessagesAsync(Guid id, DateTime? before, string? text)
    {
        var c = await LoadAsync(id);
        var me = Me.Id;
        var q = db.Messages.AsNoTracking().Where(m => m.ConversationId == id);
        if (Check.Utc(before) is { } b) q = q.Where(m => m.SentAt < b);
        if (ArabicText.Normalize(text) is { Length: > 0 } s) q = q.Where(m => m.SearchText.Contains(s));
        var rows = await q.OrderByDescending(m => m.SentAt).Take(60).Select(m => new { m.Id, m.SenderId, m.Sender.FullName, m.Text, m.SentAt, Files = m.Attachments.Select(a => new AttachmentDto(a.Id, a.Name, a.Size)).ToList() }).ToListAsync();
        var readBy = c.Members.Where(m => m.UserId != me).Select(m => m.LastReadAt).DefaultIfEmpty(DateTime.MinValue).Max();
        return rows.OrderBy(m => m.SentAt).Select(m => new MessageDto(m.Id, id, m.SenderId, m.FullName, m.Text, m.SentAt, m.Files, m.SenderId == me && m.SentAt <= readBy)).ToList();
    }

    public async Task<MessageDto> SendAsync(Guid id, SendMessage r)
    {
        Me.Demand(Permissions.MessagesSend);
        Check.Id(r.Id);
        var c = await LoadAsync(id);
        if (await db.Messages.Include(m => m.Attachments).FirstOrDefaultAsync(m => m.Id == r.Id && m.SenderId == Me.Id && m.ConversationId == id) is { } sent) return ToDto(sent);
        var ids = r.AttachmentIds ?? [];
        var attachments = await db.Attachments.Where(a => ids.Contains(a.Id) && a.ConversationId == id && a.UploadedById == Me.Id && a.MessageId == null).ToListAsync();
        if (attachments.Count != ids.Distinct().Count()) throw AppException.NotFound("Attachment");
        var text = Check.Text(r.Text, "text", 8000, required: attachments.Count == 0);
        var message = new Message { Id = r.Id, ConversationId = id, SenderId = Me.Id, Text = text, SearchText = ArabicText.Normalize(text), SentAt = uow.Now, Attachments = attachments };
        await uow.RunAsync(null, async () =>
        {
            db.Messages.Add(message);
            c.LastMessageAt = uow.Now;
            await MarkAsync(id);
            var users = await AudienceAsync(c);
            uow.Push(users, HubEvents.Message, ToDto(message));
            uow.Notify(users, NotificationType.MessageReceived, Me.FullName, c.TransactionId, conversationId: id);
        });
        return ToDto(message);
    }

    MessageDto ToDto(Message m) => new(m.Id, m.ConversationId, m.SenderId, Me.FullName, m.Text, m.SentAt, m.Attachments.Select(a => new AttachmentDto(a.Id, a.Name, a.Size)).ToList(), false);

    Task MarkAsync(Guid id) => db.Database.ExecuteSqlInterpolatedAsync(
        $"INSERT INTO \"ConversationMembers\" (\"ConversationId\", \"UserId\", \"LastReadAt\") VALUES ({id}, {Me.Id}, {uow.Now}) ON CONFLICT (\"ConversationId\", \"UserId\") DO UPDATE SET \"LastReadAt\" = GREATEST(\"ConversationMembers\".\"LastReadAt\", EXCLUDED.\"LastReadAt\")");

    public async Task ReadAsync(Guid id)
    {
        var c = await LoadAsync(id);
        await uow.RunAsync(null, async () =>
        {
            await MarkAsync(id);
            await db.Notifications.Where(n => n.UserId == Me.Id && n.ConversationId == id && n.ReadAt == null).ExecuteUpdateAsync(x => x.SetProperty(n => n.ReadAt, uow.Now));
            uow.Push((await AudienceAsync(c)).Where(u => u != Me.Id).ToList(), HubEvents.ConversationRead, id);
        });
    }

    public async Task<AttachmentDto> AttachAsync(Guid conversationId, Guid id, string name, Stream content, CancellationToken ct)
    {
        Me.Demand(Permissions.MessagesSend);
        Check.Id(id);
        await LoadAsync(conversationId);
        if (await db.Attachments.FirstOrDefaultAsync(a => a.Id == id && a.UploadedById == Me.Id) is { } done) return new(done.Id, done.Name, done.Size);
        name = Check.Text(Path.GetFileName(name), "name", 200);
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (name.Any(char.IsControl) || !(await settings.GetAsync(SettingsService.Extensions)).Split(',').Select(e => e.Trim()).Contains(Shapefile.IsPackage(name) ? "shp.zip" : ext))
            throw AppException.Invalid("type_not_allowed", $"Files of type '.{ext}' are not allowed.");
        var blob = await files.ReceiveAsync(content, Shapefile.IsPackage(name) ? "shp.zip" : ext, ct);
        var a = new Attachment { Id = id, ConversationId = conversationId, UploadedById = Me.Id, Name = name, Size = blob.Size, Sha256 = blob.Sha256, UploadedAt = uow.Now, StoragePath = $"chat/{uow.Now:yyyy}/{conversationId:N}/{id:N}.bin" };
        storage.Commit(blob, a.StoragePath);
        try { await uow.RunAsync(null, () => { db.Attachments.Add(a); return Task.CompletedTask; }); }
        catch { storage.DeleteCommitted(a.StoragePath); throw; }
        return new(a.Id, a.Name, a.Size);
    }

    public async Task<FileDownload> DownloadAsync(Guid attachmentId)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId) ?? throw AppException.NotFound("Attachment");
        await LoadAsync(a.ConversationId);
        return new(storage.OpenRead(a.StoragePath), a.Name, a.Sha256, a.Size);
    }
}

public sealed class NotificationService(IAppDb db, UnitOfWork uow, IActorAccessor accessor)
{
    public async Task<NotificationList> ListAsync(bool unreadOnly)
    {
        var me = accessor.Current.Id;
        var q = db.Notifications.AsNoTracking().Where(n => n.UserId == me);
        var unread = await q.CountAsync(n => n.ReadAt == null);
        return new(unread, await q.Where(n => !unreadOnly || n.ReadAt == null).OrderByDescending(n => n.CreatedAt).Take(200)
            .Select(n => new NotificationDto(n.Id, n.Type, n.Subject, n.TransactionId, n.TaskId, n.ConversationId, n.CreatedAt, n.ReadAt != null)).ToListAsync());
    }

    public Task ReadAsync(Guid? id)
    {
        var me = accessor.Current.Id;
        return db.Notifications.Where(n => n.UserId == me && n.ReadAt == null && (id == null || n.Id == id)).ExecuteUpdateAsync(x => x.SetProperty(n => n.ReadAt, uow.Now));
    }

    /// <summary>Run by the scheduler. The dedup key makes each task produce at most one "due soon" and one "overdue" notice per due date.</summary>
    public async Task<int> SendDeadlineNoticesAsync(int dueSoonHours)
    {
        var (now, soon, pending) = (uow.Now, uow.Now.AddHours(dueSoonHours), WorkflowRules.Pending);
        var tasks = await db.Tasks.AsNoTracking().Where(k => k.DueAt < soon && pending.Contains(k.Status) && !k.Transaction.IsDeleted).Select(k => new { Task = k, k.Transaction.Number }).ToListAsync();
        var count = 0;
        foreach (var x in tasks)
        {
            var k = x.Task;
            var overdue = k.DueAt < now;
            var users = k.AssignedToId is { } who ? [who] : await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId);
            if (overdue) users.Add(k.CreatedById);
            var key = $"{(overdue ? "over" : "soon")}:{k.Id:N}:{k.DueAt:yyyyMMddHHmm}";
            var keys = users.Select(u => $"{key}:{u}").ToList();
            var sent = await db.Notifications.Where(n => keys.Contains(n.DedupKey!)).Select(n => n.UserId).ToListAsync();
            var fresh = users.Except(sent).ToList();
            if (fresh.Count == 0) continue;
            await uow.RunAsync(null, () => { uow.Notify(fresh, overdue ? NotificationType.Overdue : NotificationType.DueSoon, $"{x.Number} - {k.Title}", k.TransactionId, k.Id, dedup: key); return Task.CompletedTask; });
            count += fresh.Count;
        }
        return count;
    }
}
