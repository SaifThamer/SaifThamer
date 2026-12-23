using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;
using System.IO;

namespace InternalWorkflow.Client;

public sealed partial class MessageItem(MessageDto m, bool mine) : ObservableObject
{
    public MessageDto Message { get; } = m;
    public bool IsMine { get; } = mine;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Footer))] public partial bool IsRead { get; set; } = m.IsRead;
    public string Footer => Format.Date(Message.SentAt) + (IsMine ? " - " + L.T(IsRead ? "c.read" : "c.sent") : "");
}

/// <summary>The messages of one conversation. Used by the chat page and inside a transaction.</summary>
public sealed partial class ChatPanel(Shell shell) : ObservableObject
{
    ApiClient Api => shell.State.Api;
    Guid _id;
    /// <summary>Kept until the server confirms the message, so sending again after a failure cannot post it twice.</summary>
    Guid _next = Guid.CreateVersion7();
    readonly List<AttachmentDto> _attached = [];
    public ObservableCollection<MessageItem> Messages { get; } = [];
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string Input { get; set; } = "";
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial string? AttachedText { get; set; }
    [ObservableProperty] public partial bool HasOlder { get; set; }
    public bool CanSend => shell.State.Has(Permissions.MessagesSend);

    public async Task OpenAsync(Guid id, string title)
    {
        if (_id != id) { Input = ""; SearchText = ""; _attached.Clear(); AttachedText = null; _next = Guid.CreateVersion7(); }
        (_id, Title, IsOpen) = (id, title, true);
        await ReloadAsync();
    }
    MessageItem Item(MessageDto m) => new(m, m.SenderId == shell.State.User.Id);
    Task<List<MessageDto>> PageAsync(DateTime? before) => Api.GetAsync<List<MessageDto>>($"conversations/{_id}/messages?text={Uri.EscapeDataString(SearchText)}{(before is { } b ? "&before=" + Uri.EscapeDataString(b.ToUniversalTime().ToString("o")) : "")}", background: true);
    public async Task ReloadAsync()
    {
        var id = _id;
        var list = await PageAsync(null);
        if (id != _id) return; // another conversation was chosen meanwhile
        Messages.Clear();
        foreach (var m in list) Messages.Add(Item(m));
        HasOlder = list.Count == 60;
        await MarkReadAsync();
    }
    async Task MarkReadAsync() { try { await Api.PostAsync($"conversations/{_id}/read", null, retry: true, background: true); await shell.RefreshBadgesAsync(); } catch (ApiException) { } }
    public async void Refresh() { if (IsOpen) try { await ReloadAsync(); } catch (ApiException) { } }
    [RelayCommand] Task Search() => shell.RunAsync(ReloadAsync);
    [RelayCommand]
    Task Older() => shell.RunAsync(async () =>
    {
        if (Messages.Count == 0) return;
        var list = await PageAsync(Messages[0].Message.SentAt);
        for (var i = 0; i < list.Count; i++) Messages.Insert(i, Item(list[i]));
        HasOlder = list.Count == 60;
    });
    [RelayCommand]
    async Task Send()
    {
        if (!IsOpen || (Input.Trim() == "" && _attached.Count == 0)) return;
        await shell.RunAsync(async () =>
        {
            var sent = await Api.PostAsync<MessageDto>($"conversations/{_id}/messages", new SendMessage(_next, Input.Trim(), [.. _attached.Select(a => a.Id)]), retry: true);
            if (Messages.All(m => m.Message.Id != sent.Id)) Messages.Add(Item(sent));
            (Input, AttachedText, _next) = ("", null, Guid.CreateVersion7()); _attached.Clear();
        });
    }
    [RelayCommand]
    async Task Attach()
    {
        foreach (var path in shell.Dialogs.PickFiles(true))
        {
            var name = Path.GetFileName(path);
            if (!await shell.RunAsync(async () => _attached.Add(await Api.UploadAsync<AttachmentDto>($"conversations/{_id}/attachments?attachmentId={Guid.CreateVersion7()}&name={Uri.EscapeDataString(name)}", path, shell.Transfer(L.F("w.uploading", name)))))) break;
        }
        AttachedText = _attached.Count == 0 ? null : string.Join("، ", _attached.Select(a => a.Name));
    }
    [RelayCommand] void ClearAttached() { _attached.Clear(); AttachedText = null; }
    [RelayCommand] Task Download(AttachmentDto a) => shell.Files.SaveAsAsync(a.Name, $"attachments/{a.Id}");
    public void OnMessage(MessageDto m)
    {
        if (!IsOpen || m.ConversationId != _id || SearchText != "" || Messages.Any(x => x.Message.Id == m.Id)) return;
        Messages.Add(Item(m));
        if (m.SenderId != shell.State.User.Id) _ = MarkReadAsync();
    }
    public void OnRead(Guid id) { if (id == _id) foreach (var m in Messages.Where(x => x.IsMine)) m.IsRead = true; }
}

