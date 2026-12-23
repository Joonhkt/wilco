using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Outcome of the capacity safeguard for a new environment: accepted with the node of each VM, or a refusal with its reason.</summary>
public sealed record LaboCapacityCheck
{
    public bool Accepted => Reason is null;

    /// <summary>Refusal with its reason ("the cluster would reach 88% of RAM, cap 85%"), null if the creation is accepted.</summary>
    public string? Reason { get; init; }

    /// <summary>The refusal quotes nodes (names, RAM per node, maintenance): only to be told to those who read the infrastructure.</summary>
    public bool NodeReason { get; init; }

    /// <summary>Node chosen for each VM, in the order of the request; empty in case of refusal.</summary>
    public IReadOnlyList<string> Placement { get; init; } = [];

    /// <summary>Used RAM of the cluster (online nodes), in %, before and after the creation.</summary>
    public double ClusterPercentBefore { get; init; }

    public double ClusterPercentAfter { get; init; }
    public int ClusterMaxPercent { get; init; }

    /// <summary>RAM reserved by the lab, in MB, before and after the creation; cap (0: none).</summary>
    public long LaboBeforeMb { get; init; }

    public long LaboAfterMb { get; init; }
    public long LaboMaxMb { get; init; }
}

/// <summary>
///     Capacity safeguard of the lab (pure core, the same in the interface and the API). The RAM counted on a node is its used RAM, plus
///     that of the powered-off lab VMs that are on it (they will take it back at startup); at cluster level is added the RAM of the environments
///     being created and not cloned yet. Each VM is placed on the online node that keeps the most margin under the per-node cap, if the
///     disks of its template are on a shared storage; otherwise on the node of the template.
/// </summary>
public static class LaboCapacity
{
    /// <summary>
    ///     The chosen template, raised to <paramref name="memoryMb" /> MB, passes under the caps of the cluster and of the nodes; true if the
    ///     template or the capacity is unknown (nothing to object).
    /// </summary>
    public static bool FitsAtMemory(LaboCapacityDto? capacity, int templateVmId, long memoryMb) =>
        templateVmId <= 0 || capacity is null || Templates(capacity, [templateVmId]) is not { } vms
        || Check(capacity, [.. vms.Select(v => v with { MemoryMb = memoryMb })]).Accepted;

    /// <summary>Checks the creation of VMs from these templates, and places each one.</summary>
    /// <param name="capacity">State of the cluster and of the lab, configured caps.</param>
    /// <param name="vms">Template of each VM to create (one entry per VM, a template can come back several times).</param>
    public static LaboCapacityCheck Check(LaboCapacityDto capacity, IReadOnlyList<LaboCapacityTemplateDto> vms)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        ArgumentNullException.ThrowIfNull(vms);

        if (capacity.Restricted)
            return CheckRestricted(capacity, vms);

        var online = capacity.Nodes.Where(n => n is { Online: true, MemTotalMb: > 0 }).ToList();
        var total = online.Sum(n => n.MemTotalMb);
        var usedBefore = online.Sum(n => n.MemUsedMb + n.LaboStoppedMb) + capacity.PendingMb;
        var added = vms.Sum(v => v.MemoryMb);
        var check = new LaboCapacityCheck
        {
            ClusterPercentBefore = Percent(usedBefore, total),
            ClusterPercentAfter = Percent(usedBefore + added, total),
            ClusterMaxPercent = capacity.ClusterRamMaxPercent,
            LaboBeforeMb = capacity.LaboReservedMb,
            LaboAfterMb = capacity.LaboReservedMb + added,
            LaboMaxMb = capacity.LaboRamMaxMb
        };

        if (online.Count == 0)
            return check with { Reason = Messages.Labo_Capacity_NoNode };
        if (capacity.LaboRamMaxMb > 0 && check.LaboAfterMb > capacity.LaboRamMaxMb)
            return check with { Reason = F(Messages.Labo_Capacity_LaboCap, Gb(check.LaboAfterMb), Gb(capacity.LaboRamMaxMb)) };
        if (check.ClusterPercentAfter > capacity.ClusterRamMaxPercent)
            return check with { Reason = F(Messages.Labo_Capacity_Cluster, check.ClusterPercentAfter, capacity.ClusterRamMaxPercent) };

