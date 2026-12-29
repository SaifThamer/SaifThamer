using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dms.Services;

public record UnitInput(UnitKind Kind, int? ParentId, string? Name, string? Code, string? Description, string? Manager, Confidentiality Clearance, bool IsActive);
public record AccountInput(int UnitId, string? Username, string? Password, int[]? RoleIds, int MaxSessions, bool IsActive);
public record RoleInput(string? Name, string[]? Permissions);
public record DeviceInput(string? Name, DeviceStatus Status, int? UnitId);

public class AdminService(DmsDb db, RequestContext ctx, Audit audit, Work work, AuthService auth, SessionCache cache, SettingsStore settings, IRealtime realtime)
{
    // كلمات لا أسهم: السهم ينقلب معناه حين تختلط العربية بالإنجليزية في سطر واحد
    static string Change(string? from, string? to) => $"من «{from}» إلى «{to}»";
    static string Name(DeviceStatus s) => s switch { DeviceStatus.Allowed => "مسموح", DeviceStatus.Blocked => "محظور", _ => "بانتظار الموافقة" };
    static string Name(Confidentiality c) => c switch { Confidentiality.Normal => "عادي", Confidentiality.Internal => "داخلي", Confidentiality.Secret => "سري", _ => "سري للغاية" };
    static string Describe(Unit u) => $"{u.Name}، الرمز {u.Code}، التخويل {Name(u.Clearance)}، {(u.IsActive ? "فعال" : "معطل")}{(u.ParentId == null ? "" : $"، تابع للقسم {u.ParentId}")}";

    // ───── الأقسام والشعب ─────

