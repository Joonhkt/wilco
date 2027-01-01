using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Maintenance of a node by a node member: the nodes that can receive its VMs, those removed from the plan by default, and the
///     VMs they do not see (counted, never named). Null elsewhere: the person has the whole datacenter, nothing changes.
/// </summary>
public sealed record NodeMaintenanceLimit
{
    /// <summary>Nodes of their groups that can receive the VMs; null: all (they maintain the whole datacenter).</summary>
    public IReadOnlySet<string>? Targets { get; init; }

    /// <summary>Nodes of the datacenter outside their groups: excluded from the evacuation plan, like a click on a host of "Where the VMs go".</summary>
    public IReadOnlyList<string> Excluded { get; init; } = [];

    /// <summary>VMs they do not see.</summary>
    public GuestMask Mask { get; init; } = GuestMask.None;
}

/// <summary>Rules of the maintenance of a node by a node member (pure core): limit, restricted request, steps that apply to the whole cluster.</summary>
public static class NodeMaintenanceRules
{
    /// <summary>Code of the "Your nodes" check of the preview.</summary>
    public const string CheckCode = "scope";

    /// <summary>
    ///     Limit for a person (<paramref name="maintain" />: "Node maintenance", <paramref name="read" />: "See the infrastructure"),
    ///     null when nothing changes: maintenance of the whole datacenter, or reading of the whole datacenter without any node member for
    ///     maintenance (read-only preview, as before).
    /// </summary>
    public static NodeMaintenanceLimit? Limit(AccessScope maintain, AccessScope read, string datacenterId, IEnumerable<string> nodes, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(maintain);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(guests);
        var names = nodes.ToList();
        var targets = Targets(maintain, read, datacenterId, names);
        var mask = read.CoversDatacenter(datacenterId)
            ? GuestMask.None
            : GuestMask.Of(guests.Where(g => !read.CoversGuest(datacenterId, g.VmId, g.Pool)).Select(g => (g.VmId, g.Name)));
        if (targets is null && mask.IsEmpty)
            return null;
        return new NodeMaintenanceLimit
        {
            Targets = targets, Mask = mask,
            Excluded = targets is null ? [] : [.. names.Where(n => !targets.Contains(n)).Order(StringComparer.Ordinal)]
        };
    }

