using System.Collections.Concurrent;
using System.Net;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public record LoginResult(string SessionToken, string? NewDeviceToken);

/// <summary>ذاكرة مؤقتة قصيرة للجلسات المتحقق منها. أي تغيير في الصلاحيات أو الحظر يفرغها فوراً.</summary>
public class SessionCache
{
    readonly ConcurrentDictionary<string, (RequestContext Ctx, DateTime Until)> _map = new();
    public RequestContext? Get(string hash) => _map.TryGetValue(hash, out var e) && e.Until > DateTime.UtcNow ? e.Ctx : null;
    public void Set(string hash, RequestContext c)
    {
        if (_map.Count > 5000) _map.Clear();
        _map[hash] = (c, DateTime.UtcNow.AddSeconds(20));
    }
    public void Clear() => _map.Clear();
}

public class AuthService(DmsDb db, SettingsStore settings, SessionCache cache, IRealtime realtime, Notifier notifier, Work work, DmsOptions options)
{
    static readonly string DummyHash = Passwords.Hash("dummy-password-for-timing");
    static readonly SemaphoreSlim HashGate = new(Math.Max(2, Environment.ProcessorCount));

    public async Task<LoginResult> Login(string? username, string? password, string? deviceName, string? deviceToken, string ip, string? userAgent, string? appVersion)
    {
        username = Text.Required(username, "اسم القسم أو الشعبة", 120);
        if (string.IsNullOrEmpty(password) || password.Length > 256) throw AppException.Invalid("أدخلوا كلمة المرور");
        var now = DateTime.UtcNow;
        var key = ArabicText.Normalize(username);
        var device = deviceToken == null ? null : await db.Devices.Include(d => d.Unit).FirstOrDefaultAsync(d => d.TokenHash == Tokens.Hash(deviceToken));

        async Task<AppException> Fail(string reason, int status, string code, string message)
        {
            db.LoginAttempts.Add(new LoginAttempt { Username = username, Ip = ip, DeviceId = device?.Id, Success = false, Reason = reason, At = DateTime.UtcNow });
            await db.SaveChangesAsync();
            return new AppException(status, code, message);
        }

        if (device?.Status == DeviceStatus.Blocked) throw await Fail("جهاز محظور", 403, "device_blocked", "هذا الجهاز محظور من الاتصال بالنظام. راجعوا مدير النظام.");

        var since = now.AddMinutes(-settings.Int("security.lock_minutes"));
        var maxFailed = settings.Int("security.max_failed");
        // آخر دخول ناجح يصفّر العداد
        var recent = await db.LoginAttempts.Where(a => a.At > since && a.Ip == ip && a.Username == username).OrderByDescending(a => a.Id).Take(maxFailed).Select(a => new { a.Success, a.Reason }).ToListAsync();
        if (recent.TakeWhile(a => !a.Success).Count(a => a.Reason == "كلمة مرور خاطئة") >= maxFailed)
            throw new AppException(429, "locked", $"تجاوزتم عدد المحاولات المسموح. أعيدوا المحاولة بعد {settings.Int("security.lock_minutes")} دقيقة.");

        var account = await db.Accounts.Include(a => a.Unit).FirstOrDefaultAsync(a => a.UsernameKey == key);
        if (account?.LockedUntil > now) throw await Fail("حساب مقفل", 429, "locked", "الحساب مقفل مؤقتاً بسبب محاولات دخول فاشلة متكررة.");

        bool ok;
        await HashGate.WaitAsync();
        try { ok = await Task.Run(() => Passwords.Verify(password, account?.PasswordHash ?? DummyHash)); }
        finally { HashGate.Release(); }
        if (account == null || !ok)
        {
            if (account != null)
            {
                // قفل الحساب كاملاً عند هجوم موزع من عدة عناوين
                var total = await db.LoginAttempts.CountAsync(a => a.At > since && a.Username == username && !a.Success);
                if (total + 1 >= maxFailed * 4) account.LockedUntil = now.AddMinutes(settings.Int("security.lock_minutes"));
            }
            throw await Fail("كلمة مرور خاطئة", 401, "bad_credentials", "اسم القسم أو كلمة المرور غير صحيحة");
        }
        if (!account.IsActive || !account.Unit.IsActive) throw await Fail("حساب معطل", 403, "inactive", "هذا الحساب معطل. راجعوا مدير النظام.");

        string? newToken = null;
        // من شاشة الخادم نفسه: يُعتمد أول جهاز تلقائياً ليبدأ المدير، وكذلك جهازه بعد الأمر reset-admin
        var bootstrap = (device == null || device.Status == DeviceStatus.Pending) && IPAddress.TryParse(ip, out var addr) && IPAddress.IsLoopback(addr)
            && (!await db.Devices.AnyAsync(d => d.Status == DeviceStatus.Allowed) || File.Exists(options.InitialAdminFile) && await db.Accounts.AnyAsync(a => a.Id == account.Id && a.Roles.Any(r => r.Code == "super_admin")));
        if (bootstrap && device != null) (device.Status, device.UnitId, device.StatusChangedAt) = (DeviceStatus.Allowed, null, now);
        if (device == null)
        {
            var approve = !settings.Bool("security.device_approval") || bootstrap;
            newToken = Tokens.New();
            var name = deviceName?.Trim();
            var host = await ReverseName(ip);
            device = new Device
            {
                TokenHash = Tokens.Hash(newToken), Name = string.IsNullOrEmpty(name) ? host ?? "جهاز " + ip : name[..Math.Min(name.Length, 80)], HostName = host,
                LastIp = ip, UserAgent = userAgent, AppVersion = appVersion, Status = approve ? DeviceStatus.Allowed : DeviceStatus.Pending,
                UnitId = bootstrap ? null : account.UnitId, FirstSeenAt = now, LastSeenAt = now
            };
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            if (!approve)
                await work.Run(() => notifier.ToAdmins("DevicePending", "جهاز جديد بانتظار الموافقة", $"{device.Name} ({ip}) — {account.Unit.Name}"));
        }
        if (device.Status == DeviceStatus.Pending)
        {
            var e = await Fail("جهاز بانتظار الموافقة", 403, "device_pending", "سُجّل هذا الجهاز وهو بانتظار موافقة مدير النظام.");
            throw new DevicePendingException(e.Message, newToken);
        }
        if (device.UnitId != null && device.UnitId != account.UnitId)
            throw await Fail("جهاز مخصص لجهة أخرى", 403, "device_unit", $"هذا الجهاز مخصص لـ «{device.Unit?.Name}» ولا يقبل حساب جهة أخرى.");

        // دخول جديد من الجهاز نفسه يحل محل جلسته السابقة
        var active = await db.Sessions.Where(s => s.AccountId == account.Id && s.EndedAt == null && s.ExpiresAt > now).ToListAsync();
        var replaced = active.Where(s => s.DeviceId == device.Id).ToList();
        if (active.Count - replaced.Count >= account.MaxSessions)
            throw await Fail("تجاوز عدد الجلسات", 403, "too_many_sessions", $"بلغ الحساب الحد الأقصى للجلسات المتزامنة ({account.MaxSessions}).");
        foreach (var s in replaced) (s.EndedAt, s.EndReason) = (now, "دخول جديد من الجهاز نفسه");

        var token = Tokens.New();
        var session = new Session
        {
            Id = Guid.NewGuid(), TokenHash = Tokens.Hash(token), CsrfToken = Tokens.New()[..32], AccountId = account.Id, DeviceId = device.Id, Ip = ip,
            CreatedAt = now, LastSeenAt = now, ExpiresAt = now.AddHours(settings.Int("security.idle_hours"))
        };
        db.Sessions.Add(session);
        account.LastLoginAt = now;
        account.LockedUntil = null;
        (device.LastSeenAt, device.LastIp, device.UserAgent, device.AppVersion) = (now, ip, userAgent, appVersion);
        var days = settings.Int("security.password_days");
        if (days > 0 && account.PasswordChangedAt < now.AddDays(-days)) account.MustChangePassword = true;
        db.LoginAttempts.Add(new LoginAttempt { Username = username, Ip = ip, DeviceId = device.Id, Success = true, Reason = "دخول ناجح", At = now });
        db.AuditLogs.Add(new AuditLog { At = now, AccountId = account.Id, UnitId = account.UnitId, DeviceId = device.Id, Ip = ip, Action = "auth.login" });
        await db.SaveChangesAsync();
        cache.Clear();
        if (replaced.Count > 0) await realtime.RevokeSessions(replaced.Select(s => s.Id), "فُتحت جلسة جديدة من هذا الجهاز");
        await realtime.ToAdmins("devices", new { });
        return new(token, newToken);
    }

