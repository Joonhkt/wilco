namespace Entities.Localization;

/// <summary>Recipients sharing a language: a single sending for them, written in that language.</summary>
public sealed record LanguageGroup(string Language, IReadOnlyList<string> Recipients);

/// <summary>
///     Language of each recipient of a sending: the one chosen by the person in My account, otherwise the default
///     language from Settings. An address without an account, or without a choice, receives the default language.
/// </summary>
public static class RecipientLanguages
{
    /// <summary>Language of an address: its choice (addresses in lowercase), otherwise the default language.</summary>
    public static string Of(string? recipient, IReadOnlyDictionary<string, string> chosen, string? fallback)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        var key = recipient?.Trim().ToLowerInvariant();
        return Languages.Effective(key is null ? null : chosen.GetValueOrDefault(key), fallback);
    }

    /// <summary>
    ///     A sending to several addresses, split by language: the addresses keep their spelling and order, the languages the order of their
    ///     first address; a duplicate address is kept only once.
    /// </summary>
    public static IReadOnlyList<LanguageGroup> Group(IEnumerable<string> recipients, IReadOnlyDictionary<string, string> chosen, string? fallback)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        var groups = new List<(string Language, List<string> Recipients)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var recipient in recipients)
        {
            var address = recipient.Trim();
            if (address.Length == 0 || !seen.Add(address))
                continue;
            var language = Of(address, chosen, fallback);
            var index = groups.FindIndex(g => g.Language == language);
            if (index < 0)
                groups.Add((language, [address]));
            else
                groups[index].Recipients.Add(address);
        }

        return [.. groups.Select(g => new LanguageGroup(g.Language, g.Recipients))];
    }
}
