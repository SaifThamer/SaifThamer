using System.Text.Json;
using InternalWorkflow.Application;
using InternalWorkflow.Contracts;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Server;

/// <summary>HTTP surface only. Every rule and permission check is in the Application services.</summary>
public static class Endpoints
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api");

        // --- server and session ---
        api.MapGet("/info", async (SettingsService s, ServerOptions o, ServerIdentity id) => new ServerInfo(o.ServerId, await s.GetAsync(SettingsService.ServerName), id.Version, Updates.Read(o)?.Version, DateTime.UtcNow)).AllowAnonymous();
        api.MapPost("/auth/login", (LoginRequest r, AuthService s, HttpContext c) => s.LoginAsync(r, c.Connection.RemoteIpAddress?.ToString())).AllowAnonymous().RequireRateLimiting("login");
        api.MapPost("/auth/logout", (AuthService s) => s.LogoutAsync());
        api.MapGet("/auth/me", (AuthService s, IActorAccessor a) => s.DescribeAsync(a.Current.Id));
        api.MapPost("/auth/password", (ChangePasswordRequest r, AuthService s) => s.ChangePasswordAsync(r));
        api.MapPut("/auth/photo", (SavePhoto r, UserService s) => s.SavePhotoAsync(r));

        // --- organisation and users ---
        api.MapGet("/org", (OrganizationService s) => s.TreeAsync());
        api.MapPost("/org/departments", (SaveDepartment r, OrganizationService s) => s.SaveDepartmentAsync(null, r));
        api.MapPut("/org/departments/{id:guid}", (Guid id, SaveDepartment r, OrganizationService s) => s.SaveDepartmentAsync(id, r));
        api.MapPost("/org/sections", (SaveSection r, OrganizationService s) => s.SaveSectionAsync(null, r));
        api.MapPut("/org/sections/{id:guid}", (Guid id, SaveSection r, OrganizationService s) => s.SaveSectionAsync(id, r));
        api.MapPost("/org/rooms", (SaveRoom r, OrganizationService s) => s.SaveRoomAsync(null, r));
        api.MapPut("/org/rooms/{id:guid}", (Guid id, SaveRoom r, OrganizationService s) => s.SaveRoomAsync(id, r));
        foreach (var kind in new[] { "departments", "sections", "rooms" }) api.MapDelete($"/org/{kind}/{{id:guid}}", (Guid id, OrganizationService s) => s.DeleteAsync(kind, id));
        api.MapGet("/directory", (UserService s) => s.DirectoryAsync());
        api.MapGet("/users", (UserService s) => s.ListAsync());
        api.MapPost("/users", (SaveUser r, UserService s) => s.SaveAsync(null, r));
        api.MapPut("/users/{id:guid}", (Guid id, SaveUser r, UserService s) => s.SaveAsync(id, r));
        api.MapPost("/users/{id:guid}/password", (Guid id, ResetPasswordRequest r, UserService s) => s.ResetPasswordAsync(id, r.NewPassword));
        api.MapGet("/users/{id:guid}/overrides", (Guid id, UserService s) => s.OverridesAsync(null, id));
        api.MapPut("/users/{id:guid}/overrides", (Guid id, OverrideDto[] r, UserService s) => s.SaveOverridesAsync(null, id, r));
        api.MapGet("/org/departments/{id:guid}/overrides", (Guid id, UserService s) => s.OverridesAsync(id, null));
        api.MapPut("/org/departments/{id:guid}/overrides", (Guid id, OverrideDto[] r, UserService s) => s.SaveOverridesAsync(id, null, r));
        api.MapGet("/roles", (UserService s) => s.RolesAsync());
        api.MapPost("/roles", (SaveRole r, UserService s) => s.SaveRoleAsync(null, r));
        api.MapPut("/roles/{id:guid}", (Guid id, SaveRole r, UserService s) => s.SaveRoleAsync(id, r));
        api.MapDelete("/roles/{id:guid}", (Guid id, UserService s) => s.DeleteRoleAsync(id));

        // --- transactions ---
        api.MapPost("/transactions/search", (TransactionQuery q, TransactionService s) => s.SearchAsync(q));
        api.MapPost("/transactions", (CreateTransaction r, TransactionService s) => s.CreateAsync(r));
        var one = api.MapGroup("/transactions/{id:guid}");
        one.MapGet("", (Guid id, TransactionService s) => s.GetAsync(id));
        one.MapPut("", (Guid id, UpdateTransaction r, TransactionService s) => s.UpdateAsync(id, r));
        one.MapPost("/issue", (Guid id, TransactionService s) => s.IssueAsync(id));
        one.MapPost("/close", (Guid id, ReasonRequest r, TransactionService s) => s.CloseAsync(id, r.Reason));
        one.MapPost("/cancel", (Guid id, ReasonRequest r, TransactionService s) => s.CancelAsync(id, r.Reason));
        one.MapPost("/reopen", (Guid id, ReasonRequest r, TransactionService s) => s.ReopenAsync(id, r.Reason));
        one.MapPost("/delete", (Guid id, ReasonRequest r, TransactionService s) => s.DeleteAsync(id, r.Reason));
        one.MapPost("/participants", (Guid id, AddParticipant r, TransactionService s) => s.AddParticipantAsync(id, r));
        one.MapDelete("/participants/{pid:guid}", (Guid id, Guid pid, TransactionService s) => s.RemoveParticipantAsync(id, pid));
        one.MapPost("/notes", (Guid id, AddNote r, TransactionService s) => s.AddNoteAsync(id, r));
        one.MapGet("/timeline", (Guid id, TransactionService s) => s.TimelineAsync(id));
        one.MapPost("/tasks", (Guid id, SendTasks r, WorkflowService s) => s.SendAsync(id, r));
        one.MapPost("/template", (Guid id, ApplyTemplate r, WorkflowService s) => s.ApplyTemplateAsync(id, r));

        // --- tasks and templates ---
        api.MapGet("/tasks", (WorkflowService s, TaskScope scope, bool openOnly, bool overdueOnly, int page, int size) => s.ListAsync(scope, openOnly, overdueOnly, page, size));
        api.MapPost("/tasks/{id:guid}/actions", (Guid id, TaskActionRequest r, WorkflowService s) => s.ActAsync(id, r));
        api.MapGet("/templates", (WorkflowService s, bool all) => s.TemplatesAsync(all));
        api.MapPost("/templates", (SaveTemplate r, WorkflowService s) => s.SaveTemplateAsync(null, r));
        api.MapPut("/templates/{id:guid}", (Guid id, SaveTemplate r, WorkflowService s) => s.SaveTemplateAsync(id, r));

        // --- workspace. Content travels as the raw request body, so large files are streamed and never held in memory. ---
        one.MapGet("/files", (Guid id, FileService s) => s.ListAsync(id));
        one.MapPost("/files", (Guid id, Guid fileId, string name, Guid? folderId, Guid? taskId, HttpContext c, FileService s) => s.UploadAsync(id, fileId, name, folderId, taskId, c.Request.Body, c.RequestAborted)).WithMetadata(new DisableRequestSizeLimitAttribute());
        one.MapPost("/folders", (Guid id, SaveFolder r, FileService s) => s.SaveFolderAsync(id, r));
        one.MapDelete("/folders/{fid:guid}", (Guid id, Guid fid, FileService s) => s.DeleteFolderAsync(id, fid));
        var file = api.MapGroup("/files/{id:guid}");
        file.MapGet("/versions", (Guid id, FileService s) => s.VersionsAsync(id));
        file.MapGet("/content", async (Guid id, int? version, FileService s) => Content(await s.DownloadAsync(id, version)));
        file.MapPost("/lock", (Guid id, FileService s) => s.LockAsync(id));
        file.MapPut("/lock", (Guid id, Guid token, FileService s) => s.RenewAsync(id, token));
        file.MapDelete("/lock", (Guid id, Guid? token, FileService s) => s.UnlockAsync(id, token));
        file.MapPost("/versions", (Guid id, Guid versionId, Guid token, int baseVersion, bool release, string? comment, HttpContext c, FileService s) =>
            s.SaveVersionAsync(id, versionId, token, baseVersion, release, comment, c.Request.Body, c.RequestAborted)).WithMetadata(new DisableRequestSizeLimitAttribute());
        file.MapPost("/restore", (Guid id, RestoreVersion r, FileService s) => s.RestoreAsync(id, r.Number));
        file.MapPut("", (Guid id, MoveFile r, FileService s) => s.MoveAsync(id, r));
        file.MapDelete("", (Guid id, FileService s) => s.DeleteAsync(id));
        file.MapGet("/access", (Guid id, FileService s) => s.GetAccessAsync(id));
        file.MapPut("/access", (Guid id, FileAccessDto r, FileService s) => s.SetAccessAsync(id, r));

        // --- chat and notifications ---
        api.MapGet("/conversations", (ChatService s) => s.ListAsync());
        api.MapPost("/conversations", (StartConversation r, ChatService s) => s.StartAsync(r));
        api.MapGet("/conversations/{id:guid}/messages", (Guid id, DateTime? before, string? text, ChatService s) => s.MessagesAsync(id, before, text));
        api.MapPost("/conversations/{id:guid}/messages", (Guid id, SendMessage r, ChatService s) => s.SendAsync(id, r));
        api.MapPost("/conversations/{id:guid}/read", (Guid id, ChatService s) => s.ReadAsync(id));
        api.MapPost("/conversations/{id:guid}/attachments", (Guid id, Guid attachmentId, string name, HttpContext c, ChatService s) => s.AttachAsync(id, attachmentId, name, c.Request.Body, c.RequestAborted)).WithMetadata(new DisableRequestSizeLimitAttribute());
        api.MapGet("/attachments/{id:guid}", async (Guid id, ChatService s) => Content(await s.DownloadAsync(id)));
        api.MapGet("/notifications", (NotificationService s, bool unreadOnly) => s.ListAsync(unreadOnly));
        api.MapPost("/notifications/read", (NotificationService s, Guid? id) => s.ReadAsync(id));

        // --- dashboard, reports, audit ---
        api.MapGet("/dashboard", (ReportService s) => s.DashboardAsync());
        api.MapGet("/reports/{kind}", async (ReportKind kind, string format, DateTime? from, DateTime? to, Guid? departmentId, Guid? transactionId, bool arabic, int offset, ReportService s) =>
        {
            var table = await s.BuildAsync(kind, from, to, departmentId, transactionId, arabic, offset);
            return format switch
            {
                "pdf" => Results.File(PdfReport.Render(table, DateTime.UtcNow.AddMinutes(offset)), "application/pdf", $"{kind}.pdf"),
                "xlsx" => Results.File(ExcelReport.Render(table), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{kind}.xlsx"),
                _ => Results.Ok(table)
            };
        });
        api.MapGet("/audit", (ReportService s, string? text, Guid? transactionId, Guid? userId, DateTime? from, DateTime? to, int page, int size) => s.AuditAsync(text, transactionId, userId, from, to, page, size));

        // --- updates ---
        api.MapGet("/updates/manifest", (ServerOptions o) => Updates.Read(o) is { } m ? Results.Ok(m) : Results.NoContent()).AllowAnonymous();
        api.MapGet("/updates/package", (ServerOptions o) => Updates.Read(o) is { } m ? Results.File(Path.Combine(Path.GetFullPath(o.UpdatesDir), m.FileName), "application/octet-stream", m.FileName) : Results.NotFound()).AllowAnonymous();

        // --- administration ---
        var admin = api.MapGroup("/admin").AddEndpointFilter(async (c, next) =>
        {
            c.HttpContext.RequestServices.GetRequiredService<IActorAccessor>().Current.Demand(Permissions.AdminServer);
            return await next(c);
        });
        admin.MapGet("/status", StatusAsync);
        admin.MapGet("/settings", (SettingsService s) => s.ListAsync());
        admin.MapPut("/settings", (Dictionary<string, string> values, SettingsService s) => s.SaveAsync(values));
        admin.MapGet("/errors", (RecentErrors e) => e.Items);
        admin.MapGet("/backups", async (AppDbContext db) => await db.BackupLogs.AsNoTracking().OrderByDescending(b => b.StartedAt).Take(200)
            .Select(b => new BackupLogDto(b.Id, b.StartedAt, b.FinishedAt, b.Success, b.Path, b.SizeBytes, b.FileCount, b.Error, b.TriggeredBy)).ToListAsync());
        admin.MapPost("/backups", async (BackupService s, ServerOptions o, ServerIdentity id, IHostApplicationLifetime life) =>
        {
            // Not tied to the request: closing the window must not leave half a backup.
            var b = await s.RunAsync(o.BackupDir, id.Version, life.ApplicationStopping);
            return new BackupLogDto(b.Id, b.StartedAt, b.FinishedAt, b.Success, b.Path, b.SizeBytes, b.FileCount, b.Error, b.TriggeredBy);
        });
        admin.MapPost("/backups/{id:guid}/verify", async (Guid id, AppDbContext db, BackupEngine engine, IHostApplicationLifetime life) =>
        {
            var b = await db.BackupLogs.FindAsync(id);
            if (b?.Path is null || !Directory.Exists(b.Path)) throw AppException.NotFound("Backup");
            try { return new { result = await engine.VerifyAsync(b.Path, life.ApplicationStopping) }; }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or IOException) { throw new AppException(422, "backup_invalid", e.Message); }
        });
        admin.MapGet("/sessions", async (AppDbContext db) => await db.Sessions.AsNoTracking().Where(x => x.RevokedAt == null).OrderByDescending(x => x.LastActivityAt)
            .Select(x => new SessionDto(x.Id, x.User.FullName, x.Machine, x.IpAddress, x.ClientVersion, x.CreatedAt, x.LastActivityAt)).ToListAsync());
        admin.MapDelete("/sessions/{id:guid}", async (Guid id, AppDbContext db, UnitOfWork uow, IRealtime realtime) =>
        {
            await uow.RunAsync(null, async () =>
            {
                var s = await db.Sessions.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("Session");
                s.RevokedAt = uow.Now;
                uow.Audit("session.revoke", details: $"{s.User.UserName} ({s.Machine})");
            });
            await realtime.EndSessionsAsync([id]);
        });
    }

    static IResult Content(FileDownload d) => Results.Stream(d.Content, "application/octet-stream", d.Name, entityTag: new($"\"{d.Sha256}\""));

    static async Task<ServerStatusDto> StatusAsync(AppDbContext db, ServerOptions o, ServerIdentity id, IRealtime rt, IMalwareScanner scanner, FileStorage storage)
    {
        long dbSize = 0, stored = 0; var ok = true; Domain.BackupLog? last = null;
        try
        {
            dbSize = (await db.Database.SqlQuery<long>($"SELECT pg_database_size(current_database()) AS \"Value\"").ToListAsync())[0];
            stored = await db.FileVersions.GroupBy(v => v.StoragePath).Select(g => g.Max(v => v.Size)).SumAsync() + await db.Attachments.SumAsync(a => a.Size);
            last = await db.BackupLogs.OrderByDescending(b => b.StartedAt).FirstOrDefaultAsync();
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { ok = false; }
        var disk = new DriveInfo(storage.Root);
        return new(id.Version, id.StartedAt, ok, dbSize, Directory.Exists(storage.Root), stored, disk.AvailableFreeSpace, disk.TotalSize, rt.ConnectedDevices, rt.OnlineUsers.Count, storage.Root,
            o.HttpsPort, o.DiscoveryPort, id.Fingerprint, scanner.IsAvailable, last?.StartedAt, last?.Success);
    }
}