    static async Task<string?> ReverseName(string ip)
    {
        try
        {
            var t = Dns.GetHostEntryAsync(ip);
            return await Task.WhenAny(t, Task.Delay(1500)) == t ? (await t).HostName.Split('.')[0] : null;
        }
        catch { return null; }
    }

    public async Task<RequestContext?> Authenticate(string token, string ip)
    {
        var hash = Tokens.Hash(token);
        if (cache.Get(hash) is { } hit && hit.Ip == ip) return hit;
        var now = DateTime.UtcNow;
        var s = await db.Sessions.Include(x => x.Account).ThenInclude(a => a.Unit).Include(x => x.Device).Include(x => x.Account.Roles).ThenInclude(r => r.Permissions)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.TokenHash == hash);
        if (s == null || s.EndedAt != null || s.ExpiresAt <= now || !s.Account.IsActive || !s.Account.Unit.IsActive || s.Device.Status != DeviceStatus.Allowed) return null;
        if (s.LastSeenAt < now.AddSeconds(-60) || s.Ip != ip)
        {
            var expires = now.AddHours(settings.Int("security.idle_hours"));
            await db.Sessions.Where(x => x.Id == s.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastSeenAt, now).SetProperty(x => x.ExpiresAt, expires).SetProperty(x => x.Ip, ip));
            await db.Devices.Where(x => x.Id == s.DeviceId).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastSeenAt, now).SetProperty(x => x.LastIp, ip));
        }
        var c = new RequestContext
        {
            AccountId = s.AccountId, UnitId = s.Account.UnitId, UnitName = s.Account.Unit.Name, Clearance = s.Account.Unit.Clearance, SessionId = s.Id, DeviceId = s.DeviceId, Ip = ip,
            CsrfToken = s.CsrfToken, MustChangePassword = s.Account.MustChangePassword, Permissions = s.Account.Roles.SelectMany(r => r.Permissions).Select(p => p.Code).ToHashSet()
        };
        db.ChangeTracker.Clear();
        cache.Set(hash, c);
        return c;
    }

    public async Task Logout(RequestContext ctx) => await EndSessions(db.Sessions.Where(s => s.Id == ctx.SessionId), "تسجيل خروج");

    public async Task<int> EndSessions(IQueryable<Session> query, string reason)
    {
        var ids = await query.Where(s => s.EndedAt == null).Select(s => s.Id).ToListAsync();
        var now = DateTime.UtcNow;
        await db.Sessions.Where(s => ids.Contains(s.Id)).ExecuteUpdateAsync(u => u.SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndReason, reason));
        cache.Clear();
        await realtime.RevokeSessions(ids, reason);
        return ids.Count;
    }

    public async Task ChangePassword(RequestContext ctx, string? current, string? next, string? initialAdminFile)
    {
        var a = await db.Accounts.FirstAsync(x => x.Id == ctx.AccountId);
        if (string.IsNullOrEmpty(current) || current.Length > 256 || !Passwords.Verify(current, a.PasswordHash))
            throw AppException.Invalid("كلمة المرور الحالية غير صحيحة");
        Passwords.CheckPolicy(next, a.Username);
        if (Passwords.Verify(next!, a.PasswordHash)) throw AppException.Invalid("اختاروا كلمة مرور مختلفة عن الحالية");
        (a.PasswordHash, a.PasswordChangedAt, a.MustChangePassword) = (Passwords.Hash(next!), DateTime.UtcNow, false);
        db.AuditLogs.Add(new AuditLog { At = DateTime.UtcNow, AccountId = a.Id, UnitId = a.UnitId, DeviceId = ctx.DeviceId, Ip = ctx.Ip, Action = "auth.password_changed" });
        await db.SaveChangesAsync();
        await EndSessions(db.Sessions.Where(s => s.AccountId == a.Id && s.Id != ctx.SessionId), "تغيير كلمة المرور");
        if (initialAdminFile != null && ctx.Has(Perm.Accounts) && File.Exists(initialAdminFile)) File.Delete(initialAdminFile);
    }
}

public class DevicePendingException(string message, string? deviceToken) : AppException(403, "device_pending", message)
{
    public string? DeviceToken { get; } = deviceToken;
}
