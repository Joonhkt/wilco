using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     What a reading reads, from the current subscriptions: wanted nodes, Ceph, VMs whose series is kept (<paramref name="Guests" />),
///     including those that want the detail per interface and per disk (<paramref name="Details" />, one more read each).
/// </summary>
internal sealed record LiveWants(bool AllNodes, IReadOnlySet<string> Nodes, bool Ceph, IReadOnlySet<int> Guests, IReadOnlySet<int>? Details = null)
{
    public bool NodeWanted(string node) => AllNodes || Nodes.Contains(node);

    /// <summary>Union of the subscriptions of a datacenter.</summary>
    public static LiveWants Of(IEnumerable<LiveTarget> targets)
    {
        var list = targets.ToList();
        return new LiveWants(list.Any(t => t.Kind == LiveTargetKind.Datacenter),
            list.Where(t => t.Kind == LiveTargetKind.Node).Select(t => t.Node).OfType<string>().ToHashSet(StringComparer.Ordinal),
            list.Any(t => t.Kind == LiveTargetKind.Datacenter),
            list.Where(t => t.Kind == LiveTargetKind.Guest).Select(t => t.VmId).OfType<int>().ToHashSet(),
            list.Where(t => t.Kind == LiveTargetKind.Guest && t.Detail).Select(t => t.VmId).OfType<int>().ToHashSet());
    }
}

/// <summary>
///     Cumulative counters of each VM at the previous reading (network and disk of /cluster/resources), to derive rates from them. Specific to
///     the loop of one datacenter, never shared between threads.
/// </summary>
internal sealed class LiveCounterMemory
{
    private Dictionary<int, (DateTimeOffset At, PveResource Resource)> _Previous = [];

    /// <summary>Measures of the running VMs of this reading, rates computed since the previous one; the reading becomes the reference.</summary>
    public IReadOnlyList<LiveGuestPoint> Next(IReadOnlyList<PveResource> resources, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var current = new Dictionary<int, (DateTimeOffset, PveResource)>();
        var points = new List<LiveGuestPoint>();
        foreach (var r in resources.Where(r => r.Type is "qemu" or "lxc" && r.VmId is not null && r.Node is not null && GuestStatuses.IsRunning(r.Status) && r.Template is not 1))
        {
            var vmId = r.VmId!.Value;
            current[vmId] = (at, r);
            // Same node only: a migrated VM starts again from new counters on its new node.
            var before = _Previous.TryGetValue(vmId, out var p) && p.Resource.Node == r.Node ? p : default;
            var seconds = before.Resource is null ? 0 : (at - before.At).TotalSeconds;
            points.Add(new LiveGuestPoint(vmId, r.Node!, new LiveMeasures
            {
                Cpu = r.Cpu,
                MemUsed = r.Mem,
                MemTotal = r.MaxMem,
                NetIn = LiveRates.PerSecond(before.Resource?.NetIn, r.NetIn, seconds),
                NetOut = LiveRates.PerSecond(before.Resource?.NetOut, r.NetOut, seconds),
                DiskRead = LiveRates.PerSecond(before.Resource?.DiskRead, r.DiskRead, seconds),
                DiskWrite = LiveRates.PerSecond(before.Resource?.DiskWrite, r.DiskWrite, seconds)
            }));
        }

        _Previous = current;
        return points;
    }
}

/// <summary>Rates per interface and IOPS per disk of a VM at a reading (<see cref="GuestLiveRates" />).</summary>
internal sealed record LiveGuestDetail(IReadOnlyList<NicRate> Nics, IReadOnlyList<DiskRate> Disks);

/// <summary>
///     Counters per interface and per disk of the VMs followed in detail at the previous reading, to derive rates from them. Specific to the loop
///     of one datacenter; a VM that is no longer followed is forgotten (its next reading starts again without a rate).
/// </summary>
internal sealed class LiveDetailMemory
{
    private Dictionary<int, GuestLiveDto> _Previous = [];

    /// <summary>Rates of these readings since the previous ones; they become the reference.</summary>
    public IReadOnlyDictionary<int, LiveGuestDetail> Next(IReadOnlyDictionary<int, GuestLiveDto> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var details = readings.ToDictionary(r => r.Key, r =>
        {
            var before = _Previous.GetValueOrDefault(r.Key);
            return new LiveGuestDetail(GuestLiveRates.Nics(before, r.Value), GuestLiveRates.Disks(before, r.Value));
        });
        _Previous = new Dictionary<int, GuestLiveDto>(readings);
        return details;
    }
}

