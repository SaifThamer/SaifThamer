using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace InternalWorkflow.Application;

/// <summary>An expected failure. <see cref="Code"/> is stable and translated by the client; the message is for logs and API users.</summary>
public sealed class AppException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public static AppException NotFound(string what = "Item") => new(404, "not_found", $"{what} was not found.");
    public static AppException Forbidden(string message = "You do not have permission to do this.") => new(403, "forbidden", message);
    public static AppException Invalid(string code, string message) => new(400, code, message);
    public static AppException Conflict(string code, string message) => new(409, code, message);
}

/// <summary>The authenticated caller, rebuilt from the database on every request.</summary>
public sealed class Actor
{
    public Guid Id { get; init; }
    public string UserName { get; init; } = "";
    public string FullName { get; init; } = "";
    public Guid? DepartmentId { get; init; }
    public Guid? SectionId { get; init; }
    public Guid SessionId { get; init; }
    public string Machine { get; init; } = "";
    public string? IpAddress { get; init; }
    public bool MustChangePassword { get; init; }
    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>();

    public bool Has(string permission) => Permissions.Contains(permission);
    public void Demand(string permission) { if (!Has(permission)) throw AppException.Forbidden($"Permission '{permission}' is required."); }
    /// <summary>Never matches a real department, so a user without one gains nothing from null comparisons in SQL.</summary>
    public Guid DepartmentKey => DepartmentId ?? Guid.Empty;
}

public interface IActorAccessor { Actor Current { get; } }

public interface IAppDb
{
    DatabaseFacade Database { get; }
    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }
    DbSet<Department> Departments { get; }
    DbSet<Section> Sections { get; }
    DbSet<Room> Rooms { get; }
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<UserPhoto> UserPhotos { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<PermissionOverride> PermissionOverrides { get; }
    DbSet<Session> Sessions { get; }
    DbSet<Transaction> Transactions { get; }
    DbSet<TransactionParticipant> TransactionParticipants { get; }
    DbSet<TransactionNote> TransactionNotes { get; }
    DbSet<WorkflowTemplate> WorkflowTemplates { get; }
    DbSet<WorkflowStep> WorkflowSteps { get; }
    DbSet<WorkTask> Tasks { get; }
    DbSet<TaskAssignment> TaskAssignments { get; }
    DbSet<TransactionFolder> TransactionFolders { get; }
    DbSet<TransactionFile> TransactionFiles { get; }
    DbSet<FileGrant> FileGrants { get; }
    DbSet<FileVersion> FileVersions { get; }
    DbSet<FileLock> FileLocks { get; }
    DbSet<Conversation> Conversations { get; }
    DbSet<ConversationMember> ConversationMembers { get; }
    DbSet<Message> Messages { get; }
    DbSet<Attachment> Attachments { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<SystemSetting> SystemSettings { get; }
    DbSet<BackupLog> BackupLogs { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
    /// <summary>Takes a row lock until the surrounding database transaction ends, serialising changes to one business transaction.</summary>
    Task LockTransactionAsync(Guid transactionId);
    Task<int> NextNumberAsync(int year);
}

public sealed record StoredBlob(string TempPath, long Size, string Sha256);

public interface IFileStorage
{
    Task<StoredBlob> ReceiveAsync(Stream content, long maxBytes, CancellationToken ct);
    /// <summary>Moves a received blob to its permanent, never-overwritten location.</summary>
    void Commit(StoredBlob blob, string relativePath);
    void Discard(StoredBlob blob);
    void DeleteCommitted(string relativePath);
    Stream OpenRead(string relativePath);
}

public enum ScanResult { Clean, Infected, Unavailable }
public interface IMalwareScanner { bool IsAvailable { get; } Task<ScanResult> ScanAsync(string path, CancellationToken ct); }

public interface IRealtime
{
    Task SendAsync(IReadOnlyCollection<Guid> userIds, string eventName, object payload);
    Task EndSessionsAsync(IReadOnlyCollection<Guid> sessionIds);
    IReadOnlySet<Guid> OnlineUsers { get; }
    int ConnectedDevices { get; }
}
