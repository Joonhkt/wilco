using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Evacuate, then HA" (pure core, tested): wilco drains the node according to the plan, then puts it into HA maintenance, which then
///     has nothing (or almost nothing) left to move. Rules shared by the maintenance wizard and the Evacuate tool.
/// </summary>
public static class HaEvacuationRules
{
    /// <summary>
    ///     HA maintenance is useful: a VM under HA is still on the node, or has left it through an evacuation noted for its return (the node is
    ///     already empty when the step comes, but HA could bring its VMs back to it during the update or the reboot).
    /// </summary>
    /// <param name="guests">VMs of the datacenter.</param>
    /// <param name="node">Node in maintenance.</param>
    /// <param name="evacuated">VMs evacuated from this node, waiting for their return.</param>
    public static bool Needed(IEnumerable<GuestSummary> guests, string node, IReadOnlySet<int> evacuated) =>
        guests.Any(g => !g.IsTemplate && g.HaState is not null && (g.Node == node || evacuated.Contains(g.VmId)));

    /// <summary>VM that HA moves by itself in HA maintenance: under HA, neither "ignored" nor "error".</summary>
    public static bool Managed(GuestSummary guest) => guest.HaState is not (null or "ignored" or "error");

    /// <summary>
    ///     Check of the evacuation: when HA maintenance follows, a VM under HA left on the node (brought back by HA to its preferred node just
    ///     after its migration, or left by the plan) does not make the evacuation fail, HA maintenance will move it and the check that follows
    ///     waits until it is gone; the other VMs left behind count.
    /// </summary>
    /// <param name="left">VMs still running on the node.</param>
    /// <param name="haFollows">HA maintenance follows the evacuation.</param>
    public static (IReadOnlyList<GuestSummary> Left, IReadOnlyList<GuestSummary> ForHa) SplitLeft(IReadOnlyList<GuestSummary> left, bool haFollows) =>
        haFollows ? ([.. left.Where(g => !Managed(g))], [.. left.Where(Managed)]) : (left, []);
}
