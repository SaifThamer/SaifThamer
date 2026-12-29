using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dms.Core;
using Dms.Services;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Dms.Tests;

[Collection("server")]
public class SecurityTests(Server s)
{
    [Fact]
    public async Task Every_api_route_requires_a_session()
    {
        var anon = s.New();
        var open = new[] { "/api/auth/login", "/api/public", "/api/health/live" };
        var routes = s.App.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(e => (Path: "/" + e.RoutePattern.RawText!.TrimStart('/'), Methods: e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["GET"])).Where(r => r.Path.StartsWith("/api/") && !open.Contains(r.Path)).ToList();
        Assert.True(routes.Count > 60);
        foreach (var (path, methods) in routes)
        {
            var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]*guid\}", Guid.Empty.ToString());
            url = System.Text.RegularExpressions.Regex.Replace(url, @"\{[^}]*\}", "1");
            var r = await anon.Http.SendAsync(new HttpRequestMessage(new HttpMethod(methods[0]), url) { Content = methods[0] == "GET" ? null : JsonContent.Create(new { }) });
            Assert.True(r.StatusCode == HttpStatusCode.Unauthorized, $"{methods[0]} {url} → {(int)r.StatusCode}");
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.Http.PostAsync("/hub/negotiate?negotiateVersion=1", null)).StatusCode);
    }

    class HasBody : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }

    [Fact]
    public async Task Lost_admin_password_is_recovered_only_from_the_server_console()
    {
        await s.As("OPR");
        using (var scope = s.App.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<Seeder>().ResetAdmin();
        var file = Path.Combine(s.DataDir, "initial-admin.txt");
        var pw = (await File.ReadAllLinesAsync(file)).Single(l => l.StartsWith("كلمة المرور: "))[13..];
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.New().TryLogin("مدير النظام", Server.Pw)).StatusCode);
        // الجهاز الجديد لقسم عادي يبقى بحاجة إلى موافقة أثناء الاسترجاع
        Assert.Equal(HttpStatusCode.Forbidden, (await s.New().TryLogin("حساب OPR", Server.Pw)).StatusCode);
        // من جهاز آخر تلزم الموافقة، ومن الخادم نفسه لا تلزم ولو فُتح بعنوانه في الشبكة
        async Task<int> From(string remote) => (await s.App.Server.SendAsync(c =>
        {
            (c.Connection.RemoteIpAddress, c.Connection.LocalIpAddress) = (IPAddress.Parse(remote), IPAddress.Parse("192.168.10.5"));
            (c.Request.Method, c.Request.Scheme, c.Request.Host, c.Request.Path) = ("POST", "https", new("dms-server"), "/api/auth/login");
            c.Request.ContentType = "application/json";
            c.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new HasBody());
            c.Request.Body = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { username = "مدير النظام", password = pw }));
        })).Response.StatusCode;
        Assert.Equal(403, await From("192.168.10.77"));
        Assert.Equal(204, await From("192.168.10.5"));
        var fresh = s.New();
        await fresh.Login("مدير النظام", pw);
        await fresh.Post("/api/auth/password", new { current = pw, next = Server.Pw });
        Assert.False(File.Exists(file));
        await s.Admin.Login("مدير النظام", Server.Pw);
    }

    [Fact]
    public async Task Daily_accounts_cannot_reach_administration()
    {
        var std = await s.As("STD");
        foreach (var u in new[] { "units", "accounts", "roles", "devices", "attempts", "audit", "settings", "health", "backups", "demo" })
            Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Get("/api/admin/" + u))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Post("/api/admin/demo"))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Post("/api/admin/accounts/missing"))).Status);
        // وبالمقابل لا يملك مدير النظام صلاحيات العمل اليومي
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => s.Admin.NewTx())).Status);
    }

    [Fact]
    public async Task Csrf_token_and_origin_are_enforced()
    {
        var std = await s.As("STD");
        var evil = new HttpRequestMessage(HttpMethod.Post, "/api/notifications/read") { Content = JsonContent.Create(new { id = 0 }) };
        evil.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await std.Http.SendAsync(evil)).StatusCode);
        std.Http.DefaultRequestHeaders.Remove("X-CSRF");
        try { Assert.Equal("csrf", (await Assert.ThrowsAsync<ApiError>(() => std.Post("/api/notifications/read", new { id = 0 }))).Code); }
        finally { std.Http.DefaultRequestHeaders.Add("X-CSRF", std.Csrf); }
    }

    [Fact]
    public async Task Secret_books_are_isolated_and_every_attempt_is_logged()
    {
        var std = await s.As("STD"); var hr = await s.As("HR"); var opr = await s.As("OPR");
        var id = await std.NewTx("كتاب سري", "Secret");
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.NewTx("x", "TopSecret"))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Refer(id, "Single", null, (s.Units["HR"], true)))).Status);
        await Assert.ThrowsAsync<ApiError>(() => hr.Tx(id));
        Assert.True(await s.Db(db => db.AuditLogs.AnyAsync(a => a.Action == "access.denied" && a.EntityId == id.ToString() && a.UnitId == s.Units["HR"] && !a.Success)));
        await std.Tx(id);
        Assert.True(await s.Db(db => db.AuditLogs.AnyAsync(a => a.Action == "secret.access" && a.EntityId == id.ToString() && a.UnitId == s.Units["STD"])));
        // المرفق محمي بحماية المعاملة نفسها
        var f = await std.Upload("سري.pdf", Files.Pdf);
        await std.Post($"/api/transactions/{id}/notes", new { attachmentIds = new[] { f } });
        Assert.Equal(HttpStatusCode.NotFound, (await opr.Http.GetAsync($"/api/files/{f}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await std.Http.GetAsync($"/api/files/{f}")).StatusCode);
    }

    [Fact]
    public async Task Upload_content_must_match_its_extension()
    {
        var std = await s.As("STD");
        await Assert.ThrowsAsync<ApiError>(() => std.Upload("virus.exe", [0x4D, 0x5A]));
        await Assert.ThrowsAsync<ApiError>(() => std.Upload("fake.pdf", Encoding.UTF8.GetBytes("<script>alert(1)</script>")));
        await Assert.ThrowsAsync<ApiError>(() => std.Upload("page.html", Encoding.UTF8.GetBytes("<html>")));
        await Assert.ThrowsAsync<ApiError>(() => std.Upload("empty.txt", []));
        await Assert.ThrowsAsync<ApiError>(() => std.Upload("fake.docx", [0x50, 0x4B, 3, 4, 0, 0]));
        var id = await std.Upload("../../etc/pass:wd.pdf", Files.Pdf);
        Assert.Equal("passwd.pdf", await s.Db(db => db.Attachments.Where(a => a.Id == id).Select(a => a.FileName).FirstAsync()));
        // لا يمكن لجهة ربط ملف رفعته جهة أخرى
        var opr = await s.As("OPR");
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiError>(() => opr.Post("/api/books/incoming", Client.Incoming(files: [id])))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await opr.Http.GetAsync($"/api/files/{id}")).StatusCode);
    }

    [Fact]
    public async Task History_and_audit_are_append_only_even_with_direct_sql()
    {
        var std = await s.As("STD");
        await std.NewTx();
        foreach (var sql in new[] { "DELETE FROM transaction_history", "UPDATE transaction_history SET summary = 'x'", "DELETE FROM audit_logs", "UPDATE audit_logs SET success = true", "TRUNCATE audit_logs", "DELETE FROM transactions", "BEGIN; SET LOCAL dms.purge_demo='on'; DELETE FROM transaction_history; COMMIT" })
            await Assert.ThrowsAsync<PostgresException>(() => s.Db(db => db.Database.ExecuteSqlRawAsync(sql)));
    }

    [Fact]
    public async Task Repeated_failures_lock_and_device_must_be_approved()
    {
        await s.As("MNT");
        var c = s.New();
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await c.TryLogin("حساب MNT", "wrong-pass-1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await c.TryLogin("حساب MNT", Server.Pw)).StatusCode);
        await s.Db(db => db.LoginAttempts.Where(a => a.Username == "حساب MNT").ExecuteDeleteAsync());
        // جهاز جديد: كلمة المرور الصحيحة لا تكفي دون موافقة المدير
        Assert.Equal(HttpStatusCode.Forbidden, (await c.TryLogin("حساب MNT", Server.Pw)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.Http.GetAsync("/api/auth/me")).StatusCode);
        await s.ApproveAll();
        await c.Login("حساب MNT", Server.Pw);
    }

    [Fact]
    public async Task Blocking_a_device_ends_only_its_sessions()
    {
        await s.As("ACC");
        var a = await s.SignIn("حساب ACC", Server.Pw);
        var b = await s.SignIn("حساب ACC", Server.Pw);
        var closed = new TaskCompletionSource();
        await using var hub = await a.Hub(h => { h.On<object>("sessionEnded", _ => closed.TrySetResult()); });
        var dev = await s.Db(db => db.Sessions.Where(x => x.CsrfToken == a.Csrf).Select(x => x.DeviceId).FirstAsync());
        await s.Admin.Put($"/api/admin/devices/{dev}", new { name = "محظور", status = "Blocked" });
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiError>(() => a.Get("/api/dashboard"))).Status);
        await b.Get("/api/dashboard");
        Assert.Equal(HttpStatusCode.Forbidden, (await a.TryLogin("حساب ACC", Server.Pw)).StatusCode);
    }

    [Fact]
    public async Task Units_with_records_cannot_be_deleted_and_last_admin_is_protected()
    {
        var std = await s.As("STD");
        await std.NewTx();
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => s.Admin.Delete($"/api/admin/units/{s.Units["STD"]}"))).Status);
        var n = await s.Admin.Post("/api/admin/units", new { kind = "Section", name = "شعبة مؤقتة", code = "TMP", clearance = "Normal", isActive = true });
        await s.Admin.Delete($"/api/admin/units/{n.GetProperty("id").GetInt32()}");
        var acc = (await s.Admin.Get("/api/admin/accounts")).EnumerateArray().First(a => a.GetProperty("username").GetString() == "مدير النظام");
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => s.Admin.Put($"/api/admin/accounts/{acc.GetProperty("id").GetInt32()}", new { unitId = acc.GetProperty("unitId").GetInt32(), username = "مدير النظام", roleIds = new[] { 2 }, maxSessions = 5, isActive = true }))).Status);
    }
}

