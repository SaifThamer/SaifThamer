namespace Dms.Core;

// ───────────── الهيكل الإداري والهوية ─────────────

/// <summary>قسم أو شعبة. الشعبة ترتبط بقسم عبر ParentId.</summary>
public class Unit
{
    public int Id { get; set; }
    public UnitKind Kind { get; set; }
    public int? ParentId { get; set; }
    public Unit? Parent { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string? Description { get; set; }
    public string? Manager { get; set; }
    /// <summary>أعلى درجة سرية يُسمح للجهة بالاطلاع عليها.</summary>
    public Confidentiality Clearance { get; set; } = Confidentiality.Internal;
    public bool IsHost { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class Account
{
    public int Id { get; set; }
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public string Username { get; set; } = "";
    public string UsernameKey { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public DateTime PasswordChangedAt { get; set; }
    public bool MustChangePassword { get; set; }
    public bool IsActive { get; set; } = true;
    public int MaxSessions { get; set; } = 10;
    public DateTime? LockedUntil { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<Role> Roles { get; set; } = [];
}

public class Role
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsSystem { get; set; }
    public List<Permission> Permissions { get; set; } = [];
}

public class Permission
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
}

public class Device
{
    public int Id { get; set; }
    public string TokenHash { get; set; } = "";
    public string Name { get; set; } = "";
    public string? HostName { get; set; }
    public string LastIp { get; set; } = "";
    public string? UserAgent { get; set; }
    public string? AppVersion { get; set; }
    public DeviceStatus Status { get; set; }
    /// <summary>إذا حُدد، لا يُقبل من الجهاز سوى حسابات هذه الجهة.</summary>
    public int? UnitId { get; set; }
    public Unit? Unit { get; set; }
    public DateTime FirstSeenAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? StatusChangedAt { get; set; }
}

public class Session
{
    public Guid Id { get; set; }
    public string TokenHash { get; set; } = "";
    public string CsrfToken { get; set; } = "";
    public int AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public int DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public string Ip { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? EndReason { get; set; }
}

public class LoginAttempt
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string Ip { get; set; } = "";
    public int? DeviceId { get; set; }
    public Device? Device { get; set; }
    public bool Success { get; set; }
    public string Reason { get; set; } = "";
    public DateTime At { get; set; }
}

// ───────────── المعاملات والكتب والإحالات ─────────────

public class Transaction
{
    public long Id { get; set; }
    public string Number { get; set; } = "";
    public BookDirection Origin { get; set; }
    public int OwnerUnitId { get; set; }
    public Unit OwnerUnit { get; set; } = null!;
    public string Subject { get; set; } = "";
    public string? Category { get; set; }
    public string? Keywords { get; set; }
    public string? Notes { get; set; }
    public Priority Priority { get; set; }
    public Confidentiality Confidentiality { get; set; }
    public TxStatus Status { get; set; }
    public DateTime? Deadline { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public DateTime? DueSoonNotifiedAt { get; set; }
    public DateTime? OverdueNotifiedAt { get; set; }
    public string SearchText { get; set; } = "";
    public Guid? ClientKey { get; set; }
    public bool IsDemo { get; set; }
    public uint Version { get; set; }
    public List<Book> Books { get; set; } = [];
    public List<Referral> Referrals { get; set; } = [];
    public List<ReferralRecipient> Recipients { get; set; } = [];
    public List<Attachment> Attachments { get; set; } = [];
    public List<Coordinate> Coordinates { get; set; } = [];
}

/// <summary>الكتاب الرسمي (وارد أو صادر). كل كتاب ينتمي إلى معاملة واحدة.</summary>
public class Book
{
    public long Id { get; set; }
    public long TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public BookDirection Direction { get; set; }
    public string Number { get; set; } = "";
    public DateOnly BookDate { get; set; }
    public DateOnly? ReceivedDate { get; set; }
    /// <summary>الجهة المرسلة للوارد، أو الجهة الموجه إليها للصادر.</summary>
    public string Party { get; set; } = "";
    public string Subject { get; set; } = "";
    public string? Notes { get; set; }
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public Guid? ClientKey { get; set; }
}

public class Referral
{
    public long Id { get; set; }
    public long TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public int FromUnitId { get; set; }
    public Unit FromUnit { get; set; } = null!;
    /// <summary>إحالة فرعية: المستلم الذي تفرعت منه.</summary>
    public long? ParentRecipientId { get; set; }
    public ReferralRecipient? ParentRecipient { get; set; }
    public ReferralMode Mode { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? ClientKey { get; set; }
    public List<ReferralRecipient> Recipients { get; set; } = [];
}

public class ReferralRecipient
{
    public long Id { get; set; }
    public long ReferralId { get; set; }
    public Referral Referral { get; set; } = null!;
    public long TransactionId { get; set; }
    public Transaction Transaction { get; set; } = null!;
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public int Step { get; set; }
    public string Requirement { get; set; } = "";
    public Priority Priority { get; set; }
    public DateTime? Deadline { get; set; }
    public bool Mandatory { get; set; } = true;
    public RecipientStatus Status { get; set; }
    /// <summary>رقم المحاولة؛ يزداد عند إعادة الإحالة إلى الجهة نفسها.</summary>
    public int Attempt { get; set; } = 1;
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? OpenedAt { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DateTime? DueSoonNotifiedAt { get; set; }
    public DateTime? OverdueNotifiedAt { get; set; }
    public List<ReferralResponse> Responses { get; set; } = [];
}

public class ReferralResponse
{
    public long Id { get; set; }
    public long RecipientId { get; set; }
    public ReferralRecipient Recipient { get; set; } = null!;
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public ResponseKind Kind { get; set; }
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class Attachment
{
    public Guid Id { get; set; }
    public long? TransactionId { get; set; }
    public long? BookId { get; set; }
    public long? ReferralId { get; set; }
    public long? ResponseId { get; set; }
    public long? MessageId { get; set; }
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public string FileName { get; set; } = "";
    public string Extension { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string StorageKey { get; set; } = "";
    public Guid? PreviousVersionId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Coordinate
{
    public long Id { get; set; }
    public long? TransactionId { get; set; }
    public long? ReferralId { get; set; }
    public long? MessageId { get; set; }
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public string Label { get; set; } = "";
    /// <summary>رمز النظام كما أدخله المستخدم، مثل EPSG:32638. لا يُفترض WGS84 أبداً.</summary>
    public string Crs { get; set; } = "";
    /// <summary>خط الطول أو الإحداثي الشرقي كما أُدخل.</summary>
    public double X { get; set; }
    /// <summary>خط العرض أو الإحداثي الشمالي كما أُدخل.</summary>
    public double Y { get; set; }
    /// <summary>المكافئ بنظام WGS84 للعرض على الخريطة؛ فارغ إذا كان النظام غير معروف.</summary>
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class TransactionHistory
{
    public long Id { get; set; }
    public long TransactionId { get; set; }
    public long? RecipientId { get; set; }
    public int? UnitId { get; set; }
    public Unit? Unit { get; set; }
    public int? DeviceId { get; set; }
    public Device? Device { get; set; }
    public string? Ip { get; set; }
    public string Action { get; set; } = "";
    public string Summary { get; set; } = "";
    /// <summary>التغييرات التفصيلية (قبل/بعد) بصيغة JSON.</summary>
    public string? Changes { get; set; }
    public DateTime At { get; set; }
}

// ───────────── الإشعارات والمحادثات والمكالمات ─────────────

public class Notification
{
    public long Id { get; set; }
    public int UnitId { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public Priority Priority { get; set; }
    public int? FromUnitId { get; set; }
    public Unit? FromUnit { get; set; }
    public long? TransactionId { get; set; }
    public long? RecipientId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
}

public class NotificationReceipt
{
    public long NotificationId { get; set; }
    public Notification Notification { get; set; } = null!;
    public int DeviceId { get; set; }
    public DateTime DeliveredAt { get; set; }
}

public class Conversation
{
    public long Id { get; set; }
    public ConversationKind Kind { get; set; }
    public string? Title { get; set; }
    public long? TransactionId { get; set; }
    public Transaction? Transaction { get; set; }
    /// <summary>مفتاح فريد يمنع تكرار المحادثة المباشرة بين الجهتين نفسيهما.</summary>
    public string? DirectKey { get; set; }
    public int CreatedByUnitId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastMessageAt { get; set; }
    public List<ConversationMember> Members { get; set; } = [];
}

public class ConversationMember
{
    public long ConversationId { get; set; }
    public Conversation Conversation { get; set; } = null!;
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public long LastDeliveredId { get; set; }
    public long LastReadId { get; set; }
    public DateTime JoinedAt { get; set; }
}

public class Message
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public Conversation Conversation { get; set; } = null!;
    public int UnitId { get; set; }
    public Unit Unit { get; set; } = null!;
    public string Body { get; set; } = "";
    public string SearchText { get; set; } = "";
    public long? ReplyToId { get; set; }
    public Message? ReplyTo { get; set; }
    public DateTime? PinnedAt { get; set; }
    public Guid ClientKey { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Call
{
    public Guid Id { get; set; }
    public int CallerUnitId { get; set; }
    public Unit CallerUnit { get; set; } = null!;
    public int CalleeUnitId { get; set; }
    public Unit CalleeUnit { get; set; } = null!;
    public int CallerDeviceId { get; set; }
    public int? CalleeDeviceId { get; set; }
    public CallOutcome Outcome { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? AnsweredAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

// ───────────── النظام ─────────────

public class AuditLog
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public int? AccountId { get; set; }
    public int? UnitId { get; set; }
    public Unit? Unit { get; set; }
    public int? DeviceId { get; set; }
    public Device? Device { get; set; }
    public string? Ip { get; set; }
    public string Action { get; set; } = "";
    public string? Entity { get; set; }
    public string? EntityId { get; set; }
    public bool Success { get; set; } = true;
    public string? Details { get; set; }
}

public class BackupRecord
{
    public Guid Id { get; set; }
    public BackupKind Kind { get; set; }
    public BackupStatus Status { get; set; }
    public string FileName { get; set; } = "";
    public string Path { get; set; } = "";
    public string? SecondaryPath { get; set; }
    public long Size { get; set; }
    public string? Sha256 { get; set; }
    public int FileCount { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public bool? VerifiedOk { get; set; }
    public DateTime? DrillAt { get; set; }
    public bool? DrillOk { get; set; }
    public string? Error { get; set; }
    public DateTime? PrunedAt { get; set; }
}

public class SystemSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

public class SavedSearch
{
    public int Id { get; set; }
    public int UnitId { get; set; }
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
