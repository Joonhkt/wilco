using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Arc of the ring of a block (summary view of Health): its severity, the length of the stroke and its offset along the circle
///     (<c>stroke-dasharray</c> and <c>stroke-dashoffset</c> of an SVG circle starting from the top).
/// </summary>
public sealed record HealthRingArc(HealthSeverity Severity, double Length, double DashOffset);

/// <summary>
///     Core of the Health page: ring of each block (points per severity), "To handle first" points of the summary view, and default-checked
///     checkbox filters of the list view (severities, families).
/// </summary>
public static class HealthOverview
{
    /// <summary>
    ///     HTML anchor of a Health point ("points to see" link of a datacenter to its detail): "pt-" and an FNV-1a hash of its key, stable
    ///     from one run to the next and safe in an id; null without a key.
    /// </summary>
    public static string? Anchor(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return null;
        var hash = 2166136261u;
        foreach (var c in key)
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return "pt-" + hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     "Points to check" of a block, the single rule of Health, of the card and of a datacenter sheet: each alert and each warning as Health
    ///     writes them (one per node, without grouping), alerts first; information items are not among them.
    /// </summary>
    public static IReadOnlyList<HealthFindingDto> Points(IEnumerable<HealthFindingDto> findings) =>
    [
        .. findings.Where(f => f.Severity is HealthSeverity.Critical or HealthSeverity.Warning)
            .OrderBy(f => f.Severity == HealthSeverity.Critical ? 0 : 1)
    ];

    /// <summary>
    ///     The last result has a block for this datacenter: without a block (added since the last check, new installation), neither "OK" nor
    ///     "all good", Health has not seen it yet.
    /// </summary>
    public static bool Checked(IEnumerable<HealthSectionDto> sections, string datacenterId) =>
        sections.Any(s => s.Kind == HealthSectionKind.Datacenter && string.Equals(s.Id, datacenterId, StringComparison.Ordinal));

    /// <summary>Number of points to check of a datacenter's block in the last result (<see cref="Points" />), 0 without a block.</summary>
    public static int PointCount(IEnumerable<HealthSectionDto> sections, string datacenterId) =>
        sections.Where(s => s.Kind == HealthSectionKind.Datacenter && string.Equals(s.Id, datacenterId, StringComparison.Ordinal))
            .Sum(s => s.Critical + s.Warnings);

    /// <summary>
    ///     Time of a datacenter's counts: that of its block (run again alone since the full check), otherwise that of the last full check.
    /// </summary>
    public static DateTimeOffset CheckedAt(HealthReportDto report, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(report);
        var block = report.Sections.Where(s => s.Kind == HealthSectionKind.Datacenter && string.Equals(s.Id, datacenterId, StringComparison.Ordinal))
            .Select(s => s.FinishedAt).DefaultIfEmpty().Max();
        return block == default ? report.CheckedAt : block;
    }

    /// <summary>
    ///     Arcs of the ring of a block, critical then warnings then information, each with the share of its points on the circumference; a gap
    ///     of <paramref name="gap" /> separates them when there are several (an arc too short for the gap keeps half its share). No arc without
    ///     a point.
    /// </summary>
    public static IReadOnlyList<HealthRingArc> RingArcs(int critical, int warnings, int infos, double circumference, double gap)
    {
        (HealthSeverity Severity, int Count)[] parts =
        [
            (HealthSeverity.Critical, Math.Max(0, critical)),
            (HealthSeverity.Warning, Math.Max(0, warnings)),
            (HealthSeverity.Info, Math.Max(0, infos))
        ];
        var shown = parts.Where(p => p.Count > 0).ToList();
        var total = shown.Sum(p => p.Count);
        if (total == 0 || circumference <= 0)
            return [];

        var spacing = shown.Count > 1 ? Math.Max(0, gap) : 0;
        var arcs = new List<HealthRingArc>(shown.Count);
        var start = 0.0;
        foreach (var (severity, count) in shown)
        {
            var share = count * circumference / total;
            arcs.Add(new HealthRingArc(severity, Math.Max(share - spacing, share / 2), start == 0 ? 0 : -start));
            start += share;
        }

        return arcs;
    }

    /// <summary>
    ///     The order of the Health points, the only one: from most to least serious, then production points (<paramref name="production" />)
    ///     before the Lab, then datacenter, then family. That of the Health page, of the API and of MCP.
    /// </summary>
    public static IReadOnlyList<T> Order<T>(IEnumerable<T> items, Func<T, HealthFindingDto> finding, Func<T, bool>? production = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(finding);
        return
        [
            .. items.OrderByDescending(x => finding(x).Severity)
                .ThenBy(x => production?.Invoke(x) == true ? 0 : 1)
                .ThenBy(x => finding(x).DatacenterName, StringComparer.Ordinal)
                .ThenBy(x => finding(x).Category, StringComparer.Ordinal)
        ];
    }

    /// <summary>Points sorted in <see cref="Order{T}" />.</summary>
    public static IReadOnlyList<HealthFindingDto> Order(IEnumerable<HealthFindingDto> findings, Func<HealthFindingDto, bool>? production = null) =>
        Order(findings, f => f, production);

    /// <summary>"To handle first" points: the first <paramref name="count" /> in <see cref="Order{T}" />.</summary>
    public static IReadOnlyList<HealthFindingDto> Priorities(IEnumerable<HealthFindingDto> findings, int count, Func<HealthFindingDto, bool>? production = null)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return [.. Order(findings, production).Take(Math.Max(0, count))];
    }

