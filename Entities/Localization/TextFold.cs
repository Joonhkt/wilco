using System.Globalization;
using System.Text;

namespace Entities.Localization;

/// <summary>Accents removed, case- and accent-insensitive comparison, identifiers (slugs): shared pure core, tested.</summary>
public static class TextFold
{
    /// <summary>Accents removed, case kept: "Win Sérver" → "Win Server" (letters without a decomposition, "Æ", remain).</summary>
    public static string Strip(string? text)
    {
        var decomposed = (text ?? "").Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                plain.Append(c);
        return plain.ToString();
    }

    /// <summary>Lowercase without accents: case- and accent-insensitive search and sort ("Équipe NORD" → "equipe nord").</summary>
    public static string Fold(string? text) => Strip(text).ToLowerInvariant();

    /// <summary>
    ///     Identifier: ASCII lowercase without accents and digits, everything else becomes a single "-", with no dash at the edges
    ///     ("Ops Été / Hiver" → "ops-ete-hiver"); empty if nothing is left.
    /// </summary>
    public static string Slug(string? text)
    {
        var slug = new StringBuilder();
        foreach (var c in Strip(text))
        {
            if (char.IsAsciiLetterOrDigit(c))
                slug.Append(char.ToLowerInvariant(c));
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }

        return slug.ToString().TrimEnd('-');
    }
}
