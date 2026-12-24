namespace InternalWorkflow.Shared;

/// <summary>The full permission catalogue. Roles and overrides are stored in the database and refer to these codes.</summary>
public static class Permissions
{
    public const string TransactionsCreate = "transactions.create";
    public const string TransactionsView = "transactions.view";
    public const string TransactionsViewAll = "transactions.viewAll";
    public const string TransactionsEdit = "transactions.edit";
    public const string TransactionsSend = "transactions.send";
    public const string TransactionsReceive = "transactions.receive";
    public const string TransactionsClose = "transactions.close";
    public const string TransactionsDelete = "transactions.delete";
    public const string TasksAssign = "tasks.assign";
    public const string FilesAdd = "files.add";
    public const string FilesEdit = "files.edit";
    public const string FilesDelete = "files.delete";
    public const string NotesAdd = "notes.add";
    public const string MessagesSend = "messages.send";
    public const string TemplatesManage = "templates.manage";
    public const string ReportsView = "reports.view";
    public const string ReportsViewAll = "reports.viewAll";
    public const string AuditView = "audit.view";
    public const string AdminOrganization = "admin.organization";
    public const string AdminUsers = "admin.users";
    public const string AdminPermissions = "admin.permissions";
    public const string AdminServer = "admin.server";

    public static readonly string[] All =
    [
        TransactionsCreate, TransactionsView, TransactionsViewAll, TransactionsEdit, TransactionsSend, TransactionsReceive,
        TransactionsClose, TransactionsDelete, TasksAssign, FilesAdd, FilesEdit, FilesDelete, NotesAdd, MessagesSend,
        TemplatesManage, ReportsView, ReportsViewAll, AuditView, AdminOrganization, AdminUsers, AdminPermissions, AdminServer
    ];

    static readonly string[] Employee =
        [TransactionsCreate, TransactionsView, TransactionsEdit, TransactionsSend, TransactionsReceive, FilesAdd, FilesEdit, NotesAdd, MessagesSend];
    static readonly string[] SectionManager = [.. Employee, TasksAssign, TransactionsClose, FilesDelete, ReportsView];
    static readonly string[] DepartmentManager = [.. SectionManager, TemplatesManage, AuditView];

    public const string AdministratorRole = "System Administrator";

    /// <summary>Seeded once on an empty database; administrators may change every role except the first.</summary>
    public static readonly (string Name, string NameAr, string[] Permissions)[] DefaultRoles =
    [
        (AdministratorRole, "مدير النظام", All),
        ("Department Manager", "مدير قسم", DepartmentManager),
        ("Section Manager", "مسؤول شعبة", SectionManager),
        ("Employee", "موظف", Employee),
        ("Read Only User", "مستخدم للاطلاع فقط", [TransactionsView])
    ];
}
