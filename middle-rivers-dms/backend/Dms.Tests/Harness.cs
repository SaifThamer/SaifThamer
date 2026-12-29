using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dms.Core;
using Dms.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dms.Tests;

/// <summary>يشغل الخادم كاملاً على قاعدة PostgreSQL حقيقية مؤقتة تُحذف بعد الاختبارات.</summary>
public class Server : IAsyncLifetime
{
    static readonly string BaseCs = Environment.GetEnvironmentVariable("DMS_TEST_DB") ?? "Host=localhost;Username=dms;Password=dms";
    public string DbName { get; } = "dms_test_" + Guid.NewGuid().ToString("N")[..10];
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "dms-test-" + Guid.NewGuid().ToString("N")[..10]);
    public WebApplicationFactory<Program> App { get; private set; } = null!;
    public Client Admin { get; private set; } = null!;
    public const string Pw = "Test-pass-2468";
    public Dictionary<string, int> Units { get; } = [];
    readonly Dictionary<string, Client> _clients = [];

    public string Cs => $"{BaseCs};Database={DbName}";

    async Task Sql(string s)
    {
        await using var c = new NpgsqlConnection(BaseCs + ";Database=postgres;Pooling=false");
        await c.OpenAsync();
        await new NpgsqlCommand(s, c).ExecuteNonQueryAsync();
    }

    public async Task InitializeAsync()
    {
        await Sql($"CREATE DATABASE {DbName}");
        App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Dms", Cs);
            b.UseSetting("Dms:DataDir", DataDir);
            b.UseSetting("Dms:BackupPassphrase", "test-passphrase-for-backups");
            b.UseSetting("Dms:InitialAdminPassword", "Initial-pass-1357");
            b.UseSetting("Dms:LoginPerMinute", "100000");
        });
        Admin = New();
        await Admin.Login("مدير النظام", "Initial-pass-1357");
        await Admin.Post("/api/auth/password", new { current = "Initial-pass-1357", next = Pw });
        await Admin.Login("مدير النظام", Pw);
        foreach (var u in (await Admin.Get("/api/directory")).EnumerateArray()) Units[u.GetProperty("code").GetString()!] = u.GetProperty("id").GetInt32();
    }

    public Client New() => new(App);

    /// <summary>عميل مسجل الدخول بحساب القسم المحدد، على جهاز معتمد خاص به.</summary>
    public async Task<Client> As(string code, bool lead = false)
    {
        if (_clients.TryGetValue(code, out var c)) return c;
        var roles = (await Admin.Get("/api/admin/roles")).GetProperty("roles").EnumerateArray().ToDictionary(r => r.GetProperty("code").GetString()!, r => r.GetProperty("id").GetInt32());
        var name = "حساب " + code;
        var acc = await Admin.Post("/api/admin/accounts", new { unitId = Units[code], username = name, password = "First-pass-9753", roleIds = new[] { roles[lead ? "unit_lead" : "unit"] }, maxSessions = 10, isActive = true });
        return _clients[code] = await SignIn(name, "First-pass-9753", true);
    }

    public async Task<Client> SignIn(string name, string pw, bool change = false)
    {
        var c = New();
        c.UnitName = name;
        var r = await c.TryLogin(name, pw);
        if (r.StatusCode == HttpStatusCode.Forbidden)
        {
            await ApproveAll();
            await c.Login(name, pw);
        }
        else r.EnsureSuccessStatusCode();
        if (change)
        {
            await c.Post("/api/auth/password", new { current = pw, next = Pw });
            await c.Login(name, Pw);
        }
        return c;
    }

    public async Task ApproveAll()
    {
        foreach (var d in (await Admin.Get("/api/admin/devices")).EnumerateArray().Where(d => d.GetProperty("status").GetString() == "Pending"))
            await Admin.Put($"/api/admin/devices/{d.GetProperty("id").GetInt32()}", new { name = d.GetProperty("name").GetString(), status = "Allowed", unitId = (int?)null });
    }

    public async Task<T> Db<T>(Func<DmsDb, Task<T>> f)
    {
        await using var s = App.Services.CreateAsyncScope();
        return await f(s.ServiceProvider.GetRequiredService<DmsDb>());
    }

    public async Task DisposeAsync()
    {
        await App.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await Sql($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{DbName}' AND backend_type = 'client backend' AND usename = current_user");
        await Sql($"DROP DATABASE IF EXISTS {DbName}");
        if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true);
    }
}

public class ApiError(HttpStatusCode status, string code, string message) : Exception($"{(int)status} {code}: {message}")
{
    public int Status => (int)status;
    public string Code => code;
    public string Text => message;
}

public class Client
{
    readonly WebApplicationFactory<Program> _app;
    public readonly CookieContainer Cookies = new();
    public readonly HttpClient Http;
    public string UnitName = "";
    public string Csrf = "";

