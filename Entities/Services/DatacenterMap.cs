using Entities.Models;

namespace Entities.Services;

/// <summary>Level of an item of the datacenter map (tile of a node): normal, to watch, to handle.</summary>
public enum MapLevel
{
    Ok,
    Warning,
    Critical
}

/// <summary>
///     Datacenter map of the home page (pure core, tested): for each datacenter, the width of its card and the grid of its nodes,
///     the RAM of its online nodes, the health points that target each node and the level of its tile, and the PBS servers where it
///     backs up (dotted lines to the PBS banner).
/// </summary>
public static class DatacenterMap
{
    /// <summary>Maximum tile columns that count in the relative width of a datacenter card (<see cref="Weight" />).</summary>
    public const int MaxColumns = 3;

    /// <summary>Columns of the tile grid of a datacenter, for the width of its card: one per node, between 1 and <see cref="MaxColumns" />.</summary>
    public static int Columns(int nodes) => Math.Clamp(nodes, 1, MaxColumns);

    /// <summary>Maximum node tiles per row, when the card is wide.</summary>
    public const int MaxPerRow = 4;

    /// <summary>Name length above which the datacenter tiles are wider (the name stays whole, on one line).</summary>
    public const int LongNameLength = 10;

    /// <summary>The tile grid has twelve columns: each row (1, 2, 3, 4 or 6 tiles) splits it into equal parts.</summary>
    public const int GridColumns = 12;

    /// <summary>
    ///     Tiles of each row for <paramref name="nodes" /> nodes and at most <paramref name="perRow" /> per row: rows of nearly
    ///     equal size (4 → 2 + 2, 5 → 3 + 2, 7 → 4 + 3), never a tile alone on its row unless there is only one; if no
    ///     split avoids it, a single column.
    /// </summary>
    public static IReadOnlyList<int> RowSizes(int nodes, int perRow)
    {
        if (nodes <= 1)
            return [1];
        for (var per = Math.Clamp(perRow, 1, MaxPerRow); per > 1; per--)
        {
            var rows = (nodes + per - 1) / per;
            var sizes = Enumerable.Range(0, rows).Select(i => (nodes / rows) + (i < nodes % rows ? 1 : 0)).ToList();
            if (sizes.Min() > 1 && sizes.All(s => GridColumns % s == 0))
                return sizes;
        }

        return Enumerable.Repeat(1, nodes).ToList();
    }

    /// <summary>Columns (out of twelve) of each tile, in node order, for at most <paramref name="perRow" /> tiles per row.</summary>
    public static IReadOnlyList<int> Spans(int nodes, int perRow) =>
        RowSizes(nodes, perRow).SelectMany(size => Enumerable.Repeat(GridColumns / size, size)).Take(Math.Max(nodes, 0)).ToList();

    /// <summary>A node name exceeds <see cref="LongNameLength" /> characters: its tiles are wider to keep it whole.</summary>
    public static bool HasLongName(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Any(n => n.Length > LongNameLength);
    }

    /// <summary>
    ///     Relative width of a datacenter card (flex-grow), according to its tile columns: 1.7 for one node, 2.4 for two, 3.1 from
    ///     three up; a single-node datacenter does not take as much room as a cluster.
    /// </summary>
    public static double Weight(int nodes) => Math.Round(1 + 0.7 * Columns(nodes), 1);

    /// <summary>Card on two rows only if there are nodes to show (limited account: one sentence, not 359 px of blank).</summary>
    public static bool IsTall(IReadOnlyList<NodeSummary>? nodes) => nodes is not { Count: 0 };

    /// <summary>RAM of a datacenter: used and total of its online nodes, and their ratio (0 with no online node).</summary>
    public static (long Used, long Total, double Fraction) Ram(IEnumerable<NodeSummary> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var online = nodes.Where(n => n.Online).ToList();
        var used = online.Sum(n => n.MemUsed);
        var total = online.Sum(n => n.MemTotal);
        return (used, total, DisplayFormat.Ratio(used, total));
    }

    /// <summary>RAM of an online node above the threshold (fraction), like the marker of the load cards.</summary>
    public static bool RamOver(NodeSummary node, double threshold)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Online && DisplayFormat.Ratio(node.MemUsed, node.MemTotal) > threshold;
    }

    /// <summary>
    ///     Health points that target a node: the link of the point, or that of one of its items, leads to the node page (whatever
    ///     the tab); most severe first.
    /// </summary>
    public static IReadOnlyList<HealthFindingDto> FindingsOf(IEnumerable<HealthFindingDto> findings, string datacenterId, string node)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var page = AppLinks.Node(datacenterId, node);
        return findings.Where(f => Targets(f.Link, page) || f.Items.Any(i => Targets(i.Link, page)))
            .OrderByDescending(f => f.Severity)
            .ToList();
    }

    /// <summary>
    ///     Level of a node tile: to handle if it is offline or targeted by a critical point; to watch if its RAM exceeds the
    ///     threshold or if it is targeted by a warning; otherwise normal. Information does not count.
    /// </summary>
    public static MapLevel NodeLevel(NodeSummary node, double ramThreshold, IEnumerable<HealthFindingDto> findings)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(findings);
        var severities = findings.Select(f => f.Severity).ToList();
        if (!node.Online || severities.Contains(HealthSeverity.Critical))
            return MapLevel.Critical;
        return RamOver(node, ramThreshold) || severities.Contains(HealthSeverity.Warning) ? MapLevel.Warning : MapLevel.Ok;
    }

    /// <summary>Datacenters that back up to this PBS server: those with an active PVE storage that targets it.</summary>
    public static IReadOnlySet<string> Writers(PbsOverviewDto server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.Writers.Where(w => !w.Disabled).Select(w => w.DatacenterId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The loss of a node (N+1) only makes sense from two nodes on: a single host has nobody to take over its VMs.</summary>
    public static bool ShowsNodeLoss(int nodes) => nodes >= 2;

    private static bool Targets(string? link, string page) =>
        link is not null && (link == page || (link.StartsWith(page, StringComparison.Ordinal) && link[page.Length] is '?' or '/' or '#'));
}
