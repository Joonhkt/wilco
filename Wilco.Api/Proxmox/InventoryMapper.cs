using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Proxmox;

/// <summary>Translation of /cluster/resources and /cluster/status into inventory objects (pure core, tested).</summary>
internal static class InventoryMapper
{
    public static GuestType? GuestTypeOf(string resourceType) => resourceType switch
    {
        "qemu" => GuestType.Qemu,
        "lxc" => GuestType.Lxc,
        _ => null
    };

    public static string PathSegment(GuestType type) => type == GuestType.Lxc ? "lxc" : "qemu";

    /// <summary>
    ///     Size of all the disks of each VM, from the content of the storages (images and rootdir, a shared storage read
    ///     once): the sum of the volumes that carry its VMID, a volume seen twice counted once.
    /// </summary>
    public static IReadOnlyDictionary<int, long> DiskSizes(IEnumerable<PveStorageContent> volumes) =>
        volumes.Where(v => v is { VmId: > 0, Size: > 0 })
            .DistinctBy(v => v.VolId, StringComparer.Ordinal)
            .GroupBy(v => v.VmId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(v => v.Size!.Value));

    /// <summary>
    ///     Disk of a VM shown everywhere: the size of all its disks when known, never less than what Proxmox gives (maxdisk,
    ///     the boot disk only for a QEMU VM), an unreadable storage not lowering the figure.
    /// </summary>
    public static IReadOnlyList<GuestSummary> WithDiskSizes(IReadOnlyList<GuestSummary> guests, IReadOnlyDictionary<int, long>? sizes) =>
        sizes is null || sizes.Count == 0
            ? guests
            : guests.Select(g => sizes.TryGetValue(g.VmId, out var size) && size > g.DiskTotal ? g with { DiskTotal = size } : g).ToList();

    /// <summary>
    ///     VMs and CTs of /cluster/resources, once each per node: Proxmox may publish the same entry twice for a short moment ("VMs that
    ///     cannot migrate" of maintenance with a VM listed twice, one time in 12).
    /// </summary>
    public static IReadOnlyList<GuestSummary> Guests(DatacenterRecord datacenter, IEnumerable<PveResource> resources) =>
        resources
            .Where(r => GuestTypeOf(r.Type) is not null && r.VmId is not null)
            .DistinctBy(r => (r.Node, r.VmId))
            .Select(r => new GuestSummary
            {
                DatacenterId = datacenter.Id,
                DatacenterName = datacenter.Name,
                VmId = r.VmId!.Value,
                Type = GuestTypeOf(r.Type)!.Value,
                Name = string.IsNullOrWhiteSpace(r.Name) ? $"{r.Type}-{r.VmId}" : r.Name,
                Node = r.Node ?? "",
                Status = r.Status ?? "unknown",
                CpuUsage = r.Cpu ?? 0,
                CpuCores = (int)(r.MaxCpu ?? 0),
                MemUsed = r.Mem ?? 0,
                MemTotal = r.MaxMem ?? 0,
                DiskTotal = r.MaxDisk ?? 0,
                UptimeSeconds = r.Uptime ?? 0,
                Tags = GuestConfigParser.SplitTags(r.Tags),
                HaState = string.IsNullOrWhiteSpace(r.HaState) ? null : r.HaState,
                IsTemplate = r.Template == 1,
                Lock = string.IsNullOrWhiteSpace(r.Lock) ? null : r.Lock,
                Pool = string.IsNullOrWhiteSpace(r.Pool) ? null : r.Pool
            })
            .OrderBy(g => g.VmId)
            .ToList();

