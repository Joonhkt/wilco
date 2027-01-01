using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>Small text rules shared by the pages and the forms.</summary>
public static partial class TextRules
{
    /// <summary>Length of a typed search (help, web links): beyond it, the input is refused by the field and cut on the server side.</summary>
    public const int MaxSearchLength = 200;

    /// <summary>Typed search cut at <see cref="MaxSearchLength" /> (without cutting a surrogate pair); null stays null.</summary>
    public static string? Search(string? query) =>
        query is null || query.Length <= MaxSearchLength ? query : query[..SafeCut(query, MaxSearchLength)];

    /// <summary>
    ///     Text that a PostgreSQL database always accepts: U+0000 (refused by the text type) and half surrogate pairs (refused by
    ///     strict UTF-8 encoding) replaced by U+FFFD; the rest unchanged. Null stays null.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static string? Storable(string? value)
    {
        if (value is null || !NeedsCleaning(value))
            return value;
        var cleaned = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                cleaned.Append(c).Append(value[++i]);
                continue;
            }

            cleaned.Append(c == '\0' || char.IsSurrogate(c) ? '\uFFFD' : c);
        }

        return cleaned.ToString();
    }

    private static bool NeedsCleaning(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\0' || char.IsLowSurrogate(c))
                return true;
            if (!char.IsHighSurrogate(c))
                continue;
            if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                return true;
            i++;
        }

        return false;
    }

    /// <summary>
    ///     Address to show or to write in a log: without its account ("user:password@"), its query nor its fragment, where a token may be. Works on
    ///     the text: an address with parameters ("app-{{version}}.tgz") keeps them.
    /// </summary>
    public static string ShownAddress(string? url)
    {
        var text = (url ?? "").Trim();
        var end = text.IndexOfAny(['?', '#']);
        if (end >= 0)
            text = text[..end];
        var start = text.IndexOf("://", StringComparison.Ordinal);
        start = start < 0 ? 0 : start + 3;
        var path = text.IndexOf('/', start);
        var account = text[start..(path < 0 ? text.Length : path)].LastIndexOf('@');
        return account < 0 ? text : text[..start] + text[(start + account + 1)..];
    }

    /// <summary>Text cut at <paramref name="max" /> characters without splitting a surrogate pair (the last complete character).</summary>
    public static int SafeCut(string value, int max) =>
        max > 0 && max < value.Length && char.IsHighSurrogate(value[max - 1]) && char.IsLowSurrogate(value[max]) ? max - 1 : Math.Min(max, value.Length);

    /// <summary>Optional field: empty or spaces only → null (not set), otherwise the text without the surrounding spaces.</summary>
    public static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>First letter in uppercase (start of a tooltip or of a state: "running" → "Running").</summary>
    public static string Capitalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    /// <summary>First name of a display name (first word): "Marc Dupuis" → "Marc"; an empty name stays as is.</summary>
    public static string FirstName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
    }

    /// <summary>Values of a comma-separated list ("a, b,,c" → a, b, c): without surrounding spaces, without empty values.</summary>
    public static string[] CommaList(string? text) => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Text cut at the last whole word fitting in <paramref name="max" /> characters, followed by "…" (never a cut word).</summary>
    public static string CutAtWord(string value, int max)
    {
        if (value.Length <= max)
            return value;
        var end = value.LastIndexOf(' ', max);
        return value[..(end > 0 ? end : SafeCut(value, max))].TrimEnd(',', ';', ':', '.', ' ') + "…";
    }

    /// <summary>Text cut at <paramref name="max" /> characters at most, without a cut mark nor half a surrogate pair (refused by the database).</summary>
    public static string Cut(string value, int max) => value.Length <= max ? value : value[..SafeCut(value, max)];

    /// <summary>SHA-256 hash of a text (UTF-8), in lowercase hexadecimal (64 characters).</summary>
    public static string Sha256Hex(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    /// <summary>Like <see cref="Cut" />, null staying null (optional column bounded in the database).</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static string? CutOrNull(string? value, int max) => value is null ? null : Cut(value, max);

    /// <summary>Run of spaces, tabs or newlines (to be reduced to a single space, or removed).</summary>
    [GeneratedRegex(@"\s+")]
    public static partial Regex Spaces();
}