[Collection("server")]
public class CommunicationTests(Server s)
{
    [Fact]
    public async Task Chat_delivers_tracks_receipts_and_deduplicates()
    {
        var std = await s.As("STD"); var gis = await s.As("GIS"); var hr = await s.As("HR");
        var got = new TaskCompletionSource<System.Text.Json.JsonElement>();
        await using var hub = await gis.Hub(h => h.On<System.Text.Json.JsonElement>("message", m => got.TrySetResult(m)));
        var c = (await std.Post($"/api/conversations/direct/{s.Units["GIS"]}")).GetProperty("id").GetInt64();
        Assert.Equal(c, (await gis.Post($"/api/conversations/direct/{s.Units["STD"]}")).GetProperty("id").GetInt64());
        var body = new { body = "السلام عليكم، نحتاج الخريطة", clientKey = Guid.NewGuid(), coordinate = new { label = "موقع", crs = "EPSG:4326", x = 44.4, y = 32.5 } };
        var m1 = (await std.Post($"/api/conversations/{c}/messages", body)).GetProperty("id").GetInt64();
        Assert.Equal(m1, (await std.Post($"/api/conversations/{c}/messages", body)).GetProperty("id").GetInt64());
        Assert.Equal(m1, (await got.Task.WaitAsync(TimeSpan.FromSeconds(5))).GetProperty("id").GetInt64());
        async Task<(long D, long R)> Peer() { var x = (await std.Get("/api/conversations")).EnumerateArray().First(x => x.GetProperty("id").GetInt64() == c).GetProperty("members").EnumerateArray().First(m => m.GetProperty("unitId").GetInt32() == s.Units["GIS"]); return (x.GetProperty("lastDeliveredId").GetInt64(), x.GetProperty("lastReadId").GetInt64()); }
        await gis.Post("/api/conversations/delivered");
        Assert.Equal((m1, 0L), await Peer());
        await gis.Post($"/api/conversations/{c}/read", new { id = m1 });
        Assert.Equal((m1, m1), await Peer());
        await gis.Post($"/api/conversations/{c}/messages", new { body = "تم", clientKey = Guid.NewGuid(), replyToId = m1 });
        await std.Post($"/api/messages/{m1}/pin");
        Assert.Single((await gis.Get($"/api/conversations/{c}/messages?pinned=true")).EnumerateArray());
        Assert.NotEmpty((await gis.Get("/api/conversations/search?q=" + Uri.EscapeDataString("الخريطه"))).EnumerateArray());
        await Assert.ThrowsAsync<ApiError>(() => hr.Get($"/api/conversations/{c}/messages"));
        Assert.Empty((await hr.Get("/api/conversations/search?q=" + Uri.EscapeDataString("الخريطه"))).EnumerateArray());
    }

