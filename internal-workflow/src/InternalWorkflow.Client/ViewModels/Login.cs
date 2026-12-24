using System.IO;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

public sealed partial class LoginViewModel(AppState state, IDialogs dialogs, StartOptions options) : ObservableObject
{
    public event Action? SignedIn;
    public event Action? LanguageSwitched;
    public string Heading => L.T(options.AdminMode ? "app.admin" : "app");
    public string Version => "v" + AppState.Version;
    [ObservableProperty] public partial string UserName { get; set; } = state.Settings.UserName ?? "";
    [ObservableProperty] public partial string? Problem { get; set; }
    [ObservableProperty] public partial string Connection { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SignInCommand))] public partial bool IsConnected { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SignInCommand))] public partial bool IsBusy { get; set; }
    bool CanSignIn => IsConnected && !IsBusy;

    public async Task StartAsync(string? why) { Problem = why; await Connect(); }

    [RelayCommand]
    async Task Connect()
    {
        IsBusy = true; IsConnected = false; Connection = L.T("connecting");
        try
        {
            if (ClientSettings.LoadTrust() is not { } trust) { Connection = L.T("notfound"); await FindFirstAsync(); return; }
            if (await ServerLocator.ConnectAsync(trust, state.Settings.Host, state.Settings.Port) is { } api) Use(api);
            else Connection = L.T("notfound");
        }
        finally { IsBusy = false; }
    }

    void Use(ApiClient api)
    {
        state.Api = api;
        (state.Settings.Host, state.Settings.Port) = (api.BaseAddress.Host, api.BaseAddress.Port);
        state.Settings.Save();
        IsConnected = true; Connection = L.F("connected.to", api.Trust.ServerName);
    }

    /// <summary>No trust file was installed: find a server, but let a person compare the fingerprint before believing it.</summary>
    async Task FindFirstAsync()
    {
        var found = await ServerLocator.DiscoverAsync();
        if (found.Count == 1) await PairAsync(found[0].Address.ToString(), found[0].Reply.Port);
    }
    async Task<bool> PairAsync(string host, int port)
    {
        TrustInfo trust;
        try { trust = await ServerLocator.ProbeAsync(host, port); }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or ApiException or System.Security.Authentication.AuthenticationException) { return false; }
        var print = string.Join(" ", trust.Fingerprint.Chunk(4).Select(c => new string(c)));
        // Marked left-to-right so the groups keep their order inside an Arabic sentence.
        if (!dialogs.Confirm(L.F("trust.body", trust.ServerName, $"\n\n\u200E{print}\u200E\n\n"), L.T("trust.title"))) return true;
        ClientSettings.SaveTrust(trust);
        if (await ServerLocator.TryAsync(host, port, trust) is { } api) Use(api);
        return true;
    }

    [RelayCommand]
    async Task Manual()
    {
        string host = "", port = "";
        if (!dialogs.Form(L.T("manual"), [new("host", L.T("host")) { Required = true, Value = state.Settings.Host }, new("port", L.T("port")) { Required = true, Value = state.Settings.Port }],
            v => { (host, port) = (v.Text("host").Trim(), v.Text("port")); return int.TryParse(port, out var p) && p is > 0 and < 65536 ? Task.CompletedTask : throw new FormProblem(L.F("required", L.T("port"))); }, L.T("ok"))) return;
        IsBusy = true; Connection = L.T("connecting"); IsConnected = false;
        try
        {
            if (ClientSettings.LoadTrust() is { } trust && await ServerLocator.TryAsync(host, int.Parse(port), trust) is { } api) { Use(api); return; }
            if (!await PairAsync(host, int.Parse(port)) || !IsConnected) Connection = L.T("notfound");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanSignIn))]
    async Task SignIn(System.Windows.Controls.PasswordBox box)
    {
        if (UserName.Trim() == "" || box.Password == "") { Problem = L.T("e.required"); return; }
        IsBusy = true; Problem = null;
        try
        {
            var r = await state.Api.LoginAsync(UserName.Trim(), box.Password, Environment.MachineName, AppState.Version);
            var current = box.Password;
            state.User = r.User;
            if (r.User.MustChangePassword && !ChangePassword(dialogs, state, current)) { await state.Api.LogoutAsync(); return; }
            state.Settings.UserName = UserName.Trim(); state.Settings.Save();
            SignedIn?.Invoke();
        }
        catch (ApiException e) { Problem = L.Error(e); }
        finally { box.Clear(); IsBusy = false; }
    }

    /// <param name="current">The temporary password that was just typed, when the change is mandatory.</param>
    public static bool ChangePassword(IDialogs dialogs, AppState state, string? current = null) => dialogs.Form(L.T("password.change"),
        [
            current is not null ? new Field("info", L.T("password.must"), FieldKind.Info) : new("current", L.T("password.current"), FieldKind.Password) { Required = true },
            new("new", L.T("password.new"), FieldKind.Password) { Required = true }, new("repeat", L.T("password.repeat"), FieldKind.Password) { Required = true }
        ],
        v => v.Text("new") != v.Text("repeat") ? throw new FormProblem(L.T("password.mismatch")) : state.Api.PostAsync("auth/password", new ChangePasswordRequest(current ?? v.Text("current"), v.Text("new"))));

    [RelayCommand] void SwitchLanguage() => LanguageSwitched?.Invoke();
}
