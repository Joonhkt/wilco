using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Action scheduler of an account limited to pools or VMs of a datacenter:
///     pure core shared by the API and the interface. On such a datacenter: only VM schedules, all within its scope, each
///     action allowed on each VM, node and storage of the actions in its groups. Whoever reads the whole datacenter keeps the previous rules.
/// </summary>
public static class ActionPlannerScope
{
    /// <summary>Features of the actions on VMs ("VM" target): those a pool or a VM can carry.</summary>
    public static IReadOnlyList<string> GuestFunctions { get; } =
    [
        Capabilities.VmPower, Capabilities.VmSnapshots, Capabilities.VmSnapshotsDelete, Capabilities.VmBackups, Capabilities.VmMigrate,
        Capabilities.VmConfig, Capabilities.VmDisks, Capabilities.VmHa
    ];

    /// <summary>The caller reads part of this datacenter (pools, VMs), not the whole datacenter.</summary>
    public static bool IsPartial(AccessScope read, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(read);
        return !read.CoversDatacenter(datacenterId) && read.TouchesDatacenter(datacenterId);
    }

    /// <summary>Schedule as a limited account on this datacenter: it reads part of it and holds an action feature on VMs there.</summary>
    public static bool MayPlanOnPart(Func<string, AccessScope> scopeOf, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(scopeOf);
        return IsPartial(scopeOf(Capabilities.Infrastructure), datacenterId) && GuestFunctions.Any(f => scopeOf(f).TouchesDatacenter(datacenterId));
    }

    /// <summary>
    ///     Schedule shown: datacenter readable in full, or a "VM" target whose VMs (at least one) are all in scope (pool read from the
    ///     inventory, <paramref name="pools" />; missing VM: not theirs), with the node and storage of each action in their groups.
    /// </summary>
    public static bool Sees(AccessScope read, string datacenterId, PlanTargetKind kind, IReadOnlyCollection<int> vmIds, IEnumerable<ActionStepDto> steps,
        IReadOnlyDictionary<int, string?> pools)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(vmIds);
        return read.CoversDatacenter(datacenterId)
               || (kind == PlanTargetKind.Vm && vmIds.Count > 0 && vmIds.All(id => Covers(read, datacenterId, id, pools)) && steps.All(s => Within(read, datacenterId, s)));
    }

    /// <summary>Node and storage of each action within the scope of its function (otherwise: same answer as for an unknown node).</summary>
    public static bool TargetsWithin(Func<string, AccessScope> scopeOf, string datacenterId, IEnumerable<ActionStepDto> steps)
    {
        ArgumentNullException.ThrowIfNull(scopeOf);
        return steps.All(s => ActionScheduleRules.Functions(s.Kind).All(f => Within(scopeOf(f), datacenterId, s)));
    }

    /// <summary>The function of an action that is not allowed on every VM (no VM: the first one); null: everything is allowed.</summary>
    public static string? MissingFunction(Func<string, AccessScope> scopeOf, string datacenterId, IReadOnlyCollection<int> vmIds, IEnumerable<ActionStepDto> steps,
        IReadOnlyDictionary<int, string?> pools) =>
        Missing(scopeOf, datacenterId, vmIds, steps, pools)?.Function;

    /// <summary>
    ///     Like <see cref="MissingFunction" />, with the first VM (in the given order) that lacks this function, so the refusal can name it
    ///     ("Missing right on this datacenter: VmPower."); null VM: no VM ticked.
    /// </summary>
    public static (string Function, int? VmId)? Missing(Func<string, AccessScope> scopeOf, string datacenterId, IReadOnlyCollection<int> vmIds,
        IEnumerable<ActionStepDto> steps, IReadOnlyDictionary<int, string?> pools)
    {
        ArgumentNullException.ThrowIfNull(scopeOf);
        ArgumentNullException.ThrowIfNull(vmIds);
        foreach (var function in steps.SelectMany(s => ActionScheduleRules.Functions(s.Kind)).Distinct(StringComparer.Ordinal))
        {
            if (vmIds.Count == 0)
                return (function, null);
            foreach (var vmId in vmIds)
                if (!Covers(scopeOf(function), datacenterId, vmId, pools))
                    return (function, vmId);
        }

        return null;
    }

    private static bool Within(AccessScope scope, string datacenterId, ActionStepDto step) =>
        (string.IsNullOrEmpty(step.TargetNode) || scope.CoversNode(datacenterId, step.TargetNode))
        && (string.IsNullOrEmpty(step.Storage) || scope.CoversStorage(datacenterId, step.Storage));

    private static bool Covers(AccessScope scope, string datacenterId, int vmId, IReadOnlyDictionary<int, string?> pools) =>
        pools.TryGetValue(vmId, out var pool) && scope.CoversGuest(datacenterId, vmId, pool);
}
