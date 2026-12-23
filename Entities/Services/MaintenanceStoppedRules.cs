using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Global choice for the stopped VMs and containers of a node to evacuate: it sets all the rows in one click.</summary>
public enum StoppedGuestsChoice
{
    /// <summary>They leave with the others (original behaviour).</summary>
    Migrate,

    /// <summary>They stay on the node.</summary>
    Stay
}

/// <summary>
///     Stopped VMs and containers of an evacuated node (node maintenance, "The whole cluster", Evacuate tool), pure core, tested: each one leaves
///     (by default) or stays on the node. A left VM is not migrated, is not counted among those that leave either, does not block
///     the "node empty?" check (which only checks running VMs) and the return of the VMs does not touch it.
/// </summary>
public static class MaintenanceStoppedRules
{
    /// <summary>A stopped VM left on the node by the person. A running VM leaves or shuts down according to the other rules, never here.</summary>
    public static bool Stays(bool running, int vmId, IReadOnlyCollection<int>? stay) => !running && stay is { Count: > 0 } && stay.Contains(vmId);

    /// <summary>
    ///     Stopped VMs counted as "to move" (checks redone after "Resume"): those that leave,
    ///     except those left by the person ("No, leave them") and those this maintenance shut down (they stay, powered back on at return).
    /// </summary>
    public static int ToMove(IEnumerable<(int VmId, bool Running, bool Leaves)> guests, IReadOnlyCollection<int>? stay, IReadOnlyCollection<int> shutDownByUs) =>
        guests.Count(g => !g.Running && g.Leaves && !Stays(false, g.VmId, stay) && !shutDownByUs.Contains(g.VmId));

    /// <summary>Global choice applied to the list of stopped VMs: "leave" names them all, "migrate" names none (default).</summary>
    public static IReadOnlyList<int> Apply(StoppedGuestsChoice choice, IEnumerable<int> stoppedVmIds) =>
        choice == StoppedGuestsChoice.Stay ? [.. stoppedVmIds.Distinct().Order()] : [];

    /// <summary>Global choice summed up by the rows: all left, all migrated, or null (mix, or nothing stopped).</summary>
    public static StoppedGuestsChoice? Summary(IEnumerable<int> stoppedVmIds, IReadOnlyCollection<int> stay)
    {
        var ids = stoppedVmIds.Distinct().ToList();
        if (ids.Count == 0)
            return null;
        var left = ids.Count(stay.Contains);
        return left == 0 ? StoppedGuestsChoice.Migrate : left == ids.Count ? StoppedGuestsChoice.Stay : null;
    }

    /// <summary>Valid list: positive numbers, not too many (the API revalidates the request).</summary>
    public static bool IsValid(IReadOnlyCollection<int>? stay, int max) => stay is not null && stay.Count <= max && stay.All(id => id > 0);

    /// <summary>Line of the job log: "Laissées sur pve-node-19 (éteintes) : a, b".</summary>
    public static string Line(string node, IEnumerable<string> names) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Stopped_Line, node, ObjectList.Block(names));
}
