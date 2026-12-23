using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Number of an operation (docs/numeros.md): object function datacenter . YY month-hex - no., for example 11131.26A-42 (VM
///     rebooted on datacenter 1, 42nd operation of October 2026). Given at launch, never changed. Pure core: formatting and parsing.
/// </summary>
public readonly partial record struct OperationNumber(OperationCode Code, int Datacenter, int Year, int Month, int Sequence)
{
    /// <summary>Maximum stored length (table columns).</summary>
    public const int MaxLength = 32;

    /// <summary>Key of a month's counter ("2026-10"), one row per month.</summary>
    public static string CounterKey(int year, int month) => string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}");

    /// <summary>Full number: "11131.26A-42".</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Code}{Datacenter}.{Short}");

    /// <summary>Short form, the one said aloud: "26A-42".</summary>
    public string Short => string.Create(CultureInfo.InvariantCulture, $"{Year % 100:00}{Month:X}-{Sequence}");

    /// <summary>Local time of a timestamp (the month of the number is read there, never from a second reading of the clock).</summary>
    public static DateTimeOffset LocalOf(DateTimeOffset timestamp, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(timestamp, zone);

    /// <summary>Number of an operation started at <paramref name="localNow" /> (local time): the year on 2 digits and the month.</summary>
    public static OperationNumber Create(OperationCode code, int datacenter, DateTimeOffset localNow, int sequence) =>
        new(code, Math.Max(0, datacenter), localNow.Year % 100, localNow.Month, sequence);

    /// <summary>Reads a full number ("11131.26A-42", month in upper or lower case); false otherwise.</summary>
    public static bool TryParse(string? text, out OperationNumber number)
    {
        number = default;
        var match = text is null ? null : FullPattern().Match(text.Trim());
        if (match is not { Success: true })
            return false;
        number = new OperationNumber(new OperationCode(Int(match.Groups["obj"].Value), Int(match.Groups["fn"].Value)), Int(match.Groups["dc"].Value),
            Int(match.Groups["yy"].Value), Convert.ToInt32(match.Groups["mm"].Value, 16), Int(match.Groups["n"].Value));
        return number.Sequence > 0;
    }

    /// <summary>
    ///     Search for an operation in typed text: the full number ("11131.26A-42") or its short form, any case, space or dash
    ///     ("26a-42", "26A 42", "26A42"); null for any other text, including a lone number ("26942" remains a searched VMID).
    ///     The result, normalized ("26A-42"), is the stored short form, or the full number (with its dot).
    /// </summary>
    public static string? SearchKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        if (TryParse(trimmed, out var full))
            return full.ToString();
        var match = ShortPattern().Match(trimmed);
        if (!match.Success || Int(match.Groups["n"].Value) <= 0)
            return null;
        var month = match.Groups["mm"].Value;
        // Without a dash or space, only a month written as a letter (A, B, C) separates the year from the number without ambiguity.
        if (match.Groups["sep"].Length == 0 && char.IsDigit(month[0]))
            return null;
        return string.Create(CultureInfo.InvariantCulture, $"{match.Groups["yy"].Value}{month.ToUpperInvariant()}-{Int(match.Groups["n"].Value)}");
    }

    /// <summary>
    ///     A lone number of 3 to 9 digits ("12345") can also be the end of an operation number ("26B-12345"): LIKE pattern of its short
    ///     form ("%-22996"); null for any other text. Added to the usual search (a VMID is always searched), it does not replace it.
    /// </summary>
    public static string? SequenceLikePattern(string? text)
    {
        var trimmed = text?.Trim();
        return trimmed is { Length: >= 3 and <= 9 } && trimmed.All(char.IsAsciiDigit) && Int(trimmed) > 0
            ? string.Create(CultureInfo.InvariantCulture, $"%-{Int(trimmed)}")
            : null;
    }

    /// <summary>True if the stored short form ("26B-12345") ends with the lone number typed (see <see cref="SequenceLikePattern" />).</summary>
    public static bool MatchesSequence(string? stored, string? text) =>
        SequenceLikePattern(text) is { } pattern && ShortOf(stored) is { } shortForm && shortForm.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase);

    /// <summary>Page of an operation for typed text ("26a 42" gives "/operations/26A-42"); null if the text is not a number (Enter in the Tasks search).</summary>
    public static string? PagePath(string? text) =>
        SearchKey(text) is { } key ? $"/operations/{Uri.EscapeDataString(ShortOf(key) ?? key)}" : null;

    /// <summary>True if the key of <see cref="SearchKey" /> is a full number (otherwise the short form).</summary>
    public static bool IsFullKey(string key) => key.Contains('.', StringComparison.Ordinal);

    /// <summary>Sort key of a number: year, month, then no. (26A-5 before 26A-42, 269-99 before 26A-1); -1 without a readable number.</summary>
    public static long SortKey(string? stored) =>
        TryParse(stored, out var number) ? (number.Year * 100L + number.Month) * 1_000_000_000L + number.Sequence : -1;

    /// <summary>True if <paramref name="stored" /> (full number) matches the key of <see cref="SearchKey" />.</summary>
    public static bool Matches(string? stored, string key) =>
        stored is not null && (stored.Equals(key, StringComparison.OrdinalIgnoreCase) || stored.EndsWith("." + key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Short form of a stored number ("26A-42"), or the text as is if it cannot be read.</summary>
    public static string? ShortOf(string? stored) => TryParse(stored, out var number) ? number.Short : stored;

    private static int Int(string digits) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

    [GeneratedRegex(@"^(?<obj>[1-9]\d)(?<fn>[1-9]\d)(?<dc>\d{1,6})\.(?<yy>\d{2})(?<mm>[1-9A-Ca-c])-(?<n>\d{1,9})$", RegexOptions.CultureInvariant)]
    private static partial Regex FullPattern();

    [GeneratedRegex(@"^(?<yy>\d{2})(?<mm>[1-9A-Ca-c])(?<sep>\s*-\s*|\s+)?(?<n>\d{1,9})$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortPattern();
}