    public static IReadOnlyList<NodeSummary> Nodes(
        DatacenterRecord datacenter,
        IEnumerable<PveResource> resources,
        IEnumerable<PveClusterStatusItem> clusterStatus,
        IReadOnlyList<GuestSummary> guests)
    {
        var ips = clusterStatus
            .Where(s => s.Type == "node" && s.Name is not null)
            .GroupBy(s => s.Name!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Ip, StringComparer.Ordinal);

        var byNode = guests.ToLookup(g => g.Node, StringComparer.Ordinal);
        return resources
            .Where(r => r.Type == "node" && r.Node is not null)
            .Select(r => new NodeSummary
            {
                DatacenterId = datacenter.Id,
                DatacenterName = datacenter.Name,
                Name = r.Node!,
                Status = r.Status ?? "unknown",
                Ip = ips.GetValueOrDefault(r.Node!),
                CpuUsage = r.Cpu ?? 0,
                CpuCores = (int)(r.MaxCpu ?? 0),
                MemUsed = r.Mem ?? 0,
                MemTotal = r.MaxMem ?? 0,
                DiskUsed = r.Disk ?? 0,
                DiskTotal = r.MaxDisk ?? 0,
                // Without templates (a template never runs), like the Node page: the same figure everywhere (dashboard, MCP).
                GuestCount = byNode[r.Node!].Count(g => !g.IsTemplate),
                RunningGuestCount = byNode[r.Node!].Count(g => g.IsRunning),
                UptimeSeconds = r.Uptime ?? 0,
                StatsUnavailable = StatsUnavailable(r)
            })
            .OrderBy(n => n.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    ///     Online node returned without statistics: neither <c>maxcpu</c> nor <c>maxmem</c> (absent, or 0). Proxmox removes them from
    ///     /cluster/resources when the token does not have <c>Sys.Audit</c> on <c>/nodes/&lt;nœud&gt;</c> (typically an ACL left on
    ///     <c>/nodes</c>, which replaces the one inherited from <c>/</c>): the resulting zeros are unknown, not null. An offline node
    ///     is never concerned (it has no measure anyway).
    /// </summary>
    public static bool StatsUnavailable(PveResource node) =>
        node.Status == "online" && node.MaxMem is null or <= 0 && node.MaxCpu is null or <= 0;

    /// <summary>
    ///     Content types of a storage, sorted: Proxmox returns them in an order that changes from one reading to another
    ///     ("images,rootdir" then "rootdir,images"); sorted, two lines can be compared by eye.
    /// </summary>
    public static string SortedContent(string? content) =>
        string.Join(',', (content ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    public static IReadOnlyList<StorageSummary> Storages(DatacenterRecord datacenter, IEnumerable<PveResource> resources) =>
        resources
            .Where(r => r.Type == "storage" && r.Storage is not null)
            .Select(r => new StorageSummary
            {
                DatacenterId = datacenter.Id,
                Storage = r.Storage!,
                Node = r.Node ?? "",
                Type = r.PluginType ?? "",
                Shared = r.Shared == 1,
                Active = r.Status == "available",
                Used = r.Disk ?? 0,
                Total = r.MaxDisk ?? 0,
                Content = SortedContent(r.Content)
            })
            .OrderBy(s => s.Storage, StringComparer.Ordinal)
            .ThenBy(s => s.Node, StringComparer.Ordinal)
            .ToList();

    /// <summary>Totals (see <see cref="StorageTotals" /> for storage).</summary>
    public static ResourceTotals Totals(IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests, IReadOnlyList<StorageSummary> storages)
    {
        var online = nodes.Where(n => n.Online).ToList();
        var cores = online.Sum(n => n.CpuCores);
        var (storageUsed, storageTotal) = StorageTotals(storages);

        var realGuests = guests.Where(g => !g.IsTemplate).ToList();
        return new ResourceTotals
        {
            NodesOnline = online.Count,
            NodesTotal = nodes.Count,
            GuestsRunning = realGuests.Count(g => g.IsRunning),
            GuestsTotal = realGuests.Count,
            CpuUsage = cores == 0 ? 0 : online.Sum(n => n.CpuUsage * n.CpuCores) / cores,
            CpuCores = cores,
            MemUsed = online.Sum(n => n.MemUsed),
            MemTotal = online.Sum(n => n.MemTotal),
            StorageUsed = storageUsed,
            StorageTotal = storageTotal
        };
    }

    /// <summary>Ceph storage (RBD or CephFS): its pools share the space of the Ceph cluster.</summary>
    public static bool IsCeph(StorageSummary storage) => storage.Type is "rbd" or "cephfs";

    /// <summary>
    ///     NAS or SAN (NFS, CIFS, PBS, GlusterFS, iSCSI…, or any shared storage other than Ceph): outside the common storage of the totals (a
    ///     28 TB NAS crushed the percentage); its detail stays on the storage pages.
    /// </summary>
    public static bool IsNas(StorageSummary storage) =>
        !IsCeph(storage) && (storage.Shared || storage.Type is "nfs" or "cifs" or "pbs" or "glusterfs" or "iscsi" or "iscsidirect" or "esxi");

    /// <summary>
    ///     Total storage of a datacenter, called "common": Ceph and local storages of the nodes only (NAS excluded: <see cref="IsNas" />).
    ///     <list type="bullet">
    ///         <item>A Ceph storage appears once per node in /cluster/resources: it is counted only once.</item>
    ///         <item>
    ///             Ceph storages (one per RBD pool, plus CephFS) share the same space: each one announces "used + free space of the
    ///             pool" (max_avail, already net of copies). Adding them up would count the free space as many times as there are pools: we
    ///             count their used spaces plus the largest free space, only once. Net (usable) capacity, never the raw capacity of the
    ///             disks (three copies: the raw figure triples the really usable space).
    ///         </item>
    ///         <item>
    ///             Two RBD storages on the same pool announce exactly the same used and the same total: counted only once.
    ///         </item>
    ///         <item>
    ///             Pools of different disk classes (ssd, hdd): their free spaces would add up, but /cluster/resources does not
    ///             say the class of a storage; the rule above (the largest free space, once) is kept, even if it underestimates.
    ///         </item>
    ///     </list>
    /// </summary>
    public static (long Used, long Total) StorageTotals(IReadOnlyList<StorageSummary> storages)
    {
        var distinct = storages
            .Where(s => s is { Active: true, Total: > 0 } && !IsNas(s))
            .GroupBy(s => s.Shared ? $"{s.DatacenterId}|{s.Storage}" : $"{s.DatacenterId}|{s.Node}|{s.Storage}", StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

        var others = distinct.Where(s => !IsCeph(s)).ToList();
        var used = others.Sum(s => s.Used);
        var total = others.Sum(s => s.Total);

        // Same pool seen by two storages (same used, same total): only once.
        var cephStorages = distinct.Where(IsCeph).DistinctBy(s => (s.DatacenterId, s.Used, s.Total)).ToList();
        if (cephStorages.Count == 0)
            return (used, total);

        var cephUsed = cephStorages.Sum(s => s.Used);
        return (used + cephUsed, total + cephUsed + cephStorages.Max(s => Math.Max(0, s.Total - s.Used)));
    }

    /// <summary>
    ///     Owned capacity of a datacenter (infrastructure cost, Pilotage): RAM of all its nodes and common storage of all their
    ///     storages (<see cref="StorageTotals" />), online or not: a powered-off node does not lower the cost.
    /// </summary>
    public static (long Ram, long Storage) HardwareTotals(IReadOnlyList<NodeSummary> nodes, IReadOnlyList<StorageSummary> storages) =>
        (nodes.Sum(n => n.MemTotal), StorageTotals([.. storages.Select(s => s with { Active = true })]).Total);

    public static ResourceTotals Sum(IEnumerable<ResourceTotals> totals)
    {
        var list = totals.ToList();
        var cores = list.Sum(t => t.CpuCores);
        return new ResourceTotals
        {
            NodesOnline = list.Sum(t => t.NodesOnline),
            NodesTotal = list.Sum(t => t.NodesTotal),
            GuestsRunning = list.Sum(t => t.GuestsRunning),
            GuestsTotal = list.Sum(t => t.GuestsTotal),
            CpuUsage = cores == 0 ? 0 : list.Sum(t => t.CpuUsage * t.CpuCores) / cores,
            CpuCores = cores,
            MemUsed = list.Sum(t => t.MemUsed),
            MemTotal = list.Sum(t => t.MemTotal),
            StorageUsed = list.Sum(t => t.StorageUsed),
            StorageTotal = list.Sum(t => t.StorageTotal)
        };
    }

    public static (string? ClusterName, bool? Quorate) Cluster(IEnumerable<PveClusterStatusItem> clusterStatus)
    {
        var cluster = clusterStatus.FirstOrDefault(s => s.Type == "cluster");
        return cluster is null ? (null, null) : (cluster.Name, cluster.Quorate == 1);
    }
}
