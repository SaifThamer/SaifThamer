using System.Security.Cryptography;
using System.Text;
using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

public sealed class AuthService(IAppDb db, UnitOfWork uow, SettingsService settings, IPasswordHasher<User> hasher, IActorAccessor actor, IRealtime realtime)
{
    static readonly User Nobody = new();
    static string? _decoyHash;
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    public static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

    public async Task<LoginResponse> LoginAsync(LoginRequest r, string? ip)
    {
        var name = NormalizeName(r.UserName ?? "");
        var machine = Check.Text(r.Machine, "machine", 100, false);
        var max = await settings.IntAsync(SettingsService.MaxFailedLogins);
        var lockMinutes = await settings.IntAsync(SettingsService.LockoutMinutes);
        var hours = await settings.IntAsync(SettingsService.SessionHours);
        var now = uow.Now;
        string? failure = null, token = null;
        User? user = null;

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            // The row lock makes parallel guesses count one by one, so they cannot slip past the lockout.
            user = await db.Users.FromSqlInterpolated($"SELECT *, xmin FROM \"Users\" WHERE \"NormalizedUserName\" = {name} FOR UPDATE").SingleOrDefaultAsync();
            if (user is null)
            {
                // Spend the same time as for a real account, so response times do not reveal which names exist.
                hasher.VerifyHashedPassword(Nobody, _decoyHash ??= hasher.HashPassword(Nobody, "decoy"), r.Password ?? "");
                failure = "invalid_login";
            }
            else if (user.LockedUntil > now) failure = "account_locked";
            else
            {
                var verdict = hasher.VerifyHashedPassword(user, user.PasswordHash, r.Password ?? "");
                if (verdict == PasswordVerificationResult.Failed)
                {
                    failure = "invalid_login";
                    if (++user.FailedLogins >= max) { user.FailedLogins = 0; user.LockedUntil = now.AddMinutes(lockMinutes); failure = "account_locked"; }
                }
                else if (!user.IsActive) failure = "account_disabled";
                else
                {
                    if (verdict == PasswordVerificationResult.SuccessRehashNeeded) user.PasswordHash = hasher.HashPassword(user, r.Password!);
                    user.FailedLogins = 0; user.LockedUntil = null; user.LastLoginAt = now;
                    token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    db.Sessions.Add(new Session
                    {
                        UserId = user.Id, TokenHash = Hash(token), Machine = machine, IpAddress = ip, ClientVersion = Check.Text(r.ClientVersion, "version", 40, false),
                        CreatedAt = now, LastActivityAt = now, ExpiresAt = now.AddHours(hours)
                    });
                }
            }
            db.AuditLogs.Add(new AuditLog
            {
                At = now, UserId = user?.Id, UserName = user?.UserName ?? (name.Length > 100 ? name[..100] : name), DepartmentId = user?.DepartmentId,
                Action = "auth.login", Machine = machine, IpAddress = ip, Success = failure is null, Details = failure
            });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        if (failure is not null) throw new AppException(401, failure, "Sign-in failed.");
        return new LoginResponse(token!, await DescribeAsync(user!.Id));
    }

    /// <summary>Resolves a bearer token. Returns null when the session is unknown, revoked, expired or idle for too long.</summary>
    public async Task<Actor?> ResolveAsync(string token, string? ip, bool countsAsActivity)
    {
        var hash = Hash(token);
        var now = uow.Now;
        var session = await db.Sessions.Include(s => s.User).FirstOrDefaultAsync(s => s.TokenHash == hash);
        if (session is null || session.RevokedAt is not null || !session.User.IsActive || session.ExpiresAt <= now) return null;
        if (session.LastActivityAt.AddMinutes(await settings.IntAsync(SettingsService.IdleMinutes)) <= now) return null;
        if (countsAsActivity && now - session.LastActivityAt > TimeSpan.FromSeconds(20))
            await db.Sessions.Where(s => s.Id == session.Id).ExecuteUpdateAsync(x => x.SetProperty(s => s.LastActivityAt, now));
        var u = session.User;
        return new Actor
        {
            Id = u.Id, UserName = u.UserName, FullName = u.FullName, DepartmentId = u.DepartmentId, SectionId = u.SectionId, SessionId = session.Id,
            Machine = session.Machine, IpAddress = ip, MustChangePassword = u.MustChangePassword, Permissions = await PermissionsOfAsync(u.Id, u.DepartmentId)
        };
    }

