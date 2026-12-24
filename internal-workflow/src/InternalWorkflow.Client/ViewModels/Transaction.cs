using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

/// <summary>A folder or a file in the shared workspace.</summary>
public sealed record WorkspaceItem(FolderDto? Folder, FileDto? File, bool CanManage, bool CanUnlock)
{
    public string Name => Folder?.Name ?? File!.Name;
    public bool IsFolder => Folder is not null;
    public string LockText => File?.Lock is { } l ? $"{l.UserName} ({l.Machine})" : "";
}

public sealed partial class TransactionPage(Shell shell, TransactionTarget target) : Page(shell)
{
    static readonly string[] Tabs = ["tasks", "files", "notes", "chat", "timeline"];
    readonly Guid _id = target.Id;
    bool _chatOpened;
    public override string Title => Data is null ? "" : $"{Data.Number}  {Data.Title}";
    public ChatPanel Chat { get; } = new(shell);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title), nameof(CanSubmitNote), nameof(Route), nameof(NowWith), nameof(Next), nameof(StepText), nameof(StepOnOtherTab), nameof(SendFirst), nameof(SendMore), nameof(CloseNow), nameof(CanIssue), nameof(HasOptions))] public partial TransactionDetails? Data { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StepOnOtherTab))] public partial int Tab { get; set; } = Math.Max(0, Array.IndexOf(Tabs, target.Tab));
    [ObservableProperty] public partial IReadOnlyList<TimelineEntry> Timeline { get; set; } = [];
    [ObservableProperty] public partial string NoteText { get; set; } = "";
    [ObservableProperty] public partial bool HasNoTasks { get; set; }
    public bool CanSubmitNote => Data?.Can.AddNotes == true;
    Guid _noteId = Guid.CreateVersion7();

    // --- where the transaction is ---
    /// <summary>One stop for the department that started it and one for each stage. Tasks of the same stage run at the same time and share a stop.</summary>
    public IReadOnlyList<Stop> Route => Data is not { } d ? [] : Stop.Of(d);
    public string NowWith
    {
        get
        {
            if (Data is not { } d) return "";
            var people = d.Tasks.Where(t => Stop.Active(t.Status)).Select(t => t.Status is WorkTaskStatus.Submitted or WorkTaskStatus.Rejected ? t.FromDepartmentName : (t.AssignedToName ?? t.ReceivedByName) is { } person ? $"{t.ToDepartmentName} ({person})" : t.ToDepartmentName).Distinct().ToList();
            return d.Status is TransactionStatus.Closed or TransactionStatus.Cancelled ? Labels.Of(d.Status, L.Arabic) : people.Count > 0 ? string.Join(L.Arabic ? "، " : ", ", people) : d.DepartmentName;
        }
    }

    // --- the one thing to do next ---
    public TaskAction? Next => Data?.Tasks.Select(TaskAction.Next).OfType<TaskAction>().FirstOrDefault();
    /// <summary>The task list has the button on the task itself, so it is repeated here only for the other tabs.</summary>
    public bool StepOnOtherTab => Next is not null && Tab != 0;
    public bool SendFirst => Data is { Can.Send: true } d && d.Tasks.All(t => t.Status == WorkTaskStatus.Cancelled);
    public bool SendMore => Data?.Can.Send == true && !SendFirst;
    public bool CloseNow => Data is { Can.Close: true } d && !SendFirst && d.Tasks.All(t => t.Status is WorkTaskStatus.Accepted or WorkTaskStatus.Cancelled);
    public bool CanIssue => Data is { Status: TransactionStatus.Draft, Can.Edit: true };
    public bool HasOptions => Data?.Can is { } c && (c.Edit || c.Send || c.Close || c.Cancel || c.Reopen || c.Delete);
    public string StepText => Next is { } n ? L.F("t.step.task", n.Task.Title) : SendFirst ? L.T("t.step.send") : CloseNow ? L.T("t.step.close") : Data?.Status is TransactionStatus.Closed or TransactionStatus.Cancelled ? "" : L.T("t.step.none");

    // --- workspace state ---
    WorkspaceDto _space = new([], []);
    [ObservableProperty] public partial IReadOnlyList<WorkspaceItem> Files { get; set; } = [];
    [ObservableProperty] public partial WorkspaceItem? SelectedFile { get; set; }
    [ObservableProperty] public partial IReadOnlyList<FolderDto> Trail { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<EditItem> Edits { get; set; } = [];
    [ObservableProperty] public partial bool NoFiles { get; set; }
    Guid? _folder;

    protected override async Task FetchAsync()
    {
        var data = Api.GetAsync<TransactionDetails>($"transactions/{_id}");
        var files = Api.GetAsync<WorkspaceDto>($"transactions/{_id}/files", background: true);
        var line = Api.GetAsync<List<TimelineEntry>>($"transactions/{_id}/timeline", background: true);
        await Task.WhenAll(data, files, line);
        Data = data.Result; _space = files.Result; Timeline = line.Result;
        HasNoTasks = Data.Tasks.Count == 0;
        ShowFolder();
        await OpenChatAsync();
    }
    partial void OnTabChanged(int value) => _ = Shell.RunAsync(OpenChatAsync);
    /// <summary>The discussion is created the first time somebody opens its tab.</summary>
    async Task OpenChatAsync()
    {
        if (Data is null || _chatOpened || Tabs[Math.Max(0, Tab)] != "chat") return;
        _chatOpened = true;
        try { await Chat.OpenAsync(await FindChatAsync(), L.T("t.chat")); }
        catch (Core.ApiException) { _chatOpened = false; throw; }
    }
    async Task<Guid> FindChatAsync()
    {
        if (S.Has(Permissions.MessagesSend)) return await Api.PostAsync<Guid>("conversations", new StartConversation(Guid.CreateVersion7(), ConversationType.Transaction, null, null, null, _id), retry: true);
        return (await Api.GetAsync<List<ConversationDto>>("conversations", background: true)).FirstOrDefault(c => c.TransactionId == _id)?.Id ?? throw new Core.ApiException("not_found", "");
    }
    public override void OnTransactionChanged(Guid id) { if (id == _id) _ = LoadAsync(); }
    public override void OnMessage(MessageDto m) => Chat.OnMessage(m);
    public override void OnConversationRead(Guid id) => Chat.OnRead(id);
    public override void OnReconnected() => Chat.Refresh();

    // --- transaction actions ---
    [RelayCommand]
    async Task Edit()
    {
        var d = Data!;
        if (Dialogs.Form(L.T("edit"),
            [
                new("title", L.T("t.title")) { Required = true, Value = d.Title }, new("book", L.T("t.book")) { Value = d.BookNumber }, new("description", L.T("t.description"), FieldKind.Multiline) { Value = d.Description },
                new("priority", L.T("t.priority"), FieldKind.Choice) { Options = AppState.Priorities(), Value = d.Priority }, new("due", L.T("t.due"), FieldKind.Date) { Value = d.DueAt?.ToLocalTime().Date }
            ],
            v => Api.PutAsync($"transactions/{_id}", new UpdateTransaction(v.Text("title"), v.Optional("book"), v.Optional("description"), (Priority)v.Raw("priority")!, v.DueDate("due"), d.Version)))) await LoadAsync();
    }
    [RelayCommand] Task Issue() => DoAsync(() => Api.PostAsync($"transactions/{_id}/issue", null), L.T("done"));
    [RelayCommand] Task Close() => Reason("close", "t.close", "t.close.note", required: false, danger: false);
    [RelayCommand] Task Cancel() => Reason("cancel", "t.cancel", "reason", required: true, danger: true);
    [RelayCommand] Task Reopen() => Reason("reopen", "t.reopen", "reason", required: true, danger: false);
    async Task Reason(string action, string title, string label, bool required, bool danger)
    {
        if (Dialogs.Form(L.T(title), [new("reason", L.T(label), FieldKind.Multiline) { Required = required }], v => Api.PostAsync($"transactions/{_id}/{action}", new ReasonRequest(v.Optional("reason"))), L.T(title), danger)) { Shell.Toast(L.T("done")); await LoadAsync(); }
    }
    [RelayCommand]
    void Delete()
    {
        if (Dialogs.Form(L.T("t.delete"), [new("info", L.F("t.delete.confirm", Data!.Number), FieldKind.Info), new("reason", L.T("reason"), FieldKind.Multiline) { Required = true }],
            v => Api.PostAsync($"transactions/{_id}/delete", new ReasonRequest(v.Text("reason"))), L.T("t.delete"), danger: true)) { Shell.Toast(L.T("done")); if (Shell.CanGoBack) Shell.GoBack(); else Shell.Open("mine"); }
    }
    [RelayCommand]
    async Task Send()
    {
        var run = Guid.CreateVersion7(); // the run id is the id of the first task
        var model = ComposeViewModel.ForTasks(S, Data!.DueAt, steps => Api.PostAsync($"transactions/{_id}/tasks", new SendTasks([.. steps.Select((s, i) => s.ToTask(i == 0 ? run : Guid.CreateVersion7()))]), retry: true));
        if (Dialogs.Compose(model)) { Tab = 0; Shell.Toast(L.T("done")); await LoadAsync(); }
    }
    [RelayCommand]
    async Task ApplyTemplate()
    {
        List<TemplateDto> list = [];
        if (!await Shell.RunAsync(async () => list = await Api.GetAsync<List<TemplateDto>>("templates?all=false"))) return;
        if (list.Count == 0) { Dialogs.Info(L.T("tp.none")); return; }
        var run = Guid.CreateVersion7();
        Option[] options = [.. list.Select(t => new Option(t.Id, $"{t.Name} ({string.Join(" ← ", t.Steps.GroupBy(s => s.Order).Select(g => string.Join(" + ", g.Select(s => s.DepartmentName))))})"))];
        if (Dialogs.Form(L.T("t.template"), [new("template", L.T("tp.name"), FieldKind.Choice) { Required = true, Options = options }], v => Api.PostAsync($"transactions/{_id}/template", new ApplyTemplate(run, v.Id("template")!.Value), retry: true), L.T("s.send"))) { Tab = 0; await LoadAsync(); }
    }
    [RelayCommand] async Task Act(TaskAction a) { if (await Shell.ActAsync(a.Task, a.Action)) await LoadAsync(); }
    [RelayCommand] Task Movement() => Shell.Files.SaveAsAsync($"{Data!.Number.Replace('/', '-')}.pdf", ReportFiles.Url(ReportKind.Movement, "pdf", null, null, null, _id));
    [RelayCommand] async Task PrintMovement() { ReportTable? r = null; if (await Shell.RunAsync(async () => r = await Api.GetAsync<ReportTable>(ReportFiles.Url(ReportKind.Movement, "json", null, null, null, _id)))) ReportFiles.Print(Dialogs, r!); }

    [RelayCommand]
    async Task AddParticipant()
    {
        if (Dialogs.Form(L.T("t.participant.add"),
            [
                new("department", L.T("u.department"), FieldKind.Choice) { Options = S.DepartmentOptions(true, L.T("none")) }, new("user", L.T("f.user"), FieldKind.Choice) { Options = S.UserOptions(null, true) },
                new("edit", L.T("w.grant.edit"), FieldKind.Check)
            ],
            v => v.Id("department") is null == v.Id("user") is null ? throw new FormProblem(L.T("t.participant.add")) : Api.PostAsync($"transactions/{_id}/participants", new AddParticipant(v.Id("department"), v.Id("user"), v.Check("edit"))), L.T("add"))) await LoadAsync();
    }
    [RelayCommand] Task RemoveParticipant(ParticipantDto p) => Dialogs.Confirm(L.F("t.participant.remove", p.Name)) ? DoAsync(() => Api.DeleteAsync($"transactions/{_id}/participants/{p.Id}")) : Task.CompletedTask;
    [RelayCommand]
    async Task AddNote()
    {
        if (NoteText.Trim() == "") return;
        await DoAsync(async () => { await Api.PostAsync($"transactions/{_id}/notes", new AddNote(_noteId, NoteText.Trim(), null), retry: true); NoteText = ""; _noteId = Guid.CreateVersion7(); });
    }

    // --- workspace ---
    void ShowFolder()
    {
        if (_folder is not null && _space.Folders.All(f => f.Id != _folder)) _folder = null;
        var trail = new List<FolderDto>();
        for (var at = _folder; at is not null;) { var f = _space.Folders.First(x => x.Id == at); trail.Insert(0, f); at = f.ParentId; }
        Trail = trail;
        var add = Data!.Can.AddFiles; var keep = SelectedFile?.File?.Id;
        var owns = Data.DepartmentId == S.User.DepartmentId;
        Files = [.. _space.Folders.Where(f => f.ParentId == _folder).OrderBy(f => f.Name).Select(f => new WorkspaceItem(f, null, add, false)),
            .. _space.Files.Where(f => f.FolderId == _folder).OrderBy(f => f.Name).Select(f => new WorkspaceItem(null, f, add, f.Lock is { } l && (l.UserId == S.User.Id || (owns && S.Has(Permissions.FilesDelete)))))];
        SelectedFile = Files.FirstOrDefault(f => f.File is not null && f.File.Id == keep);
        NoFiles = Files.Count == 0;
        Edits = [.. WorkspacePage.Describe(S).Where(e => e.Session.TransactionId == _id)];
    }
    [RelayCommand] void OpenFolder(FolderDto? f) { _folder = f?.Id; ShowFolder(); }
    [RelayCommand] void OpenSelected() { if (SelectedFile is { } i) { if (i.Folder is { } f) OpenFolder(f); else _ = ViewFile(i); } }
    [RelayCommand] async Task Upload() { if (Dialogs.PickFiles(true) is { Length: > 0 } files) await UploadDropped(files); }
    [RelayCommand] async Task UploadDropped(string[] files) { if (Data?.Can.AddFiles != true) return; await Shell.Files.UploadAsync(_id, _folder, files, _space.Files); await LoadAsync(); }
    [RelayCommand]
    async Task NewFolder()
    {
        var id = Guid.CreateVersion7();
        if (Dialogs.Form(L.T("w.folder"), [new("name", L.T("name")) { Required = true }], v => Api.PostAsync($"transactions/{_id}/folders", new SaveFolder(id, _folder, v.Text("name")), retry: true))) await LoadAsync();
    }
    [RelayCommand] Task ViewFile(WorkspaceItem i) => Shell.Files.ViewAsync(i.File!.Name, $"files/{i.File.Id}/content");
    [RelayCommand] async Task EditFile(WorkspaceItem i) { await Shell.Files.EditAsync(i.File!); await LoadAsync(); }
    [RelayCommand] Task SaveCopy(WorkspaceItem i) => Shell.Files.SaveAsAsync(i.File!.Name, $"files/{i.File.Id}/content");
    [RelayCommand]
    async Task Rename(WorkspaceItem i)
    {
        if (i.Folder is { } folder)
        {
            if (Dialogs.Form(L.T("w.rename"), [new("name", L.T("name")) { Required = true, Value = folder.Name }], v => Api.PostAsync($"transactions/{_id}/folders", new SaveFolder(folder.Id, folder.ParentId, v.Text("name"))))) await LoadAsync();
            return;
        }
        string Path(FolderDto f) => f.ParentId is { } p && _space.Folders.FirstOrDefault(x => x.Id == p) is { } parent ? Path(parent) + " / " + f.Name : f.Name;
        Option[] folders = [new(null, L.T("w.root")), .. _space.Folders.Select(f => new Option(f.Id, Path(f))).OrderBy(o => o.Text)];
        if (Dialogs.Form(L.T("w.rename"), [new("name", L.T("name")) { Required = true, Value = i.Name }, new("folder", L.T("w.folderto"), FieldKind.Choice) { Options = folders, Value = i.File!.FolderId }],
            v => Api.PutAsync($"files/{i.File.Id}", new MoveFile(v.Text("name"), v.Id("folder"))))) await LoadAsync();
    }
    [RelayCommand] Task DeleteItem(WorkspaceItem i) => Dialogs.Confirm(L.F("w.delete.confirm", i.Name), danger: true) ? DoAsync(() => Api.DeleteAsync(i.Folder is { } f ? $"transactions/{_id}/folders/{f.Id}" : $"files/{i.File!.Id}")) : Task.CompletedTask;
    [RelayCommand] Task Unlock(WorkspaceItem i) => Dialogs.Confirm(L.F("w.unlock.confirm", i.LockText), danger: true) ? DoAsync(() => Api.DeleteAsync($"files/{i.File!.Id}/lock")) : Task.CompletedTask;
    [RelayCommand]
    async Task Versions(WorkspaceItem i)
    {
        List<FileVersionDto> list = [];
        if (!await Shell.RunAsync(async () => list = await Api.GetAsync<List<FileVersionDto>>($"files/{i.File!.Id}/versions"))) return;
        var model = new VersionsViewModel(Shell, i.File!, list);
        Shell.Overlay = model;
        model.Restored += async () => { Shell.Overlay = null; await LoadAsync(); };
    }
    [RelayCommand]
    async Task Access(WorkspaceItem i)
    {
        FileAccessDto? now = null;
        if (!await Shell.RunAsync(async () => now = await Api.GetAsync<FileAccessDto>($"files/{i.File!.Id}/access"))) return;
        Option[] who = [.. S.DepartmentOptions(false), .. S.UserOptions(null, false)];
        var departments = S.Departments.Select(d => d.Id).ToHashSet();
        object?[] Granted(bool edit) => [.. now!.Grants.Where(g => g.CanEdit == edit).Select(g => (object?)(g.DepartmentId ?? g.UserId))];
        FileGrantDto Grant(Guid id, bool edit) => departments.Contains(id) ? new(id, null, edit) : new(null, id, edit);
        if (Dialogs.Form($"{L.T("w.access")}: {i.Name}",
            [new("restrict", L.T("w.restrict"), FieldKind.Check) { Value = now!.IsRestricted }, new("view", L.T("w.grant.view"), FieldKind.MultiChoice) { Options = who, Value = Granted(false) }, new("edit", L.T("w.grant.edit"), FieldKind.MultiChoice) { Options = who, Value = Granted(true) }],
            v => Api.PutAsync($"files/{i.File!.Id}/access", new FileAccessDto(v.Check("restrict"), [.. v.Ids("edit").Select(x => Grant(x, true)), .. v.Ids("view").Except(v.Ids("edit")).Select(x => Grant(x, false))])))) await LoadAsync();
    }
    [RelayCommand] void OpenDocument(EditItem e) => Shell.Files.OpenEdit(e.Session);
    [RelayCommand] async Task SaveEdit(EditItem e) { await Shell.Files.SaveEditAsync(e.Session, false); await LoadAsync(); }
    [RelayCommand] async Task FinishEdit(EditItem e) { await Shell.Files.SaveEditAsync(e.Session, true); await LoadAsync(); }
    [RelayCommand] async Task DiscardEdit(EditItem e) { await Shell.Files.DiscardAsync(e.Session); await LoadAsync(); }
}

