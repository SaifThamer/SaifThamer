using Dms.Core;
using Dms.Data;
using Dms.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Dms.Api;

public record LoginBody(string? Username, string? Password, string? DeviceName, string? AppVersion);
public record ProjectBody(string? Crs, GeoPoint[]? Points);
public record PasswordBody(string? Current, string? Next);
public record TextBody(string? Text);
public record NoteBody(string? Text, Guid[]? AttachmentIds, Guid? PreviousVersionId, CoordinateInput[]? Coordinates);
public record ExtendBody(DateTime Deadline, string? Reason);
public record IdBody(long Id);
public record GroupBody(string? Title, int[]? UnitIds);
public record SavedBody(string? Name, string? Query);
public record EndSessionsBody(Guid? SessionId, int? DeviceId, int? UnitId);
public record BackupBody(string? FileName, string? Passphrase, string? Password);
public record ConvertBody(string? Crs, double X, double Y);

public static class Endpoints
{
    public static readonly string Version = typeof(Endpoints).Assembly.GetName().Version!.ToString(3);

    public static void MapDms(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        Auth(api);
        Work(api);
        Communication(api);
        Tools(api);
        Admin(api);
    }

    static async Task<IResult> Ok(Task t) { await t; return Results.NoContent(); }

    static void Auth(RouteGroupBuilder api)
    {
        api.MapGet("/health/live", () => Results.Ok(new { ok = true }));
        api.MapGet("/public", (SettingsStore s) => new { name = s.Get("org.name"), system = s.Get("org.system"), logo = s.Get("org.logo"), version = Version });
        api.MapPost("/auth/login", async (LoginBody b, HttpContext c, AuthService auth) =>
        {
            void SetDevice(string? t) { if (t != null) c.Response.Cookies.Append(Pipeline.DeviceCookie, t, Pipeline.CookieOptions(TimeSpan.FromDays(3650))); }
            try
            {
                var ua = c.Request.Headers.UserAgent.ToString();
                var r = await auth.Login(b.Username, b.Password, b.DeviceName, c.Request.Cookies[Pipeline.DeviceCookie], c.ClientIp(), ua.Length > 400 ? ua[..400] : ua, b.AppVersion?.Length > 20 ? null : b.AppVersion);
                SetDevice(r.NewDeviceToken);
                c.Response.Cookies.Append(Pipeline.SessionCookie, r.SessionToken, Pipeline.CookieOptions(null));
                return Results.NoContent();
            }
            catch (DevicePendingException e)
            {
                SetDevice(e.DeviceToken);
                return Results.Json(new { code = e.Code, message = e.Message }, statusCode: 403);
            }
        }).RequireRateLimiting("login");
        api.MapPost("/auth/logout", async (HttpContext c, AuthService auth, RequestContext ctx) =>
        {
            await auth.Logout(ctx);
            c.Response.Cookies.Delete(Pipeline.SessionCookie, Pipeline.CookieOptions(null));
            return Results.NoContent();
        });
        api.MapPost("/auth/password", (PasswordBody b, AuthService auth, RequestContext ctx, Seeder seeder) => Ok(auth.ChangePassword(ctx, b.Current, b.Next, seeder.InitialAdminFile)));
        api.MapGet("/auth/me", async (RequestContext ctx, DmsDb db, SettingsStore s) =>
        {
            var u = await db.Units.AsNoTracking().FirstAsync(x => x.Id == ctx.UnitId);
            var device = await db.Devices.Where(d => d.Id == ctx.DeviceId).Select(d => d.Name).FirstAsync();
            return new
            {
                unit = new { u.Id, u.Name, u.Code, u.Kind, u.Clearance }, permissions = ctx.Permissions, csrf = ctx.CsrfToken, ctx.MustChangePassword, device, ctx.Ip, version = Version,
                org = new { name = s.Get("org.name"), system = s.Get("org.system"), logo = s.Get("org.logo") }, callsEnabled = s.Bool("calls.enabled"), maxFileMb = s.Int("files.max_mb"), extensions = FileService.AllowedExtensions
            };
        });
    }

