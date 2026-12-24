using InternalWorkflow.Shared;

namespace InternalWorkflow.Domain;

public class Department
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? NameEn { get; set; }
    public Guid? ManagerId { get; set; }
    public User? Manager { get; set; }
    public bool IsActive { get; set; } = true;
    public List<Section> Sections { get; set; } = [];
    public List<Room> Rooms { get; set; } = [];
}

public class Section
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public string Name { get; set; } = "";
    public string? NameEn { get; set; }
    public Guid? ManagerId { get; set; }
    public User? Manager { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Room
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public Guid? SectionId { get; set; }
    public Section? Section { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class User
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string UserName { get; set; } = "";
    public string NormalizedUserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? JobTitle { get; set; }
    public string? Phone { get; set; }
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public Guid? SectionId { get; set; }
    public Section? Section { get; set; }
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public int FailedLogins { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<UserRole> Roles { get; set; } = [];
}

/// <summary>A small JPEG. Kept apart from the user, so that reading a user does not read the picture.</summary>
public class UserPhoto
{
    public Guid UserId { get; set; }
    public byte[] Data { get; set; } = [];
}

public class Role
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Name { get; set; } = "";
    public string NameAr { get; set; } = "";
    /// <summary>The administrator role: always holds every permission and can be neither edited nor deleted.</summary>
    public bool IsSystem { get; set; }
    public List<RolePermission> Permissions { get; set; } = [];
}

public class Permission { public string Code { get; set; } = ""; }
public class RolePermission { public Guid RoleId { get; set; } public string PermissionCode { get; set; } = ""; public Permission Permission { get; set; } = null!; }
public class UserRole { public Guid UserId { get; set; } public Guid RoleId { get; set; } public Role Role { get; set; } = null!; }

/// <summary>Grants or denies one permission to a whole department or to one user. User beats department, department beats role.</summary>
public class PermissionOverride
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? DepartmentId { get; set; }
    public Guid? UserId { get; set; }
    public string PermissionCode { get; set; } = "";
    public bool Allowed { get; set; }
}

