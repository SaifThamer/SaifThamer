using System.Collections.Concurrent;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Server;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static InternalWorkflow.Tests.Extensions;

namespace InternalWorkflow.Tests;

public class WorkflowTests(ServerFixture f) : IClassFixture<ServerFixture>
{
    /// <summary>The thirteen steps of the operating scenario in section 2 of the specification.</summary>
    [Fact]
    public async Task Complete_scenario_from_operations_through_gis_and_design()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), gis = await f.LoginAsync("gis.employee"), dsn = await f.LoginAsync("dsn.employee"), fin = await f.LoginAsync("fin.employee");
        await using var live = new EventsClient(gis);
        var received = new ConcurrentQueue<NotificationDto>();
        live.Notification += received.Enqueue;
        await live.StartAsync();

        var t = await ops.PostAsync<TransactionDetails>("transactions", new CreateTransaction(Guid.CreateVersion7(), "إنشاء شبكة مياه في حي السلام", "ك/123", "تفاصيل", Priority.High, DateTime.UtcNow.AddDays(20), false));
        Assert.Matches(@"^\d{4}-\d{6}$", t.Number);
        Assert.Equal(TransactionStatus.New, t.Status);
        await ops.UploadFileAsync(t.Id, f.TempFile("كتاب رسمي.pdf", "%PDF-1.7 letter"));
        await gis.LoadAsync(t.Id).FailsAsync("not_found");                       // not involved yet

        await ops.SendTaskAsync(t.Id, Task("عمل خارطة", f.Dept["GIS"]), Task("إعداد التصميم", f.Dept["DSN"], step: 2));
        Assert.Equal(TransactionStatus.Sent, (await ops.LoadAsync(t.Id)).Status);
        await WaitAsync(() => received.Any(n => n.Type == NotificationType.TaskReceived && n.TransactionId == t.Id));
        await dsn.LoadAsync(t.Id).FailsAsync("not_found");                       // the second step has not started

        var view = await gis.LoadAsync(t.Id);
        var map = Assert.Single(view.Tasks);                                      // GIS is not told about the later step
        Assert.Contains(TaskActions.Receive, map.Actions);
        Assert.Single((await gis.GetAsync<WorkspaceDto>($"transactions/{t.Id}/files")).Files);
        await gis.DoAsync(map.Id, "الخارطة مرفقة");
        await gis.UploadFileAsync(t.Id, f.TempFile("خارطة.geojson", "{\"type\":\"FeatureCollection\"}"));

        await gis.ActAsync(map.Id, TaskActions.Accept).FailsAsync("action_not_allowed"); // nobody approves their own work
        await ops.ActAsync(map.Id, TaskActions.Return).FailsAsync("reason_required");
        await ops.ActAsync(map.Id, TaskActions.Return, "ينقص المقياس");
        Assert.Equal(TransactionStatus.NeedsCompletion, (await ops.LoadAsync(t.Id)).Status);
        await gis.ActAsync(map.Id, TaskActions.Start);
        await gis.ActAsync(map.Id, TaskActions.Submit, "أضيف المقياس");
        await ops.ActAsync(map.Id, TaskActions.Accept);

        var design = (await dsn.LoadAsync(t.Id)).Tasks.Single(k => k.Title == "إعداد التصميم");
        Assert.Equal(WorkTaskStatus.Sent, design.Status);
        await ops.PostAsync<TransactionDetails>($"transactions/{t.Id}/close", new ReasonRequest(null)).FailsAsync("open_tasks");
        await dsn.DoAsync(design.Id);
        await ops.ActAsync(design.Id, TaskActions.Accept);
        Assert.Equal(TransactionStatus.Completed, (await ops.LoadAsync(t.Id)).Status);
        Assert.Equal(TransactionStatus.Closed, (await ops.PostAsync<TransactionDetails>($"transactions/{t.Id}/close", new ReasonRequest("أنجزت"))).Status);

        await gis.PostAsync($"transactions/{t.Id}/notes", new AddNote(Guid.CreateVersion7(), "متأخر", null)).FailsAsync("transaction_closed");
        await fin.LoadAsync(t.Id).FailsAsync("not_found");
        var actions = (await ops.GetAsync<List<TimelineEntry>>($"transactions/{t.Id}/timeline")).Select(e => e.Action).ToList();
        foreach (var a in new[] { "transaction.create", "file.upload", "transaction.send", "task.receive", "task.start", "task.submit", "task.return", "task.accept", "transaction.close" }) Assert.Contains(a, actions);
    }

    [Fact]
    public async Task Parallel_tasks_finish_together_even_when_accepted_at_the_same_moment()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), ops2 = await f.LoginAsync("ops.employee"), gis = await f.LoginAsync("gis.employee"), dsn = await f.LoginAsync("dsn.employee");
        for (var round = 0; round < 5; round++)
        {
            var t = await ops.NewTransactionAsync("توازي " + round);
            NewTask a = Task("أ", f.Dept["GIS"]), b = Task("ب", f.Dept["DSN"]), last = Task("ج", f.Dept["GIS"], 2);
            await ops.SendTaskAsync(t.Id, a, b, last);
            await System.Threading.Tasks.Task.WhenAll(gis.DoAsync(a.Id), dsn.DoAsync(b.Id));
            await System.Threading.Tasks.Task.WhenAll(ops.ActAsync(a.Id, TaskActions.Accept), ops2.ActAsync(b.Id, TaskActions.Accept));
            Assert.Equal(WorkTaskStatus.Sent, (await ops.LoadAsync(t.Id)).Tasks.Single(k => k.Id == last.Id).Status);
        }
    }

    [Fact]
    public async Task Rejection_resend_assignment_and_cancel()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), boss = await f.LoginAsync("gis.manager"), gis = await f.LoginAsync("gis.employee");
        var t = await ops.NewTransactionAsync("رفض");
        var k = Task("مهمة", f.Dept["GIS"]);
        await ops.SendTaskAsync(t.Id, k);
        await gis.ActAsync(k.Id, TaskActions.Reject).FailsAsync("reason_required");
        await gis.ActAsync(k.Id, TaskActions.Reject, "ليست من اختصاصنا");
        Assert.Equal(TransactionStatus.NeedsCompletion, (await ops.LoadAsync(t.Id)).Status);
        await ops.ActAsync(k.Id, TaskActions.Resend, "بل من اختصاصكم");
        await boss.ActAsync(k.Id, TaskActions.Assign, user: f.User["ops.employee"]).FailsAsync("assignee");
        await boss.ActAsync(k.Id, TaskActions.Assign, user: f.User["gis.manager"]);
        Assert.DoesNotContain(TaskActions.Submit, (await gis.LoadAsync(t.Id)).Tasks.Single().Actions);
        await gis.ActAsync(k.Id, TaskActions.Assign, user: f.User["gis.employee"]).FailsAsync("action_not_allowed");
        await boss.ActAsync(k.Id, TaskActions.Assign, user: f.User["gis.employee"]);
        Assert.Contains((await gis.GetAsync<PagedResult<TaskDto>>("tasks?scope=Mine&openOnly=true&overdueOnly=false&page=1&size=50")).Items, x => x.Id == k.Id);
        await ops.ActAsync(k.Id, TaskActions.Cancel, "لم تعد مطلوبة");
        Assert.Equal(TransactionStatus.New, (await ops.LoadAsync(t.Id)).Status);
    }

    [Fact]
    public async Task Repeating_a_request_creates_nothing_twice()
    {
        var ops = await f.LoginAsync("ops.manager");
        var create = new CreateTransaction(Guid.CreateVersion7(), "تكرار", null, null, Priority.Normal, null, false);
        var all = await System.Threading.Tasks.Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ops.PostAsync<TransactionDetails>("transactions", create)));
        Assert.Single(all.Select(x => x.Number).Distinct());
        var send = new SendTasks([Task("مرة", f.Dept["GIS"])]);
        var note = new AddNote(Guid.CreateVersion7(), "ملاحظة", null);
        for (var i = 0; i < 2; i++) { await ops.PostAsync($"transactions/{create.Id}/tasks", send); await ops.PostAsync($"transactions/{create.Id}/notes", note); }
        var t = await ops.LoadAsync(create.Id);
        Assert.Single(t.Tasks); Assert.Single(t.Notes);
    }

    [Fact]
    public async Task Twenty_computers_work_at_the_same_time()
    {
        var clients = new List<ApiClient>(); var events = new List<EventsClient>(); var pushes = 0;
        for (var i = 0; i < 20; i++)
        {
            var c = await f.LoginAsync(i % 2 == 0 ? "ops.employee" : "gis.employee", machine: $"PC-{i:00}");
            var e = new EventsClient(c); e.TransactionChanged += _ => Interlocked.Increment(ref pushes);
            await e.StartAsync(); clients.Add(c); events.Add(e);
        }
        Assert.True((await f.Admin.GetAsync<ServerStatusDto>("admin/status")).ConnectedDevices >= 20);
        var big = f.TempFile("big.txt", new string('x', 5_000_000));
        var numbers = new ConcurrentBag<string>();
        await System.Threading.Tasks.Task.WhenAll(clients.Select(async (c, i) =>
        {
            for (var n = 0; n < 5; n++)
            {
                var t = await c.NewTransactionAsync($"معاملة {i}-{n}");
                numbers.Add(t.Number);
                await c.SendTaskAsync(t.Id, Task("عمل", f.Dept["DSN"]));
                if (n == 0) await c.UploadFileAsync(t.Id, big);
                await c.PostAsync<PagedResult<TransactionListItem>>("transactions/search", new TransactionQuery { Text = "معاملة" });
            }
        }));
        Assert.Equal(100, numbers.Distinct().Count());
        await WaitAsync(() => pushes > 100);
        foreach (var e in events) await e.DisposeAsync();
    }

    [Fact]
    public async Task Search_finds_spelling_variants_filters_and_respects_permissions()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), fin = await f.LoginAsync("fin.employee");
        var t = await ops.PostAsync<TransactionDetails>("transactions", new CreateTransaction(Guid.CreateVersion7(), "إحالة أعمال الصيانة", "ص-77%", null, Priority.Urgent, null, false));
        await ops.UploadFileAsync(t.Id, f.TempFile("مخطط.dxf", "0\nSECTION"));
        await ops.PostAsync($"transactions/{t.Id}/notes", new AddNote(Guid.CreateVersion7(), "يراجع المهندس أحمد", null));
        async Task<bool> Finds(ApiClient c, TransactionQuery q) => (await c.PostAsync<PagedResult<TransactionListItem>>("transactions/search", q with { PageSize = 200 })).Items.Any(i => i.Id == t.Id);
        foreach (var q in new TransactionQuery[] { new() { Text = "احاله اعمال" }, new() { Text = "77%" }, new() { Text = "احمد" }, new() { Text = t.Number }, new() { Text = "مخطط" }, new() { FileExtension = ".dxf" },
                     new() { Priority = Priority.Urgent, DepartmentId = f.Dept["OPS"] }, new() { UserId = f.User["ops.manager"], From = DateTime.UtcNow.AddDays(-1), To = DateTime.UtcNow.AddDays(1) } })
            Assert.True(await Finds(ops, q), q.ToString());
        Assert.False(await Finds(ops, new() { Text = "7_%" }));
        Assert.False(await Finds(ops, new() { Status = TransactionStatus.Closed }));
        Assert.False(await Finds(fin, new() { Text = "احاله" }));
    }

    [Fact]
    public async Task Drafts_stay_inside_and_stale_edits_are_refused()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), reader = await f.LoginAsync("ops.reader");
        var t = await ops.NewTransactionAsync("مسودة", draft: true);
        await f.Admin.LoadAsync(t.Id).FailsAsync("not_found");
        t = await ops.PostAsync<TransactionDetails>($"transactions/{t.Id}/issue", null);
        await f.Admin.LoadAsync(t.Id);
        UpdateTransaction Edit(string title, uint v) => new(title, null, null, Priority.Normal, null, v);
        await ops.PutAsync<TransactionDetails>($"transactions/{t.Id}", Edit("عنوان جديد", t.Version));
        await ops.PutAsync<TransactionDetails>($"transactions/{t.Id}", Edit("عنوان قديم", t.Version)).FailsAsync("concurrency");
        var r = await reader.LoadAsync(t.Id);
        Assert.False(r.Can.Edit || r.Can.Send || r.Can.AddFiles || r.Can.AddNotes);
        await reader.PutAsync<TransactionDetails>($"transactions/{t.Id}", Edit("x", r.Version)).FailsAsync("forbidden");
        await ops.PostAsync($"transactions/{t.Id}/delete", new ReasonRequest("سبب")).FailsAsync("forbidden");
        await f.Admin.PostAsync($"transactions/{t.Id}/delete", new ReasonRequest(null)).FailsAsync("required");
        await f.Admin.PostAsync($"transactions/{t.Id}/delete", new ReasonRequest("مكررة"));
        await ops.LoadAsync(t.Id).FailsAsync("not_found");
        Assert.True(await f.DbAsync(db => db.Transactions.AnyAsync(x => x.Id == t.Id && x.IsDeleted && x.DeleteReason == "مكررة")));
    }

    [Fact]
    public async Task Template_builds_the_route_with_due_dates()
    {
        var ops = await f.LoginAsync("ops.manager");
        var id = await ops.PostAsync<Guid>("templates", new SaveTemplate("مسار الخرائط", null, f.Dept["OPS"], true,
            [new(1, "خارطة", null, f.Dept["GIS"], null, null, 3, Priority.High), new(2, "تصميم", null, f.Dept["DSN"], null, null, 5, Priority.Normal)]));
        Assert.DoesNotContain(await (await f.LoginAsync("gis.manager")).GetAsync<List<TemplateDto>>("templates?all=true"), x => x.Id == id);
        var t = await ops.NewTransactionAsync("من قالب");
        var apply = new ApplyTemplate(Guid.CreateVersion7(), id);
        await ops.PostAsync($"transactions/{t.Id}/template", apply); await ops.PostAsync($"transactions/{t.Id}/template", apply);
        var tasks = (await ops.LoadAsync(t.Id)).Tasks;
        Assert.Equal([WorkTaskStatus.Sent, WorkTaskStatus.Waiting], tasks.Select(k => k.Status));
        Assert.InRange((tasks[0].DueAt!.Value - DateTime.UtcNow).TotalDays, 2.9, 3.1);
        Assert.Null(tasks[1].DueAt);
    }

    [Fact]
    public async Task Deadline_notices_are_sent_once()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), dsn = await f.LoginAsync("dsn.employee");
        var t = await ops.NewTransactionAsync("مواعيد");
        await ops.SendTaskAsync(t.Id, Task("قريبة", f.Dept["DSN"], due: DateTime.UtcNow.AddHours(3)), Task("متأخرة", f.Dept["DSN"], due: DateTime.UtcNow.AddHours(-1)));
        var jobs = f.App.Services.GetRequiredService<Scheduler>();
        await jobs.TickAsync(default); await jobs.TickAsync(default);
        var mine = (await dsn.GetAsync<NotificationList>("notifications?unreadOnly=true")).Items.Where(n => n.TransactionId == t.Id).ToList();
        Assert.Single(mine, n => n.Type == NotificationType.DueSoon); Assert.Single(mine, n => n.Type == NotificationType.Overdue);
        Assert.Contains((await ops.GetAsync<NotificationList>("notifications?unreadOnly=true")).Items, n => n.TransactionId == t.Id && n.Type == NotificationType.Overdue);
    }

    [Fact]
    public async Task Chat_is_private_ordered_and_shows_read_state()
    {
        ApiClient ops = await f.LoginAsync("ops.employee"), gis = await f.LoginAsync("gis.employee"), fin = await f.LoginAsync("fin.employee");
        await using var live = new EventsClient(gis);
        MessageDto? pushed = null; live.Message += m => pushed = m;
        await live.StartAsync();
        var start = new StartConversation(Guid.CreateVersion7(), ConversationType.Direct, null, [f.User["gis.employee"]], null, null);
        var id = await ops.PostAsync<Guid>("conversations", start);
        Assert.Equal(id, await gis.PostAsync<Guid>("conversations", new StartConversation(Guid.CreateVersion7(), ConversationType.Direct, null, [f.User["ops.employee"]], null, null)));
        var a = await ops.UploadAsync<AttachmentDto>($"conversations/{id}/attachments?attachmentId={Guid.CreateVersion7()}&name=note.txt", f.TempFile("note.txt", "مرفق"));
        var send = new SendMessage(Guid.CreateVersion7(), "أهلاً", [a.Id]);
        await ops.PostAsync<MessageDto>($"conversations/{id}/messages", send); await ops.PostAsync<MessageDto>($"conversations/{id}/messages", send);
        await WaitAsync(() => pushed?.Text == "أهلاً");
        Assert.Equal(1, (await gis.GetAsync<List<ConversationDto>>("conversations")).Single(c => c.Id == id).Unread);
        Assert.False(Assert.Single(await ops.GetAsync<List<MessageDto>>($"conversations/{id}/messages")).IsRead);
        await gis.PostAsync($"conversations/{id}/read", null);
        Assert.True((await ops.GetAsync<List<MessageDto>>($"conversations/{id}/messages?text=اهلا")).Single().IsRead);
        Assert.Equal(0, (await gis.GetAsync<List<ConversationDto>>("conversations")).Single(c => c.Id == id).Unread);

        await fin.GetAsync<List<MessageDto>>($"conversations/{id}/messages").FailsAsync("not_found");
        await fin.DownloadAsync($"attachments/{a.Id}", Path.Combine(f.Folder, "stolen")).FailsAsync("not_found");
        await f.Admin.GetAsync<List<MessageDto>>($"conversations/{id}/messages").FailsAsync("not_found");
        var depts = await ops.PostAsync<Guid>("conversations", new StartConversation(Guid.CreateVersion7(), ConversationType.Departments, null, null, f.Dept["GIS"], null));
        await gis.PostAsync<MessageDto>($"conversations/{depts}/messages", new SendMessage(Guid.CreateVersion7(), "بين القسمين", null));
        await fin.GetAsync<List<MessageDto>>($"conversations/{depts}/messages").FailsAsync("not_found");
        var t = await ops.NewTransactionAsync("محادثة");
        await gis.PostAsync<Guid>("conversations", new StartConversation(Guid.CreateVersion7(), ConversationType.Transaction, null, null, null, t.Id)).FailsAsync("not_found");
    }

    [Fact]
    public async Task Reports_render_in_every_format()
    {
        var ops = await f.LoginAsync("ops.manager");
        var t = await ops.NewTransactionAsync("تقرير المشروع GIS رقم 5 (تجريبي)");
        await ops.SendTaskAsync(t.Id, Task("متأخرة", f.Dept["GIS"], due: DateTime.UtcNow.AddDays(-2)));
        Directory.CreateDirectory(Path.Combine(f.Folder, "reports"));
        foreach (var kind in Enum.GetValues<ReportKind>())
            foreach (var (format, magic) in new[] { ("pdf", "%PDF"), ("xlsx", "PK") })
            {
                var path = Path.Combine(f.Folder, "reports", $"{kind}.{format}");
                await f.Admin.DownloadAsync($"reports/{kind}?format={format}&arabic=true&offset=180&transactionId={t.Id}", path);
                Assert.StartsWith(magic, File.ReadAllText(path));
                if (Environment.GetEnvironmentVariable("IW_TEST_KEEP") is { } keep) File.Copy(path, Path.Combine(Directory.CreateDirectory(keep).FullName, Path.GetFileName(path)), true);
            }
        Assert.Contains((await f.Admin.GetAsync<ReportTable>("reports/OverdueTasks?format=json&arabic=true&offset=0")).Rows, r => r[0] == t.Number);
        // A department manager gets figures for that department only, whatever is asked for.
        var own = await ops.GetAsync<ReportTable>($"reports/ByDepartment?format=json&arabic=true&offset=0&departmentId={f.Dept["GIS"]}");
        Assert.Equal("قسم التشغيل", Assert.Single(own.Rows)[0]);
        Assert.Equal("manager", (await ops.GetAsync<DashboardDto>("dashboard")).Kind);
        Assert.Equal("employee", (await (await f.LoginAsync("gis.employee")).GetAsync<DashboardDto>("dashboard")).Kind);
    }

    public static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await System.Threading.Tasks.Task.Delay(50);
        Assert.True(condition());
    }
}