    public async Task<HashSet<string>> PermissionsOfAsync(Guid userId, Guid? departmentId)
    {
        var roles = await db.UserRoles.Where(r => r.UserId == userId).Select(r => new { r.Role.IsSystem, Codes = r.Role.Permissions.Select(p => p.PermissionCode).ToList() }).ToListAsync();
        // Overrides never reduce the administrator role; otherwise one mistake could lock everybody out for good.
        if (roles.Any(r => r.IsSystem)) return [.. Permissions.All];
        var set = roles.SelectMany(r => r.Codes).ToHashSet();
        var dept = departmentId ?? Guid.Empty;
        var overrides = await db.PermissionOverrides.Where(o => o.UserId == userId || o.DepartmentId == dept).ToListAsync();
        foreach (var o in overrides.OrderBy(o => o.UserId is null ? 0 : 1))
            if (o.Allowed) set.Add(o.PermissionCode); else set.Remove(o.PermissionCode);
        return set;
    }

    public async Task<CurrentUserDto> DescribeAsync(Guid userId)
    {
        var u = await db.Users.AsNoTracking().Include(x => x.Department).Include(x => x.Section).FirstAsync(x => x.Id == userId);
        return new CurrentUserDto(u.Id, u.UserName, u.FullName, u.JobTitle, u.DepartmentId, u.Department?.Name, u.SectionId, u.Section?.Name,
            u.MustChangePassword, [.. await PermissionsOfAsync(u.Id, u.DepartmentId)], await settings.IntAsync(SettingsService.IdleMinutes));
    }

    public async Task LogoutAsync()
    {
        var id = actor.Current.SessionId;
        await uow.RunAsync(null, async () =>
        {
            await db.Sessions.Where(s => s.Id == id).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, uow.Now));
            // Signing out gives up every edit lock taken in this session's name on this machine.
            await db.FileLocks.Where(l => l.UserId == actor.Current.Id && l.Machine == actor.Current.Machine).ExecuteDeleteAsync();
            uow.Audit("auth.logout");
        });
        await realtime.EndSessionsAsync([id]);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest r)
    {
        var a = actor.Current;
        var user = await db.Users.FirstAsync(u => u.Id == a.Id);
        if (hasher.VerifyHashedPassword(user, user.PasswordHash, r.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
            throw AppException.Invalid("wrong_password", "The current password is not correct.");
        if (r.CurrentPassword == r.NewPassword) throw AppException.Invalid("same_password", "Choose a different password.");
        await ValidatePasswordAsync(r.NewPassword, user.UserName);
        await uow.RunAsync(null, () =>
        {
            user.PasswordHash = hasher.HashPassword(user, r.NewPassword);
            user.MustChangePassword = false;
            uow.Audit("auth.password.change");
            return Task.CompletedTask;
        });
        await RevokeAsync(a.Id, a.SessionId);
    }

    public async Task ValidatePasswordAsync(string? password, string userName)
    {
        var min = await settings.IntAsync(SettingsService.PasswordLength);
        if (password is null || password.Length < min || password.Length > 200 || !password.Any(char.IsLetter) || !password.Any(char.IsDigit)
            || password.Contains(userName, StringComparison.OrdinalIgnoreCase))
            throw AppException.Invalid("weak_password", $"Use at least {min} characters with letters and digits, not containing the user name.");
    }

    /// <summary>Ends every session of a user, optionally keeping the current one.</summary>
    public async Task RevokeAsync(Guid userId, Guid? keep = null)
    {
        var ids = await db.Sessions.Where(s => s.UserId == userId && s.RevokedAt == null && s.Id != keep).Select(s => s.Id).ToListAsync();
        await db.Sessions.Where(s => ids.Contains(s.Id)).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, uow.Now));
        await realtime.EndSessionsAsync(ids);
    }
}
