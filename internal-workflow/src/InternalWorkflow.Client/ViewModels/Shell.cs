using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace InternalWorkflow.Client;

public sealed partial class NavItem(string key, string icon) : ObservableObject
{
    public string Key { get; } = key;
    public string Icon { get; } = "I." + icon;
    public string Text => L.T("nav." + Key);
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial int Badge { get; set; }
}

/// <summary>One screen. Loading problems are shown in place with a retry button; problems with an action open a message.</summary>
public abstract partial class Page(Shell shell) : ObservableObject
{
    protected Shell Shell { get; } = shell;
    protected AppState S => Shell.State;
    protected ApiClient Api => Shell.State.Api;
    protected IDialogs Dialogs => Shell.Dialogs;
    public virtual string Title => "";
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string? Problem { get; set; }

    protected abstract Task FetchAsync();
    int _run;
    [RelayCommand]
    public async Task LoadAsync()
    {
        var run = ++_run;
        IsLoading = true;
        try { await FetchAsync(); Problem = null; }
        catch (ApiException e) { if (run == _run) Problem = e.Code == "session_ended" ? null : L.Error(e); }
        finally { if (run == _run) IsLoading = false; }
    }
    /// <summary>The server announced that this transaction changed.</summary>
    public virtual void OnTransactionChanged(Guid id) { }
    public virtual void OnMessage(MessageDto message) { }
    public virtual void OnConversationRead(Guid id) { }
    public virtual void OnNotification(NotificationDto n) { }
    /// <summary>Messages sent while the line was down were missed.</summary>
    public virtual void OnReconnected() { }
    /// <summary>Runs an action, then reloads. Errors are shown and nothing is reloaded, so the screen keeps its state.</summary>
    protected async Task DoAsync(Func<Task> action, string? toast = null) { if (await Shell.RunAsync(action)) { if (toast is not null) Shell.Toast(toast); await LoadAsync(); } }
}

