using System.Text;

namespace InternalWorkflow.Shared;

public static class ArabicText
{
    /// <summary>Folds spelling variants so that a search for "احمد" finds "أحمد" and "دائره" finds "دائرة".</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Trim().ToLowerInvariant())
        {
            if (c is >= '\u064B' and <= '\u0652' or '\u0670' or '\u0640') continue; // tashkeel and tatweel
            sb.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                'ؤ' => 'و',
                'ئ' => 'ي',
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                _ => c
            });
        }
        return sb.ToString();
    }

    public static string NormalizeAll(params string?[] parts) =>
        string.Join('\n', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize));
}
