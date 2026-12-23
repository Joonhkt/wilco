using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Node that would receive VMs in the simulated loss of another: its used RAM, what it receives, and the VMs received.</summary>
public sealed record LossReceiver(string Node, long MemTotal, long MemUsed, long Received, IReadOnlyList<CapacityPlacementDto> Guests)
{
    /// <summary>RAM already used (0 to 1).</summary>
    public double Before => DisplayFormat.Ratio(MemUsed, MemTotal);

    /// <summary>RAM used after restarting the VMs received (0 to 1).</summary>
    public double After => DisplayFormat.Ratio(MemUsed + Received, MemTotal);
}

/// <summary>Overcommit bar: fill (0 to 1), warning threshold mark (0 to 1) and level class (usage-ok, -warning, -critical).</summary>
public sealed record OvercommitBar(double Fraction, double Marker, string Level);

/// <summary>
///     "Capacity and N+1" report seen as the simulated loss of a node: node shown by default, receiving nodes with the RAM they
///     receive (VM by VM placement of the N+1 computation), RAM gap between nodes, overcommit bars and short amounts ("58 GB").
/// </summary>
public static class CapacitySimulation
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>
    ///     Node whose loss is shown: the requested one if it is online, otherwise the online node whose loss is the worst (verdict), then
    ///     the one with the most RAM to relocate, then by name. Null if no node is online.
    /// </summary>
    public static NodeCapacityDto? Selected(IReadOnlyList<NodeCapacityDto> nodes, string? requested)
    {
        var online = nodes.Where(n => n.Online).ToList();
        return online.FirstOrDefault(n => string.Equals(n.Node, requested, StringComparison.Ordinal))
               ?? online.OrderByDescending(n => n.LossVerdict)
                   .ThenByDescending(ToRelocate)
                   .ThenBy(n => n.Node, StringComparer.Ordinal)
                   .FirstOrDefault();
    }

    /// <summary>RAM to relocate if this node goes down: that of its relocatable VMs, on the basis of the N+1 computation.</summary>
    public static long ToRelocate(NodeCapacityDto node) => node.Placements.Sum(p => p.Mem);

    /// <summary>Other online nodes, in report order, with the RAM and VMs they would receive from the lost node.</summary>
    public static IReadOnlyList<LossReceiver> Receivers(CapacityReportDto report, NodeCapacityDto lost) =>
        report.Nodes
            .Where(n => n.Online && !string.Equals(n.Node, lost.Node, StringComparison.Ordinal))
            .Select(n =>
            {
                var guests = lost.Placements.Where(p => string.Equals(p.Target, n.Node, StringComparison.Ordinal)).ToList();
                return new LossReceiver(n.Node, n.MemTotal, n.MemUsed, guests.Sum(g => g.Mem), guests);
            })
            .ToList();

    /// <summary>Relocatable VMs of the lost node that find room on no other node.</summary>
    public static IReadOnlyList<CapacityPlacementDto> Unplaced(NodeCapacityDto lost) => lost.Placements.Where(p => p.Target is null).ToList();

    /// <summary>RAM threshold of a receiving node (0 to 1): 100% minus the reserve.</summary>
    public static double Threshold(CapacityReportDto report) => Math.Clamp((100 - report.ReservePercent) / 100.0, 0, 1);

    /// <summary>Gap in used RAM (0 to 1) between the most loaded and the least loaded online node; 0 below two nodes.</summary>
    public static double Spread(IReadOnlyList<NodeCapacityDto> nodes)
    {
        var ratios = nodes.Where(n => n is { Online: true, MemTotal: > 0 }).Select(n => DisplayFormat.Ratio(n.MemUsed, n.MemTotal)).ToList();
        return ratios.Count < 2 ? 0 : ratios.Max() - ratios.Min();
    }

    /// <summary>The RAM gap exceeds the report threshold ("RAM gap between nodes" setting): rebalancing is advised.</summary>
    public static bool RebalanceAdvised(CapacityReportDto report) => Spread(report.Nodes) > report.RamSpreadThresholdPoints / 100.0;

    /// <summary>CPU overcommit bar of a node (vCPU of running VMs / cores).</summary>
    public static OvercommitBar CpuBar(NodeCapacityDto node, OvercommitThresholds thresholds) =>
        Bar(node.CpuOvercommit, thresholds.CpuWarning, thresholds.CpuCritical);

    /// <summary>RAM overcommit bar of a node (configured RAM of running VMs / physical RAM).</summary>
    public static OvercommitBar RamBar(NodeCapacityDto node, OvercommitThresholds thresholds) =>
        Bar(node.RamOvercommit, thresholds.RamWarning, thresholds.RamCritical);

    /// <summary>
    ///     Bar of a ratio: full at twice the warning threshold (or at the critical threshold if it is higher), mark at the warning
    ///     threshold; orange from the warning up, red from the critical one up (never below the warning).
    /// </summary>
    public static OvercommitBar Bar(double value, double warning, double critical)
    {
        warning = Math.Max(warning, 0.01);
        critical = Math.Max(critical, warning);
        var scale = Math.Max(critical, 2 * warning);
        var level = value >= critical ? "usage-critical" : value >= warning ? "usage-warning" : "usage-ok";
        return new OvercommitBar(Math.Clamp(value / scale, 0, 1), warning / scale, level);
    }

    /// <summary>Overcommit ratio: 0.6612 → "0.66 ×".</summary>
    public static string Ratio(double value) => value.ToString("0.00", _Culture) + " ×";

    /// <summary>Reserved share as a percentage: 0.55 → "55%".</summary>
    public static string Percent(double value) => DisplayFormat.WholePercent(value, clamp: false);

    /// <summary>Short amount: "58 GB", "2.5 GB" (one decimal only below 10), "0 B".</summary>
    public static string Amount(long bytes) => DisplayFormat.Amount(bytes);
}
