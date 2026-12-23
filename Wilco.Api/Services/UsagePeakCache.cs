using System.Collections.Concurrent;
using System.Threading.Channels;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>History of a node: busy cores / cores, RAM, system disk, I/O wait (fraction; empty if not read).</summary>
internal sealed record NodeHistory(IReadOnlyList<UsageSample> Cpu, IReadOnlyList<UsageSample> Mem, IReadOnlyList<UsageSample> Root,
    IReadOnlyList<UsageSample>? IoWait = null);

/// <summary>History of a VM: busy vCPUs / vCPUs, RAM.</summary>
internal sealed record GuestHistory(IReadOnlyList<UsageSample> Cpu, IReadOnlyList<UsageSample> Mem);

/// <summary>Histories of a PBS server: CPU, RAM and usage of each datastore.</summary>
internal sealed record PbsHistory(
    DateTimeOffset ReadAt,
    IReadOnlyList<UsageSample> Cpu,
    IReadOnlyList<UsageSample> Mem,
    IReadOnlyDictionary<string, IReadOnlyList<UsageSample>> Datastores);

/// <summary>
///     Histories of a datacenter, read together in the background (<see cref="UsagePeakRefresher" />), with the size of all disks of each VM
///     (storage content): Proxmox only gives the boot disk in /cluster/resources.
/// </summary>
internal sealed record DatacenterHistory(
    DateTimeOffset ReadAt,
    IReadOnlyDictionary<string, NodeHistory> Nodes,
    IReadOnlyDictionary<string, IReadOnlyList<UsageSample>> Storages,
    IReadOnlyDictionary<int, GuestHistory> Guests,
    IReadOnlyDictionary<int, long>? DiskSizes = null)
{
    /// <summary>Key of a storage: its name if shared (a single reading for all nodes), otherwise "node|name".</summary>
    public static string StorageKey(StorageSummary storage) => storage.Shared ? storage.Storage : $"{storage.Node}|{storage.Storage}";
}

/// <summary>
///     Maxima of the period ("max 24 h") kept in memory: the Proxmox histories (rrddata "day", MAX consolidation) of the nodes,
///     storages and running VMs, re-read in the background by <see cref="UsagePeakRefresher" />. Inventory readings take their maxima from
///     it without ever waiting for Proxmox; a datacenter not yet read has none (the pages then show the current value only) and its
///     reading is requested immediately. The computation is that of the pure core <see cref="UsagePeak" /> (a total: aggregated series,
///     point by point).
/// </summary>
internal sealed class UsagePeakCache(ISettingsService settings, TimeProvider time, GuestCreationCache? creations = null) : IGuestStateKeeper
{
    private readonly ConcurrentDictionary<string, DatacenterHistory> _Histories = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PbsHistory> _Pbs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _Requested = new(StringComparer.Ordinal);

