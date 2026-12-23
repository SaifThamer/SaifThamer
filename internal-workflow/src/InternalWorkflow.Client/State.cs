using System.IO;
using System.Reflection;
using System.Text.Json;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

public sealed class ClientSettings
{
    public string Language { get; set; } = "ar";
    public string? Host { get; set; }
    public int Port { get; set; } = Discovery.DefaultHttpsPort;
    public string? UserName { get; set; }
    public bool MenuCollapsed { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 800;

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InternalWorkflow", "Client");
    static string FilePath => Path.Combine(Folder, "client.json");
    static string LocalTrust => Path.Combine(Folder, TrustInfo.FileName);
    /// <summary>Put there by the installer; only administrators can change it, so it wins over a manual pairing.</summary>
    static string MachineTrust => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "InternalWorkflow", TrustInfo.FileName);

    public static ClientSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }
    public void Save()
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* preferences only */ }
    }
    public static TrustInfo? LoadTrust()
    {
        foreach (var path in new[] { MachineTrust, LocalTrust })
            try { if (TrustInfo.FromFile(path) is { } t) return t; } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }
    public static void SaveTrust(TrustInfo trust) { Directory.CreateDirectory(Folder); File.WriteAllText(LocalTrust, trust.ToJson()); }
}

/// <summary>The signed-in session and the data every page needs.</summary>
public sealed class AppState(ClientSettings settings)
{
    public static string Version { get; } = typeof(AppState).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public ClientSettings Settings { get; } = settings;
    public ApiClient Api { get; set; } = null!;
    public CurrentUserDto User { get; set; } = null!;
    public EventsClient Events { get; set; } = null!;
    public EditSessions Edits { get; } = new(Path.Combine(ClientSettings.Folder, "edits"));
    public IReadOnlyList<DepartmentDto> Departments { get; private set; } = [];
    public IReadOnlyList<ContactDto> Contacts { get; private set; } = [];

    public bool Has(string permission) => User.Permissions.Contains(permission);
    public async Task LoadDirectoryAsync()
    {
        Departments = await Api.GetAsync<List<DepartmentDto>>("org", background: true);
        Contacts = await Api.GetAsync<List<ContactDto>>("directory", background: true);
    }

    public Option[] DepartmentOptions(bool optional, string? emptyText = null) =>
        [.. optional ? [new Option(null, emptyText ?? L.T("all"))] : Array.Empty<Option>(), .. Departments.Where(d => d.IsActive).Select(d => new Option(d.Id, L.Arabic ? d.Name : d.NameEn ?? d.Name))];
    public Option[] SectionOptions(Guid? department, string emptyText) =>
        [new Option(null, emptyText), .. Departments.Where(d => department is null || d.Id == department).SelectMany(d => d.Sections).Where(s => s.IsActive).Select(s => new Option(s.Id, L.Arabic ? s.Name : s.NameEn ?? s.Name))];
    public Option[] UserOptions(Guid? department, bool optional, string? emptyText = null) =>
        [.. optional ? [new Option(null, emptyText ?? L.T("none"))] : Array.Empty<Option>(), .. Contacts.Where(c => department is null || c.DepartmentId == department).Select(c => new Option(c.Id, department is null && c.DepartmentName is not null ? $"{c.FullName} - {c.DepartmentName}" : c.FullName))];
    public static Option[] Priorities(bool optional = false) => [.. optional ? [new Option(null, L.T("all"))] : Array.Empty<Option>(), .. Enum.GetValues<Priority>().Select(p => new Option(p, Labels.Of(p, L.Arabic)))];
    public static Option[] Statuses() => [new Option(null, L.T("all")), .. Enum.GetValues<TransactionStatus>().Select(s => new Option(s, Labels.Of(s, L.Arabic)))];
}

public sealed record Option(object? Value, string Text) { public override string ToString() => Text; }