public abstract partial class PagedPage<T>(Shell shell) : Page(shell)
{
    public ObservableCollection<T> Items { get; } = [];
    [ObservableProperty] public partial T? Selected { get; set; }
    [ObservableProperty] public partial string PageText { get; set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    protected const int PageSize = 50;
    protected int Number { get; set; } = 1;
    int _pages = 1;
    protected abstract Task<PagedResult<T>> QueryAsync(int page);
    protected override async Task FetchAsync()
    {
        var r = await QueryAsync(Number);
        _pages = Math.Max(1, (r.Total + r.PageSize - 1) / r.PageSize);
        if (Number > _pages) { Number = _pages; r = await QueryAsync(Number); }
        Items.Clear();
        foreach (var i in r.Items) Items.Add(i);
        IsEmpty = Items.Count == 0;
        PageText = L.F("page", Number, _pages, r.Total);
        PreviousCommand.NotifyCanExecuteChanged(); NextCommand.NotifyCanExecuteChanged();
    }
    bool HasPrevious => Number > 1;
    bool HasNext => Number < _pages;
    [RelayCommand(CanExecute = nameof(HasPrevious))] Task Previous() { Number--; return LoadAsync(); }
    [RelayCommand(CanExecute = nameof(HasNext))] Task Next() { Number++; return LoadAsync(); }
    [RelayCommand] protected Task FromStart() { Number = 1; return LoadAsync(); }
}

public sealed partial class Shell : ObservableObject, IAsyncDisposable
{
    readonly IServiceProvider _services;
    readonly Stack<Page> _back = new();
    readonly List<DispatcherTimer> _timers = [];
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    readonly bool _adminOnly;
    bool _ending;
    public AppState State { get; }
    public IDialogs Dialogs { get; }
    public FileWork Files { get; }
    public ObservableCollection<NavItem> Menu { get; } = [];
    /// <summary>Pages that are not needed every day. They stay folded until somebody asks for them.</summary>
    public ObservableCollection<NavItem> More { get; } = [];
    IEnumerable<NavItem> Entries => Menu.Concat(More);
    [ObservableProperty] public partial bool ShowMore { get; set; }
    public bool HasMore => More.Count > 0;
    public string UserName => State.User.FullName;
    public string UserDetail => string.Join(" - ", new[] { State.User.JobTitle, State.User.DepartmentName }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public ContactDto? Me => State.Contacts.FirstOrDefault(c => c.Id == State.User.Id);
    public void RefreshMe() => OnPropertyChanged(nameof(Me));
    public string ServerName => State.Api.Trust.ServerName;
    public string Heading => L.T(AdminMode ? "app.admin" : "app");
    /// <summary>Raised when the person must sign in again. The text explains why, if it was not their own choice.</summary>
    public event Action<string?>? SignedOut;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanGoBack))] public partial Page? Current { get; set; }
    [ObservableProperty] public partial bool Collapsed { get; set; }
    [ObservableProperty] public partial bool IsOnline { get; set; } = true;
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? ToastText { get; set; }
    /// <summary>A panel shown over the page, such as the versions of a file.</summary>
    [ObservableProperty] public partial object? Overlay { get; set; }
    [ObservableProperty] public partial string? TransferText { get; set; }
    [ObservableProperty] public partial double TransferValue { get; set; }
    [ObservableProperty] public partial bool AdminMode { get; set; }
    public bool CanGoBack => _back.Count > 0;
    public bool CanSwitchMode => !_adminOnly && AdminPages.Any();

    public Shell(IServiceProvider services, AppState state, IDialogs dialogs, StartOptions options)
    {
        (_services, State, Dialogs) = (services, state, dialogs);
        Files = new(this);
        Collapsed = state.Settings.MenuCollapsed;
        AdminMode = _adminOnly = options.AdminMode;
    }
    partial void OnCollapsedChanged(bool value) { if (!_fitting) { State.Settings.MenuCollapsed = value; State.Settings.Save(); } }
    bool _narrow, _fitting;
    /// <summary>In a small window the menu folds to icons to leave room for the work. The user's own choice comes back with the space.</summary>
    public void Fit(double width)
    {
        if (width < 1100 == _narrow) return;
        _narrow = !_narrow; _fitting = true; Collapsed = _narrow || State.Settings.MenuCollapsed; _fitting = false;
    }

    // --- menu ---
    IEnumerable<(string Key, string Icon)> AdminPages => new (string Key, string Icon, string Permission)[]
        { ("server", "server", Permissions.AdminServer), ("organization", "building", Permissions.AdminOrganization), ("users", "users", Permissions.AdminUsers), ("roles", "shield", Permissions.AdminPermissions) }
        .Where(p => State.Has(p.Permission)).Select(p => (p.Key, p.Icon));

    void BuildMenu()
    {
        Menu.Clear(); More.Clear();
        if (AdminMode)
        {
            foreach (var (key, icon) in AdminPages) Menu.Add(new(key, icon));
            if (State.Has(Permissions.TemplatesManage)) Menu.Add(new("templates", "flow"));
            if (State.Has(Permissions.AuditView)) Menu.Add(new("audit", "history"));
        }
        else
        {
            Menu.Add(new("dashboard", "dashboard"));
            Menu.Add(new("tasks", "tasks")); Menu.Add(new("mine", "folder")); Menu.Add(new("chat", "chat")); Menu.Add(new("notifications", "bell"));
            More.Add(new("workspace", "file")); More.Add(new("contacts", "contacts"));
            if (State.Has(Permissions.ReportsView)) More.Add(new("reports", "chart"));
            if (State.Has(Permissions.TemplatesManage)) More.Add(new("templates", "flow"));
            if (State.Has(Permissions.AuditView)) More.Add(new("audit", "history"));
        }
        Menu.Add(new("settings", "settings"));
        OnPropertyChanged(nameof(Heading)); OnPropertyChanged(nameof(HasMore));
    }
    void Select(string key)
    {
        if (key is "inbox" or "outbox" or "search") key = "mine"; // lists within the transactions page
        foreach (var m in Entries) m.IsSelected = m.Key == key;
        ShowMore = More.Any(m => m.IsSelected);
    }
    [RelayCommand] void ToggleMore() => ShowMore = !ShowMore;
    [RelayCommand] void SwitchMode() { AdminMode = !AdminMode; BuildMenu(); Open(Menu[0].Key); _ = RefreshBadgesAsync(); }

    [RelayCommand]
    public void Open(string key)
    {
        _back.Clear();
        Select(key);
        Show(key switch
        {
            "dashboard" => Make<DashboardPage>(),
            "mine" or "search" => Make<TransactionListPage>(TransactionBox.All), "inbox" => Make<TransactionListPage>(TransactionBox.Inbox),
            "outbox" => Make<TransactionListPage>(TransactionBox.Outbox),
            "tasks" => Make<TasksPage>(), "workspace" => Make<WorkspacePage>(), "chat" => Make<ChatPage>(), "notifications" => Make<NotificationsPage>(),
            "reports" => Make<ReportsPage>(), "contacts" => Make<ContactsPage>(), "templates" => Make<TemplatesPage>(), "audit" => Make<AuditPage>(),
            "server" => Make<ServerPage>(), "organization" => Make<OrganizationPage>(), "users" => Make<UsersPage>(), "roles" => Make<RolesPage>(),
            _ => Make<SettingsPage>()
        });
    }
    T Make<T>(params object[] args) where T : Page => ActivatorUtilities.CreateInstance<T>(_services, [this, .. args]);
    void Show(Page page) { Overlay = null; Current = page; OnPropertyChanged(nameof(CanGoBack)); OnPropertyChanged(nameof(Me)); GoBackCommand.NotifyCanExecuteChanged(); _ = page.LoadAsync(); }
    void Push(Page page) { if (Current is not null) _back.Push(Current); Show(page); }
    [RelayCommand(CanExecute = nameof(CanGoBack))] public void GoBack() { if (_back.TryPop(out var p)) Show(p); }

    public void OpenTransaction(Guid id, string? tab = null) => Push(Make<TransactionPage>(new TransactionTarget(id, tab)));
    public async Task OpenConversationAsync(StartConversation start) => await RunAsync(async () =>
    {
        var id = await State.Api.PostAsync<Guid>("conversations", start, retry: true);
        ShowConversation(id);
    });
    public void ShowConversation(Guid id) { Select("chat"); _back.Clear(); var page = Make<ChatPage>(); page.InitialId = id; Show(page); }
    public void OpenNotification(NotificationDto n)
    {
        if (n.ConversationId is { } c && n.TransactionId is null) ShowConversation(c);
        else if (n.TransactionId is { } t) OpenTransaction(t, n.ConversationId is not null ? "chat" : n.Type is NotificationType.FileAdded or NotificationType.FileUpdated ? "files" : n.Type == NotificationType.NoteAdded ? "notes" : null);
        else if (n.Type == NotificationType.BackupFailed && State.Has(Permissions.AdminServer)) { if (!AdminMode) SwitchMode(); }
    }

    // --- actions ---
    public async Task<bool> RunAsync(Func<Task> action)
    {
        IsBusy = true;
        try { await action(); return true; }
        catch (ApiException e) { if (e.Code != "session_ended") Dialogs.Error(L.Error(e)); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dialogs.Error(e.Message); return false; }
        finally { IsBusy = false; TransferText = null; }
    }
    public IProgress<double> Transfer(string text) { (TransferText, TransferValue) = (text, 0); return new Progress<double>(v => TransferValue = v); }
    int _toast;
    public async void Toast(string text)
    {
        var mine = ++_toast; ToastText = text;
        await Task.Delay(4500);
        if (mine == _toast) ToastText = null;
    }

    // --- session ---
    public async Task StartAsync()
    {
        var api = State.Api;
        BuildMenu();
        await State.LoadDirectoryAsync();
        State.Edits.Load(State.User.Id);
        api.SessionEnded += OnSessionEnded;
        api.Reachable += OnReachable;
        var hub = State.Events = new EventsClient(api);
        hub.Online += v => On(() => IsOnline = v);
        hub.Notification += n => On(() => { Badge("notifications", +1); Toast($"{L.T("n." + n.Type)}: {n.Subject}"); Current?.OnNotification(n); });
        hub.Message += m => On(() => { Current?.OnMessage(m); _ = RefreshBadgesAsync(); });
        hub.ConversationRead += id => On(() => Current?.OnConversationRead(id));
        hub.TransactionChanged += id => On(() => { _changed.Add(id); _settle!.Stop(); _settle.Start(); });
        hub.Reconnected += () => On(() => { Current?.LoadCommand.Execute(null); Current?.OnReconnected(); _ = RefreshBadgesAsync(); });
        _settle = Timer(0.4, () => { _settle!.Stop(); foreach (var id in _changed) Current?.OnTransactionChanged(id); _changed.Clear(); }, start: false);
        Timer(15, CheckIdle);
        Timer(110, KeepAlive);
        _ = hub.StartAsync();
        Open(Menu[0].Key);
        _ = RefreshBadgesAsync();
    }
    readonly HashSet<Guid> _changed = [];
    DispatcherTimer? _settle;
    void On(Action a) => _ui.BeginInvoke(() => { if (!_ending) a(); });
    void OnReachable(bool v) => On(() => IsOnline = v);
    void OnSessionEnded() => On(() => _ = EndAsync(L.T("session.ended")));
    DispatcherTimer Timer(double seconds, Action tick, bool start = true)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => tick();
        _timers.Add(t);
        if (start) t.Start();
        return t;
    }

    void CheckIdle() { if (Idle.Time > TimeSpan.FromMinutes(State.User.IdleMinutes)) _ = SignOutAsync(L.T("session.ended")); }

    /// <summary>Renews edit locks. Work in Word or a GIS program also counts as activity, so the server is told about it.</summary>
    async void KeepAlive()
    {
        await State.Edits.RenewAllAsync(State.Api);
        if (Idle.Time < TimeSpan.FromSeconds(115)) try { await State.Api.GetAsync<CurrentUserDto>("auth/me"); } catch (ApiException) { }
    }

    void Badge(string key, int change) { if (Menu.FirstOrDefault(m => m.Key == key) is { } i) i.Badge = Math.Max(0, i.Badge + change); }
    public async Task RefreshBadgesAsync()
    {
        try
        {
            var n = await State.Api.GetAsync<NotificationList>("notifications?unreadOnly=true", background: true);
            var c = await State.Api.GetAsync<List<ConversationDto>>("conversations", background: true);
            foreach (var m in Menu) { if (m.Key == "notifications") m.Badge = n.Unread; if (m.Key == "chat") m.Badge = c.Sum(x => x.Unread); }
        }
        catch (ApiException) { /* refreshed again on the next event or reconnect */ }
    }

    public bool MayLeave() => !State.Edits.Open.Any(State.Edits.HasChanges) || Dialogs.Confirm(L.T("logout.edits"));
    [RelayCommand] async Task SignOut() { if (MayLeave()) await SignOutAsync(null); }
    async Task SignOutAsync(string? why) { if (_ending) return; await State.Api.LogoutAsync(); await EndAsync(why); }
    async Task EndAsync(string? why) { if (_ending) return; await DisposeAsync(); SignedOut?.Invoke(why); }
    public async ValueTask DisposeAsync()
    {
        if (_ending) return;
        _ending = true;
        _timers.ForEach(t => t.Stop());
        State.Api.SessionEnded -= OnSessionEnded; State.Api.Reachable -= OnReachable;
        await State.Events.DisposeAsync();
    }

    /// <summary>Asks for what an action needs, then performs it. Returns true when the server confirmed it.</summary>
    public Task<bool> ActAsync(TaskDto task, string action)
    {
        Task Send(string? note, Guid? user = null) => State.Api.PostAsync($"tasks/{task.Id}/actions", new TaskActionRequest(action, note, user));
        var label = L.T("a." + action);
        switch (action)
        {
            case TaskActions.Assign:
                return Task.FromResult(Dialogs.Form(label, [new("user", L.T("k.assignee"), FieldKind.Choice) { Required = true, Value = task.AssignedToId, Options = State.UserOptions(task.ToDepartmentId, false) }], v => Send(null, v.Id("user")), label));
            case TaskActions.Submit:
                return Task.FromResult(Dialogs.Form($"{label}: {task.Title}", [new("note", L.T("a.submit.note"), FieldKind.Multiline) { Value = task.ResultNote }], v => Send(v.Optional("note")), label));
            case TaskActions.Return or TaskActions.Reject or TaskActions.Cancel:
                return Task.FromResult(Dialogs.Form($"{label}: {task.Title}", [new("note", L.T("reason"), FieldKind.Multiline) { Required = true }], v => Send(v.Text("note")), label, danger: action != TaskActions.Return));
            case TaskActions.Resend:
                return Task.FromResult(Dialogs.Form($"{label}: {task.Title}", [new("note", L.T("a.resend.note"), FieldKind.Multiline)], v => Send(v.Optional("note")), label));
            // Most people receive a task and start on it at once, so one button does both steps.
            case TaskAction.Begin: return RunAsync(async () => { await State.Api.PostAsync($"tasks/{task.Id}/actions", new TaskActionRequest(TaskActions.Receive)); await State.Api.PostAsync($"tasks/{task.Id}/actions", new TaskActionRequest(TaskActions.Start)); });
            default: return RunAsync(() => Send(null));
        }
    }
}

public sealed record StartOptions(bool AdminMode);
public sealed record TransactionTarget(Guid Id, string? Tab);
