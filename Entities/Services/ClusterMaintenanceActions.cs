using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Action of the whole-cluster maintenance (pure core, tested): its operations on each server, its texts (job title,
///     one line per server), and which servers are skipped (update only: an up-to-date server is).
/// </summary>
public static class ClusterMaintenanceActions
{
    /// <summary>Action of an old request: the value given, otherwise "Restart" if <paramref name="rebootOnly" />, otherwise "Update".</summary>
    public static ClusterMaintenanceAction Of(ClusterMaintenanceAction? action, bool rebootOnly) =>
        action ?? (rebootOnly ? ClusterMaintenanceAction.Reboot : ClusterMaintenanceAction.Update);

    /// <summary>Every online server is processed, none is "already up to date" (restart, move only).</summary>
    public static bool EveryNode(ClusterMaintenanceAction action) => action != ClusterMaintenanceAction.Update;

    /// <summary>
    ///     Operations of each server: everything (update), everything except the update (restart), or drain then bring back (move
    ///     only); <paramref name="keepMoved" /> removes the return of the VMs.
    /// </summary>
    public static MaintenanceOperations Operations(ClusterMaintenanceAction action, bool keepMoved = false)
    {
        var operations = action switch
        {
            ClusterMaintenanceAction.Reboot => MaintenancePlanner.RebootOnly,
            ClusterMaintenanceAction.MoveOnly => MaintenancePlanner.MoveOnly,
            _ => MaintenanceOperations.All
        };
        return keepMoved ? operations & ~MaintenanceOperations.Return : operations;
    }

    /// <summary>Job title: "Update of cluster X", "Restart of cluster X" or "Moving the VMs of cluster X".</summary>
    public static string Title(ClusterMaintenanceAction action, string datacenter) => string.Format(CultureInfo.CurrentCulture, action switch
    {
        ClusterMaintenanceAction.Reboot => Messages.ClusterReboot_Title,
        ClusterMaintenanceAction.MoveOnly => Messages.ClusterMove_Title,
        _ => Messages.ClusterUpdate_Title
    }, datacenter);

    /// <summary>Description of a server's checks in the job.</summary>
    public static string PlanNode(ClusterMaintenanceAction action, string node) => string.Format(CultureInfo.CurrentCulture, action switch
    {
        ClusterMaintenanceAction.Reboot => Messages.ClusterReboot_Plan_Node,
        ClusterMaintenanceAction.MoveOnly => Messages.ClusterMove_Plan_Node,
        _ => Messages.ClusterUpdate_Plan_Node
    }, node);

    /// <summary>Servers to process: online, not up to date (update), not already restarted (restart), all (move only).</summary>
    public static bool ToDo(ClusterMaintenanceAction action, ClusterUpdateNodeDto node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return action switch
        {
            ClusterMaintenanceAction.Reboot => node.Online && !node.Rebooted,
            ClusterMaintenanceAction.MoveOnly => node.Online,
            _ => !node.UpToDate
        };
    }
}
