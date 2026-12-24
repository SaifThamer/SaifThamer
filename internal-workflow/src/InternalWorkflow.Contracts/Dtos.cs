using InternalWorkflow.Shared;

namespace InternalWorkflow.Contracts;

// Create requests carry an Id chosen by the client. Re-sending the same request after a lost reply returns the
// record that was already created, so a retry can never produce a duplicate.

public record ApiError(string Code, string Message);
public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
public record Ref(Guid Id, string Name);

// --- server and session -------------------------------------------------------------------------------------------
public record ServerInfo(string ServerId, string Name, string Version, string? LatestClientVersion, DateTime ServerTime);
public record LoginRequest(string UserName, string Password, string Machine, string ClientVersion);
public record LoginResponse(string Token, CurrentUserDto User);
public record CurrentUserDto(Guid Id, string UserName, string FullName, string? JobTitle, Guid? DepartmentId, string? DepartmentName,
    Guid? SectionId, string? SectionName, bool MustChangePassword, string[] Permissions, int IdleMinutes);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

// --- organisation and users ---------------------------------------------------------------------------------------
public record SectionDto(Guid Id, Guid DepartmentId, string Name, string? NameEn, Guid? ManagerId, string? ManagerName, bool IsActive);
public record RoomDto(Guid Id, Guid DepartmentId, Guid? SectionId, string Name, bool IsActive);
public record DepartmentDto(Guid Id, string Code, string Name, string? NameEn, Guid? ManagerId, string? ManagerName, bool IsActive,
    IReadOnlyList<SectionDto> Sections, IReadOnlyList<RoomDto> Rooms);
public record SaveDepartment(string Code, string Name, string? NameEn, Guid? ManagerId, bool IsActive = true);
public record SaveSection(Guid DepartmentId, string Name, string? NameEn, Guid? ManagerId, bool IsActive = true);
public record SaveRoom(Guid DepartmentId, Guid? SectionId, string Name, bool IsActive = true);

public record ContactDto(Guid Id, string FullName, string? JobTitle, string? Phone, Guid? DepartmentId, string? DepartmentName, Guid? SectionId, string? SectionName, bool IsOnline, byte[]? Photo = null);
/// <param name="Data">A JPEG of at most <see cref="MaxBytes"/>, or null to remove the picture.</param>
public record SavePhoto(byte[]? Data) { public const int MaxBytes = 64 * 1024; }
public record UserDto(Guid Id, string UserName, string FullName, string? JobTitle, string? Phone, Guid? DepartmentId, string? DepartmentName,
    Guid? SectionId, string? SectionName, bool IsActive, bool IsLocked, DateTime? LastLoginAt, IReadOnlyList<Ref> Roles);
public record SaveUser(string UserName, string FullName, string? JobTitle, string? Phone, Guid? DepartmentId, Guid? SectionId, bool IsActive,
    Guid[] RoleIds, string? Password = null);
public record ResetPasswordRequest(string NewPassword);
public record RoleDto(Guid Id, string Name, string NameAr, bool IsSystem, string[] Permissions);
public record SaveRole(string Name, string NameAr, string[] Permissions);
public record OverrideDto(string Permission, bool Allowed);

// --- transactions -------------------------------------------------------------------------------------------------
public record TransactionListItem(Guid Id, string Number, string? BookNumber, string Title, string DepartmentName, string CreatedByName,
    DateTime CreatedAt, DateTime UpdatedAt, Priority Priority, DateTime? DueAt, TransactionStatus Status, int OpenTasks, int FileCount, bool IsOverdue);