    [Fact]
    public async Task Transaction_chat_is_limited_to_participants()
    {
        var std = await s.As("STD"); var opr = await s.As("OPR"); var hr = await s.As("HR");
        var id = await std.NewTx();
        await std.Refer(id, "Single", null, (s.Units["OPR"], true));
        var c = (await opr.Post($"/api/transactions/{id}/conversation")).GetProperty("id").GetInt64();
        await opr.Post($"/api/conversations/{c}/messages", new { body = "استفسار", clientKey = Guid.NewGuid() });
        Assert.Single((await std.Get($"/api/conversations/{c}/messages")).EnumerateArray());
        await Assert.ThrowsAsync<ApiError>(() => hr.Post($"/api/transactions/{id}/conversation"));
    }

    record CallResult(bool Ok, string? Message, Guid Id);

    [Fact]
    public async Task Call_signaling_connects_two_devices_and_reports_busy()
    {
        var std = await s.As("STD"); var gis = await s.As("GIS"); var opr = await s.As("OPR");
        var ring = new TaskCompletionSource<System.Text.Json.JsonElement>(); var answered = new TaskCompletionSource(); var signal = new TaskCompletionSource<System.Text.Json.JsonElement>(); var ended = new TaskCompletionSource<System.Text.Json.JsonElement>();
        await using var a = await std.Hub(h => { h.On<object>("callAnswered", _ => answered.TrySetResult()); h.On<System.Text.Json.JsonElement>("callEnded", e => ended.TrySetResult(e)); });
        await using var b = await gis.Hub(h => { h.On<System.Text.Json.JsonElement>("callIncoming", e => ring.TrySetResult(e)); h.On<System.Text.Json.JsonElement>("callSignal", e => signal.TrySetResult(e)); });
        await using var c = await opr.Hub();
        var t = TimeSpan.FromSeconds(5);
        var call = await a.InvokeAsync<CallResult>("StartCall", s.Units["GIS"]);
        Assert.True(call.Ok, call.Message);
        Assert.Equal("قسم الدراسات والتصاميم", (await ring.Task.WaitAsync(t)).GetProperty("unit").GetString());
        Assert.False((await c.InvokeAsync<CallResult>("StartCall", s.Units["GIS"])).Ok); // مشغول
        Assert.False(await c.InvokeAsync<bool>("AnswerCall", call.Id)); // ليست مكالمته
        Assert.True(await b.InvokeAsync<bool>("AnswerCall", call.Id));
        await answered.Task.WaitAsync(t);
        await c.InvokeAsync("Signal", call.Id, "دخيل");
        await a.InvokeAsync("Signal", call.Id, "offer");
        Assert.Equal("offer", (await signal.Task.WaitAsync(t)).GetProperty("payload").GetString());
        await b.InvokeAsync("EndCall", call.Id);
        Assert.Equal("ended", (await ended.Task.WaitAsync(t)).GetProperty("reason").GetString());
        Assert.Equal(CallOutcome.Completed, await s.Db(db => db.Calls.Where(x => x.Id == call.Id).Select(x => x.Outcome).FirstAsync()));
        // جهة غير متصلة: تُسجل مكالمة فائتة
        await s.As("HR");
        Assert.False((await a.InvokeAsync<CallResult>("StartCall", s.Units["HR"])).Ok);
        Assert.True(await s.Db(db => db.Notifications.AnyAsync(n => n.UnitId == s.Units["HR"] && n.Type == "MissedCall")));
    }

