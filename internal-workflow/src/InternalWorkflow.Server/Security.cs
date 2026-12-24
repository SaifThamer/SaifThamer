using System.Security.Claims;
using System.Text.Encodings.Web;
using InternalWorkflow.Application;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InternalWorkflow.Server;

public sealed class ActorAccessor : IActorAccessor
{
    /// <summary>Until sign-in, or in a background job, the actor has no permissions and an empty id.</summary>
    public Actor Current { get; set; } = new() { UserName = "system", Machine = Environment.MachineName };
}

public sealed class SessionAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AuthService auth, ActorAccessor accessor)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme_ = "Session";
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return AuthenticateResult.NoResult();
        // Timers and automatic refreshes identify themselves, so they do not keep an unattended session alive.
        var actor = await auth.ResolveAsync(header[7..], Context.Connection.RemoteIpAddress?.ToString(), !Request.Headers.ContainsKey("X-Background"));
        if (actor is null) return AuthenticateResult.Fail("The session has ended.");
        accessor.Current = actor;
        var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, actor.Id.ToString()), new(ClaimTypes.Name, actor.UserName), new("sid", actor.SessionId.ToString())], Scheme_);
        return AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme_));
    }
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        return Response.WriteAsJsonAsync(new ApiError("session_ended", "Sign in again."));
    }
}

public sealed class ErrorMiddleware(RequestDelegate next, ILogger<ErrorMiddleware> log)
{
    public async Task InvokeAsync(HttpContext c)
    {
        try { await next(c); }
        catch (OperationCanceledException) when (c.RequestAborted.IsCancellationRequested) { }
        catch (Exception e) when (!c.Response.HasStarted)
        {
            var (status, code, message) = e switch
            {
                AppException a => (a.Status, a.Code, a.Message),
                DbUpdateConcurrencyException => (409, "concurrency", "Someone else changed this record. Reload it and try again."),
                BadHttpRequestException b => (b.StatusCode, "bad_request", "The request is not valid."),
                FileNotFoundException or DirectoryNotFoundException => (500, "content_missing", "The stored content is missing. Tell the administrator."),
                _ => (500, "server_error", $"Unexpected error. Reference: {c.TraceIdentifier}")
            };
            if (status >= 500) log.LogError(e, "{Method} {Path} failed ({Trace})", c.Request.Method, c.Request.Path, c.TraceIdentifier);
            if (status == 403) await RecordDenialAsync(c);
            c.Response.StatusCode = status;
            await c.Response.WriteAsJsonAsync(new ApiError(code, message));
        }
    }

    // Uses its own scope: the failed request's database context may still hold half-finished changes.
    async Task RecordDenialAsync(HttpContext c)
    {
        try
        {
            var a = c.RequestServices.GetRequiredService<ActorAccessor>().Current;
            await using var scope = c.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AuditLogs.Add(new AuditLog { At = DateTime.UtcNow, UserId = a.Id, UserName = a.UserName, DepartmentId = a.DepartmentId, Action = "access.denied", Machine = a.Machine, IpAddress = a.IpAddress, Success = false, Details = $"{c.Request.Method} {c.Request.Path}" });
            await db.SaveChangesAsync();
        }
        catch (Exception e) { log.LogError(e, "Could not record a denied request"); }
    }
}
