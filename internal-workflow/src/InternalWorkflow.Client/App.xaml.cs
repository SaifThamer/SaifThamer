using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using InternalWorkflow.Client.Core;
using Microsoft.Extensions.DependencyInjection;

namespace InternalWorkflow.Client;

public partial class App : System.Windows.Application
{
    public static App Instance => (App)Current;
    IServiceProvider _services = null!;
    AppState _state = null!;
    Shell? _shell;
    MainWindow? _window;
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var admin = e.Args.Contains("--admin");
        // Two copies would share one folder of open edits, so a second start only reports that the program is open.
        _single = new Mutex(true, admin ? @"Local\InternalWorkflow.Admin" : @"Local\InternalWorkflow.Client", out var first);
        DispatcherUnhandledException += (_, x) => { Log(x.Exception); new Dialogs().Error(x.Exception.Message); x.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, x) => { Log(x.Exception); x.SetObserved(); };
        _state = new AppState(ClientSettings.Load());
        _services = new ServiceCollection().AddSingleton(_state).AddSingleton<IDialogs, Dialogs>().AddSingleton(new StartOptions(admin)).AddTransient<LoginViewModel>().AddTransient<Shell>().BuildServiceProvider();
        LoadLanguage(_state.Settings.Language);
        if (!first) { new Dialogs().Info(L.T("app.running")); Shutdown(); return; }
        FileWork.CleanViews();
        ShowLogin(null);
    }

    static void Log(Exception e)
    {
        try { Directory.CreateDirectory(ClientSettings.Folder); File.AppendAllText(Path.Combine(ClientSettings.Folder, "errors.log"), $"{DateTime.Now:s} {e}\n\n"); } catch (IOException) { }
    }

    /// <summary>Texts are read when a view is loaded, so changing the language reloads the views.</summary>
    void LoadLanguage(string language)
    {
        L.Arabic = language != "en";
        // One unambiguous date format in every date box, with month names in the chosen language.
        var culture = (CultureInfo)CultureInfo.GetCultureInfo(L.Arabic ? "ar-IQ" : "en-GB").Clone();
        culture.DateTimeFormat.Calendar = new GregorianCalendar();
        culture.DateTimeFormat.ShortDatePattern = "yyyy-MM-dd";
        culture.NumberFormat = CultureInfo.InvariantCulture.NumberFormat;
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = culture;
        Resources.MergedDictionaries.Clear();
        foreach (var name in new[] { "Theme", "Views/Common", "Views/Pages", "Views/Transaction", "Views/Admin" })
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/{typeof(App).Assembly.GetName().Name};component/{name}.xaml", UriKind.Relative) });
    }

    public async void SetLanguage(string language)
    {
        if (L.Arabic == (language != "en")) return;
        _state.Settings.Language = language; _state.Settings.Save();
        var signedIn = _shell is not null;
        if (_shell is not null) await _shell.DisposeAsync();
        LoadLanguage(language);
        if (signedIn) await ShowShellAsync("settings"); else ShowLogin(null);
    }

    void ShowWindow(object content)
    {
        var old = _window;
        if (old is not null) old.Closing -= OnClosing;
        _window = new MainWindow { Content = new System.Windows.Controls.ContentControl { Content = content, Focusable = false, FlowDirection = Dialogs.Direction }, Title = L.T("app"), Width = _state.Settings.Width, Height = _state.Settings.Height };
        if (old is not null) (_window.WindowStartupLocation, _window.Left, _window.Top, _window.WindowState) = (WindowStartupLocation.Manual, old.RestoreBounds.Left, old.RestoreBounds.Top, old.WindowState);
        _window.SizeChanged += (_, e) => (content as Shell)?.Fit(e.NewSize.Width);
        _window.Closing += OnClosing;
        _window.Closed += (s, _) => { if (s == _window) Shutdown(); };
        _window.Show();
        old?.Close();
    }

    async void ShowLogin(string? why)
    {
        _shell = null;
        var login = _services.GetRequiredService<LoginViewModel>();
        login.SignedIn += async () => await ShowShellAsync(null);
        login.LanguageSwitched += () => SetLanguage(L.Arabic ? "en" : "ar");
        ShowWindow(login);
        await login.StartAsync(why);
    }

    async Task ShowShellAsync(string? open)
    {
        var shell = _shell = _services.GetRequiredService<Shell>();
        shell.SignedOut += ShowLogin;
        try { await shell.StartAsync(); }
        catch (ApiException e) { new Dialogs().Error(L.Error(e)); ShowLogin(null); return; }
        ShowWindow(shell);
        if (open is not null) shell.Open(open);
        else await OfferUpdateAsync(shell, explicitly: false);
    }

    public async Task OfferUpdateAsync(Shell shell, bool explicitly)
    {
        InternalWorkflow.Contracts.UpdateManifest? found = null;
        try { found = await Updater.CheckAsync(_state.Api, AppState.Version); }
        catch (ApiException e) { if (explicitly) shell.Dialogs.Error(L.Error(e)); return; }
        if (found is null) { if (explicitly) shell.Toast(L.T("se.uptodate")); return; }
        if (!shell.Dialogs.Confirm(L.F("se.update.found", found.Version)) || !shell.MayLeave()) return;
        string? package = null;
        if (!await shell.RunAsync(async () => package = await Updater.DownloadAsync(_state.Api, found, Path.Combine(ClientSettings.Folder, "updates"), shell.Transfer(L.F("w.downloading", found.Version))))) return;
        try { Process.Start(new ProcessStartInfo(package!, "/SILENT /CLOSEAPPLICATIONS") { UseShellExecute = true }); }
        catch (Win32Exception e) { shell.Dialogs.Error(e.Message); return; }
        await _state.Api.LogoutAsync();
        Shutdown();
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        var w = (Window)sender!;
        if (_shell is not null && !_shell.MayLeave()) { e.Cancel = true; return; }
        if (w.WindowState == WindowState.Normal) { (_state.Settings.Width, _state.Settings.Height) = (w.ActualWidth, w.ActualHeight); _state.Settings.Save(); }
        if (_shell is null) return;
        // Finish signing out before the process ends, so the session does not linger on the server.
        e.Cancel = true; w.Hide(); w.Closing -= OnClosing;
        await _shell.DisposeAsync();
        await Task.WhenAny(_state.Api.LogoutAsync(), Task.Delay(3000));
        Shutdown();
    }
}
