using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using InternalWorkflow.Client.Core;
using InternalWorkflow.Contracts;
using InternalWorkflow.Shared;

namespace InternalWorkflow.Client;

/// <summary>What people do with documents, shared by the transaction page, the workspace and chat.</summary>
public sealed class FileWork(Shell shell)
{
    AppState S => shell.State;
    // The server already refuses these. This guards against a file that was allowed there but could still run code here.
    static readonly HashSet<string> Dangerous = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".hta", ".lnk", ".url", ".reg", ".cpl", ".jar", ".inf", ".chm", ".scf", ".dll", ".application", ".appref-ms", ".msc", ".gadget" };

    void Launch(string path)
    {
        if (Dangerous.Contains(Path.GetExtension(path))) { shell.Dialogs.Error(L.T("w.dangerous")); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Win32Exception) { shell.Dialogs.Error(L.T("w.noprogram")); }
    }

    static string ViewFolder() => Directory.CreateDirectory(Path.Combine(ClientSettings.Folder, "view", Guid.NewGuid().ToString("N")[..12])).FullName;
    /// <summary>Removes copies opened for viewing in earlier runs. A copy that is still open is skipped.</summary>
    public static void CleanViews()
    {
        var root = Path.Combine(ClientSettings.Folder, "view");
        if (!Directory.Exists(root)) return;
        foreach (var d in Directory.EnumerateDirectories(root))
            try
            {
                foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(d, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public Task ViewAsync(string name, string contentPath) => shell.RunAsync(async () =>
    {
        var folder = ViewFolder();
        var path = Path.Combine(folder, Path.GetFileName(name));
        await S.Api.DownloadAsync(contentPath, path, shell.Transfer(L.F("w.downloading", name)));
        if (Shapefile.IsPackage(name)) path = Shapefile.Unpack(path, Directory.CreateDirectory(Path.Combine(folder, "map")).FullName);
        else File.SetAttributes(path, FileAttributes.ReadOnly);
        Launch(path);
        shell.Toast(L.T("w.reader"));
    });

    public async Task SaveAsAsync(string name, string contentPath)
    {
        if (shell.Dialogs.SaveFile(name) is not { } target) return;
        if (await shell.RunAsync(() => S.Api.DownloadAsync(contentPath, target, shell.Transfer(L.F("w.downloading", name))))) shell.Toast(L.T("done"));
    }

    public async Task<bool> EditAsync(FileDto file)
    {
        EditSession? session = null;
        if (!await shell.RunAsync(async () => session = await S.Edits.BeginAsync(S.Api, S.User.Id, file, shell.Transfer(L.F("w.downloading", file.Name))))) return false;
        Launch(session!.LocalPath);
        return true;
    }
    public void OpenEdit(EditSession s) => Launch(s.LocalPath);

    public async Task SaveEditAsync(EditSession s, bool finish)
    {
        string? comment = null;
        if (S.Edits.HasChanges(s) && !shell.Dialogs.Form(s.Name, [new("comment", L.T("w.comment"))], v => { comment = v.Optional("comment"); return Task.CompletedTask; }, L.T(finish ? "w.savefinish" : "w.savekeep"))) return;
        try
        {
            shell.IsBusy = true;
            var version = await S.Edits.SaveAsync(S.Api, s, finish, comment, shell.Transfer(L.F("w.uploading", s.Name)));
            shell.Toast(version is { } v ? L.F("w.savedversion", v) : L.T("w.nochange"));
        }
        catch (ApiException e) when (e.Code is "version_conflict")
        {
            shell.IsBusy = false; shell.TransferText = null;
            if (shell.Dialogs.Confirm(L.F("w.conflict", s.Name))) await shell.RunAsync(() => S.Edits.SaveAsCopyAsync(S.Api, s, null));
        }
        catch (ApiException e) { if (e.Code != "session_ended") shell.Dialogs.Error(L.Error(e)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { shell.Dialogs.Error(e.Message); }
        finally { shell.IsBusy = false; shell.TransferText = null; }
    }

    public Task DiscardAsync(EditSession s) =>
        S.Edits.HasChanges(s) && !shell.Dialogs.Confirm(L.F("w.discard.confirm", s.Name), danger: true) ? Task.CompletedTask : shell.RunAsync(() => S.Edits.DiscardAsync(S.Api, s));

    /// <summary>Uploads documents. A .shp takes its companion files along, and a name that exists becomes a new version after asking.</summary>
    public async Task UploadAsync(Guid transaction, Guid? folder, IReadOnlyList<string> paths, IReadOnlyList<FileDto> existing)
    {
        // Companions dropped together with their .shp travel inside its package.
        var stems = paths.Where(p => p.EndsWith(".shp", StringComparison.OrdinalIgnoreCase)).SelectMany(Shapefile.Components).Where(p => !p.EndsWith(".shp", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Where(p => File.Exists(p) && !stems.Contains(p)))
        {
            string name = Path.GetFileName(path), source = path; string? temp = null;
            var ok = await shell.RunAsync(async () =>
            {
                try
                {
                    if (path.EndsWith(".shp", StringComparison.OrdinalIgnoreCase))
                    {
                        var missing = Shapefile.MissingParts(Shapefile.Components(path).Select(p => Path.GetFileName(p)));
                        if (missing.Count > 0) { shell.Dialogs.Error(L.F("w.shp.missing", string.Join(" ", missing))); return; }
                        name = Path.GetFileNameWithoutExtension(path) + Shapefile.PackageSuffix;
                        Shapefile.Pack(path, source = temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip"));
                    }
                    var progress = shell.Transfer(L.F("w.uploading", name));
                    var same = existing.FirstOrDefault(f => f.FolderId == folder && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (same is null) { await S.Api.UploadAsync<Guid>($"transactions/{transaction}/files?fileId={Guid.CreateVersion7()}&name={Uri.EscapeDataString(name)}{(folder is null ? "" : $"&folderId={folder}")}", source, progress); return; }
                    if (!shell.Dialogs.Confirm(L.F("w.exists", name))) return;
                    var grant = await S.Api.PostAsync<LockGrant>($"files/{same.Id}/lock", null);
                    await S.Api.UploadAsync<int>($"files/{same.Id}/versions?versionId={Guid.CreateVersion7()}&token={grant.Token}&baseVersion={grant.CurrentVersion}&release=true", source, progress);
                }
                finally { if (temp is not null) File.Delete(temp); }
            });
            if (!ok) break;
        }
    }
}
