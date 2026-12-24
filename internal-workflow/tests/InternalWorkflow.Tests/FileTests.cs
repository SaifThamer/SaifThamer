using System.IO.Compression;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static InternalWorkflow.Tests.Extensions;

namespace InternalWorkflow.Tests;

public class FileTests(ServerFixture f) : IClassFixture<ServerFixture>
{
    async Task<(ApiClient Ops, ApiClient Gis, Guid Transaction)> SharedAsync()
    {
        ApiClient ops = await f.LoginAsync("ops.manager"), gis = await f.LoginAsync("gis.employee");
        var t = await ops.NewTransactionAsync("ملفات");
        await ops.SendTaskAsync(t.Id, Task("مشاركة", f.Dept["GIS"]));
        return (ops, gis, t.Id);
    }
    EditSessions Sessions(string pc) => new(Path.Combine(f.Folder, "edit", pc, Guid.NewGuid().ToString("N")));
    async Task<string> ReadAsync(ApiClient c, Guid file, int? version = null)
    {
        var path = Path.Combine(f.Folder, Guid.NewGuid().ToString("N"));
        await c.DownloadAsync($"files/{file}/content{(version is null ? "" : "?version=" + version)}", path);
        return await File.ReadAllTextAsync(path);
    }

    [Fact]
    public async Task Two_people_cannot_edit_one_file_and_every_save_is_a_version()
    {
        var (ops, gis, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("تقرير.txt", "الأصل"));
        EditSessions a = Sessions("a"), b = Sessions("b");
        var s = await a.BeginAsync(ops, f.User["ops.manager"], await ops.FileAsync(t, id));
        var e = await b.BeginAsync(gis, f.User["gis.employee"], await gis.FileAsync(t, id)).FailsAsync("file_locked");
        Assert.Contains("PC-ops.manager", e.Message);
        Assert.Equal("PC-ops.manager", (await gis.FileAsync(t, id)).Lock!.Machine);
        await gis.PostAsync<int>($"files/{id}/restore", new RestoreVersion(1)).FailsAsync("file_locked");
        await gis.DeleteAsync($"files/{id}/lock").FailsAsync("forbidden");

        Assert.False(a.HasChanges(s));
        File.WriteAllText(s.LocalPath, "تعديل أول");
        Assert.Equal(2, await a.SaveAsync(ops, s, finish: false, "مسودة أولى"));
        Assert.Null(await a.SaveAsync(ops, s, finish: false));                      // nothing new, no empty version
        File.WriteAllText(s.LocalPath, "تعديل ثان");
        Assert.Equal(3, await a.SaveAsync(ops, s, finish: true));
        Assert.False(File.Exists(s.LocalPath));

        var second = await b.BeginAsync(gis, f.User["gis.employee"], await gis.FileAsync(t, id));
        Assert.Equal("تعديل ثان", File.ReadAllText(second.LocalPath));
        await b.DiscardAsync(gis, second);
        Assert.Equal(4, await ops.PostAsync<int>($"files/{id}/restore", new RestoreVersion(1)));
        Assert.Equal("الأصل", await ReadAsync(gis, id));
        Assert.Equal("تعديل أول", await ReadAsync(gis, id, 2));
        var versions = await gis.GetAsync<List<FileVersionDto>>($"files/{id}/versions");
        Assert.Equal([4, 3, 2, 1], versions.Select(v => v.Number)); Assert.Equal(1, versions[0].RestoredFrom);
    }

