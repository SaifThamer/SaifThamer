using System.Net;
using System.Net.Sockets;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Server;
using InternalWorkflow.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InternalWorkflow.Tests;

/// <summary>
/// Installs and starts the real server: the "setup" command, real PostgreSQL, real TLS, real disk. Needs
///   IW_TEST_PG      superuser connection string, e.g. "Host=127.0.0.1;Port=5432;Username=postgres;Password=...;Database=postgres"
///   IW_TEST_PG_BIN  folder with pg_dump and pg_restore
/// </summary>
public sealed class ServerFixture : IAsyncLifetime
{
    public const string AdminPassword = "Admin-pass-12345", UserPassword = "Start-pass-12345", ChangedPassword = "Changed-pass-678";
    static readonly string PgAdmin = Environment.GetEnvironmentVariable("IW_TEST_PG") ?? throw new InvalidOperationException("Set IW_TEST_PG; see ServerFixture.");
    public static readonly string PgBin = Environment.GetEnvironmentVariable("IW_TEST_PG_BIN") ?? "/usr/lib/postgresql/16/bin";
    readonly string _database = "iw_test_" + Guid.NewGuid().ToString("N")[..8];
    readonly List<ApiClient> _clients = [];

    public const int LoginLimit = 400;
    public string Folder { get; } = Directory.CreateTempSubdirectory("iwtest").FullName;
    public ServerOptions Options { get; private set; } = null!;
    public TrustInfo Trust { get; private set; } = null!;
    public WebApplication App { get; private set; } = null!;
    public ApiClient Admin { get; private set; } = null!;
    public Dictionary<string, Guid> Dept { get; } = [];
    public Dictionary<string, Guid> User { get; } = [];
    public Dictionary<string, RoleDto> Role { get; private set; } = [];

    static int FreePort(SocketType type)
    {
        using var s = new Socket(AddressFamily.InterNetwork, type, type == SocketType.Dgram ? ProtocolType.Udp : ProtocolType.Tcp);
        s.Bind(new IPEndPoint(IPAddress.Any, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("IW_PG_ADMIN", PgAdmin);
        Environment.SetEnvironmentVariable("IW_ADMIN_PASSWORD", AdminPassword);
        await Cli.SetupAsync(["setup", "--pg-bin", PgBin, "--database", _database, "--port", FreePort(SocketType.Stream).ToString(), "--host", "localhost"], Folder);
        Options = ServerOptions.Load(Folder);
        Options.DiscoveryPort = FreePort(SocketType.Dgram);
        Options.LoginAttemptsPerMinute = LoginLimit;
        // Stands in for Defender: 2 for a file with the word VIRUS, and also 2 with Defender's message when the scanner itself fails.
        var windows = OperatingSystem.IsWindows();
        var scanner = Path.Combine(Folder, windows ? "scan.cmd" : "scan.sh");
        await File.WriteAllTextAsync(scanner, windows
            ? "@echo off\r\nfindstr BROKEN \"%~1\" >nul && (echo CmdTool: Failed with hr = 0x80070422& exit 2)\r\nfindstr VIRUS \"%~1\" >nul && exit 2\r\nexit 0\r\n"
            : "#!/bin/sh\ngrep -q BROKEN \"$1\" && echo 'CmdTool: Failed with hr = 0x80070422' && exit 2\ngrep -q VIRUS \"$1\" && exit 2\nexit 0\n");
        if (!windows) File.SetUnixFileMode(scanner, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        (Options.ScannerCommand, Options.ScannerArguments) = (scanner, "\"{file}\"");
        Trust = TrustInfo.FromFile(Options.TrustPath)!;
        await StartAsync();
        Admin = await LoginAsync("admin", AdminPassword);

        foreach (var (code, name) in new[] { ("OPS", "قسم التشغيل"), ("GIS", "شعبة GIS"), ("DSN", "الدراسات والتصاميم"), ("FIN", "المالية") })
            Dept[code] = await Admin.PostAsync<Guid>("org/departments", new SaveDepartment(code, name, null, null));
        Role = (await Admin.GetAsync<List<RoleDto>>("roles")).ToDictionary(r => r.Name);
        foreach (var (user, dept, role) in new[] { ("ops.manager", "OPS", "Department Manager"), ("ops.employee", "OPS", "Employee"), ("gis.manager", "GIS", "Department Manager"), ("gis.employee", "GIS", "Employee"),
                     ("dsn.employee", "DSN", "Employee"), ("fin.employee", "FIN", "Employee"), ("ops.reader", "OPS", "Read Only User") })
            User[user] = await CreateUserAsync(user, Dept[dept], Role[role].Id);
    }

    public async Task StartAsync() { App = ServerApp.Create(Options); await ServerApp.MigrateAsync(App); await App.StartAsync(); }
    public async Task StopAsync() { await App.StopAsync(); await App.DisposeAsync(); }

    public async Task<Guid> CreateUserAsync(string name, Guid? dept, params Guid[] roles)
    {
        var id = await Admin.PostAsync<Guid>("users", new SaveUser(name, "موظف " + name, null, null, dept, null, true, roles, UserPassword));
        using var c = Anonymous();
        await c.LoginAsync(name, UserPassword, "SETUP", "1.0.0");
        await c.PostAsync("auth/password", new ChangePasswordRequest(UserPassword, ChangedPassword));
        return id;
    }

    public ApiClient Anonymous() => new("localhost", Options.HttpsPort, Trust);
    public async Task<ApiClient> LoginAsync(string user, string password = ChangedPassword, string? machine = null)
    {
        var c = Anonymous();
        await c.LoginAsync(user, password, machine ?? "PC-" + user, "1.0.0");
        lock (_clients) _clients.Add(c);
        return c;
    }

    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> body) { await using var s = App.Services.CreateAsyncScope(); return await body(s.ServiceProvider.GetRequiredService<AppDbContext>()); }

    public string TempFile(string name, string content)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Folder, "tmp", Guid.NewGuid().ToString("N"))).FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) c.Dispose();
        await StopAsync();
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(PgAdmin);
        await admin.OpenAsync();
        var names = new List<string>();
        await using (var list = new NpgsqlCommand($"SELECT datname FROM pg_database WHERE datname LIKE '{_database}%'", admin)) await using (var r = await list.ExecuteReaderAsync()) while (await r.ReadAsync()) names.Add(r.GetString(0));
        foreach (var n in names) await new NpgsqlCommand($"DROP DATABASE \"{n}\" WITH (FORCE)", admin).ExecuteNonQueryAsync();
        await new NpgsqlCommand($"DROP ROLE \"{_database}\"", admin).ExecuteNonQueryAsync();
        Directory.Delete(Folder, true);
    }
}

