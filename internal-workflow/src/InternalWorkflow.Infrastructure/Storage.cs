using System.Diagnostics;
using System.Security.Cryptography;
using InternalWorkflow.Application;
using Microsoft.Extensions.Logging;

namespace InternalWorkflow.Infrastructure;

/// <summary>Immutable blobs on disk. Names on disk never come from users and always end in .bin, so nothing here can be started by accident.</summary>
public sealed class FileStorage : IFileStorage
{
    readonly string _incoming;
    public string Root { get; }

    public FileStorage(string root)
    {
        Root = Path.GetFullPath(root);
        _incoming = Path.Combine(Root, ".incoming");
        Directory.CreateDirectory(_incoming);
    }

    public string Resolve(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relativePath));
        return full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : throw new InvalidOperationException("The path leaves the storage root.");
    }

    public async Task<StoredBlob> ReceiveAsync(Stream content, long maxBytes, CancellationToken ct)
    {
        var temp = Path.Combine(_incoming, Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 17, FileOptions.Asynchronous))
            {
                var buffer = new byte[1 << 17];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    if ((size += read) > maxBytes) throw new AppException(413, "file_too_large", $"The file is larger than {maxBytes / (1024 * 1024)} MB.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                file.Flush(flushToDisk: true); // the database must never refer to content a power cut could take away
            }
            if (size == 0) throw AppException.Invalid("file_empty", "The file is empty.");
            return new StoredBlob(temp, size, Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch { File.Delete(temp); throw; }
    }

    public void Commit(StoredBlob blob, string relativePath)
    {
        var target = Resolve(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(blob.TempPath, target, overwrite: false);
    }

    public void Discard(StoredBlob blob) => File.Delete(blob.TempPath);
    public void DeleteCommitted(string relativePath) => File.Delete(Resolve(relativePath));
    public Stream OpenRead(string relativePath) => new FileStream(Resolve(relativePath), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>Removes uploads that were interrupted by a crash.</summary>
    public int CleanIncoming(TimeSpan olderThan)
    {
        var old = Directory.EnumerateFiles(_incoming).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow - olderThan).ToList();
        foreach (var f in old) File.Delete(f);
        return old.Count;
    }
}

/// <summary>
/// Runs a command-line scanner on every upload. Without configuration it uses Microsoft Defender where installed.
/// Exit code 0 means clean and <see cref="InfectedExitCode"/> means infected; anything else counts as "could not scan".
/// </summary>
public sealed class CommandScanner(string? command, string? arguments, int infectedExitCode, ILogger<CommandScanner> log) : IMalwareScanner
{
    readonly string? _command = string.IsNullOrWhiteSpace(command) ? FindDefender() : command;
    readonly string _arguments = string.IsNullOrWhiteSpace(arguments) ? "-Scan -ScanType 3 -File \"{file}\" -DisableRemediation" : arguments;
    public int InfectedExitCode => infectedExitCode;
    public bool IsAvailable => _command is not null && File.Exists(_command);

    static string? FindDefender()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
        var newest = Directory.Exists(platform) ? Directory.EnumerateDirectories(platform).OrderDescending().Select(d => Path.Combine(d, "MpCmdRun.exe")).FirstOrDefault(File.Exists) : null;
        return newest ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
    }

    public async Task<ScanResult> ScanAsync(string path, CancellationToken ct)
    {
        if (!IsAvailable) return ScanResult.Unavailable;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            using var p = Process.Start(new ProcessStartInfo(_command!, _arguments.Replace("{file}", path)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { p.Kill(entireProcessTree: true); ct.ThrowIfCancellationRequested(); return ScanResult.Unavailable; }
            if (p.ExitCode == 0) return ScanResult.Clean;
            var text = await output.WaitAsync(TimeSpan.FromSeconds(10), ct);
            // Defender answers 2 both for a threat and for its own failure, for example when its service is off.
            if (p.ExitCode == infectedExitCode && !text.Contains("failed with hr", StringComparison.OrdinalIgnoreCase)) return ScanResult.Infected;
            log.LogError("Malware scanner ended with code {Code}: {Output}", p.ExitCode, text.Trim());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or TimeoutException) { log.LogError(e, "Malware scanner could not be started"); }
        return ScanResult.Unavailable;
    }
}