    [Fact]
    public async Task Only_one_of_many_simultaneous_lock_requests_wins()
    {
        var (ops, gis, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("سباق.txt", "x"));
        var results = await System.Threading.Tasks.Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            var c = await f.LoginAsync(i % 2 == 0 ? "ops.employee" : "gis.employee", machine: "RACE-" + i);
            try { await c.PostAsync<LockGrant>($"files/{id}/lock", null); return 1; } catch (ApiException e) when (e.Code == "file_locked") { return 0; }
        }));
        Assert.Equal(1, results.Sum());
    }

    [Fact]
    public async Task Expired_lock_a_newer_version_is_never_overwritten()
    {
        var (ops, gis, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("تعارض.txt", "v1"));
        EditSessions a = Sessions("a"), b = Sessions("b");
        async System.Threading.Tasks.Task Expire() => await f.DbAsync(db => db.FileLocks.Where(l => l.FileId == id).ExecuteUpdateAsync(x => x.SetProperty(l => l.ExpiresAt, DateTime.UtcNow.AddMinutes(-1))));
        var mine = await a.BeginAsync(ops, f.User["ops.manager"], await ops.FileAsync(t, id));
        await Expire();
        File.WriteAllText(mine.LocalPath, "عملي");
        Assert.Equal(2, await a.SaveAsync(ops, mine, finish: false));               // nobody came in between: the lock is taken again
        await Expire();
        var theirs = await b.BeginAsync(gis, f.User["gis.employee"], await gis.FileAsync(t, id));
        File.WriteAllText(theirs.LocalPath, "عمل زميلي");
        Assert.Equal(3, await b.SaveAsync(gis, theirs, finish: true));
        File.WriteAllText(mine.LocalPath, "عملي المتأخر");
        await a.SaveAsync(ops, mine, finish: true).FailsAsync("version_conflict");
        Assert.True(File.Exists(mine.LocalPath));
        Assert.Equal("عمل زميلي", await ReadAsync(ops, id));
        await a.SaveAsCopyAsync(ops, mine, null);
        Assert.Equal(2, (await ops.GetAsync<WorkspaceDto>($"transactions/{t}/files")).Files.Count);
    }

    [Fact]
    public async Task Unsent_work_survives_a_client_crash_and_a_server_restart()
    {
        var (ops, _, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("انقطاع.txt", "v1"));
        var root = Path.Combine(f.Folder, "edit", "crash");
        var before = new EditSessions(root);
        var s = await before.BeginAsync(ops, f.User["ops.manager"], await ops.FileAsync(t, id));
        File.WriteAllText(s.LocalPath, "قبل الانقطاع");
        await f.StopAsync();
        await before.SaveAsync(ops, s, finish: true).FailsAsync("offline");
        await f.StartAsync();

        var after = new EditSessions(root);                                         // the client starts again and signs in again
        after.Load(f.User["fin.employee"]); Assert.Empty(after.Open);
        after.Load(f.User["ops.manager"]);
        var resumed = Assert.Single(after.Open);
        Assert.True(after.HasChanges(resumed));
        Assert.Equal(2, await after.SaveAsync(await f.LoginAsync("ops.manager"), resumed, finish: true));
        Assert.Equal("قبل الانقطاع", await ReadAsync(ops, id));
    }

    [Fact]
    public async Task Dangerous_and_false_files_are_refused()
    {
        var (ops, _, t) = await SharedAsync();
        async System.Threading.Tasks.Task Refused(string name, string content, string code) => await ops.UploadFileAsync(t, f.TempFile("x", content), name).FailsAsync(code);
        await Refused("run.exe", "MZ", "type_not_allowed");
        await Refused("run.pdf", "MZ program", "content_mismatch");
        await Refused("fake.docx", "not a zip", "content_mismatch");
        await Refused("a.txt", "a VIRUS here", "infected");
        // A scanner that fails is not a virus: accepted by default, refused when scanning is mandatory.
        await ops.UploadFileAsync(t, f.TempFile("scanner-down.txt", "BROKEN"));
        await f.Admin.PutAsync("admin/settings", new Dictionary<string, string> { ["files.scanMode"] = "required" });
        try { await Refused("b.txt", "BROKEN", "scanner_unavailable"); }
        finally { await f.Admin.PutAsync("admin/settings", new Dictionary<string, string> { ["files.scanMode"] = "auto" }); }
        await Refused("..\\..\\evil.txt", "x", "invalid_name");
        await Refused("a/b.txt", "x", "invalid_name");
        await Refused("cod\u202Efdp.txt", "x", "invalid_name");
        await Refused("empty.txt", "", "file_empty");
        await Refused("roads.shp", "x", "shp_incomplete");
        await ops.UploadFileAsync(t, f.TempFile("same.txt", "1")); await ops.UploadFileAsync(t, f.TempFile("SAME.txt", "2")).FailsAsync("file_exists");
        await f.Admin.PutAsync("admin/settings", new Dictionary<string, string> { ["files.maxSizeMb"] = "1" });
        try { await Refused("big.txt", new string('x', 1_100_000), "file_too_large"); }
        finally { await f.Admin.PutAsync("admin/settings", new Dictionary<string, string> { ["files.maxSizeMb"] = "500" }); }
        Assert.Empty(Directory.GetFiles(Path.Combine(f.Options.FilesDir, ".incoming")));
    }

    [Fact]
    public async Task Shapefile_travels_as_one_unit()
    {
        var (ops, gis, t) = await SharedAsync();
        var dir = Path.GetDirectoryName(f.TempFile("roads.shp", "shp1"))!;
        foreach (var x in new[] { ".shx", ".dbf", ".prj" }) File.WriteAllText(Path.Combine(dir, "roads" + x), x);
        File.WriteAllText(Path.Combine(dir, "roads_old.dbf"), "other layer");
        var zip = Path.Combine(dir, "roads.shp.zip");
        Shapefile.Pack(Path.Combine(dir, "roads.shp"), zip);
        var id = await ops.UploadFileAsync(t, zip);
        var bad = Path.Combine(dir, "bad.shp.zip");
        using (var z = ZipFile.Open(bad, ZipArchiveMode.Create)) z.CreateEntryFromFile(Path.Combine(dir, "roads.shp"), "bad.shp");
        await ops.UploadFileAsync(t, bad).FailsAsync("shp_incomplete");

        var edit = Sessions("gis");
        var s = await edit.BeginAsync(gis, f.User["gis.employee"], await gis.FileAsync(t, id));
        Assert.Equal(["roads.dbf", "roads.prj", "roads.shp", "roads.shx"], Directory.GetFiles(Path.GetDirectoryName(s.LocalPath)!).Select(Path.GetFileName).Order());
        File.WriteAllText(Path.ChangeExtension(s.LocalPath, ".dbf"), "changed attributes only");
        Assert.Equal(2, await edit.SaveAsync(gis, s, finish: true));
    }

    [Fact]
    public async Task Restricted_files_are_invisible_without_a_grant()
    {
        var (ops, gis, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("سري.txt", "سر"));
        await ops.PutAsync($"files/{id}/access", new FileAccessDto(true, []));
        Assert.Empty((await gis.GetAsync<WorkspaceDto>($"transactions/{t}/files")).Files);
        await ReadAsync(gis, id).FailsAsync("not_found");
        Assert.DoesNotContain(await gis.GetAsync<List<TimelineEntry>>($"transactions/{t}/timeline"), e => e.Details?.Contains("سري") == true);
        Assert.Empty((await gis.PostAsync<PagedResult<TransactionListItem>>("transactions/search", new TransactionQuery { Text = "سري.txt" })).Items);
        await ops.PutAsync($"files/{id}/access", new FileAccessDto(true, [new(f.Dept["GIS"], null, false)]));
        Assert.Equal("سر", await ReadAsync(gis, id));
        await gis.PostAsync<LockGrant>($"files/{id}/lock", null).FailsAsync("forbidden");
        await ReadAsync(await f.LoginAsync("fin.employee"), id).FailsAsync("not_found");
    }

    [Fact]
    public async Task Storage_is_organised_and_inert()
    {
        var (ops, _, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("منظم.txt", "x"));
        var number = (await ops.LoadAsync(t)).Number;
        var path = await f.DbAsync(db => db.FileVersions.Where(v => v.FileId == id).Select(v => v.StoragePath).SingleAsync());
        Assert.StartsWith($"{DateTime.UtcNow:yyyy}/{number}/OPS/txt/{id:N}_v1_", path);
        Assert.EndsWith(".bin", path);
        var storage = f.App.Services.GetRequiredService<FileStorage>();
        Assert.Throws<InvalidOperationException>(() => storage.OpenRead("../server.json"));
    }

    [Fact]
    public async Task Folders_group_files_and_cannot_form_a_loop()
    {
        var (ops, _, t) = await SharedAsync();
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();
        await ops.PostAsync($"transactions/{t}/folders", new SaveFolder(a, null, "خرائط"));
        await ops.PostAsync($"transactions/{t}/folders", new SaveFolder(b, a, "نهائية"));
        await ops.PostAsync($"transactions/{t}/folders", new SaveFolder(a, b, "خرائط")).FailsAsync("folder_cycle");
        var id = await ops.UploadFileAsync(t, f.TempFile("a.txt", "x"));
        await ops.PutAsync($"files/{id}", new MoveFile("b.pdf", b)).FailsAsync("extension_change");
        await ops.PutAsync($"files/{id}", new MoveFile("b.txt", b));
        await ops.DeleteAsync($"transactions/{t}/folders/{b}").FailsAsync("folder_not_empty");
        await ops.DeleteAsync($"files/{id}"); await ops.DeleteAsync($"transactions/{t}/folders/{b}");
    }

    [Fact]
    public async Task Backup_restores_database_and_files()
    {
        var (ops, _, t) = await SharedAsync();
        var id = await ops.UploadFileAsync(t, f.TempFile("مهم.txt", "محتوى مهم"));
        var backup = await f.Admin.PostAsync<BackupLogDto>("admin/backups", null);
        Assert.True(backup.Success, backup.Error);
        await f.Admin.PostAsync($"admin/backups/{backup.Id}/verify", null);

        // Disaster: data written after the backup, then the whole file store is lost.
        var later = await ops.NewTransactionAsync("بعد النسخة");
        await f.StopAsync();
        Directory.Delete(f.Options.FilesDir, true);
        // As on a replacement computer: another certificate and server id. Paired clients must still recognise the server.
        var identity = f.Options.ServerId;
        File.WriteAllBytes(f.Options.CertificatePath, InternalWorkflow.Server.ServerOptions.CreateCertificate(["replacement"]));
        f.Options.ServerId = "replacement"; f.Options.Save();
        Assert.Equal(0, await Cli("restore", "--set", backup.Path!, "--yes", "--with-identity"));
        Assert.Equal(identity, InternalWorkflow.Server.ServerOptions.Load(f.Folder).ServerId);
        await f.StartAsync();

        await ops.GetAsync<CurrentUserDto>("auth/me").FailsAsync("session_ended"); // old sessions are not brought back to life
        ops = await f.LoginAsync("ops.manager");
        Assert.Equal("محتوى مهم", await ReadAsync(ops, id));
        await ops.LoadAsync(later.Id).FailsAsync("not_found");
        var next = await ops.NewTransactionAsync("بعد الاستعادة");
        Assert.False(string.IsNullOrEmpty(next.Number));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => f.DbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AuditLogs\"")));
        await f.Admin.LoginAsync("admin", ServerFixture.AdminPassword, "ADMIN", "1.0.0");

        // A damaged backup must be reported, not trusted.
        var stored = Directory.GetFiles(Path.Combine(f.Options.BackupDir, "files"), "*.bin", SearchOption.AllDirectories);
        var victim = stored.First(p => p.Contains(id.ToString("N")));
        File.WriteAllText(victim, "damaged");
        Assert.Equal(1, await Cli("verify-backup", "--set", backup.Path!));
        // The next run notices the wrong size and repairs the copy from the live store.
        Assert.True((await f.Admin.PostAsync<BackupLogDto>("admin/backups", null)).Success);
        Assert.Equal(0, await Cli("verify-backup"));
    }
    Task<int> Cli(params string[] args) => InternalWorkflow.Server.Cli.RunAsync([.. args, "--data", f.Folder]);
}
