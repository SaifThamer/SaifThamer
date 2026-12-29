using System.Net;
using Microsoft.EntityFrameworkCore;

namespace Dms.Tests;

/// <summary>خادم مستقل لأن الاستعادة تستبدل قاعدة البيانات كاملة.</summary>
public class BackupTests(Server s) : IClassFixture<Server>
{
    [Fact]
    public async Task Backup_verify_drill_restore_roundtrip()
    {
        var std = await s.As("STD");
        var file = await std.Upload("وثيقة.pdf", Files.Pdf);
        var id = (await std.Post("/api/books/incoming", Client.Incoming("قبل النسخة", files: [file]))).GetProperty("id").GetInt64();
        var name = (await s.Admin.Post("/api/admin/backups")).GetProperty("fileName").GetString()!;
        Assert.True((await s.Admin.Post("/api/admin/backups/verify", new { fileName = name })).GetProperty("ok").GetBoolean());
        Assert.False((await s.Admin.Post("/api/admin/backups/verify", new { fileName = name, passphrase = "wrong-passphrase" })).GetProperty("ok").GetBoolean());
        var drill = await s.Admin.Post("/api/admin/backups/drill", new { fileName = name });
        Assert.True(drill.GetProperty("ok").GetBoolean(), drill.ToString());
        Assert.Equal(1, drill.GetProperty("files").GetInt32());

        // تغييرات بعد النسخة، منها فقدان ملف من القرص
        var after = await std.NewTx("بعد النسخة");
        foreach (var f in Directory.GetFiles(Path.Combine(s.DataDir, "storage"), "*.bin", SearchOption.AllDirectories)) File.Delete(f);
        Assert.Equal(HttpStatusCode.Gone, (await std.Http.GetAsync($"/api/files/{file}")).StatusCode);

        Assert.Equal(400, (await Assert.ThrowsAsync<ApiError>(() => s.Admin.Post("/api/admin/backups/restore", new { fileName = name, password = "bad" }))).Status);
        var r = await s.Admin.Post("/api/admin/backups/restore", new { fileName = name, password = Server.Pw });
        Assert.True(r.GetProperty("ok").GetBoolean());

        // كل الجلسات تنتهي، والبيانات تعود إلى لحظة النسخة
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiError>(() => std.Get("/api/dashboard"))).Status);
        await std.Login("حساب STD", Server.Pw);
        await s.Admin.Login("مدير النظام", Server.Pw);
        Assert.Equal("قبل النسخة", (await std.Tx(id)).GetProperty("subject").GetString());
        await Assert.ThrowsAsync<ApiError>(() => std.Tx(after));
        Assert.Equal(Files.Pdf, await std.Http.GetByteArrayAsync($"/api/files/{file}"));
        Assert.True(await s.Db(db => db.AuditLogs.AnyAsync(a => a.Action == "backup.restore")));
        // نسخة الأمان في السجل وصالحة
        var list = (await s.Admin.Get("/api/admin/backups")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Safety", "Manual"], list.Select(b => b.GetProperty("kind").GetString()));
        Assert.All(list, b => Assert.Equal("Succeeded", b.GetProperty("status").GetString()));
        Assert.True((await s.Admin.Post("/api/admin/backups/verify", new { fileName = r.GetProperty("safety").GetString() })).GetProperty("ok").GetBoolean());
        await std.NewTx("العمل مستمر بعد الاستعادة");

        // خادم بديل: جهاز المدير غير معروف في البيانات القديمة، ويجب ألا يُقفل النظام في وجهه
        var newPc = await s.SignIn("مدير النظام", Server.Pw);
        await newPc.Post("/api/admin/backups/restore", new { fileName = name, password = Server.Pw });
        await newPc.Login("مدير النظام", Server.Pw);
        await newPc.Post("/api/admin/backups");
        // الاختبار التالي يستخدم الجلستين نفسيهما
        await s.Admin.Login("مدير النظام", Server.Pw);
        await std.Login("حساب STD", Server.Pw);
    }

    [Fact]
    public async Task Demo_data_can_be_created_and_fully_removed()
    {
        var std = await s.As("STD");
        var real = await std.NewTx("حقيقية");
        Assert.Equal(40, (await s.Admin.Post("/api/admin/demo")).GetProperty("count").GetInt32());
        Assert.Equal(40, (await s.Admin.Delete("/api/admin/demo")).GetProperty("count").GetInt32());
        Assert.Equal(0, await s.Db(db => db.Transactions.CountAsync(t => t.IsDemo)));
        await std.Tx(real);
    }
}
