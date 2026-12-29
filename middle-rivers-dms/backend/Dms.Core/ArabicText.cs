using System.Text;

namespace Dms.Core;

/// <summary>توحيد النص العربي لأغراض البحث: الهمزات والتشكيل والأرقام الهندية وما شابه.</summary>
public static class ArabicText
{
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var raw in s.Trim().ToLowerInvariant())
        {
            var c = raw switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' or 'ئ' or 'ی' => 'ي',
                'ؤ' => 'و',
                'ة' => 'ه',
                'ک' => 'ك',
                >= '٠' and <= '٩' => (char)('0' + (raw - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (raw - '۰')),
                _ => raw
            };
            if (c is 'ـ' or 'ٰ' or (>= '\u064B' and <= '\u065F') or (>= '\u200B' and <= '\u200F')) continue;
            if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static string[] Terms(string? s) => Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