public sealed partial class VersionsViewModel(Shell shell, FileDto file, IReadOnlyList<FileVersionDto> versions) : ObservableObject
{
    public string Title => $"{L.T("w.versions")}: {file.Name}";
    public IReadOnlyList<FileVersionDto> Versions { get; } = versions;
    public bool CanRestore => file.CanEdit;
    public event Action? Restored;
    [RelayCommand] Task View(FileVersionDto v) => shell.Files.ViewAsync(file.Name, $"files/{file.Id}/content?version={v.Number}");
    [RelayCommand] Task Save(FileVersionDto v) => shell.Files.SaveAsAsync(file.Name, $"files/{file.Id}/content?version={v.Number}");
    [RelayCommand]
    async Task Restore(FileVersionDto v)
    {
        if (shell.Dialogs.Confirm(L.F("w.restore.confirm", v.Number)) && await shell.RunAsync(() => shell.State.Api.PostAsync($"files/{file.Id}/restore", new RestoreVersion(v.Number)))) Restored?.Invoke();
    }
    [RelayCommand] void Close() => shell.Overlay = null;
}

/// <summary>One row of the composer: a task to send now, or a step of a template.</summary>
public sealed partial class ComposeRow : ObservableObject
{
    readonly AppState _state;
    public ComposeRow(AppState state, int step, bool isTemplate)
    {
        (_state, Step, IsTemplate) = (state, step, isTemplate);
        Departments = state.DepartmentOptions(false); Priorities = AppState.Priorities();
        Priority = Priorities.First(p => Equals(p.Value, Shared.Priority.Normal));
        OnDepartmentChanged(null);
    }
    public bool IsTemplate { get; }
    public bool IsTask => !IsTemplate;
    public Option[] Departments { get; }
    public Option[] Priorities { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StepText))] public partial int Step { get; set; }
    public string StepText => L.F("s.step", Step);
    /// <summary>Section, person, priority and the like. Most tasks need only a title and a department.</summary>
    [ObservableProperty] public partial bool ShowMore { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Instructions { get; set; } = "";
    [ObservableProperty] public partial Option? Department { get; set; }
    [ObservableProperty] public partial Option[] Sections { get; set; } = [];
    [ObservableProperty] public partial Option? Section { get; set; }
    [ObservableProperty] public partial Option[] Users { get; set; } = [];
    [ObservableProperty] public partial Option? User { get; set; }
    [ObservableProperty] public partial Option Priority { get; set; }
    [ObservableProperty] public partial DateTime? Due { get; set; }
    [ObservableProperty] public partial string Days { get; set; } = "";
    partial void OnDepartmentChanged(Option? value)
    {
        var none = new Option(null, L.T("s.everysection"));
        Sections = value is null ? [none] : _state.SectionOptions((Guid?)value.Value, none.Text); Section = Sections[0];
        Users = value is null ? [new(null, L.T("none"))] : _state.UserOptions((Guid?)value.Value, true); User = Users[0];
    }
    string? Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    public void Validate()
    {
        if (Clean(Title) is null) throw new FormProblem(L.F("required", L.T("k.title")));
        if (Department is null) throw new FormProblem(L.F("required", L.T("u.department")));
        if (IsTemplate && Days.Trim() != "" && !(int.TryParse(Days, out var d) && d is > 0 and <= 3650)) throw new FormProblem(L.F("s.daysbad", L.T("s.days")));
    }
    public NewTask ToTask(Guid id) => new(id, Title.Trim(), Clean(Instructions), (Guid)Department!.Value!, (Guid?)Section?.Value, (Guid?)User?.Value, (Priority)Priority.Value!, Due is { } d ? d.Date.AddDays(1).AddSeconds(-1).ToUniversalTime() : null, Step);
    public TemplateStepDto ToStep() => new(Step, Title.Trim(), Clean(Instructions), (Guid)Department!.Value!, null, (Guid?)Section?.Value, int.TryParse(Days, out var d) ? d : null, (Priority)Priority.Value!);
    public static ComposeRow From(AppState s, TemplateStepDto t)
    {
        var r = new ComposeRow(s, t.Order, true) { Title = t.Title, Instructions = t.Instructions ?? "", Days = t.DueInDays?.ToString() ?? "", ShowMore = t.Instructions is not null || t.SectionId is not null || t.DueInDays is not null };
        r.Department = r.Departments.FirstOrDefault(d => Equals(d.Value, t.DepartmentId));
        r.Section = r.Sections.FirstOrDefault(x => Equals(x.Value, t.SectionId)) ?? r.Sections[0];
        r.Priority = r.Priorities.First(p => Equals(p.Value, t.Priority));
        return r;
    }
}

