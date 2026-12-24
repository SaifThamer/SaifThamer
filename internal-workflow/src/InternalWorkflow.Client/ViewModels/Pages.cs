using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

public sealed record Tile(string Label, int Value, string Tone, string Target, string Icon = "I.folder");
public sealed record Bar(string Label, int Value, double Share);

public sealed partial class DashboardPage(Shell shell) : Page(shell)
{
    public override string Title => L.F("d.welcome", S.User.FullName);
    const int Shown = 8;
    /// <summary>Work that this person can move forward now, each with the one button that does it.</summary>
    [ObservableProperty] public partial IReadOnlyList<TaskAction> Todo { get; set; } = [];
    [ObservableProperty] public partial string TodoText { get; set; } = "";
    [ObservableProperty] public partial bool NothingToDo { get; set; }
    [ObservableProperty] public partial bool ShowNumbers { get; set; }
    public bool CanCreate => TransactionListPage.MayCreate(S);
    [ObservableProperty] public partial IReadOnlyList<Tile> Tiles { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Tile> Totals { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Bar> ByStatus { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Bar> ByDepartment { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Bar> ByDay { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<TimelineEntry> Recent { get; set; } = [];
    [ObservableProperty] public partial bool HasDepartments { get; set; }

    protected override async Task FetchAsync()
    {
        var numbers = Api.GetAsync<DashboardDto>("dashboard");
        Task<PagedResult<TaskDto>> Tasks(TaskScope scope) => Api.GetAsync<PagedResult<TaskDto>>($"tasks?scope={scope}&openOnly=true&overdueOnly=false&page=1&size=100", background: true);
        var received = Tasks(TaskScope.Department); var sent = Tasks(TaskScope.Sent);
        await Task.WhenAll(numbers, received, sent);
        var d = numbers.Result;
        // Late work first, then by due date. The two lists meet when a department sends a task to itself.
        var todo = received.Result.Items.Concat(sent.Result.Items).DistinctBy(t => t.Id).Select(TaskAction.Next).OfType<TaskAction>()
            .OrderByDescending(a => a.Task.IsOverdue).ThenBy(a => a.Task.DueAt ?? DateTime.MaxValue).ThenBy(a => a.Task.CreatedAt).ToList();
        Todo = [.. todo.Take(Shown)]; NothingToDo = todo.Count == 0; TodoText = todo.Count > Shown ? L.F("d.todo.more", todo.Count - Shown) : "";
        Tiles =
        [
            new(L.T("d.mytasks"), d.MyTasks, d.MyTasks > 0 ? "Info" : "Quiet", "tasks", "I.tasks"), new(L.T("d.overdue"), d.OverdueTasks, d.OverdueTasks > 0 ? "Bad" : "Quiet", "tasks", "I.clock"),
            new(L.T("d.incoming"), d.Incoming, d.Incoming > 0 ? "Info" : "Quiet", "inbox", "I.inbox"), new(L.T("d.unread"), d.UnreadNotifications, d.UnreadNotifications > 0 ? "Warn" : "Quiet", "notifications", "I.bell")
        ];
        Totals =
        [
            new(L.T("d.total"), d.Total, "Quiet", "search"), new(L.T("d.new"), d.New, "Quiet", "search"), new(L.T("d.outgoing"), d.Outgoing, "Quiet", "outbox"),
            new(L.T("d.progress"), d.InProgress, "Quiet", "search"), new(L.T("d.completed"), d.CompletedTasks, "Quiet", "tasks")
        ];
        ByStatus = Bars(d.ByStatus.Select(p => p with { Label = Labels.Of(Enum.Parse<TransactionStatus>(p.Label), L.Arabic) }));
        ByDepartment = Bars(d.ByDepartment); HasDepartments = d.Kind != "employee" && d.ByDepartment.Count > 0;
        ByDay = Bars(d.ByDay);
        Recent = d.Recent;
    }
    static Bar[] Bars(IEnumerable<ChartPoint> points) { var l = points.ToList(); var max = Math.Max(1, l.Select(p => p.Value).DefaultIfEmpty().Max()); return [.. l.Select(p => new Bar(p.Label, p.Value, (double)p.Value / max))]; }
    [RelayCommand] async Task Act(TaskAction a) { if (await Shell.ActAsync(a.Task, a.Action)) await LoadAsync(); }
    [RelayCommand] void OpenTask(TaskAction a) => Shell.OpenTransaction(a.Task.TransactionId);
    [RelayCommand] void AllTasks() => Shell.Open("tasks");
    [RelayCommand] void New() => TransactionListPage.Create(Shell);
    [RelayCommand] void OpenTile(Tile t) => Shell.Open(t.Target);
    public override void OnTransactionChanged(Guid id) => _ = LoadAsync();
}

public sealed partial class TransactionListPage : PagedPage<TransactionListItem>
{
    public override string Title => L.T("nav.mine");
    public bool CanCreate => MayCreate(S);
    public static bool MayCreate(AppState s) => s.Has(Permissions.TransactionsCreate) && s.User.DepartmentId is not null;
    public Option[] Boxes { get; } = [new(TransactionBox.All, L.T("box.all")), new(TransactionBox.Mine, L.T("box.mine")), new(TransactionBox.Inbox, L.T("box.inbox")), new(TransactionBox.Outbox, L.T("box.outbox"))];
    [ObservableProperty] public partial Option Box { get; set; }
    public Option[] Statuses { get; } = AppState.Statuses();
    public Option[] Priorities { get; } = AppState.Priorities(true);
    public Option[] Departments { get; }
    public Option[] Users { get; }
    public Option[] Sorts { get; } =
        [new("updated", L.T("t.updated")), new("created", L.T("t.created")), new("due", L.T("t.due")), new("priority", L.T("t.priority")), new("number", L.T("t.number")), new("title", L.T("t.title"))];
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial Option Status { get; set; }
    [ObservableProperty] public partial Option Priority { get; set; }
    [ObservableProperty] public partial Option Department { get; set; }
    [ObservableProperty] public partial Option Section { get; set; } = null!;
    [ObservableProperty] public partial Option[] Sections { get; set; } = [];
    [ObservableProperty] public partial Option User { get; set; }
    [ObservableProperty] public partial DateTime? From { get; set; }
    [ObservableProperty] public partial DateTime? To { get; set; }
    [ObservableProperty] public partial string Extension { get; set; } = "";
    [ObservableProperty] public partial bool OverdueOnly { get; set; }
    [ObservableProperty] public partial Option Sort { get; set; }
    [ObservableProperty] public partial bool Ascending { get; set; }
    [ObservableProperty] public partial bool ShowFilters { get; set; }

    public TransactionListPage(Shell shell, TransactionBox box) : base(shell)
    {
        Box = Boxes.First(b => Equals(b.Value, box));
        Departments = S.DepartmentOptions(true); Users = S.UserOptions(null, true, L.T("all"));
        (Status, Priority, Department, User, Sort) = (Statuses[0], Priorities[0], Departments[0], Users[0], Sorts[0]);
    }
    partial void OnDepartmentChanged(Option value) { Sections = S.SectionOptions((Guid?)value?.Value, L.T("all")); Section = Sections[0]; }
    // Choosing a filter searches at once; typing waits for Enter or the button.
    partial void OnBoxChanged(Option value) => Requery();
    partial void OnStatusChanged(Option value) => Requery();
    partial void OnPriorityChanged(Option value) => Requery();
    partial void OnSectionChanged(Option value) => Requery();
    partial void OnUserChanged(Option value) => Requery();
    partial void OnFromChanged(DateTime? value) => Requery();
    partial void OnToChanged(DateTime? value) => Requery();
    partial void OnOverdueOnlyChanged(bool value) => Requery();
    partial void OnSortChanged(Option value) => Requery();
    partial void OnAscendingChanged(bool value) => Requery();
    bool _started, _quiet;
    void Requery() { if (_started && !_quiet) _ = FromStart(); }

    protected override Task<PagedResult<TransactionListItem>> QueryAsync(int page)
    {
        _started = true;
        return Api.PostAsync<PagedResult<TransactionListItem>>("transactions/search", new TransactionQuery
        {
            Box = (TransactionBox)(Box?.Value ?? TransactionBox.All), Text = Text, Status = (TransactionStatus?)Status?.Value, Priority = (Priority?)Priority?.Value, DepartmentId = (Guid?)Department?.Value, SectionId = (Guid?)Section?.Value, UserId = (Guid?)User?.Value,
            From = From?.Date.ToUniversalTime(), To = To?.Date.AddDays(1).ToUniversalTime(), FileExtension = Extension, OverdueOnly = OverdueOnly, Sort = (string?)Sort?.Value, Ascending = Ascending, Page = page, PageSize = PageSize
        }, retry: true);
    }
    [RelayCommand]
    Task Clear()
    {
        _quiet = true;
        (Text, Extension, From, To, OverdueOnly) = ("", "", null, null, false);
        (Status, Priority, Department, User) = (Statuses[0], Priorities[0], Departments[0], Users[0]);
        _quiet = false;
        return FromStart();
    }
    [RelayCommand] void OpenItem(TransactionListItem t) => Shell.OpenTransaction(t.Id);
    [RelayCommand] void Open() { if (Selected is { } t) Shell.OpenTransaction(t.Id); }
    [RelayCommand] void New() => Create(Shell);
    public override void OnTransactionChanged(Guid id) => _ = LoadAsync();

    public static void Create(Shell shell)
    {
        // One id for the whole dialog: pressing the button again after a lost reply cannot create a second transaction.
        var id = Guid.CreateVersion7(); var run = Guid.CreateVersion7();
        var s = shell.State; var api = s.Api;
        string[] files = []; ApiException? unsent = null;
        var canSend = s.Has(Permissions.TransactionsSend);
        List<Field> fields = [new("title", L.T("t.title")) { Required = true }];
        if (canSend) { fields.Add(new("to", L.T("t.to"), FieldKind.Choice) { Options = s.DepartmentOptions(true, L.T("t.to.later")) }); fields.Add(new("what", L.T("t.what"), FieldKind.Multiline)); }
        if (s.Has(Permissions.FilesAdd)) fields.Add(new("files", L.T("t.attach"), FieldKind.Files));
        fields.AddRange(
        [
            new("due", L.T("t.due"), FieldKind.Date) { Extra = true }, new("priority", L.T("t.priority"), FieldKind.Choice) { Extra = true, Options = AppState.Priorities(), Value = InternalWorkflow.Shared.Priority.Normal },
            new("book", L.T("t.book")) { Extra = true }, new("description", L.T("t.description"), FieldKind.Multiline) { Extra = true }, new("draft", L.T("t.draft"), FieldKind.Check) { Extra = true }
        ]);
        if (!shell.Dialogs.Form(L.T("t.new"), fields, async v =>
        {
            var to = canSend ? v.Id("to") : null; var what = canSend ? v.Optional("what") : null; var priority = (Priority)v.Raw("priority")!; var due = v.DueDate("due");
            if (v.Check("draft") && to is not null) throw new FormProblem(L.T("t.draft.unsent"));
            if (what is not null && to is null) throw new FormProblem(L.T("t.to.missing"));
            await api.PostAsync("transactions", new CreateTransaction(id, v.Text("title"), v.Optional("book"), v.Optional("description"), priority, due, v.Check("draft")), retry: true);
            if (s.Has(Permissions.FilesAdd)) files = (string[])v.Raw("files")!;
            // The transaction exists from here on, so a problem with sending is reported on its page, where sending can be repeated.
            if (to is { } department) try { await api.PostAsync($"transactions/{id}/tasks", new SendTasks([new(run, v.Text("title").Trim(), what, department, null, null, priority, due)]), retry: true); } catch (ApiException e) { unsent = e; }
        }, L.T("t.create"))) return;
        shell.OpenTransaction(id);
        _ = FinishAsync();
        async Task FinishAsync()
        {
            if (unsent is not null) shell.Dialogs.Error(L.T("t.notsent") + "\n" + L.Error(unsent)); else shell.Toast(L.T("done"));
            if (files.Length > 0) { await shell.Files.UploadAsync(id, null, files, []); if (shell.Current is TransactionPage page) await page.LoadAsync(); }
        }
    }
}

public sealed partial class TasksPage : PagedPage<TaskDto>
{
    public override string Title => L.T("nav.tasks");
    public Option[] Scopes { get; }
    [ObservableProperty] public partial Option Scope { get; set; }
    [ObservableProperty] public partial bool OpenOnly { get; set; } = true;
    [ObservableProperty] public partial bool OverdueOnly { get; set; }
    public TasksPage(Shell shell) : base(shell)
    {
        Scopes = [new(TaskScope.Department, L.T("k.scope.department")), new(TaskScope.Mine, L.T("k.scope.mine")), new(TaskScope.Sent, L.T("k.scope.sent"))];
        Scope = Scopes[0];
    }
    partial void OnScopeChanged(Option value) => _ = FromStart();
    partial void OnOpenOnlyChanged(bool value) => _ = FromStart();
    partial void OnOverdueOnlyChanged(bool value) => _ = FromStart();
    protected override Task<PagedResult<TaskDto>> QueryAsync(int page) =>
        Api.GetAsync<PagedResult<TaskDto>>($"tasks?scope={Scope.Value}&openOnly={OpenOnly}&overdueOnly={OverdueOnly}&page={page}&size={PageSize}");
    [RelayCommand] async Task Act(TaskAction a) { if (await Shell.ActAsync(a.Task, a.Action)) await LoadAsync(); }
    [RelayCommand] void OpenTask(TaskDto t) => Shell.OpenTransaction(t.TransactionId);
    public override void OnTransactionChanged(Guid id) => _ = LoadAsync();
}

/// <summary>A button on a task card.</summary>
public sealed record TaskAction(TaskDto Task, string Action)
{
    /// <summary>Receive and start in one step.</summary>
    public const string Begin = "begin";
    public string Text => L.T("a." + Action);
    public bool IsMain => Action is Begin or TaskActions.Accept or TaskActions.Start or TaskActions.Submit or TaskActions.Resend;
    /// <summary>The step that moves the task forward, if this person is the one to take it.</summary>
    public static TaskAction? Next(TaskDto t) => t.Actions.Contains(TaskActions.Receive) ? new(t, Begin) : t.Actions.Select(a => new TaskAction(t, a)).FirstOrDefault(a => a.IsMain);
    /// <summary>What is worth a button: the next step, and the decisions that belong next to it. The rest is in a menu.</summary>
    public static (TaskAction[] Buttons, TaskAction[] Menu) Split(TaskDto t)
    {
        var next = Next(t);
        var others = t.Actions.Where(a => a != next?.Action).Select(a => new TaskAction(t, a)).ToLookup(a => a.Action is TaskActions.Assign or TaskActions.Return);
        return ([.. next is null ? [] : new[] { next }, .. others[true]], [.. others[false]]);
    }
}
public sealed class TaskActionsConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type t, object? p, System.Globalization.CultureInfo c) => value is not TaskDto k ? Array.Empty<TaskAction>() : t == typeof(System.Windows.Visibility) ? TaskAction.Split(k).Menu.Length > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed : p as string == "menu" ? TaskAction.Split(k).Menu : TaskAction.Split(k).Buttons;
    public object ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => System.Windows.Data.Binding.DoNothing;
}

public sealed record EditItem(EditSession Session, string State, string Tone) { public string Name => Session.Name; }

public sealed partial class WorkspacePage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.workspace");
    [ObservableProperty] public partial IReadOnlyList<EditItem> Edits { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<TransactionListItem> Recent { get; set; } = [];
    public static IReadOnlyList<EditItem> Describe(AppState s) => [.. s.Edits.Open.OrderBy(e => e.Name).Select(e => e.LockLost ? new EditItem(e, L.T("w.locklost"), "Bad") : s.Edits.HasChanges(e) ? new EditItem(e, L.T("w.changed"), "Warn") : new EditItem(e, L.T("w.unchanged"), "Quiet"))];
    protected override async Task FetchAsync()
    {
        Edits = Describe(S);
        Recent = (await Api.PostAsync<PagedResult<TransactionListItem>>("transactions/search", new TransactionQuery { PageSize = 25 }, retry: true)).Items;
    }
    [RelayCommand] void OpenDocument(EditItem e) => Shell.Files.OpenEdit(e.Session);
    [RelayCommand] async Task SaveEdit(EditItem e) { await Shell.Files.SaveEditAsync(e.Session, false); await LoadAsync(); }
    [RelayCommand] async Task FinishEdit(EditItem e) { await Shell.Files.SaveEditAsync(e.Session, true); await LoadAsync(); }
    [RelayCommand] async Task DiscardEdit(EditItem e) { await Shell.Files.DiscardAsync(e.Session); await LoadAsync(); }
    [RelayCommand] void OpenTransaction(EditItem e) => Shell.OpenTransaction(e.Session.TransactionId, "files");
    [RelayCommand] void OpenRecent(TransactionListItem t) => Shell.OpenTransaction(t.Id, "files");
}

public sealed partial class NotificationsPage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.notifications");
    [ObservableProperty] public partial IReadOnlyList<NotificationDto> Items { get; set; } = [];
    [ObservableProperty] public partial bool UnreadOnly { get; set; }
    partial void OnUnreadOnlyChanged(bool value) => _ = LoadAsync();
    protected override async Task FetchAsync() => Items = (await Api.GetAsync<NotificationList>($"notifications?unreadOnly={UnreadOnly}")).Items;
    [RelayCommand]
    async Task Open(NotificationDto n)
    {
        if (!n.IsRead) await Shell.RunAsync(() => Api.PostAsync($"notifications/read?id={n.Id}", null, retry: true));
        _ = Shell.RefreshBadgesAsync();
        Shell.OpenNotification(n);
    }
    [RelayCommand] async Task MarkAll() { await DoAsync(() => Api.PostAsync("notifications/read", null, retry: true)); await Shell.RefreshBadgesAsync(); }
    public override void OnNotification(NotificationDto n) => _ = LoadAsync();
}

public sealed partial class ReportsPage : Page
{
    public override string Title => L.T("nav.reports");
    public Option[] Kinds { get; } = [.. Enum.GetValues<ReportKind>().Where(k => k != ReportKind.Movement).Select(k => new Option(k, L.T("r." + k)))];
    public Option[] Departments { get; }
    public bool AllDepartments => S.Has(Permissions.ReportsViewAll);
    [ObservableProperty] public partial Option Kind { get; set; }
    [ObservableProperty] public partial Option Department { get; set; }
    [ObservableProperty] public partial DateTime? From { get; set; } = DateTime.Today.AddMonths(-1);
    [ObservableProperty] public partial DateTime? To { get; set; } = DateTime.Today;
    [ObservableProperty] public partial ReportTable? Report { get; set; }
    public ReportsPage(Shell shell) : base(shell) { Departments = S.DepartmentOptions(true); Kind = Kinds[0]; Department = Departments[0]; }
    partial void OnKindChanged(Option value) { if (Report is not null) _ = LoadAsync(); }
    string Url(string format) => ReportFiles.Url((ReportKind)Kind.Value!, format, From, To, (Guid?)Department.Value, null);
    protected override async Task FetchAsync() => Report = await Api.GetAsync<ReportTable>(Url("json"));
    [RelayCommand] Task Pdf() => Shell.Files.SaveAsAsync($"{Kind.Text} {DateTime.Today:yyyy-MM-dd}.pdf", Url("pdf"));
    [RelayCommand] Task Excel() => Shell.Files.SaveAsAsync($"{Kind.Text} {DateTime.Today:yyyy-MM-dd}.xlsx", Url("xlsx"));
    [RelayCommand] void Print() { if (Report is { } r) ReportFiles.Print(Dialogs, r); }
}
public static class ReportFiles
{
    public static string Url(ReportKind kind, string format, DateTime? from, DateTime? to, Guid? department, Guid? transaction)
    {
        var url = $"reports/{kind}?format={format}&arabic={L.Arabic}&offset={(int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes}";
        if (from is { } f) url += "&from=" + f.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (to is { } t) url += "&to=" + t.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return url + (department is null ? "" : $"&departmentId={department}") + (transaction is null ? "" : $"&transactionId={transaction}");
    }
    public static void Print(IDialogs dialogs, ReportTable r)
    {
        try { ReportPrinter.Print(r); }
        catch (Exception e) when (e is System.Printing.PrintSystemException or InvalidOperationException or System.ComponentModel.Win32Exception) { dialogs.Error(e.Message); }
    }
}

public sealed partial class ContactsPage(Shell shell) : Page(shell)
{
    IReadOnlyList<ContactDto> _all = [];
    public override string Title => L.T("nav.contacts");
    public bool CanMessage => S.Has(Permissions.MessagesSend);
    [ObservableProperty] public partial IReadOnlyList<ContactDto> Items { get; set; } = [];
    [ObservableProperty] public partial string Text { get; set; } = "";
    partial void OnTextChanged(string value) => Filter();
    void Filter()
    {
        var t = ArabicText.Normalize(Text);
        Items = [.. _all.Where(c => t.Length == 0 || ArabicText.Normalize($"{c.FullName} {c.JobTitle} {c.DepartmentName} {c.SectionName} {c.Phone}").Contains(t))];
    }
    protected override async Task FetchAsync() { _all = await Api.GetAsync<List<ContactDto>>("directory"); Filter(); }
    [RelayCommand] Task Message(ContactDto c) => c.Id == S.User.Id ? Task.CompletedTask : Shell.OpenConversationAsync(new(Guid.CreateVersion7(), ConversationType.Direct, null, [c.Id], null, null));
}

public sealed partial class SettingsPage : Page
{
    public override string Title => L.T("nav.settings");
    public Option[] Languages { get; } = [new("ar", "العربية"), new("en", "English")];
    [ObservableProperty] public partial Option Language { get; set; }
    public string Account => $"{S.User.FullName} ({S.User.UserName})";
    public string Version => AppState.Version;
    public string Server => $"{Api.Trust.ServerName}   {Api.BaseAddress.Host}:{Api.BaseAddress.Port}";
    public string Fingerprint => string.Join(" ", Api.Trust.Fingerprint.Chunk(4).Select(c => new string(c)));
    public SettingsPage(Shell shell) : base(shell) => Language = Languages[L.Arabic ? 0 : 1];
    partial void OnLanguageChanged(Option oldValue, Option newValue) { if (oldValue is not null && newValue is not null) App.Instance.SetLanguage((string)newValue.Value!); }
    [ObservableProperty] public partial ContactDto? Me { get; set; }
    protected override async Task FetchAsync() { await S.LoadDirectoryAsync(); Me = Shell.Me; Shell.RefreshMe(); }
    [RelayCommand]
    async Task ChangePhoto()
    {
        if (Dialogs.PickFiles(false, "*.jpg;*.jpeg;*.png;*.bmp") is not [var path]) return;
        byte[] data;
        try { data = PhotoConverter.Prepare(path); }
        catch (Exception e) when (e is NotSupportedException or IOException or UnauthorizedAccessException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { Dialogs.Error(L.T("e.bad_photo")); return; }
        await SavePhotoAsync(data);
    }
    [RelayCommand] Task RemovePhoto() => SavePhotoAsync(null);
    async Task SavePhotoAsync(byte[]? data) { if (await Shell.RunAsync(() => Api.PutAsync("auth/photo", new SavePhoto(data)))) await LoadAsync(); }
    [RelayCommand] void ChangePassword() { if (LoginViewModel.ChangePassword(Dialogs, S)) Shell.Toast(L.T("saved")); }
    [RelayCommand] Task CheckUpdate() => App.Instance.OfferUpdateAsync(Shell, explicitly: true);
}

public sealed partial class AuditPage(Shell shell) : PagedPage<AuditDto>(shell)
{
    public override string Title => L.T("nav.audit");
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial DateTime? From { get; set; }
    [ObservableProperty] public partial DateTime? To { get; set; }
    static string Utc(DateTime d) => Uri.EscapeDataString(d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
    protected override Task<PagedResult<AuditDto>> QueryAsync(int page) => Api.GetAsync<PagedResult<AuditDto>>(
        $"audit?page={page}&size={PageSize}&text={Uri.EscapeDataString(Text)}{(From is { } f ? "&from=" + Utc(f.Date) : "")}{(To is { } t ? "&to=" + Utc(t.Date.AddDays(1)) : "")}");
    [RelayCommand] void Open() { if (Selected?.TransactionNumber is not null) Shell.OpenTransaction(Selected.TransactionId!.Value); }
}