    /// <summary>Datacenters whose reading is requested (never read): the refresher gets to it without waiting for its interval.</summary>
    public Channel<string> Requests { get; } = Channel.CreateBounded<string>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropWrite });

    public int Hours => (int)Math.Max(1, settings.GetInteger(InterfaceSettings.PeakHours));

    private long Since => time.GetUtcNow().AddHours(-Hours).ToUnixTimeSeconds();

    /// <summary>Instant (Unix seconds) of the node's highest reading over the last <paramref name="hours" /> hours (RAM or CPU); null without
    /// history.</summary>
    public long? NodePeakTime(string datacenterId, string node, bool memory, int hours) =>
        Get(datacenterId) is { } history && history.Nodes.TryGetValue(node, out var series)
            ? UsagePeak.Peak(memory ? series.Mem : series.Cpu, time.GetUtcNow().AddHours(-Math.Max(1, hours)).ToUnixTimeSeconds())?.Time
            : null;

    public DatacenterHistory? Get(string datacenterId) => _Histories.GetValueOrDefault(datacenterId);

    public void Set(string datacenterId, DatacenterHistory history)
    {
        _Histories[datacenterId] = history;
        _Requested.TryRemove(datacenterId, out _);
    }

    /// <summary>
    ///     Datacenter tasks (cluster list): forgets the maxima of each number that a creation, deletion or restore finished
    ///     after their reading contradicts (<see cref="GuestCreationRules.PeaksOutdated" />).
    /// </summary>
    public void Seen(string datacenterId, IEnumerable<(int VmId, string? Type, string? Status, DateTimeOffset? Start, DateTimeOffset? End)> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (Get(datacenterId) is not { } history)
            return;
        Forget(datacenterId, tasks.Where(t => history.Guests.ContainsKey(t.VmId) && GuestCreationRules.PeaksOutdated(history.ReadAt, t.Type, t.Status, t.Start, t.End))
            .Select(t => t.VmId).ToHashSet());
    }

    /// <summary>VM born under this number (clone, new VM launched by wilco): the kept maxima are those of the number's old VM, forgotten.</summary>
    public void ForgetGuest(string datacenterId, int vmId) => Forget(datacenterId, new HashSet<int> { vmId });

    /// <summary>Finished VMs (<see cref="GuestLives" />): maxima read before the end, those of the number's old VM, forgotten.</summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        if (Get(datacenterId) is { } history && history.ReadAt < before)
            Forget(datacenterId, vmIds.ToHashSet());
        return Task.CompletedTask;
    }

    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        if (Get(datacenterId) is { } history)
            Forget(datacenterId, history.Guests.Keys.Where(id => GuestLifeRules.IsGuest(id) && !alive.Contains(id)).ToHashSet());
        return Task.CompletedTask;
    }

    private void Forget(string datacenterId, HashSet<int> vmIds)
    {
        while (vmIds.Count > 0 && Get(datacenterId) is { } history && history.Guests.Keys.Any(vmIds.Contains))
        {
            var kept = history with { Guests = history.Guests.Where(g => !vmIds.Contains(g.Key)).ToDictionary(g => g.Key, g => g.Value) };
            if (_Histories.TryUpdate(datacenterId, kept, history))
                return;
        }
    }

    /// <summary>Forgets the deleted datacenters.</summary>
    public void Keep(IReadOnlySet<string> datacenterIds)
    {
        foreach (var id in _Histories.Keys.Where(id => !datacenterIds.Contains(id)))
            _Histories.TryRemove(id, out _);
    }

    public PbsHistory? GetPbs(string serverId) => _Pbs.GetValueOrDefault(serverId);

    public void SetPbs(string serverId, PbsHistory history)
    {
        _Pbs[serverId] = history;
        _Requested.TryRemove(serverId, out _);
    }

    /// <summary>Forgets the deleted PBS servers.</summary>
    public void KeepPbs(IReadOnlySet<string> serverIds)
    {
        foreach (var id in _Pbs.Keys.Where(id => !serverIds.Contains(id)))
            _Pbs.TryRemove(id, out _);
    }

    /// <summary>Maxima of a PBS server (CPU, RAM, each readable datastore); never read, its reading is requested from the refresher.</summary>
    public PbsOverviewDto Pbs(PbsOverviewDto overview)
    {
        var history = GetPbs(overview.Server.Id);
        if (history is null)
        {
            if (_Requested.TryAdd(overview.Server.Id, 0))
                Requests.Writer.TryWrite(overview.Server.Id);
            return overview;
        }

        var since = Since;
        return overview with
        {
            CpuPeak = UsagePeak.Peak(history.Cpu, since)?.Fraction,
            MemPeak = UsagePeak.Peak(history.Mem, since)?.Fraction,
            Datastores = overview.Datastores.Select(d => d.UsageReadable && history.Datastores.TryGetValue(d.Name, out var h)
                ? d with { UsedPeak = UsagePeak.Peak(h, since)?.Fraction }
                : d).ToList()
        };
    }

    public IReadOnlyList<NodeSummary> Nodes(string datacenterId, IReadOnlyList<NodeSummary> nodes)
    {
        if (History(datacenterId) is not { } history)
            return nodes;
        var since = Since;
        return nodes.Select(n => history.Nodes.TryGetValue(n.Name, out var h) && n.Online
            ? n with
            {
                CpuPeak = UsagePeak.Peak(h.Cpu, since)?.Fraction, MemPeak = UsagePeak.Peak(h.Mem, since)?.Fraction,
                DiskPeak = UsagePeak.Peak(h.Root, since)?.Fraction,
                IoWaitPeak = h.IoWait is { } io ? UsagePeak.Peak(io, since)?.Fraction : null
            }
            : n).ToList();
    }

    private static GuestSummary WithPeaks(GuestSummary guest, UsagePeakPoint? cpu, UsagePeakPoint? mem) => guest with
    {
        CpuPeak = cpu?.Fraction, MemPeak = mem?.Fraction,
        CpuPeakAt = cpu is null ? null : DateTimeOffset.FromUnixTimeSeconds(cpu.Time), MemPeakAt = mem is null ? null : DateTimeOffset.FromUnixTimeSeconds(mem.Time)
    };

    public IReadOnlyList<GuestSummary> Guests(string datacenterId, IReadOnlyList<GuestSummary> guests)
    {
        if (History(datacenterId) is not { } history)
            return guests;
        var since = Since;
        // Disk: all the VM's disks (storage content read in the background), never less than Proxmox's boot disk.
        // Template: never any maxima; VM born after the reading (more recent kept creation): the kept ones belong to another VM of the number.
        return InventoryMapper.WithDiskSizes(guests, history.DiskSizes).Select(g => !g.IsTemplate && history.Guests.TryGetValue(g.VmId, out var h)
                                                                                  && !(creations?.Known(datacenterId, g.VmId)?.Latest > history.ReadAt)
            ? WithPeaks(g, UsagePeak.Peak(h.Cpu, since), UsagePeak.Peak(h.Mem, since))
            : g).ToList();
    }

    public IReadOnlyList<StorageSummary> Storages(string datacenterId, IReadOnlyList<StorageSummary> storages)
    {
        if (History(datacenterId) is not { } history)
            return storages;
        var since = Since;
        return storages.Select(s => history.Storages.TryGetValue(DatacenterHistory.StorageKey(s), out var h)
            ? s with { UsedPeak = UsagePeak.Peak(h, since)?.Fraction }
            : s).ToList();
    }

    /// <summary>
    ///     Maxima of a total (a datacenter, or all those of the dashboard): CPU and RAM on the aggregated series of the online nodes, storage
    ///     on that of the distinct storages. Ceph (its pools) is not in the history: its share stays today's at every instant.
    /// </summary>
    public ResourceTotals Totals(ResourceTotals totals, IReadOnlyList<PeakScope> scopes)
    {
        var since = Since;
        var nodes = new List<NodeHistory>();
        var storages = new List<IReadOnlyList<UsageSample>>();
        double cephUsed = 0, cephTotal = 0;
        foreach (var scope in scopes)
        {
            if (Get(scope.DatacenterId) is not { } history)
                return totals;
            foreach (var node in scope.Nodes.Where(n => n.Online))
            {
                // An online node without history: the total would be wrong, no maximum.
                if (!history.Nodes.TryGetValue(node.Name, out var h))
                    return totals;
                nodes.Add(h);
            }

            var distinct = scope.Storages.Where(s => s is { Active: true, Total: > 0 })
                .GroupBy(DatacenterHistory.StorageKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
            foreach (var storage in distinct.Where(s => !InventoryMapper.IsCeph(s) && !InventoryMapper.IsNas(s)))
            {
                if (history.Storages.TryGetValue(DatacenterHistory.StorageKey(storage), out var h))
                    storages.Add(h);
            }

            var (used, total) = InventoryMapper.StorageTotals(distinct.Where(InventoryMapper.IsCeph).ToList());
            cephUsed += used;
            cephTotal += total;
        }

        if (nodes.Count == 0)
            return totals;
        return totals with
        {
            CpuPeak = UsagePeak.Aggregate(nodes.Select(n => n.Cpu).ToList(), since)?.Fraction,
            MemPeak = UsagePeak.Aggregate(nodes.Select(n => n.Mem).ToList(), since)?.Fraction,
            StoragePeak = storages.Count == 0 ? null : UsagePeak.Aggregate(storages, since, cephTotal > 0 ? (cephUsed, cephTotal) : null)?.Fraction
        };
    }

    /// <summary>History of a datacenter for a caller outside the pages (Health); never read, its reading is requested without waiting for it.</summary>
    public DatacenterHistory? Request(string datacenterId) => History(datacenterId);

    /// <summary>History of the datacenter; never read, its reading is requested from the refresher (without waiting for it).</summary>
    private DatacenterHistory? History(string datacenterId)
    {
        var history = Get(datacenterId);
        if (history is null && _Requested.TryAdd(datacenterId, 0))
            Requests.Writer.TryWrite(datacenterId);
        return history;
    }
}

/// <summary>A datacenter in a total: its nodes and storages.</summary>
internal sealed record PeakScope(string DatacenterId, IReadOnlyList<NodeSummary> Nodes, IReadOnlyList<StorageSummary> Storages);
