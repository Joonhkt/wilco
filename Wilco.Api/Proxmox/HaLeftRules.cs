using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Guard before HA maintenance, after an evacuation (pure core, tested): the VMs under HA still running on the node that wilco
///     moves itself, and those it leaves to HA maintenance: left by choice (still on because they did not stop, kept on their local disk,
///     move skipped) or with no node allowed for wilco (restricted HA group, Proxmox refusal).
/// </summary>
internal static class HaLeftRules
{
    /// <summary>VMs under HA still running on the node that wilco moves (and whose presence blocks HA maintenance).</summary>
    /// <param name="guests">VMs of the datacenter, read again.</param>
    /// <param name="node">Emptied node.</param>
    /// <param name="leftByChoice">VMs left on the node by choice (still on, kept, skipped).</param>
    /// <param name="leftToHa">VMs with no node allowed for wilco, entrusted to HA maintenance.</param>
    public static IReadOnlyList<GuestSummary> ToMove(IEnumerable<GuestSummary> guests, string node, IReadOnlySet<int> leftByChoice,
        IReadOnlySet<int> leftToHa) =>
        [.. EvacuationRetry.HaStillOnNode(guests, node).Where(g => !leftByChoice.Contains(g.VmId) && !leftToHa.Contains(g.VmId))];

    /// <summary>VM under HA still running on the node that HA maintenance then takes over: named by the guard, never a blocker.</summary>
    public static IReadOnlyList<GuestSummary> LeftToHa(IEnumerable<GuestSummary> guests, string node, IReadOnlySet<int> leftByChoice,
        IReadOnlySet<int> leftToHa) =>
        [.. EvacuationRetry.HaStillOnNode(guests, node).Where(g => leftByChoice.Contains(g.VmId) || leftToHa.Contains(g.VmId))];
}
