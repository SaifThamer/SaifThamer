using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

/// <summary>
/// Runs one business operation in one database transaction. Audit rows and notifications are saved with the change they
/// describe; live pushes leave only after the commit, so nobody is told about something that was rolled back.
/// </summary>
public sealed class UnitOfWork(IAppDb db, IRealtime realtime, IActorAccessor actor, TimeProvider clock)
{
    readonly List<(IReadOnlyCollection<Guid> Users, string Event, object Payload)> _pushes = [];
    public DateTime Now { get; } = Truncate(clock.GetUtcNow().UtcDateTime);

    // PostgreSQL keeps microseconds; .NET keeps 100 ns. Truncating makes stored and returned values identical.
    static DateTime Truncate(DateTime t) => new(t.Ticks - t.Ticks % 10, DateTimeKind.Utc);

    public async Task<T> RunAsync<T>(Guid? lockTransaction, Func<Task<T>> body)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        if (lockTransaction is { } id) await db.LockTransactionAsync(id);
        var result = await body();
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        foreach (var (users, name, payload) in _pushes) await realtime.SendAsync(users, name, payload);
        _pushes.Clear();
        return result;
    }

    public Task RunAsync(Guid? lockTransaction, Func<Task> body) => RunAsync(lockTransaction, async () => { await body(); return true; });

    public void Audit(string action, Guid? transactionId = null, string? details = null, bool success = true)
    {
        var a = actor.Current;
        db.AuditLogs.Add(new AuditLog
        {
            At = Now, UserId = a.Id == Guid.Empty ? null : a.Id, UserName = a.UserName, DepartmentId = a.DepartmentId, Action = action,
            TransactionId = transactionId, Machine = a.Machine, IpAddress = a.IpAddress, Success = success, Details = details
        });
    }

    public void Push(IReadOnlyCollection<Guid> users, string eventName, object payload)
    {
        if (users.Count > 0) _pushes.Add((users, eventName, payload));
    }

    /// <summary>Notifies everyone in <paramref name="users"/> except the person who caused the event.</summary>
    public void Notify(IEnumerable<Guid> users, NotificationType type, string subject, Guid? transactionId = null, Guid? taskId = null, Guid? conversationId = null, string? dedup = null)
    {
        foreach (var user in users.Distinct().Where(u => u != actor.Current.Id))
        {
            var n = new Notification
            {
                UserId = user, Type = type, Subject = subject.Length > 300 ? subject[..300] : subject, TransactionId = transactionId, TaskId = taskId,
                ConversationId = conversationId, CreatedAt = Now, DedupKey = dedup is null ? null : $"{dedup}:{user}"
            };
            db.Notifications.Add(n);
            Push([user], HubEvents.Notification, new NotificationDto(n.Id, type, n.Subject, transactionId, taskId, conversationId, Now, false));
        }
    }

    public async Task<List<Guid>> UsersOfDepartmentAsync(Guid departmentId, Guid? sectionId = null) =>
        await db.Users.Where(u => u.IsActive && u.DepartmentId == departmentId && (sectionId == null || u.SectionId == null || u.SectionId == sectionId))
            .Select(u => u.Id).ToListAsync();

    /// <summary>Everyone who can currently open the transaction as a member of an involved department or by name.</summary>
    public async Task<List<Guid>> AudienceAsync(Transaction t)
    {
        if (t.Status == TransactionStatus.Draft)
            return await db.Users.Where(u => u.IsActive && (u.Id == t.CreatedById || u.DepartmentId == t.DepartmentId)).Select(u => u.Id).ToListAsync();
        return await db.Users.Where(u => u.IsActive && (u.Id == t.CreatedById || u.DepartmentId == t.DepartmentId ||
                db.TransactionParticipants.Any(p => p.TransactionId == t.Id && (p.UserId == u.Id || (p.DepartmentId != null && p.DepartmentId == u.DepartmentId)))))
            .Select(u => u.Id).ToListAsync();
    }

    public async Task PushChangedAsync(Transaction t) => Push(await AudienceAsync(t), HubEvents.Changed, t.Id);
}

public static class Check
{
    public static string Text(string? value, string field, int max, bool required = true)
    {
        value = value?.Trim() ?? "";
        if (required && value.Length == 0) throw AppException.Invalid("required", $"'{field}' is required.");
        if (value.Length > max) throw AppException.Invalid("too_long", $"'{field}' may have at most {max} characters.");
        return value;
    }
    public static string? Optional(string? value, string field, int max) => Text(value, field, max, false) is { Length: > 0 } s ? s : null;
    public static DateTime? Utc(DateTime? value) => value is { } v ? (v.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : v.ToUniversalTime()) : null;
    public static void Id(Guid id) { if (id == Guid.Empty) throw AppException.Invalid("required", "'id' is required."); }
}