    public Client(WebApplicationFactory<Program> app)
    {
        _app = app;
        Http = app.CreateDefaultClient(new Uri("https://localhost"), new CookieHandler(Cookies));
    }

    class CookieHandler(CookieContainer jar) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var h = jar.GetCookieHeader(r.RequestUri!);
            if (h != "") r.Headers.Add("Cookie", h);
            var res = await base.SendAsync(r, ct);
            if (res.Headers.TryGetValues("Set-Cookie", out var set)) foreach (var s in set) jar.SetCookies(r.RequestUri!, s);
            return res;
        }
    }

    public Task<HttpResponseMessage> TryLogin(string user, string pw) => Http.PostAsJsonAsync("/api/auth/login", new { username = user, password = pw, deviceName = "جهاز اختبار" });

    public async Task Login(string user, string pw)
    {
        await Read(await TryLogin(user, pw));
        var me = await Get("/api/auth/me");
        Csrf = me.GetProperty("csrf").GetString()!;
        UnitName = me.GetProperty("unit").GetProperty("name").GetString()!;
        Http.DefaultRequestHeaders.Remove("X-CSRF");
        Http.DefaultRequestHeaders.Add("X-CSRF", Csrf);
    }

    static async Task<JsonElement> Read(HttpResponseMessage r)
    {
        var s = await r.Content.ReadAsStringAsync();
        if (r.IsSuccessStatusCode) return s == "" ? default : JsonDocument.Parse(s).RootElement;
        try { var e = JsonDocument.Parse(s).RootElement; throw new ApiError(r.StatusCode, e.GetProperty("code").GetString()!, e.GetProperty("message").GetString()!); }
        catch (JsonException) { throw new ApiError(r.StatusCode, "", s); }
    }

    public async Task<JsonElement> Get(string u) => await Read(await Http.GetAsync(u));
    public async Task<JsonElement> Post(string u, object? b = null) => await Read(await Http.PostAsJsonAsync(u, b ?? new { }));
    public async Task<JsonElement> Put(string u, object b) => await Read(await Http.PutAsJsonAsync(u, b));
    public async Task<JsonElement> Delete(string u) => await Read(await Http.DeleteAsync(u));

    public async Task<Guid> Upload(string name, byte[] data) =>
        (await Read(await Http.PutAsync("/api/files?name=" + Uri.EscapeDataString(name), new ByteArrayContent(data)))).GetProperty("id").GetGuid();

    public async Task<HubConnection> Hub(Action<HubConnection>? setup = null)
    {
        var h = new HubConnectionBuilder().WithUrl("https://localhost/hub", o =>
        {
            o.HttpMessageHandlerFactory = _ => _app.Server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            o.Headers["Cookie"] = Cookies.GetCookieHeader(new Uri("https://localhost/"));
        }).Build();
        setup?.Invoke(h);
        await h.StartAsync();
        return h;
    }

    // ───── اختصارات سير العمل ─────

    public static object Incoming(string subject = "طلب إعداد خريطة", string conf = "Normal", Guid[]? files = null, Guid? key = null) => new
    {
        number = "123/أ", bookDate = "2026-01-05", receivedDate = "2026-01-06", party = "وزارة الموارد المائية", subject, priority = "Normal", confidentiality = conf, needsReferral = true, attachmentIds = files, clientKey = key
    };

    public async Task<long> NewTx(string subject = "طلب إعداد خريطة", string conf = "Normal") => (await Post("/api/books/incoming", Incoming(subject, conf))).GetProperty("id").GetInt64();

    public Task<JsonElement> Refer(long tx, string mode, long? parent, params (int Unit, bool Mandatory)[] to) => Post($"/api/transactions/{tx}/referrals", new
    {
        mode, parentRecipientId = parent, recipients = to.Select(t => new { unitId = t.Unit, requirement = "المطلوب إنجازه", priority = "High", deadline = DateTime.UtcNow.AddDays(3), mandatory = t.Mandatory })
    });

    public Task<JsonElement> Act(long recipient, string action, string? text = null, Guid[]? files = null) => Post($"/api/recipients/{recipient}/action", new { action, text, attachmentIds = files });
    public Task<JsonElement> Tx(long id) => Get($"/api/transactions/{id}");
    public async Task<string> Status(long id) => (await Tx(id)).GetProperty("status").GetString()!;
    public async Task<long> Recipient(long tx, int unit) => (await Tx(tx)).GetProperty("recipients").EnumerateArray().Last(r => r.GetProperty("unitId").GetInt32() == unit).GetProperty("id").GetInt64();
}

public static class Files
{
    public static readonly byte[] Pdf = "%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF"u8.ToArray();
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
}

[CollectionDefinition("server")]
public class ServerCollection : ICollectionFixture<Server>;
