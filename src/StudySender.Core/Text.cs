using System.Globalization;
using System.Text;

namespace StudySender.Core;

public static class Text
{
    /// <summary>Bez diakritiky a veľkých písmen (Unicode NFD, odstrániť nespacing marks, lowercase).</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}

public static class AeRules
{
    public const int MaxLength = 16;

    /// <summary>AE Title: 1–16 znakov ASCII, bez spätnej lomky a riadiacich znakov.</summary>
    public static bool IsValid(string? ae)
    {
        if (string.IsNullOrEmpty(ae) || ae.Length > MaxLength) return false;
        foreach (var c in ae)
            if (c < 0x20 || c > 0x7E || c == '\\') return false;
        return true;
    }

    public static bool IsValidPort(int? port) => port is >= 1 and <= 65535;
}
