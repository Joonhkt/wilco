using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Name borne by several VMs of the same datacenter (Health), the VMs by number.</summary>
public sealed record DuplicateGuestName(string Name, IReadOnlyList<GuestSummary> Guests)
{
    /// <summary>Fewer than 2 non-template VMs under this name (a template and its VM, two copies of a template): a remark, not a warning.</summary>
    public bool Remark => Guests.Count(g => !g.IsTemplate) < 2;
}

/// <summary>
///     Health "same name" (pure core, tested): VMs and containers of a datacenter that bear the same name (case and spaces ignored), to be
///     renamed so as not to mistake one VM for another. Empty names ignored. VMs in series: the next free name after a name
///     ("web-01" → "web-02", the counter width kept; "web" → "web-02"), for New VM (after the last one created), Clone
///     (after the source) and a name already taken; same case-insensitive comparison.
/// </summary>
public static partial class GuestNameRules
{
    public static IReadOnlyList<DuplicateGuestName> Duplicates(IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Where(g => !string.IsNullOrWhiteSpace(g.Name))
            .GroupBy(g => g.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.DistinctBy(x => x.VmId).OrderBy(x => x.VmId).ToList())
            .Where(g => g.Count > 1)
            .Select(g => new DuplicateGuestName(g[0].Name.Trim(), g))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Next free name after <paramref name="name" /> among <paramref name="used" />; empty: empty.</summary>
    public static string Next(string? name, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            return "";
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var match = Counter().Match(trimmed);
        var (stem, number, width) = match.Success && long.TryParse(match.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? (trimmed[..match.Groups["n"].Index], n, match.Groups["n"].Length)
            : (trimmed + "-", 1L, 2);
        for (var next = number + 1; next < number + 10_000; next++)
        {
            var candidate = stem + next.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
            if (!taken.Contains(candidate))
                return candidate;
        }

        return trimmed;
    }

    /// <summary>
    ///     Name suggested to a clone: for a template, its name without the "tpl-" prefix ("tpl-alma9" → "alma9", the next free one if taken),
    ///     never "tpl-alma10"; for a VM, the next free one (<see cref="Next" />).
    /// </summary>
    public static string CloneName(string? name, bool isTemplate, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var trimmed = (name ?? "").Trim();
        if (!isTemplate)
            return Next(trimmed, used);
        var stem = TemplatePrefix().Replace(trimmed, "");
        if (stem.Length == 0 || stem == trimmed)
            return Next(trimmed, used);
        return used.Contains(stem, StringComparer.OrdinalIgnoreCase) ? Next(stem, used) : stem;
    }

    /// <summary>
    ///     Free name suggested for a VM whose name is taken: its own followed by "-2", "-3"… ("web1" → "web1-2"), the first one absent from
    ///     <paramref name="used" />. The name itself is never returned; empty: empty.
    /// </summary>
    public static string FreeVariant(string? name, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            return "";
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var number = 2;
        while (taken.Contains($"{trimmed}-{number}"))
            number++;
        return $"{trimmed}-{number}";
    }

    /// <summary>
    ///     Name of a VM in series: as is if it ends with a counter ("web-01", "web-1"), otherwise with its own ("web" → "web-01"): the first
    ///     VM bears a number like the following ones ("web-01, web-02, web-03", not "web, web-02, web-03").
    /// </summary>
    public static string Numbered(string? name)
    {
        var trimmed = (name ?? "").Trim();
        return trimmed.Length == 0 || Counter().IsMatch(trimmed) ? trimmed : trimmed + "-01";
    }

    /// <summary>Name already taken: the next free one to suggest; null if it is free (or empty).</summary>
    public static string? Suggestion(string? name, IEnumerable<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var trimmed = (name ?? "").Trim();
        return trimmed.Length > 0 && used.Contains(trimmed, StringComparer.OrdinalIgnoreCase) ? Next(trimmed, used) : null;
    }

    /// <summary>Counter at the end of a name ("web-01", "node7"), 6 digits at most.</summary>
    [GeneratedRegex(@"(?<n>\d{1,6})$", RegexOptions.CultureInvariant)]
    private static partial Regex Counter();

    [GeneratedRegex(@"^(tpl|template|modele|modèle)[-_]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TemplatePrefix();
}
