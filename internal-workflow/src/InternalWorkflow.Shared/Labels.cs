namespace InternalWorkflow.Shared;

/// <summary>Display names shared by the client and by the reports the server produces.</summary>
public static class Labels
{
    static readonly Dictionary<TransactionStatus, (string Ar, string En)> Statuses = new()
    {
        [TransactionStatus.Draft] = ("مسودة", "Draft"), [TransactionStatus.New] = ("جديدة", "New"), [TransactionStatus.Sent] = ("مرسلة", "Sent"), [TransactionStatus.Received] = ("مستلمة", "Received"),
        [TransactionStatus.InProgress] = ("قيد العمل", "In progress"), [TransactionStatus.WaitingDepartment] = ("بانتظار قسم آخر", "Waiting for a department"),
        [TransactionStatus.NeedsCompletion] = ("تحتاج إلى استكمال", "Needs completion"), [TransactionStatus.Completed] = ("مكتملة", "Completed"), [TransactionStatus.Closed] = ("مغلقة", "Closed"), [TransactionStatus.Cancelled] = ("ملغاة", "Cancelled")
    };
    static readonly Dictionary<WorkTaskStatus, (string Ar, string En)> Tasks = new()
    {
        [WorkTaskStatus.Waiting] = ("بانتظار دورها", "Waiting for its turn"), [WorkTaskStatus.Sent] = ("مرسلة", "Sent"), [WorkTaskStatus.Received] = ("مستلمة", "Received"), [WorkTaskStatus.InProgress] = ("قيد العمل", "In progress"),
        [WorkTaskStatus.Submitted] = ("منجزة بانتظار القبول", "Submitted"), [WorkTaskStatus.Returned] = ("معادة للاستكمال", "Returned"), [WorkTaskStatus.Accepted] = ("مقبولة", "Accepted"), [WorkTaskStatus.Rejected] = ("مرفوضة", "Rejected"), [WorkTaskStatus.Cancelled] = ("ملغاة", "Cancelled")
    };
    static readonly Dictionary<Priority, (string Ar, string En)> Priorities = new()
    { [Priority.Low] = ("منخفضة", "Low"), [Priority.Normal] = ("عادية", "Normal"), [Priority.High] = ("عالية", "High"), [Priority.Urgent] = ("عاجلة", "Urgent") };

    static readonly Dictionary<string, (string Ar, string En)> Actions = new()
    {
        ["auth.login"] = ("تسجيل الدخول", "Signed in"), ["user.photo"] = ("تغيير الصورة الشخصية", "Picture changed"), ["auth.logout"] = ("تسجيل الخروج", "Signed out"), ["auth.password.change"] = ("تغيير كلمة المرور", "Changed password"),
        ["transaction.create"] = ("إنشاء المعاملة", "Created"), ["transaction.issue"] = ("إصدار المسودة", "Issued draft"), ["transaction.edit"] = ("تعديل البيانات", "Edited"), ["transaction.send"] = ("إرسال مهام", "Sent tasks"),
        ["transaction.close"] = ("إغلاق المعاملة", "Closed"), ["transaction.cancel"] = ("إلغاء المعاملة", "Cancelled"), ["transaction.reopen"] = ("إعادة فتح المعاملة", "Reopened"), ["transaction.delete"] = ("حذف المعاملة", "Deleted"),
        ["transaction.participant.add"] = ("إضافة مشارك", "Added participant"), ["transaction.participant.remove"] = ("إزالة مشارك", "Removed participant"), ["note.add"] = ("إضافة ملاحظة", "Added note"),
        ["task.receive"] = ("استلام المهمة", "Received task"), ["task.start"] = ("بدء العمل", "Started task"), ["task.submit"] = ("إنجاز المهمة", "Submitted task"), ["task.accept"] = ("قبول العمل", "Accepted work"), ["task.return"] = ("إعادة للاستكمال", "Returned task"),
        ["task.reject"] = ("رفض المهمة", "Rejected task"), ["task.resend"] = ("إعادة إرسال المهمة", "Resent task"), ["task.cancel"] = ("إلغاء المهمة", "Cancelled task"), ["task.assign"] = ("إسناد المهمة", "Assigned task"),
        ["file.upload"] = ("رفع ملف", "Uploaded file"), ["file.download"] = ("تنزيل ملف", "Downloaded file"), ["file.open"] = ("فتح ملف مقيد", "Opened restricted file"), ["file.version"] = ("إصدار جديد من ملف", "New file version"), ["file.restore"] = ("استعادة إصدار", "Restored version"),
        ["file.rename"] = ("إعادة تسمية أو نقل ملف", "Renamed or moved file"), ["file.delete"] = ("حذف ملف", "Deleted file"), ["file.lock"] = ("قفل ملف للتحرير", "Locked file"), ["file.unlock"] = ("تحرير قفل ملف", "Unlocked file"), ["file.unlock.forced"] = ("كسر قفل ملف", "Broke file lock"),
        ["file.access"] = ("تغيير صلاحيات ملف", "Changed file access"), ["file.infected"] = ("رفض ملف ضار", "Blocked infected file"), ["folder.save"] = ("حفظ مجلد", "Saved folder"), ["folder.delete"] = ("حذف مجلد", "Deleted folder"),
        ["user.create"] = ("إضافة مستخدم", "Added user"), ["user.edit"] = ("تعديل مستخدم", "Edited user"), ["user.roles"] = ("تغيير أدوار مستخدم", "Changed roles"), ["user.password.reset"] = ("إعادة تعيين كلمة مرور", "Reset password"),
        ["role.save"] = ("حفظ دور", "Saved role"), ["role.delete"] = ("حذف دور", "Deleted role"), ["permissions.override"] = ("تغيير صلاحيات خاصة", "Changed overrides"), ["department.create"] = ("إضافة قسم", "Added department"), ["department.edit"] = ("تعديل قسم", "Edited department"),
        ["section.create"] = ("إضافة شعبة", "Added section"), ["section.edit"] = ("تعديل شعبة", "Edited section"), ["room.create"] = ("إضافة غرفة", "Added room"), ["room.edit"] = ("تعديل غرفة", "Edited room"), ["organization.delete"] = ("حذف وحدة تنظيمية", "Deleted unit"),
        ["settings.change"] = ("تغيير إعداد", "Changed setting"), ["template.save"] = ("حفظ قالب مسار", "Saved template"), ["backup.run"] = ("نسخ احتياطي", "Backup"), ["session.revoke"] = ("إنهاء جلسة", "Ended session"), ["report.view"] = ("عرض تقرير", "Viewed report"), ["access.denied"] = ("محاولة وصول مرفوضة", "Access denied")
    };

    static string Pick((string Ar, string En) v, bool arabic) => arabic ? v.Ar : v.En;
    public static string Of(TransactionStatus s, bool arabic) => Pick(Statuses[s], arabic);
    public static string Of(WorkTaskStatus s, bool arabic) => Pick(Tasks[s], arabic);
    public static string Of(Priority p, bool arabic) => Pick(Priorities[p], arabic);
    public static string Action(string code, bool arabic) => Actions.TryGetValue(code, out var v) ? Pick(v, arabic) : code;
}
