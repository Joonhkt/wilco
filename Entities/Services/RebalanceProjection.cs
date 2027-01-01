using Entities.Models;

namespace Entities.Services;

/// <summary>A node in the plan of a rebalancing: RAM before / after the retained migrations, VMs that leave it and arrive on it.</summary>
public sealed record RebalanceNodeView(string Node, double RamBefore, double RamAfter, int Leaving, int Arriving, bool Excluded = false, long MemTotal = 0);

/// <summary>
///     Pure core of the RAM rebalancing plan ("Rebalance the RAM" tool): RAM of each node after the ticked migrations
///     only (the API projection assumes they all are), and VMs that leave or arrive per node.
/// </summary>
public static class RebalanceProjection
{
    /// <summary>
    ///     Nodes of the plan, RAM after recomputed on <paramref name="moves" /> (the ticked migrations): (used before − departures + arrivals) /
    ///     capacity. Without a known capacity (0), the API's after is kept as is.
    /// </summary>
    public static IReadOnlyList<RebalanceNodeView> Apply(IReadOnlyList<NodeProjectionDto> nodes, IReadOnlyList<ToolMoveDto> moves)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(moves);
        return nodes.Select(n =>
        {
            var leaving = moves.Where(m => m.From == n.Node).ToList();
            var arriving = moves.Where(m => m.To == n.Node).ToList();
            var after = n.MemTotal > 0
                ? Math.Max(0, (n.RamBefore * n.MemTotal - leaving.Sum(m => m.Freed ?? m.Mem) + arriving.Sum(m => m.Mem)) / n.MemTotal)
                : n.RamAfter;
            return new RebalanceNodeView(n.Node, n.RamBefore, after, leaving.Count, arriving.Count, n.Excluded, n.MemTotal);
        }).ToList();
    }

    /// <summary>Excluded nodes, as the preview receives them (tool choice: comma separated names).</summary>
    public static IReadOnlySet<string> Excluded(string? choice) =>
        TextRules.CommaList(choice).ToHashSet(StringComparer.Ordinal);

    /// <summary>Tool choice after a click on a node: excluded if it was not, reinstated otherwise (names sorted).</summary>
    public static string Toggle(string? choice, string node)
    {
        var excluded = Excluded(choice).ToHashSet(StringComparer.Ordinal);
        if (!excluded.Remove(node))
            excluded.Add(node);
        return string.Join(',', excluded.Order(StringComparer.Ordinal));
    }

    /// <summary>RAM gap between the most loaded and the least loaded node (fraction); 0 without a node.</summary>
    public static double Spread(IEnumerable<double> ratios)
    {
        var list = ratios.ToList();
        return list.Count == 0 ? 0 : list.Max() - list.Min();
    }

    /// <summary>
    ///     Tint of the ring of a node after the migrations (or a new VM): "ok", "warn" from the warning, "refused" from the
    ///     critical threshold of the RAM of a node in Health, those of the datacenter if it has them (a node has the same color everywhere).
    /// </summary>
    public static string Tone(double ramAfter, (int Warning, int Critical) thresholds) => RamThresholdRules.Severity(ramAfter, thresholds) switch
    {
        HealthSeverity.Critical => "refused",
        HealthSeverity.Warning => "warn",
        _ => "ok"
    };

    /// <summary>Class of the bar of a node after a rebalancing (same thresholds as <see cref="Tone" />).</summary>
    public static string BarLevel(double ramAfter, (int Warning, int Critical) thresholds) => Tone(ramAfter, thresholds) switch
    {
        "refused" => "usage-critical",
        "warn" => "usage-warning",
        _ => "legend-ram"
    };
}
