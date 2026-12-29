using System.IO.Compression;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;

namespace Dms.Services;

public record AttachmentView(Guid Id, string FileName, string Extension, string ContentType, long Size, string Unit, DateTime CreatedAt, long? BookId, long? ReferralId, long? ResponseId, Guid? PreviousVersionId);

/// <summary>المرفقات: تُحفظ في مجلد مركزي بأسماء عشوائية، ولا تُسلَّم إلا عبر الـ API بعد التحقق من الصلاحية.</summary>
public class FileService(DmsDb db, RequestContext ctx, DmsOptions options, SettingsStore settings, Access access)
{
    public static readonly Expression<Func<Attachment, AttachmentView>> View = a =>
        new(a.Id, a.FileName, a.Extension, a.ContentType, a.Size, a.Unit.Name, a.CreatedAt, a.BookId, a.ReferralId, a.ResponseId, a.PreviousVersionId);

    static readonly Dictionary<string, string> Types = new()
    {
        ["pdf"] = "application/pdf", ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["png"] = "image/png", ["gif"] = "image/gif", ["bmp"] = "image/bmp", ["webp"] = "image/webp", ["tif"] = "image/tiff", ["tiff"] = "image/tiff",
        ["doc"] = "application/msword", ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xls"] = "application/vnd.ms-excel", ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["ppt"] = "application/vnd.ms-powerpoint", ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ["txt"] = "text/plain", ["csv"] = "text/csv", ["kml"] = "application/vnd.google-earth.kml+xml", ["kmz"] = "application/vnd.google-earth.kmz",
        ["geojson"] = "application/geo+json", ["dwg"] = "image/vnd.dwg", ["dxf"] = "image/vnd.dxf", ["zip"] = "application/zip"
    };

    public static IEnumerable<string> AllowedExtensions => Types.Keys;
    string Root => options.Sub("storage");
    public string PathOf(string key) => Path.Combine(Root, key.Replace('/', Path.DirectorySeparatorChar));

