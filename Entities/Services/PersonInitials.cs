using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Initials of a person (pure core), the same everywhere: pills, avatars, tasks, lab, names of lab VMs. Two letters:
///     first letter of the first and last word ("Julie Martin" → "JM", "Karim Ben Ali" → "KA", "sophie.martin@example.com"
///     → "SM"); a single word: its first two letters ("sophie" → "SO"), or the first of each part if it is compound
///     ("Jean-Marc" → "JM"); "?" without a letter. The domain ("WILCO\karim") and the address ("@example.com") are ignored.
/// </summary>
public static class PersonInitials
{
    private static readonly CultureInfo _French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>The two initials, in uppercase; "?" for an empty name or one without a letter.</summary>
    public static string Of(string? name)
    {
        var text = (name ?? "").Trim();
        var slash = text.LastIndexOf('\\');
        if (slash >= 0)
            text = text[(slash + 1)..];
        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at > 0)
            text = text[..at];

        var words = text.Split([' ', '.', '_', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsLetter)).ToList();
        var letters = words.Count switch
        {
            0 => "",
            1 => Single(words[0]),
            _ => string.Concat(First(words[0]), First(words[^1]))
        };
        return letters.Length == 0 ? "?" : letters.ToUpper(_French);
    }

    /// <summary>A single word: the first letter of its first two parts if it is compound ("Jean-Marc"), otherwise its first two letters.</summary>
    private static string Single(string word)
    {
        var parts = word.Split(['-', '\''], StringSplitOptions.RemoveEmptyEntries).Where(p => p.Any(char.IsLetter)).ToList();
        return parts.Count >= 2
            ? string.Concat(First(parts[0]), First(parts[1]))
            : new string([.. word.Where(char.IsLetter).Take(2)]);
    }

    private static char First(string word) => word.First(char.IsLetter);
}
