using System.IO.Compression;

namespace InternalWorkflow.Shared;

/// <summary>
/// A shapefile is a set of files sharing a base name. It is stored as one versioned unit, "name.shp.zip",
/// so that .shp, .shx, .dbf and .prj can never drift apart.
/// </summary>
public static class Shapefile
{
    public const string PackageSuffix = ".shp.zip";
    static readonly string[] Required = [".shp", ".shx", ".dbf"];
    static readonly string[] Known = [".shp", ".shx", ".dbf", ".prj", ".cpg", ".sbn", ".sbx", ".qix", ".qpj", ".fbn", ".fbx", ".ain", ".aih", ".atx", ".shp.xml"];

    public static bool IsPackage(string fileName) => fileName.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Components(string shpPath)
    {
        var baseName = Path.GetFileNameWithoutExtension(shpPath);
        return Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(shpPath))!)
            .Where(f => Path.GetFileName(f).StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase)
                        && Known.Contains(Path.GetFileName(f)[baseName.Length..].ToLowerInvariant()))
            .Order().ToList();
    }

    public static IReadOnlyList<string> MissingParts(IEnumerable<string> names)
    {
        var list = names.ToList();
        var shp = list.FirstOrDefault(n => n.EndsWith(".shp", StringComparison.OrdinalIgnoreCase));
        if (shp is null) return Required;
        var stem = shp[..^4];
        return Required.Where(r => !list.Contains(stem + r, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public static void Pack(string shpPath, string zipPath)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in Components(shpPath)) zip.CreateEntryFromFile(file, Path.GetFileName(file));
    }

    /// <summary>Extracts into <paramref name="directory"/> (ZipFile rejects entries that escape it) and returns the .shp path.</summary>
    public static string Unpack(string zipPath, string directory)
    {
        ZipFile.ExtractToDirectory(zipPath, directory, overwriteFiles: true);
        return Directory.EnumerateFiles(directory, "*.*").First(f => f.EndsWith(".shp", StringComparison.OrdinalIgnoreCase));
    }
}
