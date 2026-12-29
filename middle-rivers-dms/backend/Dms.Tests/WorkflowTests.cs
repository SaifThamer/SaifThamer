using System.Collections.Concurrent;
using System.Text.Json;
using Dms.Core;
using Dms.Services;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dms.Tests;

[Collection("server")]
public class WorkflowTests(Server s)
{
    static async Task Until(Func<bool> f) { for (var i = 0; i < 100 && !f(); i++) await Task.Delay(50); Assert.True(f(), "لم يصل الحدث المتوقع"); }

    [Fact]
    public async Task Full_scenario_from_the_specification()
    {
        var std = await s.As("STD");
        var gis = await s.As("GIS");
        var events = new ConcurrentQueue<JsonElement>();
        await using var hub = await gis.Hub(h => h.On<JsonElement>("notification", events.Enqueue));

        var pdf = await std.Upload("الكتاب الأصلي.pdf", Files.Pdf);
        var created = await std.Post("/api/books/incoming", Client.Incoming("طلب خريطة لموقع مشروع", files: [pdf]));
        var id = created.GetProperty("id").GetInt64();
        Assert.Matches(@"^\d{4}-\d{6}$", created.GetProperty("number").GetString());
        Assert.Equal("AwaitingReferral", await std.Status(id));
        await Assert.ThrowsAsync<ApiError>(() => gis.Tx(id)); // لا اطلاع قبل الإحالة

        await std.Post($"/api/transactions/{id}/referrals", new
        {
            mode = "Single", recipients = new[] { new { unitId = s.Units["GIS"], requirement = "إعداد خريطة للموقع المحدد", priority = "Urgent", deadline = DateTime.UtcNow.AddDays(2), mandatory = true } },
            coordinates = new[] { new { label = "الموقع", crs = "EPSG:32638", x = 440000.0, y = 3680000.0 } }
        });
        await Until(() => !events.IsEmpty);
        events.TryPeek(out var n);
        Assert.Equal("ReferralNew", n.GetProperty("type").GetString());
        Assert.Equal("Urgent", n.GetProperty("priority").GetString());
        Assert.Equal("قسم الدراسات والتصاميم", n.GetProperty("fromUnit").GetString());

        // مراحل التسليم الخمس متمايزة، والإشعار لا يعني الاستلام
        JsonElement R(JsonElement t) => t.GetProperty("recipients")[0];
        bool Has(JsonElement r, string f) => r.GetProperty(f).ValueKind != JsonValueKind.Null;
        var r = R(await std.Tx(id));
        Assert.True(Has(r, "sentAt") && !Has(r, "deliveredAt") && !Has(r, "openedAt") && !Has(r, "receivedAt"));
        await gis.Post("/api/notifications/delivered", new { id = n.GetProperty("id").GetInt64() });
        r = R(await std.Tx(id));
        Assert.True(Has(r, "deliveredAt") && !Has(r, "openedAt") && !Has(r, "receivedAt"));
        await gis.Tx(id);
        r = R(await std.Tx(id));
        Assert.True(Has(r, "openedAt") && !Has(r, "receivedAt"));
        Assert.Equal("Sent", r.GetProperty("status").GetString());

        var rid = r.GetProperty("id").GetInt64();
        var early = await Assert.ThrowsAsync<ApiError>(() => std.Post($"/api/transactions/{id}/close", new { }));
        Assert.Equal(409, early.Status);
        await gis.Act(rid, "Receive");
        await gis.Act(rid, "Start");
        Assert.Equal("InProgress", await std.Status(id));
        var map = await gis.Upload("الخريطة النهائية.png", Files.Png);
        await gis.Act(rid, "Complete", "أُعدت الخريطة بمقياس 1:5000", [map]);
        Assert.Equal("Answered", await std.Status(id));
        Assert.Equal(200, (int)(await std.Http.GetAsync($"/api/files/{map}")).StatusCode);
        await std.Post($"/api/transactions/{id}/close", new { text = "استُلمت النتيجة" });

        var final = await std.Tx(id);
        Assert.Equal("Completed", final.GetProperty("status").GetString());
        var log = final.GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(["Created", "Referred", "Opened", "Received", "Started", "Answered", "Closed"], log.Select(h => h.GetProperty("action").GetString()!));
        var times = log.Select(h => h.GetProperty("at").GetDateTime()).ToList();
        Assert.Equal(times.Order(), times);
        Assert.All(log, h => Assert.True(Has(h, "unit") && Has(h, "device") && Has(h, "ip")));
        Assert.Contains((await std.Get("/api/notifications")).GetProperty("items").EnumerateArray(), x => x.GetProperty("type").GetString() == "ReferralCompleted" && x.GetProperty("transactionId").GetInt64() == id);
    }