    public async Task<AttachmentView> Upload(Stream input, string fileName, CancellationToken ct)
    {
        fileName = SafeName(fileName);
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        if (!Types.TryGetValue(ext, out var type)) throw AppException.Invalid($"نوع الملف «{ext}» غير مسموح");
        var max = settings.Int("files.max_mb") * 1024L * 1024L;
        var id = Guid.NewGuid();
        var key = $"{DateTime.UtcNow:yyyy/MM}/{id:N}.bin";
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        long size = 0;
        string sha;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buf = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buf, ct)) > 0)
                {
                    if ((size += n) > max) throw new AppException(413, "too_large", $"حجم الملف يتجاوز الحد المسموح ({settings.Int("files.max_mb")} ميغابايت)");
                    hash.AppendData(buf, 0, n);
                    await f.WriteAsync(buf.AsMemory(0, n), ct);
                }
                await f.FlushAsync(ct);
            }
            sha = Convert.ToHexString(hash.GetHashAndReset());
            if (size == 0) throw AppException.Invalid("الملف فارغ");
            if (!ContentMatches(path, ext)) throw AppException.Invalid($"محتوى الملف «{fileName}» لا يطابق امتداده");
        }
        catch { File.Delete(path); throw; }
        var a = new Attachment { Id = id, UnitId = ctx.UnitId, FileName = fileName, Extension = ext, ContentType = type, Size = size, Sha256 = sha, StorageKey = key, CreatedAt = DateTime.UtcNow };
        db.Attachments.Add(a);
        await db.SaveChangesAsync(ct);
        return new(a.Id, a.FileName, a.Extension, a.ContentType, a.Size, ctx.UnitName, a.CreatedAt, null, null, null, null);
    }

    static string SafeName(string? name)
    {
        name = Path.GetFileName((name ?? "").Replace('\\', '/')).Trim();
        name = new string(name.Where(c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c) && c is not (>= '\u202A' and <= '\u202E')).ToArray());
        if (name.Length > 180) name = name[..150] + Path.GetExtension(name);
        return name.Trim('.', ' ') == "" ? throw AppException.Invalid("اسم الملف غير صالح") : name;
    }

    /// <summary>يفحص بصمة المحتوى الفعلية بدل الثقة بالامتداد أو بنوع MIME المرسل من المتصفح.</summary>
    static bool ContentMatches(string path, string ext)
    {
        using var f = File.OpenRead(path);
        var h = new byte[4096];
        var n = f.ReadAtLeast(h, h.Length, false);
        var head = h.AsSpan(0, n);
        bool Starts(ReadOnlySpan<byte> s, ReadOnlySpan<byte> sig) => s.StartsWith(sig);
        ReadOnlySpan<byte> zip = [0x50, 0x4B, 3, 4], ole = [0xD0, 0xCF, 0x11, 0xE0];
        switch (ext)
        {
            case "pdf": return head[..Math.Min(n, 1024)].IndexOf("%PDF-"u8) >= 0;
            case "jpg" or "jpeg": return Starts(head, [0xFF, 0xD8, 0xFF]);
            case "png": return Starts(head, [0x89, 0x50, 0x4E, 0x47]);
            case "gif": return Starts(head, "GIF8"u8);
            case "bmp": return Starts(head, "BM"u8);
            case "webp": return Starts(head, "RIFF"u8) && n > 12 && head[8..12].SequenceEqual("WEBP"u8);
            case "tif" or "tiff": return Starts(head, [0x49, 0x49, 0x2A, 0]) || Starts(head, [0x4D, 0x4D, 0, 0x2A]);
            case "doc" or "xls" or "ppt": return Starts(head, ole);
            case "dwg": return Starts(head, "AC10"u8);
            case "zip": return Starts(head, zip);
            case "docx" or "xlsx" or "pptx" or "kmz":
                if (!Starts(head, zip)) return false;
                try
                {
                    f.Position = 0;
                    using var z = new ZipArchive(f, ZipArchiveMode.Read);
                    return ext switch
                    {
                        "docx" => z.GetEntry("word/document.xml") != null, "xlsx" => z.GetEntry("xl/workbook.xml") != null, "pptx" => z.GetEntry("ppt/presentation.xml") != null,
                        _ => z.Entries.Any(e => e.Name.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
                    };
                }
                catch (InvalidDataException) { return false; }
            default:
                // الملفات النصية: لا بايتات صفرية، وبداية متوافقة مع الصيغة
                if (head.IndexOf((byte)0) >= 0) return false;
                var text = Encoding.UTF8.GetString(head).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
                return ext switch { "kml" => text.StartsWith('<') && text.Contains("<kml", StringComparison.OrdinalIgnoreCase), "geojson" => text.StartsWith('{'), _ => true };
        }
    }

    /// <summary>يربط الملفات المرفوعة بسجل. لا يُقبل ملف رفعته جهة أخرى أو سبق ربطه.</summary>
    public async Task<List<Attachment>> Attach(Guid[]? ids, Action<Attachment> link)
    {
        if (ids is not { Length: > 0 }) return [];
        ids = [.. ids.Distinct()];
        var list = await db.Attachments.Where(a => ids.Contains(a.Id) && a.UnitId == ctx.UnitId && a.TransactionId == null && a.MessageId == null).ToListAsync();
        if (list.Count != ids.Length) throw AppException.Invalid("أحد المرفقات غير صالح أو سبق استخدامه. أعيدوا رفعه.");
        list.ForEach(link);
        await db.SaveChangesAsync();
        return list;
    }

    public async Task<Attachment> Open(Guid id, string purpose)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id) ?? throw AppException.NotFound("الملف");
        if (a.TransactionId != null) await access.Check(a.TransactionId.Value, $"{purpose}: {a.FileName}");
        else if (a.MessageId != null)
        {
            var conv = await db.Messages.Where(m => m.Id == a.MessageId).Select(m => new { m.ConversationId, m.Conversation.TransactionId }).FirstAsync();
            if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == conv.ConversationId && m.UnitId == ctx.UnitId)) throw AppException.NotFound("الملف");
            if (conv.TransactionId is { } tx) await access.Check(tx, $"{purpose}: {a.FileName}");
        }
        else if (a.UnitId != ctx.UnitId) throw AppException.NotFound("الملف");
        if (!File.Exists(PathOf(a.StorageKey))) throw new AppException(410, "missing", "الملف غير موجود في مخزن الخادم. راجعوا مدير النظام.");
        return a;
    }

    /// <summary>يحذف الملفات التي رُفعت ولم تُربط بأي سجل خلال يومين (نافذة أُغلقت قبل الحفظ).</summary>
    public async Task<int> CleanOrphans()
    {
        var limit = DateTime.UtcNow.AddDays(-2);
        var list = await db.Attachments.Where(a => a.TransactionId == null && a.MessageId == null && a.CreatedAt < limit).ToListAsync();
        db.Attachments.RemoveRange(list);
        await db.SaveChangesAsync();
        foreach (var a in list) File.Delete(PathOf(a.StorageKey));
        return list.Count;
    }
}
