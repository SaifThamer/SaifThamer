using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

public sealed record StatusRow(string Label, string Value, string Tone = "");
public sealed partial class SettingRow(SettingDto s) : ObservableObject
{
    public string Key { get; } = s.Key;
    public string Label => L.T("st." + Key);
    public string Hint { get; } = s.Default == "" ? "" : s.Default;
    public string Original { get; } = s.Value;
    [ObservableProperty] public partial string Value { get; set; } = s.Value;
}

public sealed partial class ServerPage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.server");
    [ObservableProperty] public partial IReadOnlyList<StatusRow> Status { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SettingRow> Settings { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<BackupLogDto> Backups { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<SessionDto> Sessions { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ErrorLogEntry> Errors { get; set; } = [];
    /// <summary>Restarting a Windows service needs the server itself, so the button appears only there.</summary>
    public bool IsLocal => IPAddress.TryParse(Api.BaseAddress.Host, out var a) ? IPAddress.IsLoopback(a) || Dns.GetHostAddresses(Dns.GetHostName()).Contains(a)
        : Api.BaseAddress.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || Api.BaseAddress.Host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    protected override async Task FetchAsync()
    {
        var s = await Api.GetAsync<ServerStatusDto>("admin/status");
        StatusRow Ok(string label, bool ok, string detail = "") => new(L.T(label), L.T(ok ? "sv.good" : "sv.bad") + (detail == "" ? "" : $"  ({detail})"), ok ? "Good" : "Bad");
        Status =
        [
            new(L.T("sv.version"), s.Version), new(L.T("sv.started"), Format.Date(s.StartedAt)), Ok("sv.database", s.DatabaseOk, Format.Size(s.DatabaseBytes)), Ok("sv.storage", s.StorageOk, $"{Format.Size(s.StorageBytes)} - \u200E{s.StoragePath}\u200E"),
            new(L.T("sv.disk"), $"{Format.Size(s.DiskFreeBytes)} / {Format.Size(s.DiskTotalBytes)}", s.DiskFreeBytes < s.DiskTotalBytes / 10 ? "Bad" : ""), new(L.T("sv.devices"), s.ConnectedDevices.ToString()), new(L.T("sv.users"), s.ActiveUsers.ToString()),
            new(L.T("sv.network"), L.F("sv.ports", s.HttpsPort, s.DiscoveryPort)), new(L.T("sv.scanner"), L.T(s.ScannerAvailable ? "sv.available" : "sv.unavailable"), s.ScannerAvailable ? "Good" : "Warn"),
            s.LastBackupAt is { } b ? new(L.T("sv.lastbackup"), $"{Format.Date(b)}  ({L.T(s.LastBackupOk == true ? "au.ok" : "au.failed")})", s.LastBackupOk == true ? "Good" : "Bad") : new(L.T("sv.lastbackup"), L.T("sv.never"), "Warn"),
            new(L.T("sv.fingerprint"), $"\u200E{string.Join(" ", s.Fingerprint.Chunk(4).Select(c => new string(c)))}\u200E")
        ];
        // Values being typed are not replaced by a refresh.
        if (Settings.All(x => x.Value == x.Original)) Settings = [.. (await Api.GetAsync<List<SettingDto>>("admin/settings")).Select(x => new SettingRow(x))];
        Backups = await Api.GetAsync<List<BackupLogDto>>("admin/backups");
        Sessions = await Api.GetAsync<List<SessionDto>>("admin/sessions");
        Errors = [.. (await Api.GetAsync<List<ErrorLogEntry>>("admin/errors")).OrderByDescending(e => e.At)];
    }
    [RelayCommand]
    async Task SaveSettings()
    {
        var changed = Settings.Where(s => s.Value != s.Original).ToDictionary(s => s.Key, s => s.Value);
        if (changed.Count == 0 || !await Shell.RunAsync(() => Api.PutAsync("admin/settings", changed))) return;
        Settings = []; Shell.Toast(L.T("saved")); await LoadAsync();
    }
    [RelayCommand]
    async Task Backup()
    {
        BackupLogDto? b = null;
        if (!await Shell.RunAsync(async () => b = await Api.PostAsync<BackupLogDto>("admin/backups", null))) return;
        if (b!.Success) Shell.Toast(L.T("done")); else Dialogs.Error(L.F("bk.failed", b.Error));
        await LoadAsync();
    }
    sealed record VerifyResult(string Result);
    [RelayCommand]
    async Task Verify(BackupLogDto b) { VerifyResult? r = null; if (await Shell.RunAsync(async () => r = await Api.PostAsync<VerifyResult>($"admin/backups/{b.Id}/verify", null))) Dialogs.Info(L.F("bk.verified", r!.Result)); }
    [RelayCommand] Task EndSession(SessionDto s) => DoAsync(() => Api.DeleteAsync($"admin/sessions/{s.Id}"));
    [RelayCommand]
    void Restart()
    {
        if (!Dialogs.Confirm(L.T("sv.restart.confirm"), danger: true)) return;
        try { Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command Restart-Service InternalWorkflowServer -Force") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }); }
        catch (Win32Exception e) { Dialogs.Error(e.Message); }
    }
}

public sealed partial class OrganizationPage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.organization");
    [ObservableProperty] public partial IReadOnlyList<DepartmentDto> Departments { get; set; } = [];
    [ObservableProperty] public partial DepartmentDto? Selected { get; set; }
    protected override async Task FetchAsync()
    {
        var keep = Selected?.Id;
        await S.LoadDirectoryAsync();
        Departments = S.Departments; Selected = Departments.FirstOrDefault(d => d.Id == keep) ?? Departments.FirstOrDefault();
    }
    [RelayCommand] Task NewDepartment() => Department(null);
    [RelayCommand] Task EditDepartment(DepartmentDto d) => Department(d);
    async Task Department(DepartmentDto? d)
    {
        if (Dialogs.Form(d?.Name ?? L.T("o.dept.new"),
            [
                new("code", L.T("o.code.hint")) { Required = true, Value = d?.Code }, new("name", L.T("name")) { Required = true, Value = d?.Name }, new("en", L.T("nameEn")) { Value = d?.NameEn },
                new("manager", L.T("o.manager"), FieldKind.Choice) { Options = S.UserOptions(null, true), Value = d?.ManagerId }, new("active", L.T("active"), FieldKind.Check) { Value = d?.IsActive ?? true }
            ],
            v => { var r = new SaveDepartment(v.Text("code"), v.Text("name"), v.Optional("en"), v.Id("manager"), v.Check("active")); return d is null ? Api.PostAsync("org/departments", r) : Api.PutAsync($"org/departments/{d.Id}", r); })) await LoadAsync();
    }
    [RelayCommand] Task NewSection() => Section(null);
    [RelayCommand] Task EditSection(SectionDto s) => Section(s);
    async Task Section(SectionDto? s)
    {
        if (Selected is not { } d) return;
        if (Dialogs.Form(s?.Name ?? L.T("o.section.new"),
            [
                new("name", L.T("name")) { Required = true, Value = s?.Name }, new("en", L.T("nameEn")) { Value = s?.NameEn },
                new("manager", L.T("o.manager"), FieldKind.Choice) { Options = S.UserOptions(null, true), Value = s?.ManagerId }, new("active", L.T("active"), FieldKind.Check) { Value = s?.IsActive ?? true }
            ],
            v => { var r = new SaveSection(d.Id, v.Text("name"), v.Optional("en"), v.Id("manager"), v.Check("active")); return s is null ? Api.PostAsync("org/sections", r) : Api.PutAsync($"org/sections/{s.Id}", r); })) await LoadAsync();
    }
    [RelayCommand] Task NewRoom() => Room(null);
    [RelayCommand] Task EditRoom(RoomDto r) => Room(r);
    async Task Room(RoomDto? room)
    {
        if (Selected is not { } d) return;
        if (Dialogs.Form(room?.Name ?? L.T("o.room.new"),
            [
                new("name", L.T("name")) { Required = true, Value = room?.Name }, new("section", L.T("u.section"), FieldKind.Choice) { Options = S.SectionOptions(d.Id, L.T("none")), Value = room?.SectionId },
                new("active", L.T("active"), FieldKind.Check) { Value = room?.IsActive ?? true }
            ],
            v => { var r = new SaveRoom(d.Id, v.Id("section"), v.Text("name"), v.Check("active")); return room is null ? Api.PostAsync("org/rooms", r) : Api.PutAsync($"org/rooms/{room.Id}", r); })) await LoadAsync();
    }
    [RelayCommand]
    Task Delete(object unit)
    {
        var (kind, id, name) = unit switch { DepartmentDto d => ("departments", d.Id, d.Name), SectionDto s => ("sections", s.Id, s.Name), RoomDto r => ("rooms", r.Id, r.Name), _ => throw new ArgumentException(null, nameof(unit)) };
        return Dialogs.Confirm(L.F("w.delete.confirm", name), danger: true) ? DoAsync(() => Api.DeleteAsync($"org/{kind}/{id}")) : Task.CompletedTask;
    }
    public bool CanOverride => S.Has(Permissions.AdminPermissions);
    [RelayCommand] Task Overrides(DepartmentDto d) => OverridesForm.EditAsync(Shell, d.Name, $"org/departments/{d.Id}/overrides");
}

public static class OverridesForm
{
    public static async Task EditAsync(Shell shell, string name, string path)
    {
        List<OverrideDto> now = [];
        if (!await shell.RunAsync(async () => now = await shell.State.Api.GetAsync<List<OverrideDto>>(path))) return;
        Option[] options = [new(null, L.T("ro.default")), new(true, L.T("ro.allow")), new(false, L.T("ro.deny"))];
        var fields = Permissions.All.Select(p => new Field(p, L.T("p." + p), FieldKind.Choice) { Options = options, Value = now.FirstOrDefault(o => o.Permission == p)?.Allowed }).ToArray();
        if (shell.Dialogs.Form($"{L.T("u.overrides")}: {name}", fields, v => shell.State.Api.PutAsync(path, Permissions.All.Where(p => v.Raw(p) is bool).Select(p => new OverrideDto(p, (bool)v.Raw(p)!)).ToArray()))) shell.Toast(L.T("saved"));
    }
}

public sealed partial class UsersPage(Shell shell) : Page(shell)
{
    IReadOnlyList<UserDto> _all = []; IReadOnlyList<RoleDto> _roles = [];
    public override string Title => L.T("nav.users");
    public bool CanOverride => S.Has(Permissions.AdminPermissions);
    [ObservableProperty] public partial IReadOnlyList<UserDto> Items { get; set; } = [];
    [ObservableProperty] public partial string Text { get; set; } = "";
    partial void OnTextChanged(string value) => Filter();
    void Filter() { var t = ArabicText.Normalize(Text); Items = [.. _all.Where(u => t.Length == 0 || ArabicText.Normalize($"{u.FullName} {u.UserName} {u.DepartmentName} {u.JobTitle}").Contains(t))]; }
    protected override async Task FetchAsync()
    {
        _all = await Api.GetAsync<List<UserDto>>("users"); _roles = await Api.GetAsync<List<RoleDto>>("roles");
        await S.LoadDirectoryAsync(); Filter();
    }
    [RelayCommand] Task New() => EditCore(null);
    [RelayCommand] Task Edit(UserDto u) => EditCore(u);
    async Task EditCore(UserDto? u)
    {
        List<Field> fields =
        [
            new("full", L.T("u.fullname")) { Required = true, Value = u?.FullName }, new("user", L.T("username")) { Required = true, Value = u?.UserName }, new("job", L.T("u.job")) { Value = u?.JobTitle }, new("phone", L.T("u.phone")) { Value = u?.Phone },
            new("department", L.T("u.department"), FieldKind.Choice) { Options = S.DepartmentOptions(true, L.T("none")), Value = u?.DepartmentId },
            new("section", L.T("u.section"), FieldKind.Choice) { Options = u?.DepartmentId is { } d ? S.SectionOptions(d, L.T("none")) : [new(null, L.T("none"))], Value = u?.SectionId, DependsOn = ("department", x => x is Guid id ? S.SectionOptions(id, L.T("none")) : [new(null, L.T("none"))]) },
            new("roles", L.T("u.roles"), FieldKind.MultiChoice) { Options = [.. _roles.Select(r => new Option(r.Id, L.Arabic ? r.NameAr : r.Name))], Value = u?.Roles.Select(r => (object?)r.Id).ToArray() ?? [.. _roles.Where(r => r.Name == "Employee").Select(r => (object?)r.Id)] },
            new("active", L.T("active"), FieldKind.Check) { Value = u?.IsActive ?? true }
        ];
        if (u is null) fields.Insert(2, new("password", L.T("u.temp"), FieldKind.Password) { Required = true });
        if (Dialogs.Form(u?.FullName ?? L.T("u.new"), fields, v =>
            {
                var r = new SaveUser(v.Text("user").Trim(), v.Text("full"), v.Optional("job"), v.Optional("phone"), v.Id("department"), v.Id("section"), v.Check("active"), v.Ids("roles"), u is null ? v.Text("password") : null);
                return u is null ? Api.PostAsync("users", r) : Api.PutAsync($"users/{u.Id}", r);
            })) { Shell.Toast(L.T("saved")); await LoadAsync(); }
    }
    [RelayCommand]
    async Task ResetPassword(UserDto u) { if (Dialogs.Form($"{L.T("u.reset")}: {u.FullName}", [new("password", L.T("u.temp"), FieldKind.Password) { Required = true }], v => Api.PostAsync($"users/{u.Id}/password", new ResetPasswordRequest(v.Text("password"))))) { Shell.Toast(L.T("saved")); await LoadAsync(); } }
    [RelayCommand] Task Overrides(UserDto u) => OverridesForm.EditAsync(Shell, u.FullName, $"users/{u.Id}/overrides");
}

public sealed record RoleItem(RoleDto Role) { public string Name => L.Arabic ? Role.NameAr : Role.Name; public string Summary => Role.IsSystem ? L.T("ro.system") : string.Join("، ", Role.Permissions.Select(p => L.T("p." + p))); public bool CanEdit => !Role.IsSystem; }

public sealed partial class RolesPage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.roles");
    [ObservableProperty] public partial IReadOnlyList<RoleItem> Items { get; set; } = [];
    protected override async Task FetchAsync() => Items = [.. (await Api.GetAsync<List<RoleDto>>("roles")).Select(r => new RoleItem(r))];
    [RelayCommand] Task New() => EditCore(null);
    [RelayCommand] Task Edit(RoleItem r) => EditCore(r.Role);
    async Task EditCore(RoleDto? r)
    {
        if (Dialogs.Form(r is null ? L.T("ro.new") : new RoleItem(r).Name,
            [
                new("ar", L.T("ro.ar")) { Required = true, Value = r?.NameAr }, new("en", L.T("nameEn")) { Required = true, Value = r?.Name },
                new("permissions", L.T("nav.roles"), FieldKind.MultiChoice) { Options = [.. Permissions.All.Select(p => new Option(p, L.T("p." + p)))], Value = r?.Permissions }
            ],
            v => { var s = new SaveRole(v.Text("en"), v.Text("ar"), [.. ((IEnumerable<object?>)v.Raw("permissions")!).Cast<string>()]); return r is null ? Api.PostAsync("roles", s) : Api.PutAsync($"roles/{r.Id}", s); })) { Shell.Toast(L.T("saved")); await LoadAsync(); }
    }
    [RelayCommand] Task Delete(RoleItem r) => Dialogs.Confirm(L.F("w.delete.confirm", r.Name), danger: true) ? DoAsync(() => Api.DeleteAsync($"roles/{r.Role.Id}")) : Task.CompletedTask;
}

public sealed partial class TemplatesPage(Shell shell) : Page(shell)
{
    public override string Title => L.T("nav.templates");
    [ObservableProperty] public partial IReadOnlyList<TemplateDto> Items { get; set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    public bool CanCreate => S.User.DepartmentId is not null || S.Has(Permissions.AdminOrganization);
    protected override async Task FetchAsync() { Items = await Api.GetAsync<List<TemplateDto>>("templates?all=true"); IsEmpty = Items.Count == 0; }
    [RelayCommand] Task New() => EditCore(null);
    [RelayCommand] Task Edit(TemplateDto t) => EditCore(t);
    async Task EditCore(TemplateDto? t) { if (Dialogs.Compose(ComposeViewModel.ForTemplate(S, t, r => t is null ? Api.PostAsync("templates", r) : Api.PutAsync($"templates/{t.Id}", r)))) { Shell.Toast(L.T("saved")); await LoadAsync(); } }
}
