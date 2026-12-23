using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Server;

/// <summary>Contents of server.json, written by "setup". It holds the database password: only administrators and the service may read it.</summary>
public sealed class ServerOptions
{
    public string ServerId { get; set; } = "";
    public int HttpsPort { get; set; } = Discovery.DefaultHttpsPort;
    public int DiscoveryPort { get; set; } = Discovery.DefaultUdpPort;
    public bool DiscoveryEnabled { get; set; } = true;
    public string DataDir { get; set; } = "";
    public string FilesDir { get; set; } = "";
    public string BackupDir { get; set; } = "";
    public string PgBin { get; set; } = "";
    public string ConnectionString { get; set; } = "";
    /// <summary>Sign-in attempts per minute from one address, before the per-account lockout is even reached.</summary>
    public int LoginAttemptsPerMinute { get; set; } = 30;
    public string? ScannerCommand { get; set; }
    public string? ScannerArguments { get; set; }
    public int ScannerInfectedExitCode { get; set; } = 2;

    public const string FileName = "server.json";
    public string CertificatePath => Path.Combine(DataDir, "server.pfx");
    public string TrustPath => Path.Combine(DataDir, TrustInfo.FileName);
    public string UpdatesDir => Path.Combine(DataDir, "updates");
    public string LogsDir => Path.Combine(DataDir, "logs");

    public static string DefaultDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "InternalWorkflow", "Server");
    public static ServerOptions Load(string dataDir)
    {
        var path = Path.Combine(dataDir, FileName);
        if (!File.Exists(path)) throw new FileNotFoundException($"{path} was not found. Run 'setup' first.");
        return JsonSerializer.Deserialize<ServerOptions>(File.ReadAllText(path))!;
    }
    public void Save() => PrivateFile.Write(Path.Combine(DataDir, FileName), JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }));

    // UserKeySet: the restricted service account may not write to the machine's key store. EphemeralKeySet does not work with Windows TLS.
    public X509Certificate2 LoadCertificate() => X509CertificateLoader.LoadPkcs12FromFile(CertificatePath, null, X509KeyStorageFlags.UserKeySet);

    public static byte[] CreateCertificate(IEnumerable<string> hostNames)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Internal Workflow Server", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var n in hostNames.Distinct()) names.AddDnsName(n);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(15));
        return cert.Export(X509ContentType.Pfx);
    }
}

public static class PrivateFile
{
    /// <summary>On Windows the installer restricts the whole data folder with icacls; elsewhere the file is created as 0600.</summary>
    public static void Write(string path, byte[] content)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var s = new FileStream(path, options);
        s.Write(content);
    }
}