        // The biggest VMs first (better filling), the result in the order of the request.
        var projected = online.ToDictionary(n => n.Name, n => n.MemUsedMb + n.LaboStoppedMb, StringComparer.Ordinal);
        var placement = new string[vms.Count];
        foreach (var (vm, index) in vms.Select((v, i) => (v, i)).OrderByDescending(x => x.v.MemoryMb).ThenBy(x => x.i))
        {
            var reachable = vm.SharedStorage ? online : online.Where(n => string.Equals(n.Name, vm.Node, StringComparison.Ordinal)).ToList();
            if (reachable.Count == 0)
                return check with { Reason = F(Messages.Labo_Capacity_TemplateNodeOffline, vm.Node ?? "?", vm.Name), NodeReason = true };
            // Node in maintenance (HA or application): it receives no VM (NodeReceiveRules).
            var candidates = reachable.Where(n => n.Maintenance is null).ToList();
            if (candidates.Count == 0)
            {
                return check with
                {
                    Reason = F(Messages.Labo_Capacity_NodesInMaintenance, vm.Name, ObjectList.Block(reachable.Select(n => $"{n.Name} {n.Maintenance}"))),
                    NodeReason = true
                };
            }

            var best = candidates
                .Select(n => (Node: n, Margin: n.MemTotalMb * (double)capacity.NodeRamMaxPercent / 100 - (projected[n.Name] + vm.MemoryMb)))
                .Where(c => c.Margin >= 0)
                .OrderByDescending(c => c.Margin)
                .ThenBy(c => c.Node.Name, StringComparer.Ordinal)
                .Select(c => c.Node)
                .FirstOrDefault();
            if (best is null)
            {
                if (vm.SharedStorage)
                {
                    // Each node says why it does not receive the VM: its RAM after the addition, offline or in maintenance.
                    var nodes = ObjectList.Block(capacity.Nodes.Select(n => !n.Online ? F(Messages.Labo_Capacity_NodeOffline, n.Name)
                        : n.Maintenance is not null ? $"{n.Name} {n.Maintenance}"
                        : $"{n.Name} {Percent(projected.GetValueOrDefault(n.Name) + vm.MemoryMb, n.MemTotalMb):0.#} %"));
                    return check with { Reason = F(Messages.Labo_Capacity_NodeShared, vm.Name, Gb(vm.MemoryMb), capacity.NodeRamMaxPercent, nodes), NodeReason = true };
                }

                var node = candidates[0];
                return check with
                {
                    Reason = F(Messages.Labo_Capacity_NodeLocal, node.Name, Percent(projected[node.Name] + vm.MemoryMb, node.MemTotalMb),
                        capacity.NodeRamMaxPercent, vm.Name),
                    NodeReason = true
                };
            }

            projected[best.Name] += vm.MemoryMb;
            placement[index] = best.Name;
        }

        return check with { Placement = placement };
    }

    /// <summary>
    ///     Capacity without node detail, for those who do not read the infrastructure: neither name, nor RAM per node, nor maintenance; the total
    ///     (caps, RAM of the lab), the RAM the cluster can still receive, and for each template the biggest VM a node would accept.
    /// </summary>
    public static LaboCapacityDto Restrict(LaboCapacityDto capacity)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        if (capacity.Restricted)
            return capacity;
        var online = capacity.Nodes.Where(n => n is { Online: true, MemTotalMb: > 0 }).ToList();
        var used = online.Sum(n => n.MemUsedMb + n.LaboStoppedMb) + capacity.PendingMb;
        var headroom = Math.Max(0, (long)Math.Floor(online.Sum(n => n.MemTotalMb) * (double)capacity.ClusterRamMaxPercent / 100 - used));
        return capacity with
        {
            Restricted = true,
            ClusterHeadroomMb = headroom,
            Nodes = [],
            Templates = [.. capacity.Templates.Select(t => new LaboCapacityTemplateDto
            {
                VmId = t.VmId,
                MemoryMb = t.MemoryMb,
                PlaceableMb = online
                    .Where(n => n.Maintenance is null && (t.SharedStorage || string.Equals(n.Name, t.Node, StringComparison.Ordinal)))
                    .Select(n => (long)Math.Floor(n.MemTotalMb * (double)capacity.NodeRamMaxPercent / 100 - (n.MemUsedMb + n.LaboStoppedMb)))
                    .DefaultIfEmpty(0).Max() is var room and > 0 ? room : 0
            })]
        };
    }

    private static LaboCapacityCheck CheckRestricted(LaboCapacityDto capacity, IReadOnlyList<LaboCapacityTemplateDto> vms)
    {
        var added = vms.Sum(v => v.MemoryMb);
        var check = new LaboCapacityCheck
        {
            ClusterMaxPercent = capacity.ClusterRamMaxPercent,
            LaboBeforeMb = capacity.LaboReservedMb,
            LaboAfterMb = capacity.LaboReservedMb + added,
            LaboMaxMb = capacity.LaboRamMaxMb
        };
        if (capacity.LaboRamMaxMb > 0 && check.LaboAfterMb > capacity.LaboRamMaxMb)
            return check with { Reason = F(Messages.Labo_Capacity_LaboCap, Gb(check.LaboAfterMb), Gb(capacity.LaboRamMaxMb)) };
        return added > capacity.ClusterHeadroomMb || vms.Any(v => v.MemoryMb > v.PlaceableMb)
            ? check with { Reason = Messages.Labo_Capacity_Full }
            : check;
    }

    /// <summary>Templates of the VMs to create, in order; null if one of them is not known to the safeguard (missing template).</summary>
    public static IReadOnlyList<LaboCapacityTemplateDto>? Templates(LaboCapacityDto capacity, IEnumerable<int> templateVmIds)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        var result = new List<LaboCapacityTemplateDto>();
        foreach (var id in templateVmIds)
        {
            if (capacity.Templates.FirstOrDefault(t => t.VmId == id) is not { } template)
                return null;
            result.Add(template);
        }

        return result;
    }

    /// <summary>Used RAM of the cluster (online nodes, powered-off lab VMs and ongoing creations included), in %.</summary>
    public static double ClusterPercent(LaboCapacityDto capacity)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        var online = capacity.Nodes.Where(n => n is { Online: true, MemTotalMb: > 0 }).ToList();
        return Percent(online.Sum(n => n.MemUsedMb + n.LaboStoppedMb) + capacity.PendingMb, online.Sum(n => n.MemTotalMb));
    }

    private static double Percent(long used, long total) => total <= 0 ? 0 : Math.Round(used * 100.0 / total, 1);

    private static double Gb(long mb) => mb / 1024.0;
}
