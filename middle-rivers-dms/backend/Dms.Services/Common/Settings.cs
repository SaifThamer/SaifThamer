using System.Globalization;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dms.Services;

public record SettingDef(string Key, string Group, string Label, string Type, string Default, string? Hint = null, int Min = 0, int Max = int.MaxValue);

/// <summary>إعدادات النظام المخزنة في قاعدة البيانات، مع ذاكرة مؤقتة تُحدَّث عند الحفظ.</summary>
public class SettingsStore(IServiceScopeFactory scopes)
{
    public static readonly SettingDef[] Defs =
    [
        new("org.name", "المديرية", "اسم المديرية", "text", "مديرية الموارد المائية — ما بين النهرين"),
        new("org.system", "المديرية", "اسم المنظومة", "text", "منظومة المراسلات والإحالات الإلكترونية"),
        new("org.logo", "المديرية", "شعار المديرية", "image", "", "صورة PNG أو JPG لا تتجاوز 300 كيلوبايت"),
        new("security.device_approval", "الأمان", "اشتراط موافقة المدير على كل جهاز جديد", "bool", "true"),
        new("security.idle_hours", "الأمان", "إنهاء الجلسة بعد خمول (ساعات)", "int", "12", null, 1, 168),
        new("security.max_failed", "الأمان", "محاولات الدخول الفاشلة قبل القفل", "int", "5", null, 3, 20),
        new("security.lock_minutes", "الأمان", "مدة القفل (دقائق)", "int", "15", null, 1, 1440),
        new("security.password_days", "الأمان", "صلاحية كلمة المرور (أيام)", "int", "180", "0 يعني بلا انتهاء", 0, 3650),
        new("files.max_mb", "الملفات", "الحد الأقصى لحجم الملف (ميغابايت)", "int", "100", null, 1, 1024),
        new("deadline.soon_hours", "المواعيد", "التنبيه قبل الموعد النهائي بـ (ساعات)", "int", "24", null, 1, 240),
        new("calls.enabled", "الاتصال", "تفعيل المكالمات الصوتية", "bool", "true", "لا يسجل النظام المكالمات؛ تُحفظ أوقاتها ومددها فقط"),
        new("backup.enabled", "النسخ الاحتياطي", "نسخ احتياطي تلقائي يومي", "bool", "true"),
        new("backup.time", "النسخ الاحتياطي", "وقت النسخ", "time", "02:00"),
        new("backup.dir", "النسخ الاحتياطي", "مجلد النسخ", "text", "", "فارغ = مجلد backups ضمن بيانات الخادم"),
        new("backup.secondary_dir", "النسخ الاحتياطي", "مجلد النسخة المنفصلة", "text", "", "قرص آخر أو جهاز آخر؛ تُنسخ إليه كل نسخة فور إنشائها"),
        new("backup.keep", "النسخ الاحتياطي", "عدد النسخ التلقائية المحتفظ بها", "int", "30", null, 3, 365),
        new("monitor.disk_min_gb", "المراقبة", "التنبيه عند انخفاض المساحة الحرة عن (غيغابايت)", "int", "10", null, 1, 10000),
        new("monitor.device_offline", "المراقبة", "إشعار المدير عند انقطاع جهاز", "bool", "false"),
    ];

    volatile Dictionary<string, string>? _cache;

    public string Get(string key)
    {
        var c = _cache ??= Load();
        return c.TryGetValue(key, out var v) ? v : Defs.First(d => d.Key == key).Default;
    }

    public int Int(string key) => int.Parse(Get(key), CultureInfo.InvariantCulture);
    public bool Bool(string key) => Get(key) == "true";
    public void Invalidate() => _cache = null;

    Dictionary<string, string> Load()
    {
        using var s = scopes.CreateScope();
        return s.ServiceProvider.GetRequiredService<DmsDb>().Settings.AsNoTracking().ToDictionary(x => x.Key, x => x.Value);
    }

    public static string Validate(string key, string? value)
    {
        var d = Defs.FirstOrDefault(x => x.Key == key) ?? throw AppException.Invalid("إعداد غير معروف: " + key);
        value = value?.Trim() ?? "";
        switch (d.Type)
        {
            case "int":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < d.Min || n > d.Max)
                    throw AppException.Invalid($"«{d.Label}» يجب أن يكون رقماً بين {d.Min} و{d.Max}");
                break;
            case "bool":
                if (value is not ("true" or "false")) throw AppException.Invalid($"قيمة «{d.Label}» غير صحيحة");
                break;
            case "time":
                if (!TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw AppException.Invalid($"«{d.Label}» يجب أن يكون بصيغة 02:00");
                break;
            case "image":
                if (value != "" && !((value.StartsWith("data:image/png;base64,") || value.StartsWith("data:image/jpeg;base64,")) && value.Length < 420_000))
                    throw AppException.Invalid("الشعار يجب أن يكون صورة PNG أو JPG لا تتجاوز 300 كيلوبايت");
                break;
            default:
                if (key is "backup.dir" or "backup.secondary_dir" && value != "")
                {
                    if (!Path.IsPathFullyQualified(value)) throw AppException.Invalid($"«{d.Label}» يجب أن يكون مساراً كاملاً");
                    try
                    {
                        Directory.CreateDirectory(value);
                        var probe = Path.Combine(value, ".dms-write-test");
                        File.WriteAllText(probe, "");
                        File.Delete(probe);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw AppException.Invalid($"لا يمكن الكتابة في المجلد {value}"); }
                }
                else if (key.StartsWith("org.")) Text.Required(value, d.Label, 200);
                break;
        }
        return value;
    }
}
