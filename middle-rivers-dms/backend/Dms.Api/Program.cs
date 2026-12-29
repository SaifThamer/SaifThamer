using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Dms.Api;
using Dms.Data;
using Dms.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

var resetAdmin = args.Contains("--reset-admin");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // خدمة ويندوز تبدأ من System32؛ المسارات النسبية تُحسب من مجلد البرنامج
    ContentRootPath = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService() || OperatingSystem.IsWindows() && resetAdmin ? AppContext.BaseDirectory : null
});
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true).AddEnvironmentVariables("DMS_");
builder.Host.UseWindowsService(o => o.ServiceName = "DmsServer");

var options = builder.Configuration.GetSection("Dms").Get<DmsOptions>() ?? new DmsOptions();
if (!Path.IsPathRooted(options.DataDir)) options.DataDir = Path.Combine(builder.Environment.ContentRootPath, options.DataDir);
var connection = builder.Configuration.GetConnectionString("Dms") ?? throw new InvalidOperationException("ConnectionStrings:Dms غير مضبوط");
if (builder.Configuration["Kestrel:Endpoints:Https:Certificate:Path"] is { Length: > 0 } pfx && File.Exists(pfx))
    using (var c = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(pfx, builder.Configuration["Kestrel:Endpoints:Https:Certificate:Password"], System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.EphemeralKeySet)) options.CertificateExpires = c.NotAfter.ToUniversalTime();

builder.Services.AddDms(connection, options);
builder.Services.AddSingleton<Realtime>().AddSingleton<IRealtime>(s => s.GetRequiredService<Realtime>());
builder.Services.AddHostedService<Scheduler>();
builder.Services.ConfigureHttpJsonOptions(o => { o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(null, false)); o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping; });
builder.Services.AddSignalR(o => { o.KeepAliveInterval = TimeSpan.FromSeconds(8); o.ClientTimeoutInterval = TimeSpan.FromSeconds(25); o.MaximumReceiveMessageSize = 128 * 1024; })
    .AddJsonProtocol(o => { o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(null, false)); });
builder.Services.AddResponseCompression(o => o.EnableForHttps = false);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.OnRejected = async (c, ct) => await c.HttpContext.Response.WriteAsJsonAsync(new { code = "rate_limited", message = "طلبات كثيرة. انتظروا دقيقة ثم أعيدوا المحاولة." }, ct);
    o.AddPolicy("login", c => RateLimitPartition.GetFixedWindowLimiter(c.ClientIp(), _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("Dms:LoginPerMinute", 30), Window = TimeSpan.FromMinutes(1) }));
});
builder.WebHost.ConfigureKestrel(k => { k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 5 * 1024 * 1024; });

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<DmsDb>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<Seeder>().Base();
    if (resetAdmin)
    {
        await scope.ServiceProvider.GetRequiredService<Seeder>().ResetAdmin();
        Console.WriteLine(options.InitialAdminFile);
        return;
    }
}

app.UseDmsSecurity();
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    ServeUnknownFileTypes = false,
    ContentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider { Mappings = { [".geojson"] = "application/geo+json", [".mjs"] = "text/javascript", [".bcmap"] = "application/octet-stream", [".pfb"] = "application/octet-stream", [".icc"] = "application/octet-stream", [".cer"] = "application/x-x509-ca-cert" } },
    // ملفات assets تحمل بصمة في أسمائها فتُخزن طويلاً؛ والبقية تُراجع دائماً
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = c.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache"
});
app.MapDms();
app.MapHub<DmsHub>("/hub");
app.MapFallback("/api/{**rest}", () => Results.Json(new { code = "not_found", message = "الواجهة المطلوبة غير موجودة" }, statusCode: 404));
app.MapFallbackToFile("index.html");
app.Run();

public partial class Program;
