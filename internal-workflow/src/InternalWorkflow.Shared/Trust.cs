using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace InternalWorkflow.Shared;

/// <summary>
/// Written by the server at setup time and shipped with the client installer. The client talks only to a server whose
/// TLS certificate matches <see cref="Fingerprint"/> and installs only updates signed by <see cref="UpdatePublicKey"/>.
/// It contains public information only.
/// </summary>
public sealed record TrustInfo(string ServerId, string ServerName, string Fingerprint, string? UpdatePublicKey, string? Host = null, int Port = Discovery.DefaultHttpsPort)
{
    public const string FileName = "server-trust.json";
    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    public static TrustInfo? FromFile(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<TrustInfo>(File.ReadAllText(path)) : null;

    public static string FingerprintOf(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));
}

/// <summary>UDP discovery only locates candidates. It is never treated as authentication: see <see cref="TrustInfo"/>.</summary>
public static class Discovery
{
    public const int DefaultUdpPort = 47800;
    public const int DefaultHttpsPort = 47443;
    const string Magic = "IWCMS-DISCOVER-1";

    public sealed record Reply(string Magic, string Nonce, string ServerId, string Name, string Version, int Port, string Fingerprint);

    public static byte[] Request(string nonce) => Encoding.UTF8.GetBytes($"{Magic}|{nonce}");

    public static string? ParseRequest(ReadOnlySpan<byte> data)
    {
        if (data.Length > 128) return null;
        var parts = Encoding.UTF8.GetString(data).Split('|');
        return parts.Length == 2 && parts[0] == Magic && parts[1].Length is >= 8 and <= 64 ? parts[1] : null;
    }

    public static byte[] Response(string nonce, string serverId, string name, string version, int port, string fingerprint) =>
        JsonSerializer.SerializeToUtf8Bytes(new Reply(Magic, nonce, serverId, name, version, port, fingerprint));

    public static Reply? ParseResponse(byte[] data, string nonce)
    {
        try
        {
            var reply = JsonSerializer.Deserialize<Reply>(data);
            return reply is { Magic: Magic, Port: > 0 and < 65536 } && reply.Nonce == nonce ? reply : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>ECDSA P-256 signatures over client update packages.</summary>
public static class UpdateSignature
{
    public static (string PrivatePem, string PublicPem) CreateKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
    }

    // The version is signed too, so an old package cannot be presented as a newer one.
    static byte[] Payload(string version, string sha256) => Encoding.UTF8.GetBytes($"{version}|{sha256.ToUpperInvariant()}");

    public static string Sign(string privatePem, string version, string sha256)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        return Convert.ToBase64String(key.SignData(Payload(version, sha256), HashAlgorithmName.SHA256));
    }

    public static bool Verify(string publicPem, string version, string sha256, string signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicPem);
            return key.VerifyData(Payload(version, sha256), Convert.FromBase64String(signature), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { return false; }
    }
}
