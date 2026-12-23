using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>What the migration plan of "The whole cluster" reads on the VMs: their place, their RAM, HA and their migration constraints.</summary>
internal interface IClusterPlanReader
{
    /// <param name="datacenter">Datacenter.</param>
    /// <param name="reuseReads">Constraints kept for a while (order or choice changed in the wizard), otherwise read again.</param>
    /// <param name="ct">Cancellation.</param>
    Task<IReadOnlyList<ClusterPlanGuest>> ClusterPlanGuestsAsync(DatacenterRecord datacenter, bool reuseReads, CancellationToken ct);
}

/// <summary>Migration constraints of all VMs of the cluster, read like those of a node evacuation (same rules, HA groups included).</summary>
internal sealed partial class ToolsService : IClusterPlanReader
{
    public async Task<IReadOnlyList<ClusterPlanGuest>> ClusterPlanGuestsAsync(DatacenterRecord datacenter, bool reuseReads, CancellationToken ct)
    {
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var online = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var all = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate && online.Contains(g.Node)).OrderBy(g => g.VmId).ToList();
        var key = $"{datacenter.Id}|cluster|{string.Join(',', all.Select(g => $"{g.VmId}@{g.Node}"))}";
        if (!reuseReads)
            _Candidates.Invalidate(key);
        var keep = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(MaintenanceSettings.PreviewReuseSeconds)));
        // Keys made of the list of VMs: the old ones (VMs added, gone) forgotten once expired.
        _Candidates.Sweep();
        var candidates = await _Candidates.GetOrAddAsync(key, keep, token => CandidatesAsync(datacenter, all, token), ct);
        var affinity = all.Any(g => g.HaState is not null)
            ? await ClusterFacts.ReadHaAffinityAsync(clients.CreateReader(datacenter), ct)
            : new Dictionary<string, HaAffinity>(StringComparer.Ordinal);
        var byVm = candidates.ToDictionary(c => c.VmId);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        return
        [
            .. all.Select(g =>
            {
                var candidate = byVm[g.VmId];
                if (affinity.TryGetValue(HaSid(g), out var a))
                    candidate = Restrict(candidate, a, nodes);
                return new ClusterPlanGuest(g.VmId, g.Name, g.Type, g.Node, g.IsRunning, g.MemUsed, g.MemTotal, g.HaState, candidate,
                    DiskMoveOffer(g, candidate, storages, online));
            })
        ];
    }

    /// <summary>
    ///     Stopped VM with a local disk that no other online node can receive (no storage of the same type, <see cref="MigrationStorageRules.CanReceive" />)
    ///     and whose disk can go to a shared storage of its node; null otherwise (snapshot, lock, local resource, no shared storage).
    /// </summary>
    private static StoppedDiskMove? DiskMoveOffer(GuestSummary guest, EvacuationCandidate candidate, IReadOnlyList<StorageSummary> storages, IReadOnlySet<string> online)
    {
        if (guest.Type != GuestType.Qemu || guest.IsRunning || candidate.LocalStorages is not { Count: > 0 } local || candidate.Locked is not null
            || candidate.LocalResources.Count > 0 || candidate.Snapshots is { Count: > 0 })
            return null;
        var others = online.Where(n => n != guest.Node).ToList();
        if (others.Count == 0 || others.Any(n => MigrationStorageRules.CanReceive(n, local, storages, "images", running: false)))
            return null;
        var shared = storages.Where(s => s.Node == guest.Node && s is { Shared: true, Active: true } && s.Accepts("images"))
            .GroupBy(s => s.Storage, StringComparer.Ordinal).Select(g => g.First()).ToList();
        return shared.Count == 0 ? null : new StoppedDiskMove(others, candidate.LocalDiskTotal, shared);
    }
}