public sealed partial class ComposeViewModel : ObservableObject
{
    readonly AppState _state; readonly Func<ComposeViewModel, Task> _submit;
    public string Title { get; }
    public string SubmitText { get; }
    public bool IsTemplate { get; }
    public bool CanShare => _state.Has(Permissions.AdminOrganization);
    public ObservableCollection<ComposeRow> Rows { get; } = [];
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial bool IsShared { get; set; }
    [ObservableProperty] public partial string? Problem { get; set; }
    public event Action? Finished;

    ComposeViewModel(AppState state, string title, string submitText, bool template, Func<ComposeViewModel, Task> submit) => (_state, Title, SubmitText, IsTemplate, _submit) = (state, title, submitText, template, submit);
    public static ComposeViewModel ForTasks(AppState s, DateTime? due, Func<IReadOnlyList<ComposeRow>, Task> send)
    {
        var m = new ComposeViewModel(s, L.T("s.compose"), L.T("s.send"), false, x => send(x.Rows));
        m.Rows.Add(new ComposeRow(s, 1, false) { Due = due?.ToLocalTime().Date });
        return m;
    }
    public static ComposeViewModel ForTemplate(AppState s, TemplateDto? t, Func<SaveTemplate, Task> save)
    {
        var m = new ComposeViewModel(s, t?.Name ?? L.T("tp.new"), L.T("save"), true, x => x.Name.Trim() == "" ? throw new FormProblem(L.F("required", L.T("tp.name")))
            : save(new(x.Name.Trim(), x.Description.Trim() is { Length: > 0 } d ? d : null, x.IsShared ? null : t?.DepartmentId ?? s.User.DepartmentId, x.IsActive, [.. x.Rows.Select(r => r.ToStep())])))
        { Name = t?.Name ?? "", Description = t?.Description ?? "", IsActive = t?.IsActive ?? true };
        m.IsShared = m.CanShare && (t is null ? s.User.DepartmentId is null : t.DepartmentId is null);
        foreach (var step in t?.Steps ?? []) m.Rows.Add(ComposeRow.From(s, step));
        if (m.Rows.Count == 0) m.Rows.Add(new(s, 1, true));
        return m;
    }
    int Last => Rows.Select(r => r.Step).DefaultIfEmpty(0).Max();
    [RelayCommand] void AddParallel() => Rows.Add(new(_state, Math.Max(1, Last), IsTemplate) { Due = Rows.LastOrDefault()?.Due });
    [RelayCommand] void AddStep() => Rows.Add(new(_state, Last + 1, IsTemplate) { Due = Rows.LastOrDefault()?.Due });
    [RelayCommand] void Remove(ComposeRow r) { if (Rows.Count > 1) Rows.Remove(r); }
    [RelayCommand]
    async Task Submit()
    {
        Problem = null;
        try { foreach (var r in Rows) r.Validate(); await _submit(this); Finished?.Invoke(); }
        catch (FormProblem e) { Problem = e.Message; }
        catch (Core.ApiException e) { Problem = L.Error(e); }
    }
}

