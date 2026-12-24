using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Server;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InternalWorkflow.Tests;

public class SecurityTests(ServerFixture f) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Client_finds_the_server_and_refuses_another_certificate()
    {
        using var found = await ServerLocator.ConnectAsync(f.Trust with { Host = null }, null, 0, f.Options.DiscoveryPort);
        Assert.NotNull(found);
        Assert.NotEmpty(await ServerLocator.DiscoverAsync(f.Options.DiscoveryPort, 500));
        var other = f.Trust with { Fingerprint = new string('A', 64) };
        Assert.Empty(await ServerLocator.DiscoverAsync(f.Options.DiscoveryPort, 500, other.Fingerprint));
        Assert.Null(await ServerLocator.TryAsync("localhost", f.Options.HttpsPort, other));
        Assert.Equal(f.Trust.Fingerprint, (await ServerLocator.ProbeAsync("localhost", f.Options.HttpsPort)).Fingerprint);
    }

    [Fact]
    public async Task Every_endpoint_needs_a_session_unless_listed()
    {
        string[] open = ["/api/info", "/api/auth/login", "/api/updates/manifest", "/api/updates/package"];
        using var http = new HttpClient(ApiClient.CreateHandler(f.Trust.Fingerprint)) { BaseAddress = new Uri($"https://localhost:{f.Options.HttpsPort}") };
        var routes = f.App.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().ToList();
        Assert.True(routes.Count > 70);
        foreach (var r in routes.Where(r => !open.Contains(r.RoutePattern.RawText)))
        {
            var path = System.Text.RegularExpressions.Regex.Replace(r.RoutePattern.RawText!, @"\{[^}]*guid\}", Guid.NewGuid().ToString()).Replace("{kind}", "ByDepartment");
            var method = r.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods[0] ?? "GET";
            var status = (int)(await http.SendAsync(new HttpRequestMessage(new HttpMethod(method), path))).StatusCode;
            Assert.True(status == 401, $"{method} {path} answered {status}");
        }
    }

    [Fact]
    public async Task People_set_only_their_own_small_jpeg_picture()
    {
        var me = await f.LoginAsync("fin.employee"); var other = await f.LoginAsync("gis.employee");
        async Task<byte[]?> Seen(string user) => (await other.GetAsync<List<ContactDto>>("directory")).Single(c => c.Id == f.User[user]).Photo;
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        await me.PutAsync("auth/photo", new SavePhoto(jpeg));
        Assert.Equal(jpeg, await Seen("fin.employee")); Assert.Null(await Seen("gis.employee"));
        await me.PutAsync("auth/photo", new SavePhoto([.. jpeg, 3]));
        Assert.Equal(7, (await Seen("fin.employee"))!.Length);
        await me.PutAsync("auth/photo", new SavePhoto("<html>"u8.ToArray())).FailsAsync("bad_photo");
        await me.PutAsync("auth/photo", new SavePhoto([.. jpeg, .. new byte[SavePhoto.MaxBytes]])).FailsAsync("bad_photo");
        await me.PutAsync("auth/photo", new SavePhoto(null));
        Assert.Null(await Seen("fin.employee"));
    }

    [Fact]
    public async Task Repeated_wrong_passwords_lock_the_account_even_in_parallel()
    {
        var id = await f.CreateUserAsync("lock.me", f.Dept["FIN"], f.Role["Employee"].Id);
        using var c = f.Anonymous();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ => { using var x = f.Anonymous(); await Assert.ThrowsAsync<ApiException>(() => x.LoginAsync("lock.me", "wrong", "X", "1")); }));
        await c.LoginAsync("lock.me", ServerFixture.ChangedPassword, "X", "1").FailsAsync("account_locked");
        await f.Admin.PostAsync($"users/{id}/password", new ResetPasswordRequest(ServerFixture.UserPassword));
        await c.LoginAsync("LOCK.ME", ServerFixture.UserPassword, "X", "1");
        await c.GetAsync<DashboardDto>("dashboard").FailsAsync("must_change_password");
        await c.PostAsync("auth/password", new ChangePasswordRequest(ServerFixture.UserPassword, "short1")).FailsAsync("weak_password");
        await c.PostAsync("auth/password", new ChangePasswordRequest(ServerFixture.UserPassword, "Another-pass-99"));
        await c.GetAsync<DashboardDto>("dashboard");
    }

    [Fact]
    public async Task Password_guessing_from_one_address_is_slowed_down()
    {
        // 127.0.0.2 is counted apart from the other tests.
        using var handler = ApiClient.CreateHandler(f.Trust.Fingerprint);
        handler.ConnectCallback = async (c, ct) =>
        {
            var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
            s.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("127.0.0.2"), 0));
            await s.ConnectAsync(System.Net.IPAddress.Loopback, c.DnsEndPoint.Port, ct);
            return new System.Net.Sockets.NetworkStream(s, true);
        };
        using var http = new HttpClient(handler) { BaseAddress = new Uri($"https://localhost:{f.Options.HttpsPort}") };
        var codes = await Task.WhenAll(Enumerable.Range(0, ServerFixture.LoginLimit + 5).Select(async _ =>
            (int)(await http.PostAsync("/api/auth/login", new StringContent("{", System.Text.Encoding.UTF8, "application/json"))).StatusCode));
        Assert.True(codes.Count(c => c == 429) >= 5);
    }

    [Fact]
    public async Task Passwords_and_tokens_are_not_stored()
    {
        var hashes = await f.DbAsync(db => db.Users.Select(u => u.PasswordHash).ToListAsync());
        Assert.DoesNotContain(hashes, h => h.Contains(ServerFixture.AdminPassword));
        Assert.False(await f.DbAsync(db => db.Sessions.AnyAsync(s => s.TokenHash == f.Admin.Token)));
    }

    [Fact]
    public async Task Idle_sessions_end_and_background_calls_do_not_keep_them_alive()
    {
        var c = await f.LoginAsync("fin.employee", machine: "IDLE");
        async Task Age(int minutes) => await f.DbAsync(db => db.Sessions.Where(s => s.Machine == "IDLE").ExecuteUpdateAsync(x => x.SetProperty(s => s.LastActivityAt, DateTime.UtcNow.AddMinutes(-minutes))));
        await Age(29);
        await c.GetAsync<CurrentUserDto>("auth/me", background: true);
        await c.GetAsync<CurrentUserDto>("auth/me");                                  // real use resets the clock
        Assert.True(await f.DbAsync(db => db.Sessions.AnyAsync(s => s.Machine == "IDLE" && s.LastActivityAt > DateTime.UtcNow.AddMinutes(-1))));
        await Age(31);
        var ended = false; c.SessionEnded += () => ended = true;
        await c.GetAsync<CurrentUserDto>("auth/me").FailsAsync("session_ended");
        Assert.True(ended);
    }

    [Fact]
    public async Task Logout_and_deactivation_end_sessions_at_once()
    {
        var id = await f.CreateUserAsync("leaver", f.Dept["FIN"], f.Role["Employee"].Id);
        var c = await f.LoginAsync("leaver");
        await f.Admin.PutAsync<Guid>($"users/{id}", new SaveUser("leaver", "Leaver", null, null, f.Dept["FIN"], null, false, [f.Role["Employee"].Id]));
        await c.GetAsync<CurrentUserDto>("auth/me").FailsAsync("session_ended");
        await f.LoginAsync("leaver").FailsAsync("account_disabled");
    }

    [Fact]
    public async Task Privileges_cannot_be_escalated()
    {
        var helpdesk = await f.Admin.PostAsync<Guid>("roles", new SaveRole("Helpdesk", "دعم", [Permissions.AdminUsers, Permissions.AdminPermissions]));
        var id = await f.CreateUserAsync("helpdesk", f.Dept["FIN"], helpdesk);
        var c = await f.LoginAsync("helpdesk");
        var admin = (await c.GetAsync<List<UserDto>>("users")).Single(u => u.UserName == "admin");
        await c.PostAsync($"users/{admin.Id}/password", new ResetPasswordRequest("Hacked-pass-123")).FailsAsync("forbidden");
        await c.PutAsync<Guid>($"users/{id}", new SaveUser("helpdesk", "x", null, null, null, null, true, [f.Role[Permissions.AdministratorRole].Id])).FailsAsync("forbidden");
        await c.PutAsync($"users/{id}/overrides", new[] { new OverrideDto(Permissions.TransactionsViewAll, true) }).FailsAsync("forbidden");
        await c.PostAsync<Guid>("roles", new SaveRole("Super", "x", Permissions.All)).FailsAsync("forbidden");
        await c.GetAsync<ServerStatusDto>("admin/status").FailsAsync("forbidden");
        await f.Admin.PutAsync<Guid>($"users/{admin.Id}", new SaveUser("admin", "x", null, null, null, null, true, [])).FailsAsync("last_admin");
        Assert.True(await f.DbAsync(db => db.AuditLogs.AnyAsync(l => l.Action == "access.denied" && l.UserName == "helpdesk")));
    }

    [Fact]
    public async Task User_override_beats_department_override_beats_role()
    {
        var id = await f.CreateUserAsync("override", f.Dept["FIN"], f.Role["Employee"].Id);
        var c = await f.LoginAsync("override");
        async Task<bool> Can() => (await c.GetAsync<CurrentUserDto>("auth/me")).Permissions.Contains(Permissions.TransactionsCreate);
        Assert.True(await Can());
        await f.Admin.PutAsync($"org/departments/{f.Dept["FIN"]}/overrides", new[] { new OverrideDto(Permissions.TransactionsCreate, false) });
        Assert.False(await Can());
        await c.NewTransactionAsync("x").FailsAsync("forbidden");
        await f.Admin.PutAsync($"users/{id}/overrides", new[] { new OverrideDto(Permissions.TransactionsCreate, true) });
        Assert.True(await Can());
        await f.Admin.PutAsync($"org/departments/{f.Dept["FIN"]}/overrides", Array.Empty<OverrideDto>());
    }

    [Fact]
    public async Task Audit_log_cannot_be_changed_even_with_sql()
    {
        foreach (var sql in new[] { "DELETE FROM \"AuditLogs\"", "UPDATE \"AuditLogs\" SET \"UserName\"='x'", "TRUNCATE \"AuditLogs\"" })
        {
            var e = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => f.DbAsync(db => db.Database.ExecuteSqlRawAsync(sql)));
            Assert.Contains("audit log", e.Message);
        }
    }

    [Fact]
    public async Task A_manager_audits_only_their_department()
    {
        var gis = await f.LoginAsync("gis.manager"); var ops = await f.LoginAsync("ops.manager");
        await ops.NewTransactionAsync("سري للتشغيل");
        var log = await gis.GetAsync<PagedResult<AuditDto>>("audit?page=1&size=500");
        Assert.NotEmpty(log.Items);
        Assert.DoesNotContain(log.Items, l => l.UserName.StartsWith("ops"));
        await (await f.LoginAsync("gis.employee")).GetAsync<PagedResult<AuditDto>>("audit?page=1&size=5").FailsAsync("forbidden");
    }

    [Fact]
    public async Task Updates_are_accepted_only_with_the_right_key()
    {
        var package = f.TempFile("setup.exe", "pretend installer 2.0");
        Assert.Throws<InvalidOperationException>(() => Updates.Publish(f.Options, package, "2.0.0", UpdateSignature.CreateKeys().PrivatePem));
        Updates.Publish(f.Options, package, "2.0.0", File.ReadAllText(Path.Combine(f.Folder, "update-private.pem")));
        using var c = f.Anonymous();
        var m = await Updater.CheckAsync(c, "1.0.0");
        Assert.NotNull(m);
        Assert.Null(await Updater.CheckAsync(c, "2.0.0"));
        Assert.True(File.Exists(await Updater.DownloadAsync(c, m, Path.Combine(f.Folder, "dl"))));
        // Somebody replaces the package on the server.
        File.WriteAllText(Path.Combine(f.Options.UpdatesDir, m.FileName), "malicious content");
        await Updater.DownloadAsync(c, m, Path.Combine(f.Folder, "dl")).FailsAsync("bad_update");
        Directory.Delete(f.Options.UpdatesDir, true);
    }
}