    /// <summary>دليل الجهات الفعالة لكل المستخدمين (للإحالة والمحادثة والاتصال).</summary>
    public async Task<object> Directory() => await db.Units.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.Kind).ThenBy(u => u.Name)
        .Select(u => new { u.Id, u.Name, u.Code, u.Kind, u.ParentId, Parent = u.Parent!.Name, u.Clearance }).ToListAsync();

    public async Task<object> Units()
    {
        ctx.Require(Perm.Units);
        return await db.Units.AsNoTracking().OrderBy(u => u.Kind).ThenBy(u => u.Name).Select(u => new
        {
            u.Id, u.Kind, u.ParentId, Parent = u.Parent!.Name, u.Name, u.Code, u.Description, u.Manager, u.Clearance, u.IsHost, u.IsActive, u.CreatedAt,
            Accounts = db.Accounts.Count(a => a.UnitId == u.Id), Transactions = db.Transactions.Count(t => t.OwnerUnitId == u.Id), OpenTasks = db.Recipients.Count(r => r.UnitId == u.Id && r.FinishedAt == null && r.SentAt != null)
        }).ToListAsync();
    }

    public Task<object> SaveUnit(int? id, UnitInput i) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Units);
        if (!Enum.IsDefined(i.Kind) || !Enum.IsDefined(i.Clearance)) throw AppException.Invalid("بيانات الجهة غير صحيحة");
        var u = id == null ? new Unit { CreatedAt = DateTime.UtcNow } : await db.Units.FindAsync(id) ?? throw AppException.NotFound("الجهة");
        var name = Text.Required(i.Name, "الاسم", 120);
        var code = Text.Required(i.Code, "الرمز", 20).ToUpperInvariant();
        if (await db.Units.AnyAsync(x => x.Id != u.Id && x.Name == name)) throw AppException.Conflict("يوجد قسم أو شعبة بالاسم نفسه");
        if (await db.Units.AnyAsync(x => x.Id != u.Id && x.Code == code)) throw AppException.Conflict("الرمز مستخدم لجهة أخرى");
        if (i.Kind == UnitKind.Section)
        {
            if (i.ParentId is { } p && !await db.Units.AnyAsync(x => x.Id == p && x.Kind == UnitKind.Department && x.Id != u.Id)) throw AppException.Invalid("ترتبط الشعبة بقسم فقط");
            if (id != null && await db.Units.AnyAsync(x => x.ParentId == id)) throw AppException.Conflict("لا يمكن تحويل قسم يضم شعباً إلى شعبة");
        }
        var disabling = id != null && u.IsActive && !i.IsActive;
        if (disabling)
        {
            if (u.IsHost) throw AppException.Conflict("لا يمكن تعطيل الجهة المستضيفة للخادم");
            var open = await db.Recipients.CountAsync(r => r.UnitId == id && r.SentAt != null && r.FinishedAt == null);
            if (open > 0) throw AppException.Conflict($"لدى الجهة {open} إحالة مفتوحة. تُنجز أو تُلغى قبل التعطيل.");
            if (await db.Units.AnyAsync(x => x.ParentId == id && x.IsActive)) throw AppException.Conflict("انقلوا الشعب التابعة أو عطلوها أولاً");
        }
        var before = id == null ? null : Describe(u);
        (u.Kind, u.ParentId, u.Name, u.Code, u.Description, u.Manager, u.Clearance, u.IsActive, u.UpdatedAt) =
            (i.Kind, i.Kind == UnitKind.Section ? i.ParentId : null, name, code, Text.Optional(i.Description, "الوصف", 1000), Text.Optional(i.Manager, "المسؤول", 200), i.Clearance, i.IsActive, DateTime.UtcNow);
        if (id == null) db.Units.Add(u);
        await db.SaveChangesAsync();
        audit.Add(id == null ? "unit.create" : disabling ? "unit.disable" : "unit.update", "Unit", u.Id, before == null ? Describe(u) : Change(before, Describe(u)));
        work.After(async () =>
        {
            cache.Clear();
            if (disabling) await auth.EndSessions(db.Sessions.Where(s => s.Account.UnitId == u.Id), "تعطيل الجهة");
            await realtime.ToAll("directory", new { });
        });
        return new { u.Id };
    });

    public async Task DeleteUnit(int id)
    {
        ctx.Require(Perm.Units);
        var u = await db.Units.FindAsync(id) ?? throw AppException.NotFound("الجهة");
        if (u.IsHost) throw AppException.Conflict("لا يمكن حذف الجهة المستضيفة للخادم");
        try
        {
            await work.Run(() => { db.Units.Remove(u); audit.Add("unit.delete", "Unit", id, u.Name); return Task.CompletedTask; });
        }
        // قيود المفاتيح الأجنبية هي الضامن: أي سجل تاريخي مرتبط يمنع الحذف
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation })
        {
            throw AppException.Conflict("توجد سجلات مرتبطة بهذه الجهة فلا يمكن حذفها. عطلوها بدلاً من ذلك.");
        }
        await realtime.ToAll("directory", new { });
    }

    // ───── الحسابات والأدوار ─────

    public async Task<object> Accounts()
    {
        ctx.Require(Perm.Accounts);
        var now = DateTime.UtcNow;
        return await db.Accounts.AsNoTracking().OrderBy(a => a.Username).Select(a => new
        {
            a.Id, a.UnitId, Unit = a.Unit.Name, a.Username, a.IsActive, a.MustChangePassword, a.PasswordChangedAt, a.MaxSessions, a.LastLoginAt, Locked = a.LockedUntil > now,
            Roles = a.Roles.Select(r => new { r.Id, r.Name }), Sessions = db.Sessions.Count(s => s.AccountId == a.Id && s.EndedAt == null && s.ExpiresAt > now)
        }).ToListAsync();
    }

    public Task<object> SaveAccount(int? id, AccountInput i) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Accounts);
        var a = id == null ? new Account { CreatedAt = DateTime.UtcNow } : await db.Accounts.Include(x => x.Roles).FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("الحساب");
        if (!await db.Units.AnyAsync(u => u.Id == i.UnitId)) throw AppException.Invalid("اختاروا القسم أو الشعبة");
        var username = Text.Required(i.Username, "اسم المستخدم", 120);
        var key = ArabicText.Normalize(username);
        if (await db.Accounts.AnyAsync(x => x.Id != a.Id && x.UsernameKey == key)) throw AppException.Conflict("اسم المستخدم موجود مسبقاً");
        if (i.MaxSessions is < 1 or > 200) throw AppException.Invalid("عدد الجلسات بين 1 و200");
        var roles = await db.Roles.Where(r => (i.RoleIds ?? Array.Empty<int>()).Contains(r.Id)).ToListAsync();
        if (roles.Count == 0) throw AppException.Invalid("حددوا دوراً واحداً على الأقل");
        string? generated = null;
        if (id == null)
        {
            var pw = string.IsNullOrEmpty(i.Password) ? generated = Passwords.Generate() : i.Password;
            Passwords.CheckPolicy(pw, username);
            (a.PasswordHash, a.PasswordChangedAt, a.MustChangePassword) = (Passwords.Hash(pw), DateTime.UtcNow, true);
            db.Accounts.Add(a);
        }
        var disabled = a.IsActive && !i.IsActive;
        (a.UnitId, a.Username, a.UsernameKey, a.MaxSessions, a.IsActive) = (i.UnitId, username, key, i.MaxSessions, i.IsActive);
        a.Roles.Clear();
        a.Roles.AddRange(roles);
        await db.SaveChangesAsync();
        await EnsureAdminRemains();
        audit.Add(id == null ? "account.create" : "account.update", "Account", a.Id, $"{username} — {string.Join("، ", roles.Select(r => r.Name))} — {(i.IsActive ? "فعال" : "معطل")}");
        work.After(async () => { cache.Clear(); if (disabled) await auth.EndSessions(db.Sessions.Where(s => s.AccountId == a.Id), "تعطيل الحساب"); });
        return new { a.Id, password = generated };
    });

    async Task EnsureAdminRemains()
    {
        if (!await db.Accounts.AnyAsync(a => a.IsActive && a.Unit.IsActive && a.Roles.Any(r => r.Permissions.Any(p => p.Code == Perm.Accounts))))
            throw AppException.Conflict("يجب أن يبقى حساب فعال واحد على الأقل بصلاحية إدارة الحسابات");
    }

    public Task<object> ResetPassword(int id, string? password) => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Accounts);
        var a = await db.Accounts.FindAsync(id) ?? throw AppException.NotFound("الحساب");
        var generated = string.IsNullOrEmpty(password) ? Passwords.Generate() : null;
        Passwords.CheckPolicy(password = generated ?? password, a.Username);
        (a.PasswordHash, a.PasswordChangedAt, a.MustChangePassword, a.LockedUntil) = (Passwords.Hash(password!), DateTime.UtcNow, true, null);
        audit.Add("account.password_reset", "Account", id, a.Username);
        work.After(() => auth.EndSessions(db.Sessions.Where(s => s.AccountId == id), "إعادة تعيين كلمة المرور"));
        return new { password = generated };
    });

    /// <summary>ينشئ حساباً لكل جهة فعالة بلا حساب، بكلمات مرور عشوائية تُعرض مرة واحدة.</summary>
    public Task<object> CreateMissingAccounts() => work.Run<object>(async () =>
    {
        ctx.Require(Perm.Accounts);
        var role = await db.Roles.FirstAsync(r => r.Code == "unit");
        var units = await db.Units.Where(u => u.IsActive && !db.Accounts.Any(a => a.UnitId == u.Id)).OrderBy(u => u.Name).ToListAsync();
        var result = new List<object>();
        foreach (var u in units)
        {
            var pw = Passwords.Generate();
            db.Accounts.Add(new Account { UnitId = u.Id, Username = u.Name, UsernameKey = ArabicText.Normalize(u.Name), PasswordHash = Passwords.Hash(pw), PasswordChangedAt = DateTime.UtcNow, MustChangePassword = true, CreatedAt = DateTime.UtcNow, Roles = [role] });
            result.Add(new { username = u.Name, password = pw });
        }
        if (units.Count > 0) audit.Add("account.bulk_create", "Account", null, string.Join("، ", units.Select(u => u.Name)));
        return result;
    });

    public async Task<object> Roles()
    {
        ctx.Require(Perm.Accounts);
        return new
        {
            roles = await db.Roles.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.Code, r.Name, r.IsSystem, Permissions = r.Permissions.Select(p => p.Code) }).ToListAsync(),
            permissions = Perm.All.Select(p => new { p.Code, p.Name, p.Category })
        };
    }

    public Task SaveRole(int? id, RoleInput i) => work.Run(async () =>
    {
        ctx.Require(Perm.Accounts);
        var r = id == null ? new Role { Code = "r" + Guid.NewGuid().ToString("N")[..10] } : await db.Roles.Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("الدور");
        r.Name = Text.Required(i.Name, "اسم الدور", 100);
        r.Permissions.Clear();
        r.Permissions.AddRange(await db.Permissions.Where(p => (i.Permissions ?? Array.Empty<string>()).Contains(p.Code)).ToListAsync());
        if (id == null) db.Roles.Add(r);
        await db.SaveChangesAsync();
        await EnsureAdminRemains();
        audit.Add(id == null ? "role.create" : "role.update", "Role", r.Id, $"{r.Name}: {string.Join(", ", r.Permissions.Select(p => p.Code))}");
        work.After(() => { cache.Clear(); return Task.CompletedTask; });
    });

    public Task DeleteRole(int id) => work.Run(async () =>
    {
        ctx.Require(Perm.Accounts);
        var r = await db.Roles.Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("الدور");
        if (r.IsSystem) throw AppException.Conflict("لا يمكن حذف أدوار النظام الأساسية");
        if (await db.Accounts.AnyAsync(a => a.Roles.Any(x => x.Id == id))) throw AppException.Conflict("الدور مستخدم في حسابات قائمة");
        r.Permissions.Clear();
        await db.SaveChangesAsync();
        db.Roles.Remove(r);
        audit.Add("role.delete", "Role", id, r.Name);
    });

    // ───── الأجهزة والجلسات ─────

    public async Task<object> Devices()
    {
        ctx.Require(Perm.Devices);
        var now = DateTime.UtcNow;
        var list = await db.Devices.AsNoTracking().OrderBy(d => d.Status == DeviceStatus.Pending ? 0 : 1).ThenByDescending(d => d.LastSeenAt).Take(1000).Select(d => new
        {
            d.Id, d.Name, d.HostName, Ip = d.LastIp, d.UserAgent, d.AppVersion, d.Status, d.UnitId, Unit = d.Unit!.Name, d.FirstSeenAt, d.LastSeenAt,
            Sessions = db.Sessions.Where(s => s.DeviceId == d.Id && s.EndedAt == null && s.ExpiresAt > now).Select(s => new { s.Id, Account = s.Account.Username, Unit = s.Account.Unit.Name, s.CreatedAt, s.LastSeenAt, s.Ip }).ToList()
        }).ToListAsync();
        return list.Select(d => new { d.Id, d.Name, d.HostName, d.Ip, d.UserAgent, d.AppVersion, d.Status, d.UnitId, d.Unit, d.FirstSeenAt, d.LastSeenAt, d.Sessions, Online = d.Sessions.Any(s => realtime.IsSessionOnline(s.Id)), Current = d.Id == ctx.DeviceId });
    }

    public Task SaveDevice(int id, DeviceInput i) => work.Run(async () =>
    {
        ctx.Require(Perm.Devices);
        var d = await db.Devices.FindAsync(id) ?? throw AppException.NotFound("الجهاز");
        if (!Enum.IsDefined(i.Status)) throw AppException.Invalid("حالة غير صحيحة");
        if (id == ctx.DeviceId && i.Status != DeviceStatus.Allowed) throw AppException.Conflict("لا يمكن حظر الجهاز الذي تستخدمونه الآن");
        if (i.UnitId != null && !await db.Units.AnyAsync(u => u.Id == i.UnitId)) throw AppException.Invalid("الجهة غير موجودة");
        var changed = d.Status != i.Status;
        var old = d.Status;
        (d.Name, d.Status, d.UnitId) = (Text.Required(i.Name, "اسم الجهاز", 80), i.Status, i.UnitId);
        if (changed) d.StatusChangedAt = DateTime.UtcNow;
        audit.Add(changed ? $"device.{i.Status.ToString().ToLowerInvariant()}" : "device.update", "Device", id, $"{d.Name} ({d.LastIp})" + (changed ? $": {Change(Name(old), Name(d.Status))}" : ""));
        work.After(async () =>
        {
            if (i.Status != DeviceStatus.Allowed) await auth.EndSessions(db.Sessions.Where(s => s.DeviceId == id), "حظر الجهاز من مدير النظام");
            else if (i.UnitId != null) await auth.EndSessions(db.Sessions.Where(s => s.DeviceId == id && s.Account.UnitId != i.UnitId), "تخصيص الجهاز لجهة أخرى");
        });
        work.PushAdmins("devices", new { });
    });

    public async Task<int> EndSessions(Guid? sessionId, int? deviceId, int? unitId)
    {
        ctx.Require(Perm.Devices);
        var q = db.Sessions.Where(s => s.Id != ctx.SessionId);
        q = sessionId != null ? q.Where(s => s.Id == sessionId) : deviceId != null ? q.Where(s => s.DeviceId == deviceId) : unitId != null ? q.Where(s => s.Account.UnitId == unitId) : throw AppException.Invalid("حددوا الجلسة");
        var n = await auth.EndSessions(q, "إنهاء من مدير النظام");
        await audit.Write("session.terminate", "Session", sessionId?.ToString() ?? deviceId?.ToString() ?? unitId?.ToString(), $"عدد الجلسات: {n}");
        await realtime.ToAdmins("devices", new { });
        return n;
    }

    public async Task<object> Attempts(int page, bool failedOnly)
    {
        ctx.Require(Perm.Devices);
        return await db.LoginAttempts.AsNoTracking().Where(a => !failedOnly || !a.Success).OrderByDescending(a => a.Id)
            .Select(a => new { a.Id, a.Username, a.Ip, Device = a.Device!.Name, a.Success, a.Reason, a.At }).ToPage(page, 50);
    }

    // ───── التدقيق والإعدادات ─────

    public async Task<object> AuditLog(int page, string? action, int? unitId, bool failedOnly, DateOnly? from, DateOnly? to, DmsOptions options)
    {
        ctx.Require(Perm.Audit);
        var q = db.AuditLogs.AsNoTracking();
        if (!string.IsNullOrEmpty(action)) q = q.Where(a => a.Action.StartsWith(action));
        if (unitId != null) q = q.Where(a => a.UnitId == unitId);
        if (failedOnly) q = q.Where(a => !a.Success);
        if (from != null) { var f = options.ToUtc(from.Value); q = q.Where(a => a.At >= f); }
        if (to != null) { var t = options.ToUtc(to.Value.AddDays(1)); q = q.Where(a => a.At < t); }
        return await q.OrderByDescending(a => a.Id).Select(a => new { a.Id, a.At, a.Action, a.Entity, a.EntityId, a.Details, a.Success, a.Ip, Unit = a.Unit!.Name, Device = a.Device!.Name }).ToPage(page, 50);
    }

    public object Settings()
    {
        ctx.Require(Perm.Settings);
        return SettingsStore.Defs.Select(d => new { d.Key, d.Group, d.Label, d.Type, d.Hint, Value = settings.Get(d.Key) });
    }

    public Task SaveSettings(Dictionary<string, string?> values) => work.Run(async () =>
    {
        ctx.Require(Perm.Settings);
        foreach (var (key, raw) in values)
        {
            var v = SettingsStore.Validate(key, raw);
            var old = settings.Get(key);
            if (old == v) continue;
            var s = await db.Settings.FindAsync(key);
            if (s == null) db.Settings.Add(s = new SystemSetting { Key = key });
            (s.Value, s.UpdatedAt) = (v, DateTime.UtcNow);
            audit.Add("settings.update", "Setting", key, key == "org.logo" ? "تغيير الشعار" : Change(old, v));
        }
        work.After(async () => { settings.Invalidate(); await realtime.ToAll("settings", new { }); });
    });
}
