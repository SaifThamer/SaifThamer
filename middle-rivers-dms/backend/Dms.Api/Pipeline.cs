using System.Net;
using Dms.Core;
using Dms.Services;
using Microsoft.EntityFrameworkCore;

namespace Dms.Api;

/// <summary>خط الحماية الذي يمر به كل طلب قبل الوصول إلى أي وظيفة.</summary>
public static class Pipeline
{
    public const string SessionCookie = "__Host-dms-session", DeviceCookie = "__Host-dms-device";

    public static string ClientIp(this HttpContext c)
    {
        var ip = c.Connection.RemoteIpAddress ?? IPAddress.Loopback;
        // فتح المنظومة على الخادم باسمه يصل من عنوانه في الشبكة لا من 127.0.0.1؛ تطابق الطرفين يعني الجهاز نفسه
        if (ip.Equals(c.Connection.LocalIpAddress)) return IPAddress.Loopback.ToString();
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    public static CookieOptions CookieOptions(TimeSpan? age) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = age, IsEssential = true };

    public static void UseDmsSecurity(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<DmsOptions>();
        var networks = options.AllowedNetworks.Select(IPNetwork.Parse).ToArray();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Dms.Request");

        app.Use(async (c, next) =>
        {
            try { await next(); }
            catch (Exception e) when (!c.Response.HasStarted)
            {
                if (e is OperationCanceledException && c.RequestAborted.IsCancellationRequested) return;
                var (status, code, message) = e switch
                {
                    AppException a => (a.Status, a.Code, a.Message),
                    DbUpdateConcurrencyException => (409, "conflict", "عُدّل السجل من جهاز آخر في اللحظة نفسها. حدّثوا الصفحة وأعيدوا المحاولة."),
                    DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: "23505" } } => (409, "duplicate", "السجل موجود مسبقاً"),
                    BadHttpRequestException b => (b.StatusCode, "bad_request", "الطلب غير صحيح"),
                    _ => (500, "server_error", "حدث خطأ في الخادم. أُبلغ مدير النظام في السجل.")
                };
                if (status == 500) log.LogError(e, "خطأ غير متوقع في {Path}", c.Request.Path);
                c.Response.StatusCode = status;
                await c.Response.WriteAsJsonAsync(new { code, message });
            }
        });

        app.Use(async (c, next) =>
        {
            var ip = IPAddress.Parse(c.ClientIp().Split('%')[0]);
            if (!networks.Any(n => n.Contains(ip))) { c.Response.StatusCode = 403; return; }
            var h = c.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "microphone=(self), camera=(), geolocation=()";
            h["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; img-src 'self' data: blob:; media-src 'self' blob:; style-src 'self' 'unsafe-inline'; worker-src 'self' blob:; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
            if (c.Request.IsHttps) h["Strict-Transport-Security"] = "max-age=31536000";
            await next();
        });

        app.Use(async (c, next) =>
        {
            var api = c.Request.Path.StartsWithSegments("/api");
            if (!api && !c.Request.Path.StartsWithSegments("/hub")) { await next(); return; }
            c.Response.Headers.CacheControl = "no-store";
            var m = app.Services.GetRequiredService<Maintenance>();
            if (m.Active) throw new AppException(503, "maintenance", (m.Reason ?? "النظام في وضع الصيانة") + ". أعيدوا المحاولة بعد قليل.");

            // رفض أي طلب مصدره موقع آخر (CSRF واختطاف WebSocket)
            var origin = c.Request.Headers.Origin.ToString();
            if (origin != "" && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Authority == c.Request.Host.Value)) throw new AppException(403, "bad_origin", "مصدر الطلب غير مسموح");

            var ctx = c.RequestServices.GetRequiredService<RequestContext>();
            ctx.Ip = c.ClientIp();
            if (c.Request.Cookies[SessionCookie] is { Length: 64 } token && await c.RequestServices.GetRequiredService<AuthService>().Authenticate(token, ctx.Ip) is { } found)
            {
                ctx.CopyFrom(found);
                c.Items["ctx"] = found;
            }
            var path = c.Request.Path.Value!;
            var open = path is "/api/auth/login" or "/api/public" or "/api/health/live";
            if (!open && !ctx.IsAuthenticated) throw new AppException(401, "unauthenticated", "انتهت الجلسة. سجلوا الدخول من جديد.");
            if (api && !open && !HttpMethods.IsGet(c.Request.Method) && !HttpMethods.IsHead(c.Request.Method) && c.Request.Headers["X-CSRF"] != ctx.CsrfToken)
                throw new AppException(403, "csrf", "رمز الحماية غير صالح. حدّثوا الصفحة.");
            if (ctx.MustChangePassword && !open && !path.StartsWith("/api/auth/") && !path.StartsWith("/hub")) throw new AppException(403, "must_change_password", "يجب تغيير كلمة المرور أولاً");
            await next();
        });
    }
}