    /// <summary>
    ///     Nodes that can receive: null for all (whole datacenter); otherwise those of their groups for maintenance, or for reading if
    ///     they have maintenance on no node of this datacenter (read-only preview of a node).
    /// </summary>
    public static IReadOnlySet<string>? Targets(AccessScope maintain, AccessScope read, string datacenterId, IEnumerable<string> nodes)
    {
        ArgumentNullException.ThrowIfNull(maintain);
        ArgumentNullException.ThrowIfNull(read);
        if (maintain.CoversDatacenter(datacenterId))
            return null;
        if (maintain.HasNodeIn(datacenterId))
            return nodes.Where(n => maintain.CoversNode(datacenterId, n)).ToHashSet(StringComparer.Ordinal);
        if (read.CoversDatacenter(datacenterId))
            return null;
        return nodes.Where(n => read.CoversNode(datacenterId, n)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    ///     Restricted request: nodes outside their groups excluded from the plan (added to those they excluded), per-VM choices kept for their VMs only
    ///     (a VM they do not see is never shut down, left, stripped of its CD or moved by a choice made about it).
    /// </summary>
    public static MaintenanceRequest Restrict(MaintenanceRequest request, NodeMaintenanceLimit? limit, string node)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (limit is null)
            return request;
        var mask = limit.Mask;
        List<int> Seen(IEnumerable<int> ids) => [.. ids.Where(id => !mask.Hides(id))];
        return request with
        {
            ExcludedNodes = [.. request.ExcludedNodes.Concat(limit.Excluded.Where(n => n != node)).Distinct(StringComparer.Ordinal)],
            ShutdownVmIds = Seen(request.ShutdownVmIds), MoveAnywayVmIds = Seen(request.MoveAnywayVmIds), EjectCdVmIds = Seen(request.EjectCdVmIds),
            DeleteSnapshotVmIds = Seen(request.DeleteSnapshotVmIds),
            StoppedStayVmIds = Seen(request.StoppedStayVmIds), RunningStayVmIds = Seen(request.RunningStayVmIds), ReturnStayVmIds = Seen(request.ReturnStayVmIds),
            ReturnAnywayVmIds = Seen(request.ReturnAnywayVmIds), LocalDiskShutdownVmIds = Seen(request.LocalDiskShutdownVmIds),
            LocalDiskMoves = request.LocalDiskMoves.Where(m => !mask.Hides(m.Key)).ToDictionary(m => m.Key, m => m.Value)
        };
    }

    /// <summary>
    ///     Operations of the plan whose write applies to the whole cluster, and why (one per step):
    ///     "Prepare" with Ceph (noout is a flag of the whole Ceph); "Reboot" or "Stop" with Ceph (without noout, Ceph rebalances the whole
    ///     cluster); "Check" when it would remove a noout left by a previous maintenance; "Put in maintenance" and "Exit
    ///     maintenance" (HA chooses its nodes by itself across the whole cluster). Evacuate, Bring back, Update, Back up the host stay on the node.
    /// </summary>
    /// <remarks>
    ///     An HA step with no effect (no VM of the node under HA, or nothing to lift, as the plan says) writes nothing: it
    ///     does not require the whole datacenter. <paramref name="haManaged" /> and <paramref name="haMaintenanceAlready" /> as in
    ///     <see cref="MaintenancePlanner.HaExitAsked" />.
    /// </remarks>
    public static IReadOnlyList<(MaintenanceOperations Operation, string Reason)> WholeDatacenterSteps(MaintenanceOperations operations, bool ceph, bool nooutLeftByUs,
        bool haManaged = true, bool haMaintenanceAlready = false)
    {
        var steps = new List<(MaintenanceOperations, string)>();
        if (ceph && operations.HasFlag(MaintenanceOperations.Prepare))
            steps.Add((MaintenanceOperations.Prepare, Messages.Maintenance_Scope_ReasonNoout));
        if (operations.HasFlag(MaintenanceOperations.HaMaintenance) && haManaged && !haMaintenanceAlready)
            steps.Add((MaintenanceOperations.HaMaintenance, Messages.Maintenance_Scope_ReasonHa));
        if (ceph && operations.HasFlag(MaintenanceOperations.Reboot))
            steps.Add((MaintenanceOperations.Reboot, Messages.Maintenance_Scope_ReasonCephDown));
        if (ceph && operations.HasFlag(MaintenanceOperations.Shutdown))
            steps.Add((MaintenanceOperations.Shutdown, Messages.Maintenance_Scope_ReasonCephDown));
        if (ceph && nooutLeftByUs && operations.HasFlag(MaintenanceOperations.Control) && !operations.HasFlag(MaintenanceOperations.Prepare))
            steps.Add((MaintenanceOperations.Control, Messages.Maintenance_Scope_ReasonNoout));
        if (operations.HasFlag(MaintenanceOperations.HaExit) && MaintenancePlanner.HaExitAsked(operations, haManaged, haMaintenanceAlready))
            steps.Add((MaintenanceOperations.HaExit, Messages.Maintenance_Scope_ReasonHa));
        return steps;
    }

    /// <summary>
    ///     Checks of a restricted maintenance (none for the whole datacenter): a "Your nodes" line (where the VMs go, or no node
    ///     to receive them: blocking), a blocking line per step that applies to the whole cluster, and the removal of snapshots of a VM
    ///     they do not see (blocking).
    /// </summary>
    public static IReadOnlyList<MaintenanceCheckDto> Checks(NodeMaintenanceLimit? limit, string node, MaintenanceOperations operations, bool ceph, bool nooutLeftByUs,
        int guestsOnNode, IEnumerable<string> onlineNodes, bool deletesHiddenSnapshots, bool haManaged = true, bool haMaintenanceAlready = false)
    {
        ArgumentNullException.ThrowIfNull(onlineNodes);
        if (limit is null)
            return [];
        var checks = new List<MaintenanceCheckDto>();
        if (limit.Targets is { } targets && operations.HasFlag(MaintenanceOperations.Evacuate))
        {
            var receivers = onlineNodes.Where(n => n != node && targets.Contains(n)).Order(StringComparer.Ordinal).ToList();
            checks.Add(receivers.Count == 0 && guestsOnNode > 0
                ? Check(MaintenanceCheckStatus.Blocking, F(Messages.Maintenance_Scope_NoTarget, node))
                : Check(MaintenanceCheckStatus.Info, receivers.Count == 0 ? F(Messages.Maintenance_Scope_NoTarget, node) : F(Messages.Maintenance_Scope_Targets, ObjectList.Block(receivers))));
        }

        foreach (var (operation, reason) in WholeDatacenterSteps(operations, ceph, nooutLeftByUs, haManaged, haMaintenanceAlready))
            checks.Add(Check(MaintenanceCheckStatus.Blocking, F(Messages.Maintenance_Scope_WholeDatacenter, MaintenancePlanner.Label(operation), reason),
                MaintenancePlanner.Label(operation)));
        if (deletesHiddenSnapshots)
            checks.Add(Check(MaintenanceCheckStatus.Blocking, Messages.Maintenance_Scope_Snapshots, Messages.Function_VmSnapshots));
        return checks;
    }

    /// <remarks>One chip per refused step (its name), "Your nodes" for where the VMs go, never three identical chips.</remarks>
    private static MaintenanceCheckDto Check(MaintenanceCheckStatus status, string message, string? label = null) =>
        new() { Code = CheckCode, Label = label ?? Messages.Maintenance_Check_Scope, Status = status, Message = message };

    /// <summary>
    ///     Storage chosen for local disks (arrival per target node, disk moved before the maintenance) outside the person's groups
    ///     (<paramref name="maintain" />: "Node maintenance"); null: all allowed, or the whole datacenter.
    /// </summary>
    public static string? StorageRefused(MaintenanceRequest request, AccessScope maintain, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(maintain);
        return request.ArrivalStorages.Values.Concat(request.LocalDiskMoves.Values).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
            .FirstOrDefault(s => !ResourceScopeRules.CoversStorage(maintain, datacenterId, s));
    }
}
