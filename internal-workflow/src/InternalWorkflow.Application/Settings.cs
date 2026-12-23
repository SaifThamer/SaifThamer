using InternalWorkflow.Contracts;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;

namespace InternalWorkflow.Application;

/// <summary>Settings an administrator can change while the system runs. Defaults and validation live here.</summary>
public sealed class SettingsService(IAppDb db, UnitOfWork uow, IActorAccessor actor)
{
    public const string IdleMinutes = "session.idleMinutes", SessionHours = "session.maxHours", MaxFailedLogins = "security.maxFailedLogins",
        LockoutMinutes = "security.lockoutMinutes", PasswordLength = "security.passwordMinLength", MaxFileMb = "files.maxSizeMb",
        Extensions = "files.allowedExtensions", LockMinutes = "files.lockMinutes", ScanMode = "files.scanMode", DueSoonHours = "tasks.dueSoonHours",
        BackupEnabled = "backup.enabled", BackupTime = "backup.time", BackupKeep = "backup.keep", BackupPath = "backup.path",
        BackupSecondPath = "backup.secondPath", ServerName = "server.name", Organization = "organization.name";

    static string? Range(string v, int min, int max) => int.TryParse(v, out var n) && n >= min && n <= max ? null : $"must be a number from {min} to {max}";
    static string? AbsolutePath(string v) => v == "" || Path.IsPathFullyQualified(v) ? null : "must be a full path";

    static readonly Dictionary<string, (string Default, Func<string, string?> Validate)> Catalogue = new()
    {
        [Organization] = ("", _ => null),
        [ServerName] = ("Internal Workflow Server", v => v.Trim() == "" ? "is required" : null),
        [IdleMinutes] = ("30", v => Range(v, 2, 1440)),
        [SessionHours] = ("12", v => Range(v, 1, 168)),
        [MaxFailedLogins] = ("5", v => Range(v, 3, 50)),
        [LockoutMinutes] = ("15", v => Range(v, 1, 1440)),
        [PasswordLength] = ("10", v => Range(v, 8, 64)),
        [MaxFileMb] = ("500", v => Range(v, 1, 4096)),
        [Extensions] = ("pdf,docx,doc,xlsx,xls,pptx,ppt,jpg,jpeg,png,tif,tiff,dwg,dxf,shp.zip,geojson,json,kml,kmz,zip,txt,csv,gpkg,tfw",
            v => v.Split(',').All(e => System.Text.RegularExpressions.Regex.IsMatch(e.Trim(), "^[a-z0-9]+(\\.[a-z0-9]+)?$")) ? null : "must be a comma-separated list of extensions"),
        [LockMinutes] = ("10", v => Range(v, 2, 240)),
        // auto: scan when a scanner exists; required: refuse uploads when it does not; off: never scan
        [ScanMode] = ("auto", v => v is "auto" or "required" or "off" ? null : "must be auto, required or off"),
        [DueSoonHours] = ("24", v => Range(v, 1, 240)),
        [BackupEnabled] = ("true", v => v is "true" or "false" ? null : "must be true or false"),
        [BackupTime] = ("22:00", v => TimeOnly.TryParseExact(v, "HH:mm", out _) ? null : "must be a time such as 22:00"),
        [BackupKeep] = ("14", v => Range(v, 2, 365)),
        [BackupPath] = ("", AbsolutePath),
        [BackupSecondPath] = ("", AbsolutePath)
    };

    Dictionary<string, string>? _cache;
    public async Task<string> GetAsync(string key)
    {
        _cache ??= await db.SystemSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value);
        return _cache.TryGetValue(key, out var v) ? v : Catalogue[key].Default;
    }
    public async Task<int> IntAsync(string key) => int.Parse(await GetAsync(key));

    public async Task<IReadOnlyList<SettingDto>> ListAsync()
    {
        actor.Current.Demand(Permissions.AdminServer);
        var list = new List<SettingDto>();
        foreach (var (key, (def, _)) in Catalogue) list.Add(new(key, await GetAsync(key), def));
        return list;
    }

    public Task SaveAsync(IReadOnlyDictionary<string, string> values) => uow.RunAsync(null, async () =>
    {
        actor.Current.Demand(Permissions.AdminServer);
        foreach (var (key, raw) in values)
        {
            if (!Catalogue.TryGetValue(key, out var def)) throw AppException.Invalid("unknown_setting", $"Unknown setting '{key}'.");
            var value = raw.Trim();
            if (def.Validate(value) is { } problem) throw AppException.Invalid("invalid_setting", $"'{key}' {problem}.");
            var row = await db.SystemSettings.FindAsync(key);
            if ((row?.Value ?? def.Default) == value) continue;
            uow.Audit("settings.change", details: $"{key}: {row?.Value ?? def.Default} -> {value}");
            if (row is null) db.SystemSettings.Add(new SystemSetting { Key = key, Value = value }); else row.Value = value;
        }
        _cache = null;
    });
}
