using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Node whose running VMs have more assigned RAM than its physical RAM: total assigned, node RAM, largest VMs.</summary>
public sealed record RamAssigned(string Node, long Assigned, long Physical, double Ratio, IReadOnlyList<GuestSummary> Largest);

/// <summary>
///     Assigned RAM of a node (Health check): sum of the configured RAM of the running VMs and containers of the node (templates excluded),
///     compared with its physical RAM. Beyond the threshold (100% by default), the host promises more than it has: it swaps or kills a VM as soon as they
///     all consume (seen in the lab: 272 GB assigned for 252 GB, kernel panic of a nested node).
/// </summary>
public static class RamAssignedRules
{
    /// <summary>"Assigned RAM" Health check (HealthCheckIds.NodeRamAssigned).</summary>
    public const string HealthCheck = "node-ram-assigned";

    /// <summary>Largest VMs listed in the alert.</summary>
    public const int LargestCount = 5;

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Online nodes (known RAM) whose assigned RAM exceeds <paramref name="threshold" /> (1.0 = 100%), by name.</summary>
    public static IReadOnlyList<RamAssigned> Over(IEnumerable<NodeSummary> nodes, IEnumerable<GuestSummary> guests, double threshold)
    {
        var running = guests.Where(g => g is { IsRunning: true, IsTemplate: false } && g.MemTotal > 0)
            .ToLookup(g => g.Node, StringComparer.Ordinal);
        return
        [
            .. nodes.Where(n => n is { Online: true, StatsUnavailable: false } && n.MemTotal > 0)
                .Select(n =>
                {
                    var vms = running[n.Name].ToList();
                    var assigned = vms.Sum(g => g.MemTotal);
                    return new RamAssigned(n.Name, assigned, n.MemTotal, (double)assigned / n.MemTotal,
                        [.. vms.OrderByDescending(g => g.MemTotal).ThenBy(g => g.Name, StringComparer.Ordinal).Take(LargestCount)]);
                })
                .Where(r => r.Ratio > threshold)
                .OrderBy(r => r.Node, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     Title of the alert: "pve2 : RAM promise 108 % : plus de RAM donnée aux VM qu'il n'en a" (whole percentage); threshold set below
    ///     100% and RAM not exceeded: "pve1 : RAM promise 77 % : au-delà du seuil de 50 %" (the "more than it has" was wrong).
    /// </summary>
    public static string Title(RamAssigned over, int thresholdPercent = 100)
    {
        ArgumentNullException.ThrowIfNull(over);
        var percent = string.Create(_Culture, $"{Math.Round(over.Ratio * 100, MidpointRounding.AwayFromZero):0}{DisplayFormat.PercentSign}");
        return over.Ratio > 1
            ? string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeRamAssigned, over.Node, percent)
            : string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeRamAssignedThreshold, over.Node, percent, thresholdPercent);
    }

    /// <summary>Detail of the alert: more RAM than the node, or only beyond the set threshold.</summary>
    public static string Detail(RamAssigned over)
    {
        ArgumentNullException.ThrowIfNull(over);
        return over.Ratio > 1 ? Messages.Health_NodeRamAssignedDetail : Messages.Health_NodeRamAssignedThresholdDetail;
    }
}