/// <summary>A stop on the way of a transaction through the departments.</summary>
public sealed record Stop(string Place, string Text, string Tone, bool IsDone, bool IsCurrent, bool IsLast)
{
    public string Icon => IsDone ? "I.check" : Tone == "Bad" ? "I.alert" : "I.clock";
    public static bool Active(WorkTaskStatus s) => s is WorkTaskStatus.Sent or WorkTaskStatus.Received or WorkTaskStatus.InProgress or WorkTaskStatus.Submitted or WorkTaskStatus.Returned or WorkTaskStatus.Rejected;
    public static IReadOnlyList<Stop> Of(TransactionDetails d)
    {
        // A cancelled task is not on the way any more.
        var stages = d.Tasks.Where(t => t.Status != WorkTaskStatus.Cancelled).GroupBy(t => (t.RunId, t.StepOrder)).Select(g => g.ToList()).ToList();
        var stops = new List<Stop> { new(d.DepartmentName, L.T("t.started"), "Good", stages.Count > 0, stages.Count == 0 && d.Status is not (TransactionStatus.Closed or TransactionStatus.Cancelled), stages.Count == 0) };
        for (var i = 0; i < stages.Count; i++)
        {
            // A stage is as far as the task that is least far.
            var behind = stages[i].FirstOrDefault(t => Active(t.Status)) ?? stages[i].FirstOrDefault(t => t.Status != WorkTaskStatus.Accepted) ?? stages[i][0];
            stops.Add(new(string.Join(L.Arabic ? "، " : ", ", stages[i].Select(t => t.ToDepartmentName).Distinct()), Labels.Of(behind.Status, L.Arabic), Format.Tone(behind.Status), behind.Status == WorkTaskStatus.Accepted, Active(behind.Status), i == stages.Count - 1));
        }
        return stops;
    }
}