/// <summary>
///     Live reading of a datacenter (pure core, tested): nodes and VMs of /cluster/resources, I/O wait from the status of each node, network
///     of the node read from its history (Proxmox only gives it per minute), node disk = sum of its VMs, Ceph (rates, IOPS, latency).
///     Only the requested series appear in it; all VMs are used for the disk of the nodes.
/// </summary>
internal static class LiveReadings
{
    public static LiveSampleDto Build(string datacenterId, DateTimeOffset at, IReadOnlyList<PveResource> resources, IReadOnlyList<LiveGuestPoint> guests,
        LiveWants wants, IReadOnlyDictionary<string, double?> ioWaits, IReadOnlyDictionary<string, (double? In, double? Out)> networks, LiveCephMeasures? ceph,
        IReadOnlyDictionary<int, LiveGuestDetail>? details = null, IReadOnlyDictionary<string, StorageIoReading>? storage = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(wants);
        var nodes = resources.Where(r => r.Type == "node" && r.Node is not null && r.Status == "online" && wants.NodeWanted(r.Node))
            .OrderBy(r => r.Node, StringComparer.Ordinal)
            .Select(r =>
            {
                var (read, write) = LiveRates.NodeDisk(guests, r.Node!);
                var net = networks.GetValueOrDefault(r.Node!);
                return new LiveNodePoint(r.Node!, new LiveMeasures
                {
                    Cpu = r.Cpu, MemUsed = r.Mem, MemTotal = r.MaxMem, NetIn = net.In, NetOut = net.Out, DiskRead = read, DiskWrite = write,
                    IoWait = ioWaits.GetValueOrDefault(r.Node!)
                }, wants.Nodes.Contains(r.Node!) ? TopGuests(resources, r.Node!) : null, StorageOf(storage, r.Node!), storage?.GetValueOrDefault(r.Node!)?.IostatMissing == true,
                    storage?.GetValueOrDefault(r.Node!)?.IostatError);
            })
            .ToList();
        return new LiveSampleDto
        {
            DatacenterId = datacenterId, At = at, Nodes = nodes, Guests =
            [
                .. guests.Where(g => wants.Guests.Contains(g.VmId))
                    .Select(g => details?.GetValueOrDefault(g.VmId) is { } detail ? g with { Nics = detail.Nics, Disks = detail.Disks } : g)
            ],
            Ceph = wants.Ceph ? ceph : null
        };
    }

    /// <summary>Pools and disks read on the node; null without a reading, or when it returned nothing (neither ZFS nor iostat).</summary>
    private static IReadOnlyList<LiveStorageMeasures>? StorageOf(IReadOnlyDictionary<string, StorageIoReading>? storage, string node) =>
        storage?.GetValueOrDefault(node) is { Items.Count: > 0 } reading ? reading.Items : null;

    /// <summary>
    ///     Running VMs of a node that take the most CPU and RAM (5 of each, merged), taken from the list already read: no extra
    ///     call. Templates and stopped VMs discarded.
    /// </summary>
    public static IReadOnlyList<LiveTopGuest> TopGuests(IReadOnlyList<PveResource> resources, string node)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return LiveTops.Keep(resources
            .Where(r => r.Type is "qemu" or "lxc" && r.VmId is not null && r.Node == node && GuestStatuses.IsRunning(r.Status) && r.Template is not 1)
            .Select(r => new LiveTopGuest(r.VmId!.Value, r.Name ?? "", (r.Cpu ?? 0) * (r.MaxCpu ?? 0), (int)(r.MaxCpu ?? 0), r.Mem ?? 0, r.MaxMem ?? 0)));
    }

    /// <summary>Running VMs (virtual machines only: a container has no detail) whose detail is wanted, with their current node.</summary>
    public static IReadOnlyList<(int VmId, string Node)> DetailsToRead(IReadOnlyList<PveResource> resources, LiveWants wants)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(wants);
        return
        [
            .. resources.Where(r => r.Type == "qemu" && r.VmId is { } id && r.Node is not null && GuestStatuses.IsRunning(r.Status) && r.Template is not 1
                                    && wants.Details?.Contains(id) == true)
                .Select(r => (r.VmId!.Value, r.Node!))
        ];
    }

    /// <summary>Nodes to read one by one (status, network history): online and requested.</summary>
    public static IReadOnlyList<string> NodesToRead(IReadOnlyList<PveResource> resources, LiveWants wants) =>
        [.. resources.Where(r => r.Type == "node" && r.Node is not null && r.Status == "online" && wants.NodeWanted(r.Node)).Select(r => r.Node!).Order(StringComparer.Ordinal)];

    /// <summary>Last point of a node's history that has a network rate (the current point is often empty).</summary>
    public static (double? In, double? Out) Network(IEnumerable<PveNodeRrdSample> points) =>
        points.Where(p => p.NetIn is not null || p.NetOut is not null).OrderBy(p => p.Time).LastOrDefault() is { } last ? (last.NetIn, last.NetOut) : (null, null);

    /// <summary>Ceph: rates and IOPS of "ceph status" (pgmap), average latency of the OSDs in service (OSD tree, null without it).</summary>
    public static LiveCephMeasures Ceph(JsonElement status, JsonElement? osdTree)
    {
        var pgs = CephStatusParser.Pgs(status);
        double? latency = null;
        if (osdTree is { } tree)
        {
            var values = CephOsdTreeParser.Parse(tree, "").Hosts.SelectMany(h => h.Osds).Where(o => o.Up)
                .Select(o => o.CommitLatencyMs ?? o.ApplyLatencyMs).OfType<double>().ToList();
            latency = values.Count == 0 ? null : Math.Round(values.Average(), 2);
        }

        return new LiveCephMeasures
        {
            ReadBytes = pgs.ReadBytesPerSecond, WriteBytes = pgs.WriteBytesPerSecond, ReadOps = pgs.ReadOpsPerSecond, WriteOps = pgs.WriteOpsPerSecond,
            LatencyMs = latency
        };
    }
}
