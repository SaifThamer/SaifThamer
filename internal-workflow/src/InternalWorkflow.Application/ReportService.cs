using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed class ReportService(IAppDb db, UnitOfWork uow, IActorAccessor accessor, SettingsService settings, TransactionService transactions)
{
    Actor Me => accessor.Current;

    public async Task<DashboardDto> DashboardAsync()
    {
        Guid me = Me.Id, dept = Me.DepartmentKey;
        var (now, pending) = (uow.Now, WorkflowRules.Pending);
        var kind = Me.Has(Permissions.AdminServer) ? "admin" : Me.Has(Permissions.TasksAssign) ? "manager" : "employee";
        var q = db.Transactions.AsNoTracking().VisibleTo(Me);
        var tasks = db.Tasks.AsNoTracking().VisibleTo(db, Me).Where(k => k.SentAt != null);
        // An employee sees figures about their own tasks, a manager about the department, an administrator about everything.
        var scoped = kind switch { "admin" => tasks, "manager" => tasks.Where(k => k.ToDepartmentId == dept), _ => tasks.Where(k => k.AssignedToId == me) };
        var status = await q.GroupBy(t => t.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        int Of(params TransactionStatus[] s) => status.Where(x => s.Contains(x.Key)).Sum(x => x.Count);
        var since = now.Date.AddDays(-13);
        var days = await q.Where(t => t.CreatedAt >= since).GroupBy(t => t.CreatedAt.Date).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var byDept = kind == "employee" ? [] : await q.GroupBy(t => t.Department.Name).Select(g => new ChartPoint(g.Key, g.Count())).ToListAsync();
        var visible = q.Select(t => (Guid?)t.Id);
        string[] noise = ["file.download", "file.open", "file.lock", "file.unlock"];
        var recent = await db.AuditLogs.AsNoTracking().Where(l => l.Success && visible.Contains(l.TransactionId) && !noise.Contains(l.Action)).OrderByDescending(l => l.Id).Take(12)
            .Join(db.Transactions, l => l.TransactionId, t => t.Id, (l, t) => new { l.Id, l.At, UserName = db.Users.Where(u => u.Id == l.UserId).Select(u => u.FullName).FirstOrDefault() ?? l.UserName, l.Action, t.Number, t.Title }).OrderByDescending(x => x.Id).ToListAsync();
        return new(kind, status.Sum(s => s.Count), Of(TransactionStatus.New),
            await q.CountAsync(t => t.Tasks.Any(k => k.ToDepartmentId == dept && k.SentAt != null)), await q.CountAsync(t => t.Tasks.Any(k => k.FromDepartmentId == dept && k.SentAt != null)),
            Of(TransactionStatus.Sent, TransactionStatus.Received, TransactionStatus.InProgress, TransactionStatus.WaitingDepartment, TransactionStatus.NeedsCompletion),
            await scoped.CountAsync(k => k.Status == WorkTaskStatus.Accepted), await scoped.CountAsync(k => k.DueAt < now && pending.Contains(k.Status)),
            await tasks.CountAsync(k => k.AssignedToId == me && pending.Contains(k.Status)), await db.Notifications.CountAsync(n => n.UserId == me && n.ReadAt == null),
            status.OrderBy(s => s.Key).Select(s => new ChartPoint(s.Key.ToString(), s.Count)).ToList(), byDept.OrderByDescending(p => p.Value).Take(10).ToList(),
            Enumerable.Range(0, 14).Select(i => since.AddDays(i)).Select(d => new ChartPoint(d.ToString("MM-dd"), days.FirstOrDefault(x => x.Key == d)?.Count ?? 0)).ToList(),
            recent.Select(x => new TimelineEntry(x.At, x.UserName, x.Action, $"{x.Number} - {x.Title}")).ToList());
    }

    public async Task<PagedResult<AuditDto>> AuditAsync(string? text, Guid? transactionId, Guid? userId, DateTime? from, DateTime? to, int page, int size)
    {
        Me.Demand(Permissions.AuditView);
        (page, size) = (Math.Max(1, page), Math.Clamp(size, 1, 500));
        var q = AuditVisible();
        if (transactionId is not null) q = q.Where(l => l.TransactionId == transactionId);
        if (userId is not null) q = q.Where(l => l.UserId == userId);
        if (Check.Utc(from) is { } f) q = q.Where(l => l.At >= f);
        if (Check.Utc(to) is { } t) q = q.Where(l => l.At < t);
        if (!string.IsNullOrWhiteSpace(text)) { var s = $"%{text.Trim()}%"; q = q.Where(l => EF.Functions.ILike(l.Action, s) || EF.Functions.ILike(l.UserName, s) || EF.Functions.ILike(l.Details!, s)); }
        var total = await q.CountAsync();
        return new(await q.OrderByDescending(l => l.Id).Skip((page - 1) * size).Take(size).Select(l => new AuditDto(l.Id, l.At, db.Users.Where(u => u.Id == l.UserId).Select(u => u.FullName + " (" + u.UserName + ")").FirstOrDefault() ?? l.UserName, l.Action, l.TransactionId,
            db.Transactions.Where(x => x.Id == l.TransactionId).Select(x => x.Number).FirstOrDefault(), l.Machine, l.IpAddress, l.Success, l.Details)).ToListAsync(), total, page, size);
    }

    /// <summary>A department manager audits their own department; the whole log needs viewAll.</summary>
    IQueryable<AuditLog> AuditVisible()
    {
        var dept = Me.DepartmentKey;
        var q = db.AuditLogs.AsNoTracking();
        return Me.Has(Permissions.TransactionsViewAll) ? q : q.Where(l => l.DepartmentId == dept);
    }

    public async Task<ReportTable> BuildAsync(ReportKind kind, DateTime? fromLocal, DateTime? toLocal, Guid? departmentId, Guid? transactionId, bool arabic, int utcOffsetMinutes)
    {
        if (kind != ReportKind.Movement) Me.Demand(Permissions.ReportsView);
        var offset = TimeSpan.FromMinutes(Math.Clamp(utcOffsetMinutes, -840, 840));
        string L(string ar, string en) => arabic ? ar : en;
        string D(DateTime? d) => d is { } v ? (v + offset).ToString("yyyy-MM-dd HH:mm") : "";
        string Days(double? d) => d is { } v ? v.ToString("0.0") : "-";
        var today = (uow.Now + offset).Date;
        var fromDay = fromLocal?.Date ?? today.AddMonths(-1);
        var toDay = toLocal?.Date ?? today;
        // The chosen days are whole days in the user's time zone.
        var from = DateTime.SpecifyKind(fromDay - offset, DateTimeKind.Utc);
        var to = DateTime.SpecifyKind(toDay.AddDays(1) - offset, DateTimeKind.Utc);
        var (now, pending) = (uow.Now, WorkflowRules.Pending);
        var organisation = await settings.GetAsync(SettingsService.Organization);

        // Without reports.viewAll the figures cover the caller's own department only.
        var scope = Me.Has(Permissions.ReportsViewAll) ? departmentId : Me.DepartmentKey;
        var all = db.Transactions.AsNoTracking().Where(t => !t.IsDeleted && t.Status != TransactionStatus.Draft && (scope == null || t.DepartmentId == scope));
        var tx = all.Where(t => t.CreatedAt >= from && t.CreatedAt < to);
        var tk = db.Tasks.AsNoTracking().Where(k => k.SentAt != null && !k.Transaction.IsDeleted && (scope == null || k.ToDepartmentId == scope));
        var tasksInPeriod = tk.Where(k => k.SentAt >= from && k.SentAt < to);

        var rows = new List<IReadOnlyList<string>>();
        string title; string[] columns;
        switch (kind)
        {
            case ReportKind.ByDepartment:
                title = L("المعاملات حسب القسم", "Transactions by department");
                columns = [L("القسم", "Department"), L("الإجمالي", "Total"), L("المفتوحة", "Open"), L("المكتملة والمغلقة", "Completed / closed"), L("الملغاة", "Cancelled")];
                foreach (var g in await tx.GroupBy(t => t.Department.Name).Select(g => new
                {
                    g.Key, Total = g.Count(), Done = g.Count(t => t.Status == TransactionStatus.Completed || t.Status == TransactionStatus.Closed), Cancelled = g.Count(t => t.Status == TransactionStatus.Cancelled)
                }).OrderByDescending(x => x.Total).ToListAsync()) rows.Add([g.Key, $"{g.Total}", $"{g.Total - g.Done - g.Cancelled}", $"{g.Done}", $"{g.Cancelled}"]);
                break;
            case ReportKind.ByPeriod:
                title = L("المعاملات حسب الفترة الزمنية", "Transactions by period");
                columns = [L("الشهر", "Month"), L("المنشأة", "Created"), L("المغلقة", "Closed")];
                var created = await tx.Select(t => t.CreatedAt).ToListAsync();
                var closed = await all.Where(t => t.ClosedAt >= from && t.ClosedAt < to && t.Status == TransactionStatus.Closed).Select(t => t.ClosedAt!.Value).ToListAsync();
                string Month(DateTime d) => (d + offset).ToString("yyyy-MM");
                foreach (var m in created.Concat(closed).Select(Month).Distinct().Order()) rows.Add([m, $"{created.Count(d => Month(d) == m)}", $"{closed.Count(d => Month(d) == m)}"]);
                break;
            case ReportKind.CompletedTasks:
                title = L("المهام المكتملة", "Completed tasks");
                columns = [L("المعاملة", "Transaction"), L("المهمة", "Task"), L("من قسم", "From"), L("إلى قسم", "To"), L("الموظف", "Employee"), L("تاريخ الإرسال", "Sent"), L("تاريخ الإنجاز", "Completed"), L("المدة (يوم)", "Days")];
                foreach (var k in await tk.Where(k => k.Status == WorkTaskStatus.Accepted && k.CompletedAt >= from && k.CompletedAt < to).OrderBy(k => k.CompletedAt).Take(5000)
                    .Select(k => new { k.Transaction.Number, k.Title, From = k.FromDepartment.Name, To = k.ToDepartment.Name, Who = k.AssignedTo!.FullName ?? k.ReceivedBy!.FullName, k.SentAt, k.CompletedAt }).ToListAsync())
                    rows.Add([k.Number, k.Title, k.From, k.To, k.Who ?? "-", D(k.SentAt), D(k.CompletedAt), Days((k.CompletedAt - k.SentAt)?.TotalDays)]);
                break;
            case ReportKind.OverdueTasks:
                title = L("المهام المتأخرة", "Overdue tasks");
                columns = [L("المعاملة", "Transaction"), L("المهمة", "Task"), L("القسم المسؤول", "Department"), L("الموظف", "Employee"), L("تاريخ الاستحقاق", "Due"), L("التأخير (يوم)", "Days late")];
                foreach (var k in await tk.Where(k => k.DueAt < now && pending.Contains(k.Status)).OrderBy(k => k.DueAt).Take(5000)
                    .Select(k => new { k.Transaction.Number, k.Title, To = k.ToDepartment.Name, Who = k.AssignedTo!.FullName, k.DueAt }).ToListAsync())
                    rows.Add([k.Number, k.Title, k.To, k.Who ?? "-", D(k.DueAt), Days((now - k.DueAt)?.TotalDays)]);
                break;
            case ReportKind.DepartmentPerformance:
                title = L("أداء الأقسام", "Department performance");
                columns = [L("القسم", "Department"), L("المهام الواردة", "Received tasks"), L("المنجزة", "Completed"), L("المتأخرة حالياً", "Overdue now"), L("المعادة أو المرفوضة", "Returned / rejected"), L("نسبة الإنجاز", "Completion"), L("متوسط الإنجاز (يوم)", "Average days")];
                foreach (var g in (await tasksInPeriod.Select(k => new { k.ToDepartment.Name, k.Status, k.DueAt, k.SentAt, k.SubmittedAt }).ToListAsync()).GroupBy(k => k.Name).OrderBy(g => g.Key))
                {
                    var done = g.Where(k => k.Status == WorkTaskStatus.Accepted).ToList();
                    rows.Add([g.Key, $"{g.Count()}", $"{done.Count}", $"{g.Count(k => k.DueAt < now && pending.Contains(k.Status))}", $"{g.Count(k => k.Status is WorkTaskStatus.Returned or WorkTaskStatus.Rejected)}",
                        $"{100.0 * done.Count / g.Count():0}%", Days(done.Average(k => (k.SubmittedAt - k.SentAt)?.TotalDays))]);
                }
                break;
            case ReportKind.AverageDuration:
                title = L("متوسط مدة إنجاز المعاملات", "Average time to close");
                columns = [L("القسم", "Department"), L("المعاملات المغلقة", "Closed"), L("المتوسط (يوم)", "Average days"), L("الأقصر", "Shortest"), L("الأطول", "Longest")];
                foreach (var g in (await all.Where(t => t.Status == TransactionStatus.Closed && t.ClosedAt >= from && t.ClosedAt < to).Select(t => new { t.Department.Name, t.CreatedAt, t.ClosedAt }).ToListAsync()).GroupBy(t => t.Name).OrderBy(g => g.Key))
                {
                    var d = g.Select(t => (t.ClosedAt!.Value - t.CreatedAt).TotalDays).ToList();
                    rows.Add([g.Key, $"{d.Count}", Days(d.Average()), Days(d.Min()), Days(d.Max())]);
                }
                break;
            case ReportKind.OpenTransactions:
                title = L("المعاملات المفتوحة", "Open transactions");
                columns = [L("الرقم", "Number"), L("العنوان", "Title"), L("القسم", "Department"), L("الحالة", "Status"), L("بانتظار", "Waiting for"), L("تاريخ الإنشاء", "Created"), L("الاستحقاق", "Due")];
                foreach (var t in await tx.Where(t => t.Status != TransactionStatus.Closed && t.Status != TransactionStatus.Cancelled).OrderBy(t => t.CreatedAt).Take(5000)
                    .Select(t => new { t.Number, t.Title, Dept = t.Department.Name, t.Status, t.CreatedAt, t.DueAt, Waiting = t.Tasks.Where(k => pending.Contains(k.Status)).Select(k => k.ToDepartment.Name).ToList() }).ToListAsync())
                    rows.Add([t.Number, t.Title, t.Dept, Labels.Of(t.Status, arabic), string.Join(L("، ", ", "), t.Waiting.Distinct()), D(t.CreatedAt), D(t.DueAt)]);
                break;
            case ReportKind.Activity:
                title = L("سجل النشاطات", "Activity");
                Me.Demand(Permissions.AuditView);
                columns = [L("الوقت", "Time"), L("المستخدم", "User"), L("العملية", "Action"), L("الجهاز", "Computer"), L("النتيجة", "Result"), L("التفاصيل", "Details")];
                foreach (var l in await AuditVisible().Where(l => l.At >= from && l.At < to && (departmentId == null || l.DepartmentId == departmentId)).OrderBy(l => l.Id).Take(5000).ToListAsync())
                    rows.Add([D(l.At), l.UserName, Labels.Action(l.Action, arabic), l.Machine, l.Success ? L("نجاح", "OK") : L("فشل", "Failed"), l.Details ?? ""]);
                break;
            default:
                var t0 = await transactions.GetAsync(transactionId ?? throw AppException.Invalid("required", "'transactionId' is required."));
                title = L($"حركة المعاملة {t0.Number}", $"Movement of {t0.Number}");
                columns = [L("الوقت", "Time"), L("المستخدم", "User"), L("الإجراء", "Action"), L("التفاصيل", "Details")];
                foreach (var e in await transactions.TimelineAsync(t0.Id)) rows.Add([D(e.At), e.UserName, Labels.Action(e.Action, arabic), e.Details ?? ""]);
                return new(title, $"{organisation}  {t0.Title}".Trim(), columns, rows, arabic);
        }
        uow.Audit("report.view", details: kind.ToString());
        await db.SaveChangesAsync();
        var period = kind == ReportKind.OverdueTasks ? D(now) : L($"من {fromDay:yyyy-MM-dd} إلى {toDay:yyyy-MM-dd}", $"{fromDay:yyyy-MM-dd} to {toDay:yyyy-MM-dd}");
        return new(title, string.IsNullOrEmpty(organisation) ? period : $"{organisation} | {period}", columns, rows, arabic);
    }
}