    [Fact]
    public async Task Sequential_referral_advances_one_step_at_a_time()
    {
        var std = await s.As("STD"); var opr = await s.As("OPR"); var sup = await s.As("SUP");
        var id = await std.NewTx();
        await std.Refer(id, "Sequential", null, (s.Units["OPR"], true), (s.Units["SUP"], true));
        await Assert.ThrowsAsync<ApiError>(() => sup.Tx(id)); // دوره لم يحن
        var a = await std.Recipient(id, s.Units["OPR"]);
        await opr.Act(a, "Receive");
        await opr.Act(a, "Complete", "تم");
        var b = await sup.Recipient(id, s.Units["SUP"]);
        Assert.Equal("AwaitingReceipt", await std.Status(id));
        await sup.Act(b, "Reject", "ليس من اختصاصنا");
        Assert.Equal("Returned", await std.Status(id));
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => std.Post($"/api/transactions/{id}/close", new { }))).Status);
        await std.Act(b, "Reissue", "المطلوب متابعة ميدانية من اختصاصكم");
        await sup.Act(b, "Receive");
        await sup.Act(b, "Complete", "تمت المتابعة");
        await std.Post($"/api/transactions/{id}/close", new { });
    }

    [Fact]
    public async Task Parallel_and_sub_referrals_block_until_resolved()
    {
        var std = await s.As("STD"); var opr = await s.As("OPR"); var sup = await s.As("SUP"); var gis = await s.As("GIS");
        var id = await std.NewTx();
        await std.Refer(id, "Parallel", null, (s.Units["OPR"], true), (s.Units["SUP"], false));
        var a = await std.Recipient(id, s.Units["OPR"]);
        // إحالة فرعية قبل الاستلام مرفوضة، وبعده مقبولة
        await Assert.ThrowsAsync<ApiError>(() => opr.Refer(id, "Single", a, (s.Units["GIS"], true)));
        await opr.Act(a, "Receive");
        await Assert.ThrowsAsync<ApiError>(() => opr.Refer(id, "Single", null, (s.Units["GIS"], true)));
        await opr.Refer(id, "Single", a, (s.Units["GIS"], true));
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => opr.Act(a, "Complete", "تم"))).Status);
        var g = await gis.Recipient(id, s.Units["GIS"]);
        await gis.Act(g, "RequestInfo", "ما حدود الموقع؟");
        Assert.Equal("AwaitingInfo", await std.Status(id));
        // المعلومات تأتي من القسم المحيل نفسه لا من مالك المعاملة
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Act(g, "ProvideInfo", "..."))).Status);
        await opr.Act(g, "ProvideInfo", "الحدود مرفقة");
        await gis.Act(g, "Receive");
        await gis.Act(g, "Complete", "تم");
        await opr.Act(a, "Complete", "تم");
        // إحالة SUP غير إلزامية: لا تمنع الإغلاق وتُلغى تلقائياً
        await std.Post($"/api/transactions/{id}/close", new { });
        Assert.Contains((await std.Tx(id)).GetProperty("recipients").EnumerateArray(), r => r.GetProperty("unitId").GetInt32() == s.Units["SUP"] && r.GetProperty("status").GetString() == "Cancelled");
    }

    [Fact]
    public async Task Only_the_right_party_can_act_and_only_in_order()
    {
        var std = await s.As("STD"); var opr = await s.As("OPR"); var sup = await s.As("SUP");
        var id = await std.NewTx();
        await std.Refer(id, "Single", null, (s.Units["OPR"], true));
        var a = await std.Recipient(id, s.Units["OPR"]);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiError>(() => sup.Act(a, "Receive"))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Act(a, "Receive"))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => opr.Act(a, "Start"))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiError>(() => opr.Act(a, "Reject"))).Status); // السبب إلزامي
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => opr.Post($"/api/transactions/{id}/close", new { }))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => std.Refer(id, "Single", null, (s.Units["OPR"], true)))).Status);
        await std.Act(a, "Cancel", "لم تعد مطلوبة");
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiError>(() => opr.Tx(id))).Status); // أُلغيت قبل الاستلام
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Post($"/api/transactions/{id}/reopen", new { text = "x" }))).Status);
    }

    [Fact]
    public async Task Concurrent_devices_cannot_double_apply_an_action()
    {
        var std = await s.As("STD"); var opr = await s.As("OPR");
        var second = await s.SignIn("حساب OPR", Server.Pw);
        var id = await std.NewTx();
        await std.Refer(id, "Single", null, (s.Units["OPR"], true));
        var a = await std.Recipient(id, s.Units["OPR"]);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i => { try { await (i % 2 == 0 ? opr : second).Act(a, "Receive"); return true; } catch (ApiError e) { Assert.Equal(409, e.Status); return false; } }));
        Assert.Single(results, x => x);
        Assert.Single((await std.Tx(id)).GetProperty("history").EnumerateArray(), h => h.GetProperty("action").GetString() == "Received");
    }

    [Fact]
    public async Task Stale_edit_is_rejected()
    {
        var std = await s.As("STD");
        var id = await std.NewTx("قديم");
        var v = (await std.Tx(id)).GetProperty("version").GetUInt32();
        object E(string subject) => new { subject, priority = "High", confidentiality = "Normal", bookNumber = "5", party = "جهة", version = v };
        await std.Put($"/api/transactions/{id}", E("جديد"));
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiError>(() => std.Put($"/api/transactions/{id}", E("متأخر")))).Status);
        var t = await std.Tx(id);
        Assert.Equal("جديد", t.GetProperty("subject").GetString());
        Assert.Contains("قديم", t.GetProperty("history").EnumerateArray().Last().GetProperty("changes").GetString());
    }

    [Fact]
    public async Task Retried_requests_do_not_duplicate_records()
    {
        var std = await s.As("STD");
        var key = Guid.NewGuid();
        var a = await std.Post("/api/books/incoming", Client.Incoming(key: key));
        var b = await std.Post("/api/books/incoming", Client.Incoming(key: key));
        Assert.Equal(a.GetProperty("id").GetInt64(), b.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Internal_numbers_are_unique_and_gapless_under_concurrency()
    {
        var std = await s.As("STD");
        var nums = (await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => std.Post("/api/books/incoming", Client.Incoming())))).Select(x => int.Parse(x.GetProperty("number").GetString()![5..])).Order().ToList();
        Assert.Equal(Enumerable.Range(nums[0], 25), nums);
    }

    [Fact]
    public async Task Outgoing_book_links_to_incoming_and_archives_with_it()
    {
        var std = await s.As("STD");
        var id = await std.NewTx("كتاب يحتاج جواباً");
        var o = await std.Post("/api/books/outgoing", new { number = "77", bookDate = "2026-02-01", party = "محافظة بابل", subject = "جواب", priority = "Normal", confidentiality = "Normal", transactionId = id, clientKey = Guid.NewGuid() });
        Assert.Equal(id, o.GetProperty("id").GetInt64());
        Assert.Equal(2, (await std.Tx(id)).GetProperty("books").GetArrayLength());
        await std.Post($"/api/transactions/{id}/close", new { });
        await std.Post($"/api/transactions/{id}/archive", new { });
        var t = await std.Tx(id);
        Assert.Equal("Archived", t.GetProperty("status").GetString());
        Assert.All(t.GetProperty("books").EnumerateArray(), b => Assert.NotEqual(JsonValueKind.Null, b.GetProperty("archivedAt").ValueKind));
    }

    [Fact]
    public async Task Overdue_referral_notifies_both_sides_once()
    {
        var std = await s.As("STD"); var opr = await s.As("OPR");
        var id = await std.NewTx();
        await std.Refer(id, "Single", null, (s.Units["OPR"], true));
        await s.Db(db => db.Recipients.Where(r => r.TransactionId == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Deadline, DateTime.UtcNow.AddMinutes(-5))));
        var sch = s.App.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Scheduler>().Single();
        for (var i = 0; i < 2; i++) await using (var sc = s.App.Services.CreateAsyncScope()) await sch.Deadlines(sc.ServiceProvider);
        Assert.Equal(2, await s.Db(db => db.Notifications.CountAsync(n => n.TransactionId == id && n.Type == "Overdue")));
        Assert.Contains((await opr.Get("/api/referrals?late=true")).GetProperty("items").EnumerateArray(), r => r.GetProperty("txId").GetInt64() == id);
    }

    [Fact]
    public async Task Search_ignores_hamza_and_indic_digits_and_respects_visibility()
    {
        var std = await s.As("STD"); var hr = await s.As("HR");
        var id = await std.NewTx("إنشاء مبزل أبو غرق ٤٥٦");
        async Task<bool> Finds(Client c, string q) => (await c.Get("/api/books?q=" + Uri.EscapeDataString(q))).GetProperty("items").EnumerateArray().Any(b => b.GetProperty("transactionId").GetInt64() == id);
        Assert.True(await Finds(std, "انشاء ابو 456"));
        Assert.True(await Finds(std, "أبو غرق"));
        Assert.False(await Finds(std, "أبو غرق %"));
        Assert.False(await Finds(hr, "أبو غرق"));
        var f = await std.Get("/api/books?direction=Incoming&status=open&priority=Normal&from=2026-01-01&to=2026-01-31&party=" + Uri.EscapeDataString("الموارد") + "&sort=date&asc=true&page=1&size=5");
        Assert.True(f.GetProperty("total").GetInt32() > 0 && f.GetProperty("items").GetArrayLength() <= 5);
    }

    [Fact]
    public async Task All_reports_run_and_export()
    {
        var std = await s.As("STD");
        var today = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd");
        foreach (var k in new[] { "incoming", "outgoing", "referrals", "completed", "late", "performance", "duration", "movement", "devices", "activity" })
        {
            var u = $"/api/reports/{k}?from=2026-01-01&to={today}";
            Assert.True((await s.Admin.Get(u)).GetProperty("columns").GetArrayLength() > 2);
            var pdf = await s.Admin.Http.GetByteArrayAsync(u + "&format=pdf");
            Assert.Equal("%PDF"u8.ToArray(), pdf[..4]);
            var x = await s.Admin.Http.GetByteArrayAsync(u + "&format=xlsx");
            Assert.Equal("PK"u8.ToArray(), x[..2]);
        }
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiError>(() => std.Get($"/api/reports/activity?from=2026-01-01&to={today}"))).Status);
        await std.Get("/api/dashboard");
    }
}
