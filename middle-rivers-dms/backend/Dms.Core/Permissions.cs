namespace Dms.Core;

public static class Perm
{
    public const string TxCreate = "tx.create", TxRefer = "tx.refer", TxClose = "tx.close", TxArchive = "tx.archive", TxReopen = "tx.reopen",
        BookOutgoing = "book.outgoing", Chat = "chat.use", Call = "call.use", Reports = "reports.own", ReportsAll = "reports.all",
        Units = "admin.units", Accounts = "admin.accounts", Devices = "admin.devices", Backup = "admin.backup",
        Settings = "admin.settings", Audit = "admin.audit", Monitor = "admin.monitor";

    public static readonly (string Code, string Name, string Category)[] All =
    [
        (TxCreate, "تسجيل الكتب الواردة وتعديلها", "العمل اليومي"),
        (BookOutgoing, "إنشاء الكتب الصادرة", "العمل اليومي"),
        (TxRefer, "إحالة المعاملات والرد عليها", "العمل اليومي"),
        (TxClose, "إغلاق المعاملات", "العمل اليومي"),
        (TxArchive, "أرشفة المعاملات", "العمل اليومي"),
        (TxReopen, "إعادة فتح المعاملات المغلقة", "صلاحيات خاصة"),
        (Chat, "المحادثات الداخلية", "التواصل"),
        (Call, "المكالمات الصوتية", "التواصل"),
        (Reports, "تقارير القسم", "التقارير"),
        (ReportsAll, "تقارير جميع الأقسام", "التقارير"),
        (Units, "إدارة الأقسام والشعب", "إدارة النظام"),
        (Accounts, "إدارة الحسابات والأدوار", "إدارة النظام"),
        (Devices, "إدارة الأجهزة والجلسات", "إدارة النظام"),
        (Backup, "النسخ الاحتياطي والاستعادة", "إدارة النظام"),
        (Settings, "إعدادات النظام", "إدارة النظام"),
        (Audit, "سجل التدقيق", "إدارة النظام"),
        (Monitor, "مراقبة الخادم", "إدارة النظام"),
    ];

    /// <summary>أدوار النظام الابتدائية. إدارة النظام مفصولة عمداً عن العمل اليومي.</summary>
    public static readonly (string Code, string Name, string[] Perms)[] DefaultRoles =
    [
        ("super_admin", "مدير النظام الرئيسي", [Units, Accounts, Devices, Backup, Settings, Audit, Monitor, ReportsAll]),
        ("unit", "قسم / شعبة", [TxCreate, BookOutgoing, TxRefer, TxClose, TxArchive, Chat, Call, Reports]),
        ("unit_lead", "قسم بصلاحيات موسعة", [TxCreate, BookOutgoing, TxRefer, TxClose, TxArchive, TxReopen, Chat, Call, Reports, ReportsAll]),
    ];
}

/// <summary>خطأ متوقع يُعرض نصه للمستخدم كما هو.</summary>
public class AppException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    public static AppException NotFound(string what = "العنصر المطلوب") => new(404, "not_found", $"{what} غير موجود أو غير مصرح لكم بالاطلاع عليه");
    public static AppException Forbidden(string m = "لا تملكون صلاحية تنفيذ هذا الإجراء") => new(403, "forbidden", m);
    public static AppException Invalid(string m) => new(400, "invalid", m);
    public static AppException Conflict(string m) => new(409, "conflict", m);
}