public class Session
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string TokenHash { get; set; } = "";
    public string Machine { get; set; } = "";
    public string? IpAddress { get; set; }
    public string? ClientVersion { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastActivityAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public class Transaction
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string? BookNumber { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public Guid DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public Guid CreatedById { get; set; }
    public User CreatedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Priority Priority { get; set; } = Priority.Normal;
    public DateTime? DueAt { get; set; }
    public TransactionStatus Status { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? ClosingNote { get; set; }
    public bool IsDeleted { get; set; }
    public string? DeleteReason { get; set; }
    public string SearchText { get; set; } = "";
    public uint Version { get; set; }
    public List<TransactionParticipant> Participants { get; set; } = [];
    public List<WorkTask> Tasks { get; set; } = [];
    public List<TransactionNote> Notes { get; set; } = [];
    public List<TransactionFile> Files { get; set; } = [];

    public void RefreshSearchText() => SearchText = ArabicText.NormalizeAll(Number, BookNumber, Title, Description);
    public bool IsFinal => Status is TransactionStatus.Closed or TransactionStatus.Cancelled;
}

/// <summary>A department or a single user that may open the transaction's workspace.</summary>
public class TransactionParticipant
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TransactionId { get; set; }
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public bool CanEdit { get; set; }
    public DateTime AddedAt { get; set; }
}

public class TransactionNote
{
    public Guid Id { get; set; }
    public Guid TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public Guid? TaskId { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string Text { get; set; } = "";
    public string SearchText { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class NumberSequence { public int Year { get; set; } public int LastValue { get; set; } }

public class WorkflowTemplate
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>Null means the template is available to every department.</summary>
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public bool IsActive { get; set; } = true;
    public List<WorkflowStep> Steps { get; set; } = [];
}

/// <summary>Steps sharing an Order run in parallel; the next Order starts once all of them are finished.</summary>
public class WorkflowStep
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TemplateId { get; set; }
    public int Order { get; set; }
    public string Title { get; set; } = "";
    public string? Instructions { get; set; }
    public Guid DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public Guid? SectionId { get; set; }
    public Section? Section { get; set; }
    public int? DueInDays { get; set; }
    public Priority Priority { get; set; } = Priority.Normal;
}

public class WorkTask
{
    public Guid Id { get; set; }
    public Guid TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    /// <summary>Tasks sent together form a run; sequencing is evaluated inside the run.</summary>
    public Guid RunId { get; set; }
    public int StepOrder { get; set; }
    public string Title { get; set; } = "";
    public string? Instructions { get; set; }
    public Guid FromDepartmentId { get; set; }
    public Department FromDepartment { get; set; } = null!;
    public Guid ToDepartmentId { get; set; }
    public Department ToDepartment { get; set; } = null!;
    public Guid? ToSectionId { get; set; }
    public Section? ToSection { get; set; }
    public Guid CreatedById { get; set; }
    public User CreatedBy { get; set; } = null!;
    public Guid? AssignedToId { get; set; }
    public User? AssignedTo { get; set; }
    public Guid? ReceivedById { get; set; }
    public User? ReceivedBy { get; set; }
    public Priority Priority { get; set; }
    public WorkTaskStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DueAt { get; set; }
    /// <summary>For template steps: the due date is computed when the step is released.</summary>
    public int? DueInDays { get; set; }
    public string? ResultNote { get; set; }
    public string? Reason { get; set; }
    public uint Version { get; set; }
    public List<TaskAssignment> Assignments { get; set; } = [];
}

public class TaskAssignment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TaskId { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public Guid AssignedById { get; set; }
    public DateTime AssignedAt { get; set; }
}

public class TransactionFolder
{
    public Guid Id { get; set; }
    public Guid TransactionId { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "";
}

public class TransactionFile
{
    public Guid Id { get; set; }
    public Guid TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public Guid? FolderId { get; set; }
    public TransactionFolder? Folder { get; set; }
    public Guid? TaskId { get; set; }
    public string Name { get; set; } = "";
    public string Extension { get; set; } = "";
    public int CurrentVersion { get; set; }
    public Guid CreatedById { get; set; }
    public User CreatedBy { get; set; } = null!;
    public Guid DepartmentId { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid UpdatedById { get; set; }
    public User UpdatedBy { get; set; } = null!;
    public DateTime UpdatedAt { get; set; }
    /// <summary>When set, only the uploading department and explicit grants can see the file.</summary>
    public bool IsRestricted { get; set; }
    public bool IsDeleted { get; set; }
    public uint Version { get; set; }
    public List<FileVersion> Versions { get; set; } = [];
    public List<FileGrant> Grants { get; set; } = [];
    public FileLock? Lock { get; set; }
}

public class FileGrant
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid FileId { get; set; }
    public Guid? DepartmentId { get; set; }
    public Guid? UserId { get; set; }
    public bool CanEdit { get; set; }
}

public class FileVersion
{
    public Guid Id { get; set; }
    public Guid FileId { get; set; }
    public int Number { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>Relative to the storage root. Never sent to clients. Content at a path is immutable.</summary>
    public string StoragePath { get; set; } = "";
    public Guid UploadedById { get; set; }
    public User UploadedBy { get; set; } = null!;
    public DateTime UploadedAt { get; set; }
    public string? Comment { get; set; }
    public int? RestoredFrom { get; set; }
}

public class FileLock
{
    public Guid FileId { get; set; }
    public Guid Token { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public string Machine { get; set; } = "";
    public DateTime AcquiredAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public class Conversation
{
    public Guid Id { get; set; }
    public ConversationType Type { get; set; }
    public string? Title { get; set; }
    /// <summary>Canonical key that prevents a second direct, department or transaction conversation for the same parties.</summary>
    public string? UniqueKey { get; set; }
    public Guid? TransactionId { get; set; }
    public Transaction? Transaction { get; set; }
    public Guid? DepartmentAId { get; set; }
    public Department? DepartmentA { get; set; }
    public Guid? DepartmentBId { get; set; }
    public Department? DepartmentB { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastMessageAt { get; set; }
    public List<ConversationMember> Members { get; set; } = [];
    public List<Message> Messages { get; set; } = [];
}

/// <summary>For direct and group chats this is membership; for department and transaction chats it only stores the read position.</summary>
public class ConversationMember
{
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTime LastReadAt { get; set; }
}

public class Message
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Conversation Conversation { get; set; } = null!;
    public Guid SenderId { get; set; }
    public User Sender { get; set; } = null!;
    public string Text { get; set; } = "";
    public string SearchText { get; set; } = "";
    public DateTime SentAt { get; set; }
    public List<Attachment> Attachments { get; set; } = [];
}

public class Attachment
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Guid? MessageId { get; set; }
    public Guid UploadedById { get; set; }
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string StoragePath { get; set; } = "";
    public DateTime UploadedAt { get; set; }
}

public class Notification
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public NotificationType Type { get; set; }
    /// <summary>Data only (number, title, name). The client renders the sentence in the user's language.</summary>
    public string Subject { get; set; } = "";
    public Guid? TransactionId { get; set; }
    public Guid? TaskId { get; set; }
    public Guid? ConversationId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public string? DedupKey { get; set; }
}

/// <summary>Append-only: a database trigger rejects UPDATE, DELETE and TRUNCATE.</summary>
public class AuditLog
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public Guid? DepartmentId { get; set; }
    public string Action { get; set; } = "";
    public Guid? TransactionId { get; set; }
    public string Machine { get; set; } = "";
    public string? IpAddress { get; set; }
    public bool Success { get; set; } = true;
    public string? Details { get; set; }
}

public class SystemSetting { public string Key { get; set; } = ""; public string Value { get; set; } = ""; }

public class BackupLog
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public bool Success { get; set; }
    public string? Path { get; set; }
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public string? Error { get; set; }
    public string TriggeredBy { get; set; } = "";
}
