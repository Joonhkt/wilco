using Entities.Models;

namespace Entities.Services;

/// <summary>Colour of a host in the load card: a slot of the categorical palette, or "others" beyond.</summary>
/// <param name="Node">Node name.</param>
/// <param name="Slot">Slot 0..<see cref="NodeLoadSegments.Slots" />-1, or -1 (grouped under "others").</param>
public sealed record HostColor(string Node, int Slot);

/// <summary>Share of a host in the total bar.</summary>
/// <param name="Node">Node, or null for the "other hosts" segment.</param>
/// <param name="Slot">Colour (see <see cref="HostColor" />).</param>
/// <param name="Width">Length of the segment, in thousandths of the bar (the segments add up exactly to <see cref="LoadBar.Width" />).</param>
/// <param name="Share">Share of the host in the datacenter measurement (0..1).</param>
/// <param name="Value">Own measurement of the host (fraction of its capacity, 0..1).</param>
public sealed record LoadSegment(string? Node, int Slot, int Width, double Share, double Value);

/// <summary>Total bar: its value, its length in thousandths, its per-host segments and the maximum of the period (dotted), never below the value.</summary>
public sealed record LoadBar(double Value, int Width, IReadOnlyList<LoadSegment> Segments, double? Peak);

/// <summary>
///     Pure core of the load card of a datacenter: colour of each host (stable, by name order, offline included: a node that
///     goes down does not repaint the others), and total bars segmented by host. CPU weighted by cores, RAM in bytes; an offline
///     host does not count. Lengths in thousandths rounded by largest remainder, so that the segments land exactly on the total.
/// </summary>
public static class NodeLoadSegments
{
    /// <summary>Distinct colours of the categorical palette; beyond, the following hosts share the "others" colour.</summary>
    public const int Slots = 8;

    /// <summary>Colour of each host, in display order (name).</summary>
    public static IReadOnlyList<HostColor> Colors(IEnumerable<NodeSummary> nodes) =>
        nodes.Select(n => n.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select((name, i) => new HostColor(name, i < Slots ? i : -1)).ToList();

    /// <summary>
    ///     CPU of the total: the bar is worth the instantaneous load weighted by cores, each host takes its share of cores × load; the
    ///     maximum of the datacenter over the period (<paramref name="clusterPeak" />, taken from the aggregated series: the node maxima do not
    ///     fall at the same instant) extends it as a dotted line, like any "max 24 h" bar (UsagePeak).
    /// </summary>
    public static LoadBar Cpu(IReadOnlyList<NodeSummary> nodes, double? clusterPeak)
    {
        var online = nodes.Where(n => n.Online).ToList();
        var cores = online.Sum(n => n.CpuCores);
        var value = Math.Clamp(cores == 0 ? 0 : online.Sum(n => n.CpuUsage * n.CpuCores) / cores, 0, 1);
        var weights = online.ToDictionary(n => n.Name, n => Math.Max(0, n.CpuUsage) * n.CpuCores, StringComparer.Ordinal);
        return Build(nodes, value, weights, n => Math.Clamp(n.CpuUsage, 0, 1), UsagePeak.Shown(clusterPeak, value));
    }

    /// <summary>
    ///     RAM of the total: the bar is worth the RAM used now over the RAM of the online hosts, each host takes its bytes; the
    ///     maximum of the datacenter over the period (<paramref name="clusterPeak" />) extends the bar as a dotted line.
    /// </summary>
    public static LoadBar Ram(IReadOnlyList<NodeSummary> nodes, double? clusterPeak)
    {
        var online = nodes.Where(n => n.Online).ToList();
        var total = online.Sum(n => n.MemTotal);
        var value = total <= 0 ? 0 : Math.Clamp((double)online.Sum(n => n.MemUsed) / total, 0, 1);
        var weights = online.ToDictionary(n => n.Name, n => (double)Math.Max(0, n.MemUsed), StringComparer.Ordinal);
        return Build(nodes, value, weights, n => DisplayFormat.Ratio(n.MemUsed, n.MemTotal), clusterPeak is null ? null : UsagePeak.Shown(clusterPeak, value));
    }

    /// <summary>
    ///     Largest remainder rounding: positive values spread over <paramref name="total" /> units, which add up exactly to
    ///     <paramref name="total" /> (on equal remainders, input order decides). All 0 if the weights are zero.
    /// </summary>
    public static IReadOnlyList<int> Apportion(IReadOnlyList<double> weights, int total)
    {
        var sum = weights.Sum(w => Math.Max(0, w));
        if (total <= 0 || sum <= 0)
            return weights.Select(_ => 0).ToList();

        var exact = weights.Select(w => Math.Max(0, w) / sum * total).ToList();
        var result = exact.Select(e => (int)Math.Floor(e)).ToArray();
        var left = total - result.Sum();
        foreach (var index in exact.Select((e, i) => (Remainder: e - Math.Floor(e), Index: i)).OrderByDescending(x => x.Remainder).ThenBy(x => x.Index)
                     .Take(left).Select(x => x.Index))
            result[index]++;
        return result;
    }

    private static LoadBar Build(IReadOnlyList<NodeSummary> nodes, double value, IReadOnlyDictionary<string, double> weights,
        Func<NodeSummary, double> ownValue, double? peak)
    {
        var colors = Colors(nodes);
        var byName = nodes.GroupBy(n => n.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Coloured hosts, in order, then an "others" segment for those beyond the palette.
        var parts = new List<(string? Node, int Slot, double Weight, double Own)>();
        foreach (var color in colors.Where(c => c.Slot >= 0 && weights.ContainsKey(c.Node)))
            parts.Add((color.Node, color.Slot, weights[color.Node], ownValue(byName[color.Node])));
        var others = colors.Where(c => c.Slot < 0 && weights.ContainsKey(c.Node)).ToList();
        if (others.Count > 0)
            parts.Add((null, -1, others.Sum(c => weights[c.Node]), others.Average(c => ownValue(byName[c.Node]))));

        var width = (int)Math.Round(value * 1000, MidpointRounding.AwayFromZero);
        var sum = parts.Sum(p => p.Weight);
        var widths = Apportion(parts.Select(p => p.Weight).ToList(), width);
        var segments = parts.Select((p, i) => new LoadSegment(p.Node, p.Slot, widths[i], sum <= 0 ? 0 : p.Weight / sum, p.Own))
            .Where(s => s.Share > 0 || s.Width > 0).ToList();
        // Without a known share (no online host with a measurement), the bar keeps its length: the interface draws it in a single colour.
        return new LoadBar(value, width, segments, peak);
    }
}