public record CreateTransaction(Guid Id, string Title, string? BookNumber, string? Description, Priority Priority, DateTime? DueAt, bool AsDraft);
public record UpdateTransaction(string Title, string? BookNumber, string? Description, Priority Priority, DateTime? DueAt, uint Version);
public record ParticipantDto(Guid Id, Guid? DepartmentId, Guid? UserId, string Name, bool CanEdit);
public record AddParticipant(Guid? DepartmentId, Guid? UserId, bool CanEdit);
public record NoteDto(Guid Id, Guid? TaskId, string UserName, string Text, DateTime CreatedAt);
public record AddNote(Guid Id, string Text, Guid? TaskId);
public record ReasonRequest(string? Reason);
/// <summary>What the current user may do with this transaction, computed by the server so the client can hide dead buttons.</summary>
public record TransactionAbilities(bool Edit, bool Send, bool Close, bool Cancel, bool Reopen, bool Delete, bool AddFiles, bool AddNotes, bool ManageParticipants);
public record TransactionDetails(Guid Id, string Number, string? BookNumber, string Title, string? Description, Guid DepartmentId, string DepartmentName,
    string CreatedByName, DateTime CreatedAt, DateTime UpdatedAt, Priority Priority, DateTime? DueAt, TransactionStatus Status, DateTime? ClosedAt,
    string? ClosingNote, uint Version, IReadOnlyList<ParticipantDto> Participants, IReadOnlyList<TaskDto> Tasks, IReadOnlyList<NoteDto> Notes,
    TransactionAbilities Can);
public record TimelineEntry(DateTime At, string UserName, string Action, string? Details);