public static class Updates
{
    const string ManifestName = "manifest.json";
    public static UpdateManifest? Read(ServerOptions o)
    {
        var path = Path.Combine(o.UpdatesDir, ManifestName);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    public static UpdateManifest Publish(ServerOptions o, string file, string version, string privatePem)
    {
        if (!System.Version.TryParse(version, out _)) throw new ArgumentException("The version must look like 1.2.0.");
        Directory.CreateDirectory(o.UpdatesDir);
        var name = $"InternalWorkflow.ClientSetup-{version}.exe";
        File.Copy(file, Path.Combine(o.UpdatesDir, name), overwrite: true);
        using var stream = File.OpenRead(Path.Combine(o.UpdatesDir, name));
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        var manifest = new UpdateManifest(version, name, stream.Length, sha, UpdateSignature.Sign(privatePem, version, sha));
        if (TrustInfo.FromFile(o.TrustPath)?.UpdatePublicKey is not { } pub || !UpdateSignature.Verify(pub, version, sha, manifest.Signature))
            throw new InvalidOperationException("This key does not match the public key installed on the clients.");
        var temp = Path.Combine(o.UpdatesDir, ManifestName + ".tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(manifest));
        File.Move(temp, Path.Combine(o.UpdatesDir, ManifestName), overwrite: true);
        return manifest;
    }
}