// Each class gets its own server and database, so the classes run side by side.

public static class Extensions
{
    public static async Task<ApiException> FailsAsync(this Task call, string code)
    {
        var e = await Assert.ThrowsAsync<ApiException>(() => call);
        Assert.Equal(code, e.Code);
        return e;
    }
    public static Task<TransactionDetails> NewTransactionAsync(this ApiClient c, string title, bool draft = false) =>
        c.PostAsync<TransactionDetails>("transactions", new CreateTransaction(Guid.CreateVersion7(), title, null, null, Priority.Normal, null, draft));
    public static Task SendTaskAsync(this ApiClient c, Guid transaction, params NewTask[] tasks) => c.PostAsync($"transactions/{transaction}/tasks", new SendTasks(tasks));
    public static NewTask Task(string title, Guid dept, int step = 1, DateTime? due = null) => new(Guid.CreateVersion7(), title, null, dept, null, null, Priority.Normal, due, step);
    public static Task<TaskDto> ActAsync(this ApiClient c, Guid task, string action, string? note = null, Guid? user = null) => c.PostAsync<TaskDto>($"tasks/{task}/actions", new TaskActionRequest(action, note, user));
    public static async Task DoAsync(this ApiClient c, Guid task, string result = "تم")
    { await c.ActAsync(task, TaskActions.Receive); await c.ActAsync(task, TaskActions.Start); await c.ActAsync(task, TaskActions.Submit, result); }
    public static Task<Guid> UploadFileAsync(this ApiClient c, Guid transaction, string path, string? name = null, Guid? id = null) =>
        c.UploadAsync<Guid>($"transactions/{transaction}/files?fileId={id ?? Guid.CreateVersion7()}&name={Uri.EscapeDataString(name ?? Path.GetFileName(path))}", path);
    public static Task<TransactionDetails> LoadAsync(this ApiClient c, Guid id) => c.GetAsync<TransactionDetails>($"transactions/{id}");
    public static async Task<FileDto> FileAsync(this ApiClient c, Guid transaction, Guid file) => (await c.GetAsync<WorkspaceDto>($"transactions/{transaction}/files")).Files.Single(f => f.Id == file);
}
