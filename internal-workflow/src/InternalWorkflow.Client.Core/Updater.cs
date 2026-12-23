using System.Security.Cryptography;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client.Core;

public static class Updater
{
    /// <summary>Returns a newer, correctly signed manifest, or null.</summary>
    public static async Task<UpdateManifest?> CheckAsync(ApiClient api, string currentVersion)
    {
        if (api.Trust.UpdatePublicKey is not { } key) return null;
        var m = await api.GetAsync<UpdateManifest?>("updates/manifest", background: true);
        return m is not null && Version.TryParse(m.Version, out var offered) && offered > Version.Parse(currentVersion) && UpdateSignature.Verify(key, m.Version, m.Sha256, m.Signature) ? m : null;
    }

    /// <summary>Downloads the package and refuses it unless its content is exactly what was signed.</summary>
    public static async Task<string> DownloadAsync(ApiClient api, UpdateManifest m, string folder, IProgress<double>? progress = null)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"ClientSetup-{Version.Parse(m.Version)}.exe");
        await api.DownloadAsync("updates/package", path, progress);
        string actual;
        await using (var s = File.OpenRead(path)) actual = Convert.ToHexString(await SHA256.HashDataAsync(s));
        if (actual == m.Sha256 && api.Trust.UpdatePublicKey is { } key && UpdateSignature.Verify(key, m.Version, actual, m.Signature)) return path;
        File.Delete(path);
        throw new ApiException("bad_update", "The update package does not match its signature.");
    }
}
