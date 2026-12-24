using System.Windows.Markup;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

/// <summary>All interface text, one line per entry: key | Arabic | English.</summary>
public static class L
{
    public static bool Arabic { get; set; } = true;

    static readonly Dictionary<string, (string Ar, string En)> All = Table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => l.Split('|')).ToDictionary(p => p[0].Trim(), p => (p[1].Trim(), p[2].Trim()));

    public static string T(string key) => All.TryGetValue(key, out var v) ? (Arabic ? v.Ar : v.En) : key;
    public static string F(string key, params object?[] args) => string.Format(T(key), args);
    public static string Error(ApiException e) => All.ContainsKey("e." + e.Code) ? T("e." + e.Code) + (e.Code is "file_locked" or "invalid_setting" or "backup_invalid" or "weak_password" ? "\n" + e.Message : "") : e.Message;

    const string Table = """
        app|نظام إدارة المعاملات والمهام|Workflow & Collaboration
        app.admin|إدارة الخادم والنظام|Server administration
        nav.dashboard|الرئيسية|Home
        nav.mine|المعاملات|Transactions
        nav.tasks|المهام|Tasks
        nav.workspace|ملفاتي المفتوحة|My open files
        nav.chat|الدردشة|Chat
        nav.notifications|الإشعارات|Notifications
        nav.reports|التقارير|Reports
        nav.contacts|جهات الاتصال|Contacts
        nav.templates|قوالب مسارات العمل|Workflow templates
        nav.audit|سجل التدقيق|Audit log
        nav.settings|الإعدادات|Settings
        nav.server|الخادم|Server
        nav.organization|الأقسام والشعب|Departments
        nav.users|المستخدمون|Users
        nav.roles|الأدوار والصلاحيات|Roles & permissions
        nav.admin|إدارة النظام|Administration
        nav.menu|طي القائمة أو توسيعها|Collapse or expand the menu
        nav.more|المزيد|More
        box.mine|معاملاتي|Mine
        box.inbox|الواردة إلى قسمي|Sent to my department
        box.outbox|الصادرة من قسمي|Sent by my department
        box.all|الكل|All
        app.running|البرنامج مفتوح بالفعل على هذا الجهاز|The program is already open on this computer
        ok|موافق|OK
        sort|الترتيب|Sort by
        sort.asc|تصاعدي|Ascending
        IP|عنوان IP|IP address
        cancel|إلغاء|Cancel
        save|حفظ|Save
        close|إغلاق|Close
        yes|نعم|Yes
        no|لا|No
        add|إضافة|Add
        edit|تعديل|Edit
        delete|حذف|Delete
        refresh|تحديث|Refresh
        back|رجوع|Back
        search|بحث|Search
        all|الكل|All
        none|بلا|None
        name|الاسم|Name
        nameEn|الاسم بالإنجليزية|English name
        code|الرمز|Code
        active|فعّال|Active
        actions|الإجراءات|Actions
        options|خيارات أخرى|Other options
        more.options|خيارات إضافية|More options
        fewer.options|إخفاء الخيارات الإضافية|Hide the extra options
        details|التفاصيل|Details
        reason|السبب|Reason
        note|ملاحظة|Note
        notes|الملاحظات|Notes
        saved|تم الحفظ|Saved
        done|تمت العملية|Done
        empty|لا توجد بيانات|Nothing here yet
        page|صفحة {0} من {1} - العدد {2}|Page {0} of {1} - {2} items
        prev|السابق|Previous
        next|التالي|Next
        required|هذا الحقل مطلوب: {0}|This field is required: {0}
        s.daysbad|{0}: أدخل رقماً من 1 إلى 3650|{0}: enter a number from 1 to 3650
        online|متصل بالخادم|Connected
        offline|الخادم غير متصل - تجري إعادة المحاولة|Server not connected - retrying
        offline.hint|لا يمكن تنفيذ العمليات حتى يعود الاتصال. ما كتبته محفوظ في النافذة.|Actions are paused until the connection is back. What you typed is kept.
        login|تسجيل الدخول|Sign in
        login.subtitle|أدخل بيانات حسابك للمتابعة|Enter your account details to continue
        login.promise|اعرف أين وصلت كل معاملة، ومن المسؤول عنها، وما المطلوب إنجازه.|Know where every transaction is, who has it, and what must be done.
        login.step1|إنشاء|Create
        login.step2|إرسال|Send
        login.step3|إنجاز|Complete
        login.step4|قبول وإغلاق|Accept & close
        username|اسم المستخدم|User name
        password|كلمة المرور|Password
        language.switch|English|العربية
        connecting|جارٍ البحث عن الخادم...|Looking for the server...
        connected.to|متصل بـ {0}|Connected to {0}
        notfound|لم يُعثر على الخادم في الشبكة|The server was not found on this network
        retry|إعادة المحاولة|Try again
        manual|إعداد الاتصال يدوياً|Set up the connection
        host|عنوان الخادم (اسم أو IP)|Server address (name or IP)
        port|المنفذ|Port
        trust.title|التحقق من هوية الخادم|Confirm the server's identity
        trust.body|هذا أول اتصال بالخادم «{0}». قارن البصمة التالية بالبصمة الظاهرة في شاشة إدارة الخادم، ولا توافق إلا إذا تطابقتا تماماً:{1}هل البصمتان متطابقتان؟|This is the first connection to "{0}". Compare this fingerprint with the one shown on the server administration page. Accept only if they are identical:{1}Do they match?
        password.change|تغيير كلمة المرور|Change password
        password.must|يجب تغيير كلمة المرور المؤقتة قبل المتابعة|Change your temporary password to continue
        password.current|كلمة المرور الحالية|Current password
        password.new|كلمة المرور الجديدة|New password
        password.repeat|تكرار كلمة المرور الجديدة|Repeat the new password
        password.mismatch|كلمتا المرور غير متطابقتين|The passwords do not match
        logout|تسجيل الخروج|Sign out
        logout.edits|لديك ملفات مفتوحة للتحرير فيها تعديلات لم تُرفع. ستبقى محفوظة على هذا الجهاز. هل تريد الخروج؟|You have edited files that were not uploaded. They stay on this computer. Leave anyway?
        session.ended|انتهت الجلسة. سجّل الدخول من جديد.|Your session has ended. Sign in again.
        t.new|معاملة جديدة|New transaction
        t.create|إنشاء المعاملة|Create transaction
        t.to|إلى أي قسم؟|Which department?
        t.to.later|بدون إرسال الآن|Do not send yet
        t.to.missing|اختر القسم الذي سيستلم المطلوب.|Choose the department that receives this.
        t.what|ما المطلوب منه؟|What should they do?
        t.attach|المرفقات|Attachments
        t.attach.pick|إضافة ملفات|Add files
        t.attach.none|لا توجد ملفات|No files
        t.draft.unsent|المسودة لا تُرسل. ألغِ «حفظ كمسودة» أو اختر «بدون إرسال الآن».|A draft is not sent. Clear "Save as draft" or choose "Do not send yet".
        t.notsent|حُفظت المعاملة، لكنها لم تُرسل إلى القسم. اضغط «إرسال إلى الأقسام» للمحاولة من جديد.|The transaction is saved but was not sent. Use "Send to departments" to try again.
        t.step.task|المطلوب منك: {0}|Your turn: {0}
        t.step.send|الخطوة التالية: أرسلها إلى القسم المعني|Next: send it to the right department
        t.step.close|اكتمل العمل، ويمكنك إغلاق المعاملة|The work is complete. You can close the transaction
        t.step.none|لا يلزمك شيء الآن|Nothing for you to do now
        t.number|رقم المعاملة|Number
        t.book|رقم الكتاب|Letter number
        t.title|عنوان المعاملة|Title
        t.description|وصف الموضوع|Description
        t.department|القسم المنشئ|Department
        t.creator|أنشأها|Created by
        t.created|تاريخ الإنشاء|Created
        t.updated|آخر تحديث|Updated
        t.priority|الأولوية|Priority
        t.due|تاريخ الاستحقاق|Due
        t.status|الحالة|Status
        t.files|الملفات|Files
        t.draft|حفظ كمسودة|Save as draft
        t.issue|إصدار المسودة|Issue draft
        t.send|إرسال إلى الأقسام|Send to departments
        t.template|تطبيق قالب|Apply template
        t.close|إغلاق المعاملة|Close transaction
        t.cancel|إلغاء المعاملة|Cancel transaction
        t.reopen|إعادة فتح|Reopen
        t.delete|حذف المعاملة|Delete transaction
        t.delete.confirm|ستختفي المعاملة {0} من جميع الشاشات، ويُسجل الحذف وسببه في سجل التدقيق.|Transaction {0} will disappear from every screen. The deletion and its reason are recorded in the audit log.
        t.close.note|ملاحظة الإغلاق|Closing note
        t.participants|الأقسام المشاركة|Participants
        t.participant.add|إضافة قسم أو موظف|Add department or person
        t.participant.remove|هل تريد إزالة {0} من المعاملة؟|Remove {0} from this transaction?
        t.timeline|حركة المعاملة|History
        t.movement|تقرير الحركة|Movement report
        t.chat|محادثة المعاملة|Discussion
        t.overdue|متأخرة|Overdue
        t.now|عند الآن:|Now with:
        t.started|بدأت المعاملة هنا|Started here
        t.info|البيانات|Details
        t.sendfirst|لم تُرسل أي مهمة بعد. استخدم «إرسال إلى الأقسام» أو طبّق قالباً جاهزاً.|No task has been sent yet. Use "Send to departments" or apply a template.
        f.from|من تاريخ|From
        f.to|إلى تاريخ|To
        f.status|الحالة|Status
        f.priority|الأولوية|Priority
        f.department|القسم|Department
        f.section|الشعبة|Section
        f.user|الموظف|Employee
        f.type|نوع الملف|File type
        f.overdue|المتأخرة فقط|Overdue only
        f.text|رقم المعاملة أو الكتاب أو العنوان أو الملاحظات أو اسم ملف|Number, letter number, title, notes or file name
        f.more|فلاتر|Filters
        f.clear|مسح الفلاتر|Clear filters
        k.title|المهمة|Task
        k.instructions|التعليمات|Instructions
        k.from|من|From
        k.to|إلى|To
        k.assignee|المكلّف|Assigned to
        k.result|النتيجة|Result
        k.step|المرحلة|Step
        k.sent|أُرسلت|Sent
        k.received|استُلمت|Received
        k.started|بدأت|Started
        k.finished|أُنجزت|Finished
        k.scope.mine|المسندة إليّ|Assigned to me
        k.scope.department|مهام قسمي|My department
        k.scope.sent|أرسلناها|Sent by us
        k.openonly|غير المنجزة فقط|Open only
        k.open|فتح المعاملة|Open transaction
        a.receive|استلام فقط|Receive only
        a.begin|استلام وبدء العمل|Receive and start
        a.start|بدء العمل|Start
        a.submit|إنجاز العمل|Finish
        a.accept|قبول العمل|Accept
        a.return|إعادة للاستكمال|Return
        a.reject|رفض|Reject
        a.resend|إعادة إرسال|Resend
        a.cancel|إلغاء المهمة|Cancel task
        a.assign|إسناد إلى موظف|Assign
        a.submit.note|ملخص ما تم إنجازه|What was done
        a.resend.note|توضيح إضافي للقسم المستلم|Additional explanation
        s.compose|إرسال مهام إلى الأقسام|Send tasks to departments
        s.step|المرحلة {0}|Step {0}
        s.hint|اكتب المهمة واختر القسم. مهام المرحلة الواحدة تُنفذ معاً، ثم تبدأ المرحلة التالية تلقائياً.|Write the task and choose the department. Tasks of one step run together, then the next step starts by itself.
        s.add|إضافة مهمة في المرحلة نفسها|Add a task to this step
        s.addstep|إضافة مرحلة تالية|Add the next step
        s.send|إرسال|Send
        s.days|مدة الإنجاز (أيام)|Days to finish
        s.everysection|كل القسم|Whole department
        tp.new|قالب جديد|New template
        tp.name|اسم القالب|Template name
        tp.shared|متاح لكل الأقسام|Available to all departments
        tp.steps|المراحل|Steps
        tp.none|لا توجد قوالب متاحة لقسمك|No templates are available to your department
        w.upload|رفع ملفات|Upload files
        w.folder|مجلد جديد|New folder
        w.root|الملفات|Files
        w.open|عرض|View
        w.editfile|تحرير|Edit
        w.saveas|تنزيل نسخة|Download copy
        w.versions|الإصدارات|Versions
        w.rename|إعادة تسمية أو نقل|Rename or move
        w.access|الصلاحيات|Access
        w.unlock|كسر القفل|Break lock
        w.unlock.confirm|يحرر {0} هذا الملف الآن. كسر القفل يمنعه من حفظ تعديلاته فوق النسخة الحالية. هل تتابع؟|{0} is editing this file. Breaking the lock stops them from saving over the current version. Continue?
        w.size|الحجم|Size
        w.version|الإصدار|Version
        w.modifiedby|آخر تعديل بواسطة|Modified by
        w.modified|تاريخ التعديل|Modified
        w.lock|قيد التحرير بواسطة|Being edited by
        w.restricted|مقيد|Restricted
        w.delete.confirm|هل تريد حذف «{0}»؟|Delete "{0}"?
        w.uploading|جارٍ رفع {0}|Uploading {0}
        w.downloading|جارٍ تنزيل {0}|Downloading {0}
        w.exists|يوجد ملف بالاسم «{0}». هل تريد رفع هذه النسخة كإصدار جديد منه؟|"{0}" already exists. Upload this copy as a new version of it?
        w.shp.missing|ملف الخارطة ناقص. الملفات المطلوبة غير الموجودة بجانبه: {0}|The shapefile is incomplete. Missing next to it: {0}
        w.restoreshort|استعادة|Restore
        w.restore.confirm|سيُضاف الإصدار {0} كإصدار جديد، وتبقى الإصدارات الأخرى محفوظة. هل تتابع؟|Version {0} will be added as a new version. The others are kept. Continue?
        w.restoredfrom|مستعاد من {0}|Restored from {0}
        w.comment|وصف التعديل (اختياري)|What changed (optional)
        w.edits|ملفات قيد التحرير على هذا الجهاز|Files being edited on this computer
        w.edits.hint|احفظ المستند في برنامجه أولاً، ثم اختر «حفظ وإنهاء» لرفع الإصدار الجديد وتحرير القفل.|Save the document in its own program first, then choose "Save & finish" to upload the new version and release the lock.
        w.edits.none|لا توجد ملفات قيد التحرير|No files are being edited
        w.recent|أحدث المعاملات|Latest transactions
        w.savekeep|حفظ ومتابعة|Save & continue
        w.savefinish|حفظ وإنهاء|Save & finish
        w.discard|إنهاء دون حفظ|Stop without saving
        w.discard.confirm|لن تُرفع تعديلاتك على «{0}». تبقى نسخة منها في مجلد على هذا الجهاز. هل تتابع؟|Your changes to "{0}" will not be uploaded. A copy stays in a folder on this computer. Continue?
        w.reopen|فتح المستند|Open document
        w.changed|تعديلات لم تُرفع|Unsent changes
        w.unchanged|لا تعديلات|No changes
        w.locklost|فُقد القفل|Lock lost
        w.nochange|لا توجد تعديلات جديدة|There are no new changes
        w.savedversion|حُفظ الإصدار {0}|Version {0} saved
        w.conflict|حفظ شخص آخر إصداراً أحدث من «{0}» أثناء عملك. لن يُستبدل عمله. هل تريد رفع نسختك كملف منفصل؟|Someone saved a newer version of "{0}" while you were working. Theirs is not replaced. Upload yours as a separate file?
        w.noprogram|لا يوجد برنامج على هذا الجهاز لفتح هذا النوع من الملفات. استخدم «تنزيل نسخة».|No program on this computer opens this file type. Use "Download copy".
        w.dangerous|لا يُسمح بفتح هذا النوع من الملفات من داخل النظام.|Files of this type cannot be opened from here.
        w.restrict|تقييد الملف: يراه قسمك والأقسام المحددة فقط|Restrict: only your department and those selected can see it
        w.grant.view|عرض|View
        w.grant.edit|تحرير|Edit
        w.folderto|المجلد|Folder
        w.reader|فُتح للعرض فقط؛ التعديلات على هذه النسخة لا تُحفظ في النظام|Opened for viewing; changes to this copy are not saved
        c.new|محادثة جديدة|New conversation
        c.direct|موظف|Person
        c.department|قسم|Department
        c.group|مجموعة|Group
        c.kind|نوع المحادثة|Kind
        c.groupname|اسم المجموعة|Group name
        c.members|الأعضاء|Members
        c.type|اكتب رسالة...|Type a message...
        c.send|إرسال|Send
        c.attach|إرفاق ملف|Attach file
        c.read|قُرئت|Read
        c.sent|أُرسلت|Sent
        c.pick|اختر محادثة من القائمة أو ابدأ محادثة جديدة|Choose a conversation or start a new one
        c.searchin|بحث في المحادثة|Search this conversation
        c.message|مراسلة|Message
        n.markall|تعليم الكل كمقروء|Mark all as read
        n.unreadonly|غير المقروءة فقط|Unread only
        n.TransactionArrived|معاملة جديدة وصلت إلى قسمك|A transaction reached your department
        n.TaskReceived|مهمة جديدة لقسمك|New task for your department
        n.TaskAssigned|أُسندت إليك مهمة|A task was assigned to you
        n.FileAdded|أُضيف ملف|A file was added
        n.FileUpdated|حُدّث ملف|A file was updated
        n.NoteAdded|أُضيفت ملاحظة|A note was added
        n.TaskReturned|أُعيدت مهمة للاستكمال|A task was returned
        n.TaskSubmitted|أُنجزت مهمة وتنتظر قبولك|A task is finished and awaits acceptance
        n.TaskAccepted|قُبل عملكم|Your work was accepted
        n.TaskRejected|رُفضت مهمة|A task was rejected
        n.TaskCancelled|أُلغيت مهمة|A task was cancelled
        n.DueSoon|اقترب موعد استحقاق مهمة|A task is due soon
        n.Overdue|تأخر إنجاز مهمة|A task is overdue
        n.MessageReceived|رسالة جديدة|New message
        n.TransactionClosed|أُغلقت معاملة|A transaction was closed
        n.BackupFailed|فشل النسخ الاحتياطي|Backup failed
        d.welcome|مرحباً، {0}|Welcome, {0}
        d.todo|المطلوب منك الآن|What you need to do
        d.todo.none|لا يوجد عمل ينتظرك الآن|Nothing is waiting for you
        d.todo.more|عرض {0} مهام أخرى|Show {0} more tasks
        d.numbers|عرض الأرقام والإحصاءات|Show the numbers
        d.total|إجمالي المعاملات|All transactions
        d.new|معاملات جديدة|New
        d.incoming|الواردة|Incoming
        d.outgoing|الصادرة|Outgoing
        d.progress|قيد الإنجاز|In progress
        d.completed|مهام مكتملة|Completed tasks
        d.overdue|مهام متأخرة|Overdue tasks
        d.mytasks|المسندة إليّ|My tasks
        d.unread|إشعارات جديدة|Unread notices
        d.bystatus|المعاملات حسب الحالة|By status
        d.bydepartment|المعاملات حسب القسم|By department
        d.byday|المعاملات المنشأة خلال 14 يوماً|Created in the last 14 days
        d.recent|آخر النشاطات|Recent activity
        r.kind|نوع التقرير|Report
        r.show|عرض|Show
        r.pdf|تصدير PDF|Export PDF
        r.excel|تصدير Excel|Export Excel
        r.print|طباعة|Print
        r.ByDepartment|المعاملات حسب القسم|Transactions by department
        r.ByPeriod|المعاملات حسب الفترة|Transactions by period
        r.CompletedTasks|المهام المكتملة|Completed tasks
        r.OverdueTasks|المهام المتأخرة|Overdue tasks
        r.DepartmentPerformance|أداء الأقسام|Department performance
        r.AverageDuration|متوسط مدة الإنجاز|Average duration
        r.OpenTransactions|المعاملات المفتوحة|Open transactions
        r.Activity|النشاطات|Activity
        u.fullname|الاسم الكامل|Full name
        u.job|الوظيفة|Job title
        u.phone|الهاتف|Phone
        u.department|القسم|Department
        u.section|الشعبة|Section
        u.roles|الأدوار|Roles
        u.last|آخر دخول|Last sign-in
        u.locked|مقفل|Locked
        u.new|مستخدم جديد|New user
        u.temp|كلمة مرور مؤقتة|Temporary password
        u.reset|إعادة تعيين كلمة المرور|Reset password
        u.overrides|صلاحيات خاصة|Special permissions
        u.online|متصل الآن|Online
        o.dept.new|قسم جديد|New department
        o.section.new|شعبة جديدة|New section
        o.room.new|غرفة جديدة|New room
        o.manager|المدير المسؤول|Manager
        o.code.hint|الرمز (أحرف لاتينية، مثل OPS)|Code (Latin letters, e.g. OPS)
        o.sections|الشعب|Sections
        o.rooms|الغرف|Rooms
        o.pick|اختر قسماً لعرض الشعب والغرف|Choose a department to see its sections and rooms
        ro.new|دور جديد|New role
        ro.ar|الاسم بالعربية|Arabic name
        ro.system|دور مدير النظام يملك كل الصلاحيات دائماً ولا يمكن تعديله|The administrator role always has every permission and cannot be changed
        ro.default|حسب الدور|From role
        ro.allow|سماح|Allow
        ro.deny|منع|Deny
        p.transactions.create|إنشاء معاملة|Create transactions
        p.transactions.view|عرض معاملات القسم|View the department's transactions
        p.transactions.viewAll|عرض معاملات كل الأقسام|View every department's transactions
        p.transactions.edit|تعديل بيانات المعاملة|Edit transactions
        p.transactions.send|إرسال المعاملات والمهام|Send transactions and tasks
        p.transactions.receive|استلام المهام وإنجازها|Receive and complete tasks
        p.transactions.close|إغلاق المعاملات وإلغاؤها|Close and cancel transactions
        p.transactions.delete|حذف المعاملات بإجراء موثق|Delete transactions with a recorded reason
        p.tasks.assign|إسناد المهام إلى الموظفين|Assign tasks to employees
        p.files.add|إضافة مرفقات|Add files
        p.files.edit|تحرير الملفات|Edit files
        p.files.delete|حذف المرفقات وكسر الأقفال|Delete files and break locks
        p.notes.add|إضافة ملاحظات|Add notes
        p.messages.send|إرسال الرسائل|Send messages
        p.templates.manage|إدارة قوالب مسارات العمل|Manage workflow templates
        p.reports.view|عرض تقارير القسم|View the department's reports
        p.reports.viewAll|عرض تقارير كل الأقسام|View every department's reports
        p.audit.view|عرض سجل الإجراءات|View the audit log
        p.admin.organization|إدارة الأقسام والشعب|Manage departments
        p.admin.users|إدارة المستخدمين|Manage users
        p.admin.permissions|إدارة الأدوار والصلاحيات|Manage roles and permissions
        p.admin.server|إدارة الخادم والنسخ الاحتياطي|Manage the server and backups
        au.when|الوقت|Time
        au.user|المستخدم|User
        au.action|العملية|Action
        au.machine|الجهاز|Computer
        au.result|النتيجة|Result
        au.ok|نجاح|OK
        au.failed|فشل|Failed
        sv.status|الحالة|Status
        sv.settings|إعدادات النظام والأمان|System & security settings
        sv.backups|النسخ الاحتياطي|Backups
        sv.sessions|الأجهزة المتصلة|Connected computers
        sv.errors|سجل الأخطاء|Error log
        sv.version|إصدار الخادم|Server version
        sv.started|بدأ التشغيل|Started
        sv.database|قاعدة البيانات|Database
        sv.storage|تخزين الملفات|File storage
        sv.disk|المساحة الحرة على القرص|Free disk space
        sv.devices|الأجهزة المتصلة|Connected computers
        sv.users|المستخدمون النشطون|Active users
        sv.scanner|فحص البرمجيات الضارة|Malware scanner
        sv.lastbackup|آخر نسخة احتياطية|Last backup
        sv.network|الشبكة|Network
        sv.ports|HTTPS {0} - اكتشاف UDP {1}|HTTPS {0} - discovery UDP {1}
        sv.fingerprint|بصمة الخادم|Server fingerprint
        sv.good|يعمل|Working
        sv.bad|لا يعمل|Not working
        sv.available|متوفر|Available
        sv.unavailable|غير متوفر|Not available
        sv.never|لم تُنفذ بعد|Never
        sv.restart|إعادة تشغيل الخدمة|Restart service
        sv.restart.confirm|سينقطع الاتصال عن جميع الأجهزة لثوانٍ ثم يعود تلقائياً. هل تتابع؟|All computers lose the connection for a few seconds and reconnect by themselves. Continue?
        sv.endsession|إنهاء الجلسة|End session
        sv.activity|آخر نشاط|Last activity
        sv.level|المستوى|Level
        sv.message|الرسالة|Message
        bk.run|إنشاء نسخة الآن|Back up now
        bk.verify|اختبار الاستعادة|Test restore
        bk.verified|النسخة سليمة وقابلة للاستعادة: {0}|The backup is sound and can be restored: {0}
        bk.path|المسار|Location
        bk.files|عدد الملفات|Files
        bk.by|بواسطة|By
        bk.failed|فشل النسخ الاحتياطي: {0}|The backup failed: {0}
        bk.hint|اضبط مسار النسخ على قرص منفصل من «إعدادات النظام والأمان». الاستعادة الكاملة تُنفذ من جهاز الخادم وفق دليل النسخ الاحتياطي.|Point the backup folder to a separate disk under "System & security settings". A full restore is done on the server itself, as the backup guide explains.
        st.organization.name|اسم الدائرة (يظهر في التقارير)|Organisation name (shown on reports)
        st.server.name|اسم الخادم|Server name
        st.session.idleMinutes|إغلاق الجلسة بعد خمول (دقيقة)|End idle sessions after (minutes)
        st.session.maxHours|أقصى مدة للجلسة (ساعة)|Longest session (hours)
        st.security.maxFailedLogins|محاولات الدخول الفاشلة قبل القفل|Failed sign-ins before lockout
        st.security.lockoutMinutes|مدة قفل الحساب (دقيقة)|Lockout (minutes)
        st.security.passwordMinLength|أقل طول لكلمة المرور|Shortest password
        st.files.maxSizeMb|أقصى حجم للملف (ميغابايت)|Largest file (MB)
        st.files.allowedExtensions|أنواع الملفات المسموحة|Allowed file types
        st.files.lockMinutes|مدة قفل الملف قبل التجديد (دقيقة)|File lock before renewal (minutes)
        st.files.scanMode|فحص البرمجيات الضارة: auto أو required أو off|Malware scan: auto, required or off
        st.tasks.dueSoonHours|التنبيه قبل الاستحقاق (ساعة)|Warn before due (hours)
        st.backup.enabled|النسخ التلقائي: true أو false|Automatic backup: true or false
        st.backup.time|وقت النسخ اليومي|Daily backup time
        st.backup.keep|عدد النسخ المحفوظة|Backups to keep
        st.backup.path|مجلد النسخ الاحتياطي (فارغ = الافتراضي)|Backup folder (empty = default)
        st.backup.secondPath|مجلد نسخة ثانية على وحدة خارجية (اختياري)|Second copy on an external drive (optional)
        se.language|لغة الواجهة|Interface language
        se.account|الحساب|Account
        se.photo|تغيير الصورة|Change picture
        se.photo.remove|إزالة الصورة|Remove picture
        se.connection|الاتصال بالخادم|Server connection
        se.version|إصدار البرنامج|Program version
        se.update|البحث عن تحديث|Check for updates
        se.uptodate|لديك أحدث إصدار|You have the latest version
        se.update.found|يتوفر الإصدار {0}. سيُغلق البرنامج ويبدأ التثبيت. هل تريد التحديث الآن؟|Version {0} is available. The program closes and the installer starts. Update now?
        se.restart|تتغير اللغة فوراً|The language changes at once
        e.offline|تعذر الوصول إلى الخادم. لم يؤكد الخادم تنفيذ العملية؛ أعد المحاولة بعد عودة الاتصال.|The server could not be reached and has not confirmed the action. Try again when the connection is back.
        e.invalid_login|اسم المستخدم أو كلمة المرور غير صحيحة.|Wrong user name or password.
        e.account_locked|الحساب مقفل مؤقتاً بسبب محاولات خاطئة متكررة. انتظر أو راجع مدير النظام.|The account is locked after repeated wrong passwords. Wait, or ask the administrator.
        e.account_disabled|هذا الحساب معطل.|This account is disabled.
        e.too_many_attempts|محاولات كثيرة. انتظر دقيقة ثم أعد المحاولة.|Too many attempts. Wait a minute.
        e.session_ended|انتهت الجلسة. سجّل الدخول من جديد.|Your session has ended. Sign in again.
        e.must_change_password|يجب تغيير كلمة المرور أولاً.|Change your password first.
        e.wrong_password|كلمة المرور الحالية غير صحيحة.|The current password is not correct.
        e.same_password|اختر كلمة مرور مختلفة.|Choose a different password.
        e.weak_password|كلمة المرور ضعيفة: استخدم أحرفاً وأرقاماً بطول كافٍ ودون اسم المستخدم.|The password is too weak.
        e.forbidden|لا تملك صلاحية تنفيذ هذه العملية.|You do not have permission to do this.
        e.not_found|العنصر غير موجود أو لا تملك صلاحية عرضه.|It does not exist, or you may not see it.
        e.concurrency|عدّل شخص آخر هذه البيانات. حدّث الصفحة ثم أعد المحاولة.|Someone else changed this. Refresh and try again.
        e.duplicate|هذه القيمة مستخدمة من قبل.|This value is already used.
        e.in_use|لا يمكن الحذف لوجود سجلات مرتبطة. يمكنك التعطيل بدلاً من ذلك.|Records still refer to it. Deactivate it instead.
        e.open_tasks|ما زالت هناك مهام مفتوحة. يجب قبولها أو إلغاؤها أولاً.|There are open tasks. Accept or cancel them first.
        e.is_draft|لا يمكن إغلاق مسودة.|A draft cannot be closed.
        e.transaction_closed|المعاملة مغلقة أو ملغاة.|The transaction is closed or cancelled.
        e.action_not_allowed|تغيرت حالة المهمة، أو أن الإجراء ليس من صلاحيتك. حدّث الصفحة.|The task changed or this is not yours to do. Refresh.
        e.reason_required|يجب كتابة السبب.|Give a reason.
        e.required|أكمل الحقول المطلوبة.|Fill in the required fields.
        e.too_long|النص أطول من المسموح.|The text is too long.
        e.no_department|حسابك غير مرتبط بقسم. راجع مدير النظام.|Your account has no department. Ask the administrator.
        e.department_inactive|القسم المستلم غير فعّال.|The receiving department is not active.
        e.section_mismatch|الشعبة لا تتبع القسم المحدد.|The section does not belong to that department.
        e.assignee|الموظف لا يتبع القسم المستلم.|The employee is not in the receiving department.
        e.invalid_username|اسم المستخدم يقبل الأحرف والأرقام و . - _ فقط.|Use letters, digits, . - _ for the user name.
        e.invalid_code|رمز القسم يقبل الأحرف اللاتينية والأرقام فقط.|Use Latin letters and digits for the code.
        e.last_admin|يجب بقاء مدير نظام فعّال واحد على الأقل.|At least one active administrator is required.
        e.file_locked|الملف قيد التحرير لدى مستخدم آخر.|Someone else is editing this file.
        e.lock_lost|انتهى قفل التحرير.|The edit lock has expired.
        e.version_conflict|يوجد إصدار أحدث على الخادم.|The server has a newer version.
        e.file_exists|يوجد ملف بهذا الاسم.|A file with this name exists.
        e.file_too_large|الملف أكبر من الحد المسموح.|The file is too large.
        e.file_empty|الملف فارغ.|The file is empty.
        e.bad_photo|تعذّر استخدام هذه الصورة. اختر صورة JPG أو PNG أخرى.|This picture cannot be used. Choose another JPG or PNG.
        e.type_not_allowed|هذا النوع من الملفات غير مسموح.|This file type is not allowed.
        e.content_mismatch|محتوى الملف لا يطابق نوعه.|The content does not match the file type.
        e.infected|رفض برنامج الحماية هذا الملف.|The malware scanner rejected this file.
        e.scanner_unavailable|الرفع متوقف لأن برنامج الحماية غير متوفر على الخادم.|Uploads are blocked: the malware scanner is not available.
        e.shp_incomplete|ملف الخارطة يجب أن يُرفع مع ملفي shx و dbf.|A shapefile needs its .shx and .dbf files.
        e.invalid_name|الاسم يحتوي على رموز غير مسموحة.|The name contains characters that are not allowed.
        e.extension_change|لا يمكن تغيير نوع الملف بإعادة التسمية.|Renaming cannot change the file type.
        e.folder_not_empty|المجلد غير فارغ.|The folder is not empty.
        e.damaged_download|وصل الملف تالفاً. أعد المحاولة.|The file arrived damaged. Try again.
        e.bad_update|ملف التحديث غير موثوق، ولم يُثبّت.|The update is not genuine and was not installed.
        e.backup_running|تجري عملية نسخ أخرى الآن.|Another backup is running.
        e.backup_invalid|النسخة الاحتياطية غير صالحة:|The backup is not usable:
        e.invalid_setting|قيمة غير صحيحة:|Invalid value:
        e.members|حدد الأعضاء.|Choose the members.
        """;
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class T(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => L.T(key);
}