public sealed partial class ChatPage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.chat");
    public Guid? InitialId { get; set; }
    public ChatPanel Panel { get; } = new(shell);
    public bool CanStart => S.Has(Permissions.MessagesSend);
    [ObservableProperty] public partial IReadOnlyList<ConversationDto> Conversations { get; set; } = [];
    [ObservableProperty] public partial ConversationDto? Selected { get; set; }
    bool _refreshing;
    partial void OnSelectedChanged(ConversationDto? value) { if (!_refreshing && value is not null) _ = Shell.RunAsync(() => Panel.OpenAsync(value.Id, value.Title)); }
    protected override async Task FetchAsync()
    {
        var keep = InitialId ?? Selected?.Id; var open = InitialId is not null; InitialId = null;
        var list = await Api.GetAsync<List<ConversationDto>>("conversations", background: true);
        _refreshing = !open;
        Conversations = list; Selected = list.FirstOrDefault(c => c.Id == keep);
        _refreshing = false;
    }
    public override void OnMessage(MessageDto m) { Panel.OnMessage(m); _ = LoadAsync(); }
    public override void OnConversationRead(Guid id) => Panel.OnRead(id);
    public override void OnReconnected() => Panel.Refresh();
    [RelayCommand]
    async Task New()
    {
        var id = Guid.CreateVersion7(); Guid? opened = null;
        Option[] kinds = [new(ConversationType.Direct, L.T("c.direct")), new(ConversationType.Group, L.T("c.group")), .. S.User.DepartmentId is null ? Array.Empty<Option>() : [new Option(ConversationType.Departments, L.T("c.department"))]];
        ConversationType kind = ConversationType.Direct;
        if (kinds.Length > 1 && !Dialogs.Form(L.T("c.new"), [new("kind", L.T("c.kind"), FieldKind.Choice) { Options = kinds, Value = kinds[0].Value }], v => { kind = (ConversationType)v.Raw("kind")!; return Task.CompletedTask; }, L.T("next"))) return;
        var others = S.UserOptions(null, false).Where(o => !Equals(o.Value, S.User.Id)).ToArray();
        Field[] fields = kind switch
        {
            ConversationType.Direct => [new("user", L.T("c.direct"), FieldKind.Choice) { Required = true, Options = others }],
            ConversationType.Departments => [new("department", L.T("c.department"), FieldKind.Choice) { Required = true, Options = [.. S.DepartmentOptions(false).Where(d => !Equals(d.Value, S.User.DepartmentId))] }],
            _ => [new("name", L.T("c.groupname")) { Required = true }, new("users", L.T("c.members"), FieldKind.MultiChoice) { Options = others }]
        };
        if (Dialogs.Form(L.T("c.new"), fields, async v => opened = await Api.PostAsync<Guid>("conversations", kind switch
            {
                ConversationType.Direct => new StartConversation(id, kind, null, [v.Id("user")!.Value], null, null),
                ConversationType.Departments => new StartConversation(id, kind, null, null, v.Id("department"), null),
                _ => new StartConversation(id, kind, v.Text("name"), v.Ids("users"), null, null)
            }, retry: true), L.T("ok"))) { InitialId = opened; await LoadAsync(); }
    }
}