    static void Work(RouteGroupBuilder api)
    {
        api.MapGet("/dashboard", (BookQueries q) => q.Dashboard());
        api.MapGet("/books", ([AsParameters] BookFilter f, BookQueries q) => q.List(f));
        api.MapGet("/lookups", (BookQueries q) => q.Lookups());
        api.MapGet("/transactions/suggest", (string? q, BookQueries s) => s.Suggest(q));
        api.MapPost("/books/incoming", (IncomingInput b, TransactionService s) => s.CreateIncoming(b));
        api.MapPost("/books/outgoing", (OutgoingInput b, TransactionService s) => s.CreateOutgoing(b));

        var tx = api.MapGroup("/transactions/{id:long}");
        tx.MapGet("", (long id, TransactionService s) => s.Detail(id));
        tx.MapPut("", (long id, TxEdit b, TransactionService s) => Ok(s.Edit(id, b)));
        tx.MapPost("/close", (long id, TextBody b, TransactionService s) => Ok(s.Close(id, b.Text)));
        tx.MapPost("/reopen", (long id, TextBody b, TransactionService s) => Ok(s.Reopen(id, b.Text)));
        tx.MapPost("/archive", (long id, TransactionService s) => Ok(s.Archive(id)));
        tx.MapPost("/notes", (long id, NoteBody b, TransactionService s) => Ok(s.AddNote(id, b.Text, b.AttachmentIds, b.PreviousVersionId, b.Coordinates)));
        tx.MapPost("/referrals", (long id, ReferralInput b, ReferralService s) => s.Create(id, b));
        tx.MapPost("/conversation", (long id, ChatService s) => s.ForTransaction(id));

        api.MapGet("/referrals", (string? box, string? status, bool? late, string? q, int? page, int? size, ReferralService s) => s.List(box ?? "in", status, late == true, q, page ?? 1, size ?? 25));
        api.MapPost("/recipients/{id:long}/action", (long id, ActionInput b, ReferralService s) => Ok(s.Act(id, b)));
        api.MapPost("/recipients/{id:long}/extend", (long id, ExtendBody b, ReferralService s) => Ok(s.Extend(id, b.Deadline, b.Reason)));

        api.MapGet("/searches", (BookQueries q) => q.Saved());
        api.MapPost("/searches", (SavedBody b, BookQueries q) => Ok(q.Save(b.Name, b.Query)));
        api.MapDelete("/searches/{id:int}", (int id, BookQueries q) => Ok(q.Delete(id)));

        // المحتوى يُرسل خاماً في جسم الطلب ليُكتب إلى القرص تدفقياً دون تحميله في الذاكرة
        api.MapPut("/files", async (string name, HttpContext c, FileService s, SettingsStore settings) =>
        {
            if (c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = settings.Int("files.max_mb") * 1048576L + 1;
            return await s.Upload(c.Request.Body, name, c.RequestAborted);
        });
        api.MapGet("/files/{id:guid}", async (Guid id, bool? inline, HttpContext c, FileService s) =>
        {
            var a = await s.Open(id, inline == true ? "معاينة ملف" : "تنزيل ملف");
            var safe = inline == true && (a.ContentType.StartsWith("image/") || a.ContentType == "application/pdf");
            c.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            return Results.File(s.PathOf(a.StorageKey), safe ? a.ContentType : "application/octet-stream", safe ? null : a.FileName, enableRangeProcessing: true);
        });
    }

    static void Communication(RouteGroupBuilder api)
    {
        api.MapGet("/notifications", (bool? unread, int? page, int? size, NotificationService s) => s.List(unread == true, page ?? 1, size ?? 30));
        api.MapPost("/notifications/delivered", (IdBody b, NotificationService s) => Ok(s.Delivered(b.Id)));
        api.MapPost("/notifications/read", (IdBody b, NotificationService s) => Ok(s.Read(b.Id == 0 ? null : b.Id)));

        var c = api.MapGroup("/conversations");
        c.MapGet("", (ChatService s) => s.List());
        c.MapPost("/direct/{unitId:int}", (int unitId, ChatService s) => s.OpenDirect(unitId));
        c.MapPost("/group", (GroupBody b, ChatService s) => s.CreateGroup(b.Title, b.UnitIds));
        c.MapPost("/{id:long}/members", (long id, GroupBody b, ChatService s) => Ok(s.AddToGroup(id, b.UnitIds)));
        c.MapGet("/{id:long}/messages", (long id, long? before, long? after, string? q, bool? pinned, ChatService s) => s.Messages(id, before, after, q, pinned == true));
        c.MapPost("/{id:long}/messages", (long id, MessageInput b, ChatService s) => s.Send(id, b));
        c.MapPost("/{id:long}/read", (long id, IdBody b, ChatService s) => Ok(s.Mark(id, b.Id, true)));
        c.MapPost("/{id:long}/delivered", (long id, IdBody b, ChatService s) => Ok(s.Mark(id, b.Id, false)));
        c.MapPost("/delivered", (ChatService s) => Ok(s.DeliveredAll()));
        c.MapGet("/search", (string? q, ChatService s) => s.SearchAll(q));
        api.MapPost("/messages/{id:long}/pin", (long id, ChatService s) => Ok(s.Pin(id, true)));
        api.MapDelete("/messages/{id:long}/pin", (long id, ChatService s) => Ok(s.Pin(id, false)));
        api.MapGet("/calls", (int? page, CallLogService s) => s.List(page ?? 1));
        api.MapGet("/presence", (Realtime rt, CallRegistry calls) => new { online = rt.OnlineUnits(), busy = calls.BusyUnits() });
        api.MapGet("/directory", (AdminService s) => s.Directory());
    }

    static void Tools(RouteGroupBuilder api)
    {
        api.MapGet("/gis/crs", () => Crs.All);
        api.MapPost("/gis/convert", (ConvertBody b) => { var (lat, lon) = GisService.Convert(b.Crs, b.X, b.Y); return new { lat, lon }; });
        api.MapPost("/gis/project", (ProjectBody b) => GisService.Project(b.Crs, b.Points));
        api.MapGet("/gis/file/{id:guid}", (Guid id, string? crs, GisService s) => s.Parse(id, crs));
        api.MapGet("/gis/maps", (GisService s) => s.Maps());
        api.MapGet("/gis/tiles/{map}/{z:int}/{x:int}/{y:int}", (string map, int z, int x, int y, GisService s, HttpContext c) =>
        {
            if (s.Tile(map, z, x, y) is not { } t) return Results.NotFound();
            c.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.Bytes(t, t is [0x89, ..] ? "image/png" : t is [0xFF, ..] ? "image/jpeg" : "image/webp");
        });

        api.MapGet("/reports", (ReportService s) => s.Available());
        api.MapGet("/reports/{key}", async (string key, DateOnly from, DateOnly to, int? unitId, string? format, ReportService s, ReportExport x, RequestContext ctx, DmsDb db, Audit audit) =>
        {
            var r = await s.Run(key, from, to, unitId);
            if (format is not ("xlsx" or "pdf")) return Results.Ok(r);
            var unit = !ctx.Has(Perm.ReportsAll) ? ctx.UnitName : unitId == null ? "جميع الأقسام" : await db.Units.Where(u => u.Id == unitId).Select(u => u.Name).FirstOrDefaultAsync() ?? "";
            await audit.Write("report.export", "Report", key, $"{r.Period} ({format})");
            return format == "pdf" ? Results.File(x.Pdf(r, unit), "application/pdf", $"{r.Title} {from:yyyy-MM-dd}.pdf")
                : Results.File(x.Excel(r, unit), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{r.Title} {from:yyyy-MM-dd}.xlsx");
        });
    }

    static void Admin(RouteGroupBuilder root)
    {
        var a = root.MapGroup("/admin");
        a.MapGet("/units", (AdminService s) => s.Units());
        a.MapPost("/units", (UnitInput b, AdminService s) => s.SaveUnit(null, b));
        a.MapPut("/units/{id:int}", (int id, UnitInput b, AdminService s) => s.SaveUnit(id, b));
        a.MapDelete("/units/{id:int}", (int id, AdminService s) => Ok(s.DeleteUnit(id)));
        a.MapGet("/accounts", (AdminService s) => s.Accounts());
        a.MapPost("/accounts", (AccountInput b, AdminService s) => s.SaveAccount(null, b));
        a.MapPut("/accounts/{id:int}", (int id, AccountInput b, AdminService s) => s.SaveAccount(id, b));
        a.MapPost("/accounts/{id:int}/password", (int id, PasswordBody b, AdminService s) => s.ResetPassword(id, b.Next));
        a.MapPost("/accounts/missing", (AdminService s) => s.CreateMissingAccounts());
        a.MapGet("/roles", (AdminService s) => s.Roles());
        a.MapPost("/roles", (RoleInput b, AdminService s) => Ok(s.SaveRole(null, b)));
        a.MapPut("/roles/{id:int}", (int id, RoleInput b, AdminService s) => Ok(s.SaveRole(id, b)));
        a.MapDelete("/roles/{id:int}", (int id, AdminService s) => Ok(s.DeleteRole(id)));
        a.MapGet("/devices", (AdminService s) => s.Devices());
        a.MapPut("/devices/{id:int}", (int id, DeviceInput b, AdminService s) => Ok(s.SaveDevice(id, b)));
        a.MapPost("/sessions/end", async (EndSessionsBody b, AdminService s) => new { ended = await s.EndSessions(b.SessionId, b.DeviceId, b.UnitId) });
        a.MapGet("/attempts", (int? page, bool? failed, AdminService s) => s.Attempts(page ?? 1, failed == true));
        a.MapGet("/audit", (int? page, string? action, int? unitId, bool? failed, DateOnly? from, DateOnly? to, AdminService s, DmsOptions o) => s.AuditLog(page ?? 1, action, unitId, failed == true, from, to, o));
        a.MapGet("/settings", (AdminService s) => s.Settings());
        a.MapPut("/settings", (Dictionary<string, string?> b, AdminService s) => Ok(s.SaveSettings(b)));
        a.MapGet("/health", (HealthService s, RequestContext ctx) => { ctx.Require(Perm.Monitor); return s.Report(); });
        a.MapGet("/demo", async (Seeder s, RequestContext ctx) => { ctx.Require(Perm.Settings); return new { count = await s.DemoCount() }; });
        a.MapPost("/demo", async (Seeder s) => new { count = await s.Demo() });
        a.MapDelete("/demo", async (Seeder s, FileService f) => new { count = await s.PurgeDemo(f) });

        a.MapGet("/backups", (BackupService s, RequestContext ctx) => { ctx.Require(Perm.Backup); return s.List(); });
        a.MapPost("/backups", async (BackupService s, RequestContext ctx, Audit audit) =>
        {
            ctx.Require(Perm.Backup);
            var r = await s.Create(BackupKind.Manual);
            await audit.Write("backup.create", "Backup", r.FileName, r.Error, r.Status == BackupStatus.Succeeded);
            return r.Status == BackupStatus.Succeeded ? Results.Ok(new { r.FileName }) : throw new AppException(500, "backup_failed", "فشل النسخ الاحتياطي: " + r.Error);
        });
        a.MapPost("/backups/verify", async (BackupBody b, BackupService s, RequestContext ctx, Audit audit) =>
        {
            ctx.Require(Perm.Backup);
            var r = await s.Verify(b.FileName ?? "", b.Passphrase);
            await audit.Write("backup.verify", "Backup", b.FileName);
            return r;
        });
        a.MapPost("/backups/drill", async (BackupBody b, BackupService s, RequestContext ctx, Audit audit) =>
        {
            ctx.Require(Perm.Backup);
            var r = await s.Drill(b.FileName ?? "", b.Passphrase);
            await audit.Write("backup.drill", "Backup", b.FileName);
            return r;
        });
        a.MapPost("/backups/restore", async (BackupBody b, BackupService s, RequestContext ctx, DmsDb db, Audit audit) =>
        {
            ctx.Require(Perm.Backup);
            // عملية لا رجعة فيها على البيانات الحالية: تتطلب إعادة إدخال كلمة المرور
            var hash = await db.Accounts.Where(x => x.Id == ctx.AccountId).Select(x => x.PasswordHash).FirstAsync();
            if (string.IsNullOrEmpty(b.Password) || b.Password.Length > 256 || !Passwords.Verify(b.Password, hash)) throw AppException.Invalid("كلمة المرور غير صحيحة");
            await audit.Write("backup.restore_requested", "Backup", b.FileName);
            await db.Database.CloseConnectionAsync();
            return await s.Restore(b.FileName ?? "", b.Passphrase, ctx);
        });
    }
}
