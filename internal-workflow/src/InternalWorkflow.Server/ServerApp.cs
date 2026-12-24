using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using InternalWorkflow.Application;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Infrastructure;
using InternalWorkflow.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace InternalWorkflow.Server;

public static class ServerApp
{
    public static string Version { get; } = typeof(ServerApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public static BackupOptions BackupOptions(ServerOptions o) => new(o.ConnectionString, o.PgBin, o.FilesDir,
        [Path.Combine(o.DataDir, ServerOptions.FileName), o.CertificatePath, o.TrustPath]);

    public static WebApplication Create(ServerOptions o)
    {
        // The content root is the program folder: a Windows service starts in System32.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, ApplicationName = typeof(ServerApp).Assembly.GetName().Name });
        builder.Host.UseWindowsService(s => s.ServiceName = "InternalWorkflowServer");
        var errors = new RecentErrors();
        builder.Services.AddSerilog(l => l.MinimumLevel.Information().MinimumLevel.Override("Microsoft", LogEventLevel.Warning).MinimumLevel.Override("System", LogEventLevel.Warning)
            .Enrich.FromLogContext().WriteTo.Console().WriteTo.Sink(errors)
            .WriteTo.File(new CompactJsonFormatter(), Path.Combine(o.LogsDir, "server-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 60, fileSizeLimitBytes: 50_000_000, rollOnFileSizeLimit: true));

        var certificate = o.LoadCertificate();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 2 * 1024 * 1024; // uploads opt out; the file store enforces its own limit
            k.ListenAnyIP(o.HttpsPort, l => l.UseHttps(certificate));
        });

        var s = builder.Services;
        s.AddSingleton(o).AddSingleton(errors).AddSingleton(TimeProvider.System).AddSingleton(new ServerIdentity(Version, TrustInfo.FingerprintOf(certificate), DateTime.UtcNow));
        s.AddDbContext<AppDbContext>(b => b.UseNpgsql(o.ConnectionString));
        s.AddScoped<IAppDb>(p => p.GetRequiredService<AppDbContext>());
        s.AddScoped<ActorAccessor>().AddScoped<IActorAccessor>(p => p.GetRequiredService<ActorAccessor>());
        s.AddScoped<UnitOfWork>().AddScoped<SettingsService>().AddScoped<AuthService>().AddScoped<OrganizationService>().AddScoped<UserService>().AddScoped<WorkflowService>()
            .AddScoped<TransactionService>().AddScoped<FileService>().AddScoped<ChatService>().AddScoped<NotificationService>().AddScoped<ReportService>().AddScoped<BackupService>();
        s.Configure<PasswordHasherOptions>(h => h.IterationCount = 210_000);
        s.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        s.AddSingleton(_ => new FileStorage(o.FilesDir)).AddSingleton<IFileStorage>(p => p.GetRequiredService<FileStorage>());
        s.AddSingleton<IMalwareScanner>(p => new CommandScanner(o.ScannerCommand, o.ScannerArguments, o.ScannerInfectedExitCode, p.GetRequiredService<ILogger<CommandScanner>>()));
        s.AddSingleton(BackupOptions(o)).AddSingleton<BackupEngine>();
        s.AddSingleton<ConnectionRegistry>().AddSingleton<IRealtime, SignalRRealtime>();
        s.AddSignalR().AddJsonProtocol(j => j.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        s.ConfigureHttpJsonOptions(j => j.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        s.AddAuthentication(SessionAuthentication.Scheme_).AddScheme<AuthenticationSchemeOptions, SessionAuthentication>(SessionAuthentication.Scheme_, null);
        // Everything needs a session unless it says otherwise, so a new endpoint cannot be left open by accident.
        s.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        s.AddRateLimiter(r =>
        {
            r.RejectionStatusCode = 429;
            r.OnRejected = async (c, ct) => await c.HttpContext.Response.WriteAsJsonAsync(new ApiError("too_many_attempts", "Too many attempts. Wait a minute."), ct);
            r.AddPolicy("login", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "", _ => new() { PermitLimit = o.LoginAttemptsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });
        s.AddHostedService<DiscoveryResponder>();
        s.AddSingleton<Scheduler>().AddHostedService(p => p.GetRequiredService<Scheduler>());

        var app = builder.Build();
        app.UseMiddleware<ErrorMiddleware>();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(async (c, next) =>
        {
            // A temporary password opens nothing except the page that replaces it.
            if (c.RequestServices.GetRequiredService<ActorAccessor>().Current.MustChangePassword && !c.Request.Path.StartsWithSegments("/api/auth"))
                throw new AppException(403, "must_change_password", "Change your password first.");
            await next();
        });
        Endpoints.Map(app);
        app.MapHub<EventsHub>("/hub");
        return app;
    }

    public static async Task MigrateAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await DatabaseSetup.MigrateAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
