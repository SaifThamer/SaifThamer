using System.Linq.Expressions;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed class WorkflowService(IAppDb db, UnitOfWork uow, IActorAccessor accessor)
{
    Actor Me => accessor.Current;

    sealed record Row(WorkTask Task, string Number, string Title, TransactionStatus TransactionStatus, string From, string To, string? Section, string CreatedBy, string? AssignedTo, string? ReceivedBy);
    static readonly Expression<Func<WorkTask, Row>> ToRow = k => new Row(k, k.Transaction.Number, k.Transaction.Title, k.Transaction.Status, k.FromDepartment.Name, k.ToDepartment.Name,
        k.ToSection!.Name, k.CreatedBy.FullName, k.AssignedTo!.FullName, k.ReceivedBy!.FullName);

    TaskDto Map(Row r)
    {
        var k = r.Task;
        return new(k.Id, k.TransactionId, r.Number, r.Title, k.RunId, k.StepOrder, k.Title, k.Instructions, k.FromDepartmentId, r.From, k.ToDepartmentId, r.To, k.ToSectionId, r.Section,
            r.CreatedBy, k.AssignedToId, r.AssignedTo, r.ReceivedBy, k.Priority, k.Status, k.CreatedAt, k.SentAt, k.ReceivedAt, k.StartedAt, k.SubmittedAt, k.CompletedAt, k.DueAt,
            k.ResultNote, k.Reason, k.DueAt < uow.Now && WorkflowRules.Pending.Contains(k.Status),
            r.TransactionStatus is TransactionStatus.Closed or TransactionStatus.Cancelled ? [] : [.. Allowed(k)]);
    }

    public async Task<IReadOnlyList<TaskDto>> ListForTransactionAsync(Transaction t)
    {
        var rows = await db.Tasks.AsNoTracking().VisibleTo(db, Me).Where(k => k.TransactionId == t.Id).OrderBy(k => k.CreatedAt).ThenBy(k => k.StepOrder).ThenBy(k => k.Id).Select(ToRow).ToListAsync();
        return rows.Select(Map).ToList();
    }

    public async Task<PagedResult<TaskDto>> ListAsync(TaskScope scope, bool openOnly, bool overdueOnly, int page, int size)
    {
        Guid me = Me.Id, dept = Me.DepartmentKey;
        var section = Me.SectionId;
        var assigns = Me.Has(Permissions.TasksAssign);
        var (now, pending) = (uow.Now, WorkflowRules.Pending);
        var q = db.Tasks.AsNoTracking().VisibleTo(db, Me).Where(k => k.SentAt != null);
        q = scope switch
        {
            TaskScope.Mine => q.Where(k => k.AssignedToId == me),
            TaskScope.Sent => q.Where(k => k.FromDepartmentId == dept),
            _ => q.Where(k => k.ToDepartmentId == dept && (assigns || k.ToSectionId == null || section == null || k.ToSectionId == section))
        };
        if (openOnly) q = q.Where(k => k.Status != WorkTaskStatus.Accepted && k.Status != WorkTaskStatus.Cancelled);
        if (overdueOnly) q = q.Where(k => k.DueAt < now && pending.Contains(k.Status));
        (page, size) = (Math.Max(1, page), Math.Clamp(size, 1, 200));
        var total = await q.CountAsync();
        var rows = await q.OrderByDescending(k => k.SentAt).Skip((page - 1) * size).Take(size).Select(ToRow).ToListAsync();
        return new(rows.Select(Map).ToList(), total, page, size);
    }

    // --- sending ---
    public Task SendAsync(Guid transactionId, SendTasks r)
    {
        if (r.Tasks is not { Count: > 0 and <= 50 }) throw AppException.Invalid("required", "Add between 1 and 50 tasks.");
        return CreateRunAsync(transactionId, r.Tasks[0].Id, _ => Task.FromResult(r.Tasks.Select(n => (n, (int?)null)).ToList()));
    }

    public Task ApplyTemplateAsync(Guid transactionId, ApplyTemplate r) => CreateRunAsync(transactionId, r.RunId, async _ =>
    {
        var dept = Me.DepartmentKey;
        var template = await db.WorkflowTemplates.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == r.TemplateId && x.IsActive && (x.DepartmentId == null || x.DepartmentId == dept))
                       ?? throw AppException.NotFound("Template");
        return template.Steps.OrderBy(s => s.Order).Select((s, i) => (new NewTask(i == 0 ? r.RunId : Guid.CreateVersion7(), s.Title, s.Instructions, s.DepartmentId, s.SectionId, null, s.Priority, null, s.Order), s.DueInDays)).ToList();
    });

    async Task CreateRunAsync(Guid transactionId, Guid runId, Func<Transaction, Task<List<(NewTask Task, int? DueInDays)>>> build)
    {
        Check.Id(runId);
        await uow.RunAsync(transactionId, async () =>
        {
            var t = await Access.LoadAsync(db, Me, transactionId);
            Me.Demand(Permissions.TransactionsSend);
            Access.DemandOpen(t);
            if (Me.DepartmentId is not { } from || !Access.CanContribute(Me, t)) throw AppException.Forbidden("Your department is not taking part in this transaction.");
            if (await db.Tasks.AnyAsync(k => k.RunId == runId && k.TransactionId == transactionId)) return; // a retry of a request that already succeeded
            var run = new List<WorkTask>();
            foreach (var (n, dueInDays) in await build(t))
            {
                if (!await db.Departments.AnyAsync(d => d.Id == n.ToDepartmentId && d.IsActive)) throw AppException.Invalid("department_inactive", "The receiving department does not exist or is not active.");
                if (n.ToSectionId is not null && !await db.Sections.AnyAsync(s => s.Id == n.ToSectionId && s.DepartmentId == n.ToDepartmentId && s.IsActive)) throw AppException.Invalid("section_mismatch", "The section does not belong to the department.");
                if (n.AssignedToId is not null) await RequireMemberAsync(n.AssignedToId.Value, n.ToDepartmentId);
                Check.Id(n.Id);
                var task = new WorkTask
                {
                    Id = n.Id, TransactionId = transactionId, RunId = runId, StepOrder = n.Step, Title = Check.Text(n.Title, "title", 300), Instructions = Check.Optional(n.Instructions, "instructions", 4000),
                    FromDepartmentId = from, ToDepartmentId = n.ToDepartmentId, ToSectionId = n.ToSectionId, CreatedById = Me.Id, AssignedToId = n.AssignedToId, Priority = n.Priority,
                    Status = WorkTaskStatus.Waiting, CreatedAt = uow.Now, DueAt = Check.Utc(n.DueAt), DueInDays = dueInDays
                };
                if (n.AssignedToId is { } who) task.Assignments.Add(new TaskAssignment { TaskId = task.Id, UserId = who, AssignedById = Me.Id, AssignedAt = uow.Now });
                run.Add(task);
            }
            db.Tasks.AddRange(run);
            uow.Audit("transaction.send", transactionId, string.Join("; ", run.Select(k => $"[{k.StepOrder}] {k.Title}")));
            await db.SaveChangesAsync();
            await ReleaseAsync(t, run);
            await FinishAsync(t);
        });
    }

    async Task ReleaseAsync(Transaction t, IReadOnlyCollection<WorkTask> run)
    {
        foreach (var k in WorkflowRules.NextToRelease(run))
        {
            (k.Status, k.SentAt) = (WorkTaskStatus.Sent, uow.Now);
            if (k.DueInDays is { } days) k.DueAt = uow.Now.AddDays(days);
            if (k.ToDepartmentId != t.DepartmentId)
            {
                var p = t.Participants.FirstOrDefault(x => x.DepartmentId == k.ToDepartmentId);
                if (p is null)
                {
                    p = new TransactionParticipant { TransactionId = t.Id, DepartmentId = k.ToDepartmentId, AddedAt = uow.Now };
                    t.Participants.Add(p); db.TransactionParticipants.Add(p);
                    uow.Notify(await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId), NotificationType.TransactionArrived, $"{t.Number} - {t.Title}", t.Id);
                }
                p.CanEdit = true;
            }
            await NotifyReceiversAsync(t, k);
        }
    }

    async Task NotifyReceiversAsync(Transaction t, WorkTask k)
    {
        if (k.AssignedToId is { } who) uow.Notify([who], NotificationType.TaskAssigned, $"{t.Number} - {k.Title}", t.Id, k.Id);
        else uow.Notify(await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId), NotificationType.TaskReceived, $"{t.Number} - {k.Title}", t.Id, k.Id);
    }

    async Task FinishAsync(Transaction t)
    {
        await db.SaveChangesAsync();
        t.Status = WorkflowRules.DeriveStatus(await db.Tasks.Where(x => x.TransactionId == t.Id).ToListAsync());
        t.UpdatedAt = uow.Now;
        await db.SaveChangesAsync();
        await uow.PushChangedAsync(t);
    }

    async Task RequireMemberAsync(Guid userId, Guid departmentId)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId && u.IsActive && u.DepartmentId == departmentId)) throw AppException.Invalid("assignee", "The employee does not belong to the receiving department.");
    }

    // --- acting on a task ---
    IEnumerable<string> Allowed(WorkTask k)
    {
        bool sender = k.FromDepartmentId == Me.DepartmentKey && Me.Has(Permissions.TransactionsSend);
        bool manager = Me.Has(Permissions.TasksAssign);
        bool receiver = k.ToDepartmentId == Me.DepartmentKey && Me.Has(Permissions.TransactionsReceive)
                        && (manager || k.ToSectionId is null || Me.SectionId is null || k.ToSectionId == Me.SectionId);
        // Once somebody is named, the work is theirs; a manager can still step in or reassign.
        bool worker = receiver && (k.AssignedToId is null || k.AssignedToId == Me.Id || manager);
        bool May(WorkTaskStatus to) => WorkflowRules.CanMove(k.Status, to);
        if (receiver && k.Status == WorkTaskStatus.Sent) yield return TaskActions.Receive;
        if (worker && k.Status is WorkTaskStatus.Received or WorkTaskStatus.Returned && worker) yield return TaskActions.Start;
        if (worker && May(WorkTaskStatus.Submitted)) yield return TaskActions.Submit;
        if (worker && May(WorkTaskStatus.Rejected)) yield return TaskActions.Reject;
        if (k.ToDepartmentId == Me.DepartmentKey && manager && WorkflowRules.Pending.Contains(k.Status)) yield return TaskActions.Assign;
        if (sender && k.Status == WorkTaskStatus.Submitted) { yield return TaskActions.Accept; yield return TaskActions.Return; }
        if (sender && k.Status == WorkTaskStatus.Rejected) yield return TaskActions.Resend;
        if (sender && May(WorkTaskStatus.Cancelled)) yield return TaskActions.Cancel;
    }

    public async Task<TaskDto> ActAsync(Guid taskId, TaskActionRequest r)
    {
        var transactionId = await db.Tasks.VisibleTo(db, Me).Where(k => k.Id == taskId).Select(k => (Guid?)k.TransactionId).FirstOrDefaultAsync() ?? throw AppException.NotFound("Task");
        await uow.RunAsync(transactionId, async () =>
        {
            var t = await Access.LoadAsync(db, Me, transactionId);
            Access.DemandOpen(t);
            var k = await db.Tasks.FirstAsync(x => x.Id == taskId);
            if (!Allowed(k).Contains(r.Action)) throw AppException.Conflict("action_not_allowed", $"'{r.Action}' is not possible for you while the task is {k.Status}.");
            var subject = $"{t.Number} - {k.Title}";
            var note = Check.Optional(r.Note, "note", 4000);
            string Reason() => note ?? throw AppException.Invalid("reason_required", "Explain the reason.");
            async Task TellSenderAsync(NotificationType type)
            {
                var users = await uow.UsersOfDepartmentAsync(k.FromDepartmentId);
                if (!users.Contains(k.CreatedById)) users.Add(k.CreatedById);
                uow.Notify(users, type, subject, t.Id, k.Id);
            }
            switch (r.Action)
            {
                case TaskActions.Receive:
                    (k.Status, k.ReceivedAt, k.ReceivedById) = (WorkTaskStatus.Received, uow.Now, Me.Id); break;
                case TaskActions.Start:
                    k.Status = WorkTaskStatus.InProgress; k.StartedAt ??= uow.Now; break;
                case TaskActions.Submit:
                    (k.Status, k.SubmittedAt, k.ResultNote, k.Reason) = (WorkTaskStatus.Submitted, uow.Now, note, null);
                    await TellSenderAsync(NotificationType.TaskSubmitted); break;
                case TaskActions.Reject:
                    (k.Status, k.Reason) = (WorkTaskStatus.Rejected, Reason());
                    await TellSenderAsync(NotificationType.TaskRejected); break;
                case TaskActions.Accept:
                    (k.Status, k.CompletedAt) = (WorkTaskStatus.Accepted, uow.Now);
                    uow.Notify(await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId), NotificationType.TaskAccepted, subject, t.Id, k.Id); break;
                case TaskActions.Return:
                    (k.Status, k.Reason) = (WorkTaskStatus.Returned, Reason());
                    uow.Notify(k.AssignedToId is { } w ? [w] : await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId), NotificationType.TaskReturned, subject, t.Id, k.Id); break;
                case TaskActions.Resend:
                    (k.Status, k.SentAt, k.ReceivedAt, k.ReceivedById, k.StartedAt) = (WorkTaskStatus.Sent, uow.Now, null, null, null);
                    if (note is not null) k.Instructions = Check.Optional($"{k.Instructions}\n{note}", "instructions", 4000);
                    await NotifyReceiversAsync(t, k); break;
                case TaskActions.Cancel:
                    var wasSent = k.SentAt is not null;
                    (k.Status, k.Reason) = (WorkTaskStatus.Cancelled, Reason());
                    if (wasSent) uow.Notify(await uow.UsersOfDepartmentAsync(k.ToDepartmentId, k.ToSectionId), NotificationType.TaskCancelled, subject, t.Id, k.Id);
                    break;
                case TaskActions.Assign:
                    var who = r.UserId ?? throw AppException.Invalid("required", "'userId' is required.");
                    await RequireMemberAsync(who, k.ToDepartmentId);
                    k.AssignedToId = who;
                    db.TaskAssignments.Add(new TaskAssignment { TaskId = k.Id, UserId = who, AssignedById = Me.Id, AssignedAt = uow.Now });
                    uow.Notify([who], NotificationType.TaskAssigned, subject, t.Id, k.Id); break;
            }
            uow.Audit("task." + r.Action, t.Id, note is null ? k.Title : $"{k.Title}: {note}");
            if (WorkflowRules.IsFinished(k.Status)) await ReleaseAsync(t, await db.Tasks.Where(x => x.RunId == k.RunId && x.TransactionId == t.Id).ToListAsync());
            await FinishAsync(t);
        });
        return Map(await db.Tasks.AsNoTracking().Where(k => k.Id == taskId).Select(ToRow).FirstAsync());
    }

    // --- templates ---
    public async Task<IReadOnlyList<TemplateDto>> TemplatesAsync(bool all)
    {
        var dept = Me.DepartmentKey;
        var manage = all && Me.Has(Permissions.TemplatesManage);
        var everywhere = Me.Has(Permissions.AdminOrganization);
        return await db.WorkflowTemplates.AsNoTracking().Where(t => (t.IsActive || manage) && (t.DepartmentId == null || t.DepartmentId == dept || (manage && everywhere))).OrderBy(t => t.Name)
            .Select(t => new TemplateDto(t.Id, t.Name, t.Description, t.DepartmentId, t.IsActive, t.Steps.OrderBy(s => s.Order).Select(s =>
                new TemplateStepDto(s.Order, s.Title, s.Instructions, s.DepartmentId, s.Department.Name, s.SectionId, s.DueInDays, s.Priority)).ToList())).ToListAsync();
    }

    public Task<Guid> SaveTemplateAsync(Guid? id, SaveTemplate r) => uow.RunAsync(null, async () =>
    {
        Me.Demand(Permissions.TemplatesManage);
        var everywhere = Me.Has(Permissions.AdminOrganization);
        var t = id is null ? new WorkflowTemplate() : await db.WorkflowTemplates.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("Template");
        // A department manager owns that department's templates; shared ones belong to the administrator.
        if (!everywhere && (r.DepartmentId != Me.DepartmentId || r.DepartmentId is null || (id is not null && t.DepartmentId != Me.DepartmentId))) throw AppException.Forbidden("You can only manage your own department's templates.");
        if (r.Steps is not { Count: > 0 and <= 50 }) throw AppException.Invalid("required", "Add between 1 and 50 steps.");
        (t.Name, t.Description, t.DepartmentId, t.IsActive) = (Check.Text(r.Name, "name", 200), Check.Optional(r.Description, "description", 2000), r.DepartmentId, r.IsActive);
        if (id is null) db.WorkflowTemplates.Add(t);
        db.WorkflowSteps.RemoveRange(t.Steps);
        t.Steps = [];
        foreach (var s in r.Steps)
        {
            if (!await db.Departments.AnyAsync(d => d.Id == s.DepartmentId)) throw AppException.NotFound("Department");
            if (s.SectionId is not null && !await db.Sections.AnyAsync(x => x.Id == s.SectionId && x.DepartmentId == s.DepartmentId)) throw AppException.Invalid("section_mismatch", "The section does not belong to the department.");
            db.WorkflowSteps.Add(new WorkflowStep { TemplateId = t.Id, Order = s.Order, Title = Check.Text(s.Title, "title", 300), Instructions = Check.Optional(s.Instructions, "instructions", 4000), DepartmentId = s.DepartmentId, SectionId = s.SectionId, DueInDays = s.DueInDays, Priority = s.Priority });
        }
        uow.Audit("template.save", details: t.Name);
        return t.Id;
    });
}
