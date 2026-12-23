using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     One mass action at a time per cluster: maintenance (a node, the cluster, firmware), evacuation, return of VMs, RAM
///     rebalancing, group migration (Inventory), full shutdown, adding or removing a node. Two of these actions together target the same nodes
///     without seeing each other (each computes the room as if the other did not exist): the second is refused, with the name of the one running.
/// </summary>
public static class MassGestureRules
{
    /// <summary>Actions that move VMs in bulk: tools (evacuate, bring back, rebalance, restart by migration) and group migration of the Inventory.</summary>
    public static bool MovesGuests(string tool) => tool is ToolIds.Evacuate or ToolIds.ReturnGuests or ToolIds.Rebalance or ToolIds.Migration
        or ToolIds.QemuRefresh;

    /// <summary>Mass action: moves VMs in bulk or stops, adds, removes nodes.</summary>
    public static bool IsMass(string tool) =>
        MovesGuests(tool) || tool is ToolIds.Maintenance or ToolIds.ClusterPower or ToolIds.NodeAdd or ToolIds.NodeRemove;

    /// <summary>Mass action in progress on this datacenter (unfinished job, suspended included), the oldest first; null otherwise.</summary>
    /// <param name="jobs">Recent jobs (in memory).</param>
    /// <param name="datacenterId">Targeted datacenter.</param>
    public static JobDto? Running(IEnumerable<JobDto> jobs, string datacenterId) =>
        jobs.Where(j => j.DatacenterId == datacenterId && !j.IsFinished && IsMass(j.Tool))
            .OrderBy(j => j.StartedAt)
            .FirstOrDefault();

    /// <summary>
    ///     Node removal in progress on this datacenter, which also refuses a single migration (explicit or "(auto)") launched outside a job,
    ///     like group migration: the VM could arrive on the leaving node, after its "no more VMs" check. Null otherwise.
    /// </summary>
    public static JobDto? RemovalRunning(IEnumerable<JobDto> jobs, string datacenterId) =>
        jobs.Where(j => j.DatacenterId == datacenterId && !j.IsFinished && j.Tool == ToolIds.NodeRemove).OrderBy(j => j.StartedAt).FirstOrDefault();

    /// <summary>Refusal: ""Maintenance of pve-node-01: …" in progress on this cluster: one mass action at a time…".</summary>
    public static string Refusal(JobDto running)
    {
        ArgumentNullException.ThrowIfNull(running);
        return string.Format(CultureInfo.CurrentCulture, Messages.MassGesture_Busy, running.Title);
    }
}