public enum TransactionBox { All, Mine, Inbox, Outbox }
public record TransactionQuery
{
    public TransactionBox Box { get; init; }
    public string? Text { get; init; }
    public TransactionStatus? Status { get; init; }
    public Priority? Priority { get; init; }
    public Guid? DepartmentId { get; init; }
    public Guid? SectionId { get; init; }
    public Guid? UserId { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public string? FileExtension { get; init; }
    public bool OverdueOnly { get; init; }
    public string? Sort { get; init; }
    public bool Ascending { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}

// --- tasks and workflow -------------------------------------------------------------------------------------------
public record TaskDto(Guid Id, Guid TransactionId, string TransactionNumber, string TransactionTitle, Guid RunId, int StepOrder, string Title, string? Instructions,
    Guid FromDepartmentId, string FromDepartmentName, Guid ToDepartmentId, string ToDepartmentName, Guid? ToSectionId, string? ToSectionName,
    string CreatedByName, Guid? AssignedToId, string? AssignedToName, string? ReceivedByName, Priority Priority, WorkTaskStatus Status,
    DateTime CreatedAt, DateTime? SentAt, DateTime? ReceivedAt, DateTime? StartedAt, DateTime? SubmittedAt, DateTime? CompletedAt, DateTime? DueAt,
    string? ResultNote, string? Reason, bool IsOverdue, string[] Actions);
public record NewTask(Guid Id, string Title, string? Instructions, Guid ToDepartmentId, Guid? ToSectionId, Guid? AssignedToId, Priority Priority, DateTime? DueAt, int Step = 1);
public record SendTasks(IReadOnlyList<NewTask> Tasks);
public record ApplyTemplate(Guid RunId, Guid TemplateId);
public record TaskActionRequest(string Action, string? Note = null, Guid? UserId = null);
public static class TaskActions
{
    public const string Receive = "receive", Start = "start", Submit = "submit", Accept = "accept", Return = "return",
        Reject = "reject", Resend = "resend", Cancel = "cancel", Assign = "assign";
}
public enum TaskScope { Mine, Department, Sent }
public record TemplateStepDto(int Order, string Title, string? Instructions, Guid DepartmentId, string? DepartmentName, Guid? SectionId, int? DueInDays, Priority Priority);
public record TemplateDto(Guid Id, string Name, string? Description, Guid? DepartmentId, bool IsActive, IReadOnlyList<TemplateStepDto> Steps);
public record SaveTemplate(string Name, string? Description, Guid? DepartmentId, bool IsActive, IReadOnlyList<TemplateStepDto> Steps);

// --- workspace ----------------------------------------------------------------------------------------------------
public record FolderDto(Guid Id, Guid? ParentId, string Name);
public record SaveFolder(Guid Id, Guid? ParentId, string Name);
public record LockDto(Guid UserId, string UserName, string Machine, DateTime AcquiredAt, DateTime ExpiresAt);
public record FileDto(Guid Id, Guid TransactionId, Guid? FolderId, Guid? TaskId, string Name, string Extension, long Size, int CurrentVersion,
    string CreatedByName, DateTime CreatedAt, string UpdatedByName, DateTime UpdatedAt, bool IsRestricted, LockDto? Lock, bool CanEdit, bool CanDelete);
public record WorkspaceDto(IReadOnlyList<FolderDto> Folders, IReadOnlyList<FileDto> Files);
public record FileVersionDto(int Number, long Size, string Sha256, string UploadedByName, DateTime UploadedAt, string? Comment, int? RestoredFrom);
public record MoveFile(string Name, Guid? FolderId);
public record LockGrant(Guid Token, DateTime ExpiresAt, int CurrentVersion);
public record RestoreVersion(int Number);
public record FileGrantDto(Guid? DepartmentId, Guid? UserId, bool CanEdit);
public record FileAccessDto(bool IsRestricted, IReadOnlyList<FileGrantDto> Grants);

// --- chat and notifications ---------------------------------------------------------------------------------------
public record ConversationDto(Guid Id, ConversationType Type, string Title, Guid? TransactionId, DateTime LastMessageAt, string? LastMessage, int Unread, IReadOnlyList<Ref> Members);
public record StartConversation(Guid Id, ConversationType Type, string? Title, Guid[]? UserIds, Guid? DepartmentId, Guid? TransactionId);
public record AttachmentDto(Guid Id, string Name, long Size);
public record MessageDto(Guid Id, Guid ConversationId, Guid SenderId, string SenderName, string Text, DateTime SentAt, IReadOnlyList<AttachmentDto> Attachments, bool IsRead);
public record SendMessage(Guid Id, string Text, Guid[]? AttachmentIds);
public record NotificationDto(Guid Id, NotificationType Type, string Subject, Guid? TransactionId, Guid? TaskId, Guid? ConversationId, DateTime CreatedAt, bool IsRead);
public record NotificationList(int Unread, IReadOnlyList<NotificationDto> Items);

/// <summary>Names of the messages pushed over SignalR. "Changed" carries the id of a transaction whose data should be reloaded.</summary>
public static class HubEvents { public const string Notification = "notification", Message = "message", Changed = "changed", ConversationRead = "conversationRead", SessionEnded = "sessionEnded"; }

// --- dashboard, reports, audit ------------------------------------------------------------------------------------
public record ChartPoint(string Label, int Value);
public record DashboardDto(string Kind, int Total, int New, int Incoming, int Outgoing, int InProgress, int CompletedTasks, int OverdueTasks, int MyTasks,
    int UnreadNotifications, IReadOnlyList<ChartPoint> ByStatus, IReadOnlyList<ChartPoint> ByDepartment, IReadOnlyList<ChartPoint> ByDay,
    IReadOnlyList<TimelineEntry> Recent);
public enum ReportKind { ByDepartment, ByPeriod, CompletedTasks, OverdueTasks, DepartmentPerformance, AverageDuration, OpenTransactions, Activity, Movement }
public record ReportTable(string Title, string Subtitle, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, bool RightToLeft);
public record AuditDto(long Id, DateTime At, string UserName, string Action, Guid? TransactionId, string? TransactionNumber, string Machine, string? IpAddress, bool Success, string? Details);

// --- administration -----------------------------------------------------------------------------------------------
public record ServerStatusDto(string Version, DateTime StartedAt, bool DatabaseOk, long DatabaseBytes, bool StorageOk, long StorageBytes, long DiskFreeBytes, long DiskTotalBytes,
    int ConnectedDevices, int ActiveUsers, string StoragePath, int HttpsPort, int DiscoveryPort, string Fingerprint, bool ScannerAvailable, DateTime? LastBackupAt, bool? LastBackupOk);
public record SettingDto(string Key, string Value, string Default);
public record BackupLogDto(Guid Id, DateTime StartedAt, DateTime? FinishedAt, bool Success, string? Path, long SizeBytes, int FileCount, string? Error, string TriggeredBy);
public record SessionDto(Guid Id, string UserName, string Machine, string? IpAddress, string? ClientVersion, DateTime CreatedAt, DateTime LastActivityAt);
public record ErrorLogEntry(DateTime At, string Level, string Message);
public record UpdateManifest(string Version, string FileName, long Size, string Sha256, string Signature);