    [Fact]
    public async Task Gis_files_are_parsed_with_explicit_crs()
    {
        var std = await s.As("STD");
        async Task<System.Text.Json.JsonElement> P(string n, string content, string q = "") => await std.Get($"/api/gis/file/{await std.Upload(n, Encoding.UTF8.GetBytes(content))}{q}");
        var kml = await P("a.kml", "<?xml version=\"1.0\"?><kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><name>ناظم</name><Point><coordinates>44.4,32.5,0</coordinates></Point></Placemark></kml>");
        Assert.Equal("ناظم", kml[0].GetProperty("name").GetString());
        var gj = await P("a.geojson", "{\"type\":\"FeatureCollection\",\"crs\":{\"type\":\"name\",\"properties\":{\"name\":\"urn:ogc:def:crs:EPSG::32638\"}},\"features\":[{\"type\":\"Feature\",\"properties\":{},\"geometry\":{\"type\":\"LineString\",\"coordinates\":[[440000,3680000],[441000,3681000]]}}]}");
        Assert.InRange(gj[0].GetProperty("points")[0][1].GetDouble(), 33.2, 33.3);
        Assert.Equal("crs_required", (await Assert.ThrowsAsync<ApiError>(() => P("a.csv", "name,easting,northing\nأ,440000,3680000"))).Code);
        var csv = await P("a.csv", "name,easting,northing\nأ,440000,3680000", "?crs=EPSG:32638");
        Assert.InRange(csv[0].GetProperty("points")[0][0].GetDouble(), 44.3, 44.4);
        // هجوم XXE
        await Assert.ThrowsAsync<ApiError>(() => P("x.kml", "<!DOCTYPE k [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><kml><Placemark><name>&x;</name><Point><coordinates>1,1</coordinates></Point></Placemark></kml>"));
    }
}
