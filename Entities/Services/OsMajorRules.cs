using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     System of a machine reduced to "family + major version" for the "OS" filter of the Vulnerabilities report: "Debian 12",
///     "Windows Server 2022", "Proxmox VE 9". Never a build or a minor version (12.7 becomes 12); Ubuntu, Alpine and openSUSE Leap
///     keep two numbers (24.04), that is their version. Pure core, tested.
/// </summary>
public static partial class OsMajorRules
{
    /// <summary>Value of the address ("?os=") of machines whose system is not read.</summary>
    public const string Unknown = "?";

    [GeneratedRegex(@"^(?<name>.*?)[\s]+v?(?<ver>\d+(?:\.\d+)*)(?<r2>\s+R2\b)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    /// <summary>"Debian GNU/Linux 12 (bookworm)" → "Debian 12"; null when the system is not read.</summary>
    public static string? Label(string? osName)
    {
        var text = (osName ?? "").Trim();
        if (text.IndexOf(" (", StringComparison.Ordinal) is > 0 and var cut)
            text = text[..cut];
        text = text.Replace(" GNU/Linux", "", StringComparison.OrdinalIgnoreCase).Replace("Microsoft ", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (text.Length == 0)
            return null;
        // Name read in the guest: bounded before the regex (lazy group followed by spaces, polynomial backtracking).
        var match = VersionPattern().Match(text.Length <= 200 ? text : text[..200]);
        if (!match.Success)
            return text;
        var name = match.Groups["name"].Value.Trim();
        var parts = match.Groups["ver"].Value.Split('.');
        var keep = name.Contains("Ubuntu", StringComparison.OrdinalIgnoreCase) || name.Contains("Alpine", StringComparison.OrdinalIgnoreCase)
                   || name.Contains("Leap", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        var version = string.Join('.', parts.Take(keep));
        return $"{name} {version}{(match.Groups["r2"].Success ? " R2" : "")}";
    }

    /// <summary>Systems present with their number of machines, sorted ("Debian 12", "Debian 13", "Windows Server 2022"…); unknown ones last.</summary>
    public static IReadOnlyList<(string Value, int Count)> Options(IEnumerable<string?> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        var list = labels.ToList();
        var named = list.Where(l => l is not null).GroupBy(l => l!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase))
            .Select(g => (g.Key, g.Count()));
        var unknown = list.Count(l => l is null);
        return [.. named, .. unknown > 0 ? [(Unknown, unknown)] : Array.Empty<(string, int)>()];
    }

    /// <summary>Separator of systems in the address ("?os=Debian 12,Ubuntu 24.04").</summary>
    public const char Separator = ',';

    /// <summary>"?os=" as a set of systems: a single one (old link) or several separated by commas; empty = no filter.</summary>
    public static IReadOnlySet<string> Parse(string? filter) =>
        (filter ?? "").Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>Set of systems as "?os=" (sorted, for a stable address); null when nothing is checked.</summary>
    public static string? Format(IEnumerable<string> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var list = selected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return list.Count == 0 ? null : string.Join(Separator, list);
    }

    /// <summary>The machine is kept by the "?os=" filter: empty, all; "?", system not read; otherwise its label; several values, the union.</summary>
    public static bool Matches(string? filter, string? label)
    {
        if (string.IsNullOrEmpty(filter))
            return true;
        var wanted = Parse(filter);
        return wanted.Count == 0 || (label is null ? wanted.Contains(Unknown) : wanted.Contains(label));
    }

    /// <summary>
    ///     The filter choices with the systems of the address: an "?os=" that matches no choice (system gone, old link) is added at the
    ///     end with zero machines, so that the active filter stays visible and can be left.
    /// </summary>
    public static IReadOnlyList<(string Value, int Count)> WithCurrent(IReadOnlyList<(string Value, int Count)> options, string? filter)
    {
        ArgumentNullException.ThrowIfNull(options);
        var missing = Parse(filter).Where(f => !options.Any(o => string.Equals(o.Value, f, StringComparison.Ordinal))).ToList();
        return missing.Count == 0 ? options : [.. options, .. missing.Select(m => (m, 0))];
    }
}
