using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed class TransactionService(IAppDb db, UnitOfWork uow, IActorAccessor accessor, WorkflowService workflow)
{
    Actor Me => accessor.Current;

    public async Task<PagedResult<TransactionListItem>> SearchAsync(TransactionQuery r)
    {
        var now = uow.Now;
        var pending = WorkflowRules.Pending;
        Guid me = Me.Id, dept = Me.DepartmentKey;
        var q = db.Transactions.AsNoTracking().VisibleTo(Me);
        q = r.Box switch
        {
            TransactionBox.Mine => q.Where(t => t.CreatedById == me || t.Tasks.Any(k => k.AssignedToId == me)),
            TransactionBox.Inbox => q.Where(t => t.Tasks.Any(k => k.ToDepartmentId == dept && k.SentAt != null)),
            TransactionBox.Outbox => q.Where(t => t.Tasks.Any(k => k.FromDepartmentId == dept && k.SentAt != null)),
            _ => q
        };
        if (ArabicText.Normalize(r.Text) is { Length: > 0 } text)
        {
            var like = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var files = db.TransactionFiles.VisibleTo(db, Me);
            q = q.Where(t => EF.Functions.Like(t.SearchText, like, "\\") || t.Notes.Any(n => EF.Functions.Like(n.SearchText, like, "\\"))
                             || files.Any(f => f.TransactionId == t.Id && EF.Functions.ILike(f.Name, like, "\\")));
        }
        if (r.Status is { } s) q = q.Where(t => t.Status == s);
        if (r.Priority is { } p) q = q.Where(t => t.Priority == p);
        if (r.DepartmentId is { } d) q = q.Where(t => t.DepartmentId == d || t.Tasks.Any(k => k.ToDepartmentId == d && k.SentAt != null));
        if (r.SectionId is { } sec) q = q.Where(t => t.CreatedBy.SectionId == sec || t.Tasks.Any(k => k.ToSectionId == sec && k.SentAt != null));
        if (r.UserId is { } u) q = q.Where(t => t.CreatedById == u || t.Tasks.Any(k => k.AssignedToId == u || k.CreatedById == u));
        if (Check.Utc(r.From) is { } from) q = q.Where(t => t.CreatedAt >= from);
        if (Check.Utc(r.To) is { } to) q = q.Where(t => t.CreatedAt < to);
        if (!string.IsNullOrWhiteSpace(r.FileExtension))
        {
            var ext = r.FileExtension.Trim().TrimStart('.').ToLowerInvariant();
            var files = db.TransactionFiles.VisibleTo(db, Me);
            q = q.Where(t => files.Any(f => f.TransactionId == t.Id && f.Extension == ext));
        }
        if (r.OverdueOnly) q = q.Where(t => (t.DueAt < now && t.Status != TransactionStatus.Completed && t.Status != TransactionStatus.Closed && t.Status != TransactionStatus.Cancelled)
                                            || t.Tasks.Any(k => k.DueAt < now && pending.Contains(k.Status)));
        var total = await q.CountAsync();
        q = (r.Sort, r.Ascending) switch
        {
            ("number", true) => q.OrderBy(t => t.Number), ("number", false) => q.OrderByDescending(t => t.Number),
            ("title", true) => q.OrderBy(t => t.Title), ("title", false) => q.OrderByDescending(t => t.Title),
            ("due", true) => q.OrderBy(t => t.DueAt), ("due", false) => q.OrderByDescending(t => t.DueAt),
            ("priority", true) => q.OrderBy(t => t.Priority), ("priority", false) => q.OrderByDescending(t => t.Priority),
            ("created", true) => q.OrderBy(t => t.CreatedAt), ("created", false) => q.OrderByDescending(t => t.CreatedAt),
            (_, true) => q.OrderBy(t => t.UpdatedAt), _ => q.OrderByDescending(t => t.UpdatedAt)
        };
        int size = Math.Clamp(r.PageSize, 1, 200), page = Math.Max(1, r.Page);
        var visibleFiles = db.TransactionFiles.VisibleTo(db, Me);
        var items = await q.Skip((page - 1) * size).Take(size).Select(t => new TransactionListItem(t.Id, t.Number, t.BookNumber, t.Title, t.Department.Name, t.CreatedBy.FullName,
            t.CreatedAt, t.UpdatedAt, t.Priority, t.DueAt, t.Status, t.Tasks.Count(k => k.Status != WorkTaskStatus.Accepted && k.Status != WorkTaskStatus.Cancelled),
            visibleFiles.Count(f => f.TransactionId == t.Id),
            (t.DueAt < now && t.Status != TransactionStatus.Completed && t.Status != TransactionStatus.Closed && t.Status != TransactionStatus.Cancelled)
              || t.Tasks.Any(k => k.DueAt < now && pending.Contains(k.Status)))).ToListAsync();
        return new(items, total, page, size);
    }

    public async Task<TransactionDetails> GetAsync(Guid id)
    {
        var t = await db.Transactions.AsNoTracking().VisibleTo(Me).Include(x => x.Department).Include(x => x.CreatedBy)
            .Include(x => x.Participants).ThenInclude(p => p.Department).Include(x => x.Participants).ThenInclude(p => p.User)
            .Include(x => x.Notes).ThenInclude(n => n.User).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("Transaction");
        var tasks = await workflow.ListForTransactionAsync(t);
        bool owns = Access.Owns(Me, t), open = !t.IsFinal, contribute = Access.CanContribute(Me, t);
        var openTasks = tasks.Any(k => !WorkflowRules.IsFinished(k.Status));
        var can = new TransactionAbilities(
            Edit: owns && open && Me.Has(Permissions.TransactionsEdit),
            Send: contribute && Me.DepartmentId is not null && Me.Has(Permissions.TransactionsSend),
            Close: owns && open && t.Status != TransactionStatus.Draft && !openTasks && Me.Has(Permissions.TransactionsClose),
            Cancel: owns && open && Me.Has(Permissions.TransactionsClose),
            Reopen: owns && t.IsFinal && Me.Has(Permissions.TransactionsClose),
            Delete: CanDelete(t),
            AddFiles: contribute && Me.Has(Permissions.FilesAdd),
            AddNotes: contribute && Me.Has(Permissions.NotesAdd),
            ManageParticipants: owns && open && Me.Has(Permissions.TransactionsSend));
        return new(t.Id, t.Number, t.BookNumber, t.Title, t.Description, t.DepartmentId, t.Department.Name, t.CreatedBy.FullName, t.CreatedAt, t.UpdatedAt, t.Priority, t.DueAt, t.Status,
            t.ClosedAt, t.ClosingNote, t.Version,
            t.Participants.Select(p => new ParticipantDto(p.Id, p.DepartmentId, p.UserId, p.Department?.Name ?? p.User!.FullName, p.CanEdit)).ToList(), tasks,
            t.Notes.OrderBy(n => n.CreatedAt).Select(n => new NoteDto(n.Id, n.TaskId, n.User.FullName, n.Text, n.CreatedAt)).ToList(), can);
    }

    bool CanDelete(Transaction t) => t.Status == TransactionStatus.Draft ? t.CreatedById == Me.Id : Me.Has(Permissions.TransactionsDelete);

    public async Task<TransactionDetails> CreateAsync(CreateTransaction r)
    {
        Me.Demand(Permissions.TransactionsCreate);
        Check.Id(r.Id);
        if (Me.DepartmentId is not { } dept) throw AppException.Invalid("no_department", "Your account is not linked to a department.");
        if (await db.Transactions.AnyAsync(t => t.Id == r.Id && t.CreatedById == Me.Id)) return await GetAsync(r.Id);
        try
        {
            await uow.RunAsync(null, async () =>
            {
                var t = new Transaction
                {
                    Id = r.Id, DepartmentId = dept, CreatedById = Me.Id, CreatedAt = uow.Now, UpdatedAt = uow.Now,
                    Status = r.AsDraft ? TransactionStatus.Draft : TransactionStatus.New
                };
                Apply(t, r.Title, r.BookNumber, r.Description, r.Priority, r.DueAt);
                // The counter row stays locked until commit, so numbers are unique and have no gaps.
                var year = uow.Now.ToLocalTime().Year;
                t.Number = $"{year}-{await db.NextNumberAsync(year):D6}";
                t.RefreshSearchText();
                db.Transactions.Add(t);
                uow.Audit("transaction.create", t.Id, t.Number);
                await db.SaveChangesAsync();
                await uow.PushChangedAsync(t);
            });
        }
        catch (DbUpdateException) when (db.Transactions.AsNoTracking().Any(t => t.Id == r.Id && t.CreatedById == Me.Id)) { /* the same request arrived twice in parallel */ }
        return await GetAsync(r.Id);
    }

    static void Apply(Transaction t, string title, string? book, string? description, Priority priority, DateTime? due)
    {
        (t.Title, t.BookNumber, t.Description, t.Priority, t.DueAt) =
            (Check.Text(title, "title", 300), Check.Optional(book, "bookNumber", 100), Check.Optional(description, "description", 8000), priority, Check.Utc(due));
        t.RefreshSearchText();
    }

    async Task<TransactionDetails> ChangeAsync(Guid id, string permission, Func<Transaction, Task> change, bool ownerOnly = true, bool allowFinal = false)
    {
        await uow.RunAsync(id, async () =>
        {
            var t = await Access.LoadAsync(db, Me, id);
            Me.Demand(permission);
            if (ownerOnly && !Access.Owns(Me, t)) throw AppException.Forbidden("Only the originating department can do this.");
            if (!allowFinal) Access.DemandOpen(t);
            await change(t);
            t.UpdatedAt = uow.Now;
            await db.SaveChangesAsync();
            await uow.PushChangedAsync(t);
        });
        return await GetAsync(id);
    }

    public Task<TransactionDetails> UpdateAsync(Guid id, UpdateTransaction r) => ChangeAsync(id, Permissions.TransactionsEdit, t =>
    {
        if (t.Version != r.Version) throw AppException.Conflict("concurrency", "Someone else changed this transaction. Reload it and try again.");
        var before = (t.Title, t.BookNumber, t.Description, t.Priority, t.DueAt);
        Apply(t, r.Title, r.BookNumber, r.Description, r.Priority, r.DueAt);
        var changes = new List<string>();
        if (before.Title != t.Title) changes.Add($"title: {before.Title} -> {t.Title}");
        if (before.BookNumber != t.BookNumber) changes.Add($"bookNumber: {before.BookNumber} -> {t.BookNumber}");
        if (before.Description != t.Description) changes.Add("description");
        if (before.Priority != t.Priority) changes.Add($"priority: {before.Priority} -> {t.Priority}");
        if (before.DueAt != t.DueAt) changes.Add($"dueAt: {before.DueAt:yyyy-MM-dd} -> {t.DueAt:yyyy-MM-dd}");
        uow.Audit("transaction.edit", id, string.Join("; ", changes));
        return Task.CompletedTask;
    });

    public Task<TransactionDetails> IssueAsync(Guid id) => ChangeAsync(id, Permissions.TransactionsCreate, t =>
    {
        if (t.Status == TransactionStatus.Draft) { t.Status = TransactionStatus.New; uow.Audit("transaction.issue", id); }
        return Task.CompletedTask;
    });

    public Task<TransactionDetails> CloseAsync(Guid id, string? note) => ChangeAsync(id, Permissions.TransactionsClose, async t =>
    {
        if (t.Status == TransactionStatus.Draft) throw AppException.Conflict("is_draft", "A draft cannot be closed.");
        if (await db.Tasks.AnyAsync(k => k.TransactionId == id && k.Status != WorkTaskStatus.Accepted && k.Status != WorkTaskStatus.Cancelled))
            throw AppException.Conflict("open_tasks", "All tasks must be accepted or cancelled first.");
        (t.Status, t.ClosedAt, t.ClosingNote) = (TransactionStatus.Closed, uow.Now, Check.Optional(note, "note", 2000));
        await ReleaseLocksAsync(id);
        uow.Audit("transaction.close", id, t.ClosingNote);
        uow.Notify(await uow.AudienceAsync(t), NotificationType.TransactionClosed, $"{t.Number} - {t.Title}", id);
    });

    public Task<TransactionDetails> CancelAsync(Guid id, string? reason) => ChangeAsync(id, Permissions.TransactionsClose, async t =>
    {
        reason = Check.Text(reason, "reason", 2000);
        foreach (var k in await db.Tasks.Where(k => k.TransactionId == id && k.Status != WorkTaskStatus.Accepted && k.Status != WorkTaskStatus.Cancelled).ToListAsync())
        {
            if (k.SentAt is not null) uow.Notify(await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId), NotificationType.TaskCancelled, $"{t.Number} - {k.Title}", id, k.Id);
            (k.Status, k.Reason) = (WorkTaskStatus.Cancelled, reason);
        }
        (t.Status, t.ClosedAt, t.ClosingNote) = (TransactionStatus.Cancelled, uow.Now, reason);
        await ReleaseLocksAsync(id);
        uow.Audit("transaction.cancel", id, reason);
    });

    public Task<TransactionDetails> ReopenAsync(Guid id, string? reason) => ChangeAsync(id, Permissions.TransactionsClose, async t =>
    {
        if (!t.IsFinal) throw AppException.Conflict("not_closed", "The transaction is already open.");
        reason = Check.Text(reason, "reason", 2000);
        (t.ClosedAt, t.ClosingNote) = (null, null);
        t.Status = WorkflowRules.DeriveStatus(await db.Tasks.Where(k => k.TransactionId == id).ToListAsync());
        uow.Audit("transaction.reopen", id, reason);
    }, allowFinal: true);

    /// <summary>Hides the transaction and records who did it and why. The rows and the files stay in the store.</summary>
    public Task DeleteAsync(Guid id, string? reason) => uow.RunAsync(id, async () =>
    {
        var t = await Access.LoadAsync(db, Me, id);
        if (!CanDelete(t)) throw AppException.Forbidden();
        reason = Check.Text(reason, "reason", 2000, required: t.Status != TransactionStatus.Draft);
        uow.Push(await uow.AudienceAsync(t), HubEvents.Changed, id);
        (t.IsDeleted, t.DeleteReason) = (true, reason);
        await ReleaseLocksAsync(id);
        uow.Audit("transaction.delete", id, $"{t.Number} ({t.Status}): {reason}");
    });

    Task ReleaseLocksAsync(Guid id) => db.FileLocks.Where(l => db.TransactionFiles.Any(f => f.Id == l.FileId && f.TransactionId == id)).ExecuteDeleteAsync();

    public Task<TransactionDetails> AddParticipantAsync(Guid id, AddParticipant r) => ChangeAsync(id, Permissions.TransactionsSend, async t =>
    {
        if (r.DepartmentId is null == r.UserId is null) throw AppException.Invalid("participant", "Give either a department or a user.");
        if (r.DepartmentId is not null && !await db.Departments.AnyAsync(d => d.Id == r.DepartmentId && d.IsActive)) throw AppException.NotFound("Department");
        if (r.UserId is not null && !await db.Users.AnyAsync(u => u.Id == r.UserId && u.IsActive)) throw AppException.NotFound("User");
        if (t.Status == TransactionStatus.Draft) t.Status = TransactionStatus.New;
        var p = t.Participants.FirstOrDefault(x => x.DepartmentId == r.DepartmentId && x.UserId == r.UserId);
        if (p is null) db.TransactionParticipants.Add(new TransactionParticipant { TransactionId = id, DepartmentId = r.DepartmentId, UserId = r.UserId, CanEdit = r.CanEdit, AddedAt = uow.Now });
        else p.CanEdit = r.CanEdit;
        uow.Audit("transaction.participant.add", id, $"{r.DepartmentId ?? r.UserId} edit={r.CanEdit}");
        var users = r.UserId is { } u ? [u] : await uow.UsersOfDepartmentAsync(r.DepartmentId!.Value);
        if (p is null) uow.Notify(users, NotificationType.TransactionArrived, $"{t.Number} - {t.Title}", id);
    });

    public Task<TransactionDetails> RemoveParticipantAsync(Guid id, Guid participantId) => ChangeAsync(id, Permissions.TransactionsSend, async t =>
    {
        var p = t.Participants.FirstOrDefault(x => x.Id == participantId) ?? throw AppException.NotFound("Participant");
        if (p.DepartmentId is not null && await db.Tasks.AnyAsync(k => k.TransactionId == id && k.ToDepartmentId == p.DepartmentId && k.SentAt != null && k.Status != WorkTaskStatus.Accepted && k.Status != WorkTaskStatus.Cancelled))
            throw AppException.Conflict("open_tasks", "This department still has an open task here.");
        uow.Push(await uow.AudienceAsync(t), HubEvents.Changed, id);
        db.TransactionParticipants.Remove(p);
        uow.Audit("transaction.participant.remove", id, (p.DepartmentId ?? p.UserId).ToString());
    });

    public async Task<TransactionDetails> AddNoteAsync(Guid id, AddNote r)
    {
        Check.Id(r.Id);
        if (await db.TransactionNotes.AnyAsync(n => n.Id == r.Id && n.UserId == Me.Id)) return await GetAsync(id);
        return await ChangeAsync(id, Permissions.NotesAdd, async t =>
        {
            if (!Access.CanContribute(Me, t)) throw AppException.Forbidden();
            if (r.TaskId is not null && !await db.Tasks.VisibleTo(db, Me).AnyAsync(k => k.Id == r.TaskId && k.TransactionId == id)) throw AppException.NotFound("Task");
            var text = Check.Text(r.Text, "text", 4000);
            db.TransactionNotes.Add(new TransactionNote { Id = r.Id, TransactionId = id, TaskId = r.TaskId, UserId = Me.Id, Text = text, SearchText = ArabicText.Normalize(text), CreatedAt = uow.Now });
            uow.Audit("note.add", id);
            uow.Notify(await uow.AudienceAsync(t), NotificationType.NoteAdded, $"{t.Number} - {t.Title}", id, r.TaskId);
        }, ownerOnly: false);
    }

    /// <summary>The movement of the transaction, for anyone who can open it. File names of restricted files are left out.</summary>
    public async Task<IReadOnlyList<TimelineEntry>> TimelineAsync(Guid id)
    {
        await Access.LoadAsync(db, Me, id);
        string[] hidden = Me.Has(Permissions.AuditView) ? [] : ["file.download", "file.open"];
        var hiddenNames = await db.TransactionFiles.Where(f => f.TransactionId == id && f.IsRestricted && !db.TransactionFiles.VisibleTo(db, Me).Any(v => v.Id == f.Id)).Select(f => f.Name).ToListAsync();
        var rows = await db.AuditLogs.AsNoTracking().Where(l => l.TransactionId == id && l.Success && !hidden.Contains(l.Action)).OrderBy(l => l.Id)
            .Select(l => new TimelineEntry(l.At, db.Users.Where(u => u.Id == l.UserId).Select(u => u.FullName).FirstOrDefault() ?? l.UserName, l.Action, l.Details)).ToListAsync();
        return rows.Select(r => r.Action.StartsWith("file.") && hiddenNames.Any(n => r.Details?.Contains(n) == true) ? r with { Details = null } : r).ToList();
    }
}