    /// <summary>
    ///     Full list below "To handle first": the points not already in it (the list no longer repeats the head), in the order received.
    /// </summary>
    public static IReadOnlyList<HealthFindingDto> Rest(IEnumerable<HealthFindingDto> findings, IReadOnlyCollection<HealthFindingDto> priorities)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(priorities);
        var shown = new HashSet<HealthFindingDto>(priorities, ReferenceEqualityComparer.Instance);
        return findings.Where(f => !shown.Contains(f)).ToList();
    }

    /// <summary>
    ///     Click on a box of a filter checked by default (severities and families of the list view): a checked box retains its value, and an
    ///     empty selection retains them all (<see cref="SelectionRules.Matches{TValue}" />). Unchecking removes the value (from all, if nothing
    ///     was filtered), checking puts it back; checking everything again means filtering nothing. The last checked box cannot be unchecked:
    ///     the filter never empties the list by itself.
    /// </summary>
    /// <param name="selected">Retained values (empty: all).</param>
    /// <param name="value">Value of the clicked box.</param>
    /// <param name="options">Offered values.</param>
    public static IReadOnlySet<TValue> ToggleChecked<TValue>(IReadOnlySet<TValue> selected, TValue value, IEnumerable<TValue> options)
        where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(options);
        var proposed = new HashSet<TValue>(options);
        if (IsLastChecked(selected, value, proposed))
            return selected;

        var retained = selected.Count == 0 ? new HashSet<TValue>(proposed) : new HashSet<TValue>(selected);
        if (!retained.Remove(value))
            retained.Add(value);
        return proposed.IsSubsetOf(retained) ? new HashSet<TValue>() : retained;
    }

    /// <summary>The box is the only one checked among those offered: greyed out, it cannot be unchecked (the filter never empties the list).</summary>
    public static bool IsLastChecked<TValue>(IReadOnlySet<TValue> selected, TValue value, IEnumerable<TValue> options) where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(options);
        var proposed = options as IReadOnlySet<TValue> ?? new HashSet<TValue>(options);
        if (!proposed.Contains(value) || !SelectionRules.Matches(selected, value))
            return false;
        return (selected.Count == 0 ? proposed.Count : proposed.Count(selected.Contains)) == 1;
    }

    /// <summary>Severity of an address ("?severity=critical", counter of the To handle widget); null for an absent or unknown value.</summary>
    public static HealthSeverity? ParseSeverity(string? value) => value switch
    {
        "critical" => HealthSeverity.Critical,
        "warning" => HealthSeverity.Warning,
        "info" => HealthSeverity.Info,
        _ => null
    };

    /// <summary>
    ///     Severity filter of a page opened through an address: "?severity=…" sets its filter (retained in <c>fromAddress</c>), the next address
    ///     without a severity clears it if it came from the address; a filter that the person changed by hand is never touched.
    /// </summary>
    public static (IReadOnlySet<HealthSeverity> Filter, IReadOnlySet<HealthSeverity>? FromAddress) AddressFilter(string? severity, IReadOnlySet<HealthSeverity> current,
        IReadOnlySet<HealthSeverity>? fromAddress)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (ParseSeverity(severity) is { } parsed)
        {
            var set = new HashSet<HealthSeverity> { parsed };
            return (set, set);
        }

        return ReferenceEquals(current, fromAddress) ? (new HashSet<HealthSeverity>(), null) : (current, null);
    }

    /// <summary>Link to the Health list filtered on a severity (counters of the To handle widget).</summary>
    public static string SeverityLink(HealthSeverity severity) => $"/health?view=list&severity={severity.ToString().ToLowerInvariant()}";

    /// <summary>
    ///     Button of a counter ("Show only critical ones"): retains only this severity, or removes the filter if it already retained only it.
    /// </summary>
    public static IReadOnlySet<HealthSeverity> ShowOnly(IReadOnlySet<HealthSeverity> selected, HealthSeverity severity)
    {
        ArgumentNullException.ThrowIfNull(selected);
        return IsOnly(selected, severity) ? new HashSet<HealthSeverity>() : new HashSet<HealthSeverity> { severity };
    }

    /// <summary>
    ///     Block (datacenter or PBS server) of each point, by its stable key: the points of <see cref="HealthReportDto.Findings" /> are copies
    ///     of those of the blocks (read from JSON), equal by key but not by value (distinct item lists).
    /// </summary>
    public static IReadOnlyDictionary<string, string> SectionsByKey(HealthReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in report.Sections)
            foreach (var finding in section.Findings)
                if (finding.Key is { } key)
                    index.TryAdd(key, section.Id);
        return index;
    }

    /// <summary>Kind of block (datacenter or PBS) of each point, by its stable key: used to read the right target (<c>/datacenters</c> or <c>/pbs</c>).</summary>
    public static IReadOnlyDictionary<string, EndpointKind> KindsByKey(HealthReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var index = new Dictionary<string, EndpointKind>(StringComparer.Ordinal);
        foreach (var section in report.Sections)
            foreach (var finding in section.Findings)
                if (finding.Key is { } key)
                    index.TryAdd(key, section.Kind == HealthSectionKind.Pbs ? EndpointKind.Pbs : EndpointKind.Pve);
        return index;
    }

    /// <summary>The filter retains only this severity (counter button pressed).</summary>
    public static bool IsOnly(IReadOnlySet<HealthSeverity> selected, HealthSeverity severity)
    {
        ArgumentNullException.ThrowIfNull(selected);
        return selected.Count == 1 && selected.Contains(severity);
    }
}
