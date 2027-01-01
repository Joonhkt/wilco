using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.SignalR;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Hubs;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Rights of a connection to the live feed: computed at connection, and what is needed to recompute them (outside "view as").</summary>
/// <param name="Access">The person's rights; null for an old token without computed rights (<paramref name="Everything" /> from its roles).</param>
/// <param name="Everything">Without computed rights: inventory read roles present.</param>
/// <param name="Inputs">What is needed to recompute the rights; null in "view as".</param>
public sealed record LiveViewer(EffectiveAccessDto? Access, bool Everything, AccessInputs? Inputs)
{
    public AccessScope Scope => Access is null ? Everything ? AccessScope.Everything : AccessScope.Nothing : AccessScope.Of(Access.Grants, Capabilities.Infrastructure);
}

/// <summary>Calls made to Proxmox by the reading of a datacenter, and readings done (load measure).</summary>
public sealed record LiveLoad(int Ticks, int Calls);

/// <summary>
///     Live measures: Proxmox is only read for what is displayed. Each page subscribes (datacenter, node, VM); a single
///     reading per datacenter, at the configured pace, serves all the sessions looking at it; nobody left: the reading stops. Each
///     session only receives what it sees (rights re-checked on subscription and when they change). Unreachable datacenter: told to the
///     pages, reading paused until the next connection check. In-memory history of 60 min at most.
/// </summary>
public interface ILiveFeed
{
    void Connect(string connectionId, LiveViewer viewer);

    /// <summary>Subscribes the connection to what it is allowed to see; the rest is refused. Returns the in-memory history.</summary>
    Task<LiveSubscribeResult> SubscribeAsync(string connectionId, IReadOnlyList<LiveTarget> targets, CancellationToken ct);

    void Unsubscribe(string connectionId, IReadOnlyList<LiveTarget> targets);

    /// <summary>Connection closed: all its subscriptions drop.</summary>
    void Forget(string connectionId);

    /// <summary>Rights changed: each connection immediately loses what it no longer sees.</summary>
    Task RevalidateAsync();

    /// <summary>Load of a datacenter's reading since startup (readings, calls to Proxmox).</summary>
    LiveLoad Load(string datacenterId);
}

internal sealed class LiveFeed(
    IHubContext<ProxmoxHub, IProxmoxHubClient> hub,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ISettingsService settings,
    IServiceProvider services,
    IStorageIoReader storageReader,
    TimeProvider time,
    ILogger<LiveFeed> logger) : ILiveFeed, IDisposable
{
    /// <summary>Step of a node's history in Proxmox (rrddata "hour"): its network is not re-read more often.</summary>
    private static readonly TimeSpan _NodeRrdStep = TimeSpan.FromSeconds(60);

    /// <summary>Targets followed by one connection: far above what a page shows, so that a reader cannot make them grow without end.</summary>
    internal const int MaxTargets = 1000;

    private readonly Lock _Lock = new();
    private readonly Dictionary<string, Connection> _Connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Loop> _Loops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LiveHistory> _Histories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Ticks, int Calls)> _Load = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _Stopping = new();

    public void Connect(string connectionId, LiveViewer viewer)
    {
        lock (_Lock)
            _Connections[connectionId] = new Connection(viewer);
    }

    public async Task<LiveSubscribeResult> SubscribeAsync(string connectionId, IReadOnlyList<LiveTarget> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(targets);
        Connection? connection;
        lock (_Lock)
            connection = _Connections.GetValueOrDefault(connectionId);
        if (connection is null)
            return new LiveSubscribeResult { Refused = targets };

        // Rights recomputed during the check (RevalidateAsync): it was made with the previous ones, it is redone with the current
        // ones; never a target added on stale rights. Three changes in a row: everything is refused.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            LiveViewer viewer;
            lock (_Lock)
                viewer = connection.Viewer;
            var accepted = new List<LiveTarget>();
            var refused = new List<LiveTarget>();
            foreach (var target in targets.Distinct())
                (accepted.Count < MaxTargets && await AllowsAsync(viewer.Scope, target, ct) ? accepted : refused).Add(target);

            List<LiveTarget> all;
            lock (_Lock)
            {
                // Closed during the check: nothing is started for it.
                if (!_Connections.ContainsKey(connectionId))
                    return new LiveSubscribeResult { Refused = targets };
                if (!ReferenceEquals(connection.Viewer, viewer))
                    continue;
                foreach (var target in accepted.ToList())
                {
                    if (connection.Targets.Count >= MaxTargets && !connection.Targets.Contains(target))
                    {
                        accepted.Remove(target);
                        refused.Add(target);
                        continue;
                    }

                    connection.Targets.Add(target);
                    if (!_Loops.TryGetValue(target.DatacenterId, out var loop))
                        Start(target.DatacenterId);
                    else if (loop.Paused)
                        // Page opening on a paused datacenter: new attempt right away, without waiting for the next check.
                        loop.Wake.TrySetResult();
                }

                all = [.. connection.Targets];
            }

            return new LiveSubscribeResult
            {
                Accepted = accepted, Refused = refused, History = HistoryFor(accepted.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal), all),
                RhythmSeconds = Rhythm()
            };
        }

        return new LiveSubscribeResult { Refused = targets };
    }

    public void Unsubscribe(string connectionId, IReadOnlyList<LiveTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        lock (_Lock)
        {
            if (_Connections.TryGetValue(connectionId, out var connection))
                connection.Targets.ExceptWith(targets);
        }
    }

    public void Forget(string connectionId)
    {
        lock (_Lock)
            _Connections.Remove(connectionId);
    }

    /// <summary>
    ///     One re-check at a time: two rights changes close together (given then removed) start two passes; without ordering, the
    ///     first could finish after the second and put back on the connection the rights from before the removal.
    /// </summary>
    private readonly SemaphoreSlim _Revalidation = new(1, 1);

    public async Task RevalidateAsync()
    {
        await _Revalidation.WaitAsync();
        try
        {
            await RevalidateOnceAsync();
        }
        finally
        {
            _Revalidation.Release();
        }
    }

    private async Task RevalidateOnceAsync()
    {
        List<(string Id, Connection Connection)> tracked;
        lock (_Lock)
            tracked = [.. _Connections.Where(c => c.Value.Viewer.Inputs is not null).Select(c => (c.Key, c.Value))];
        if (tracked.Count == 0)
            return;
        // Resolved here: the rights computation notifies real time when they change (circular dependency otherwise).
        var resolver = services.GetRequiredService<IAccessResolver>();
        foreach (var (id, connection) in tracked)
            try
            {
                await RevalidateAsync(resolver, id, connection);
            }
            catch (Exception ex)
            {
                // Rights unknown: this connection keeps nothing it followed with the previous ones; the others are still judged.
                lock (_Lock)
                {
                    connection.Viewer = connection.Viewer with { Access = null, Everything = false };
                    connection.Targets.Clear();
                }

                logger.LogWarning(ex, "Abonnements au direct d'une connexion retirés : droits non relus après un changement");
            }
    }

    private async Task RevalidateAsync(IAccessResolver resolver, string id, Connection connection)
    {
        var access = await resolver.ResolveAsync(connection.Viewer.Inputs!, CancellationToken.None);
        var viewer = connection.Viewer with { Access = access };
        var seen = new HashSet<LiveTarget>();
        var lost = new List<LiveTarget>();
        while (true)
        {
            // The new rights are only set once ALL the current targets have been re-checked with them: a target subscribed
            // during the check (checked with the previous rights) is re-checked in the next round, never forgotten.
            List<LiveTarget> pending;
            lock (_Lock)
            {
                if (!_Connections.ContainsKey(id))
                    return;
                pending = [.. connection.Targets.Where(t => !seen.Contains(t))];
                if (pending.Count == 0)
                {
                    connection.Viewer = viewer;
                    connection.Targets.ExceptWith(lost);
                    return;
                }
            }

            foreach (var target in pending)
            {
                seen.Add(target);
                if (!await AllowsAsync(viewer.Scope, target, CancellationToken.None))
                    lost.Add(target);
            }
        }
    }

    /// <summary>Targets followed by a connection (read by the rights tests).</summary>
    internal IReadOnlyCollection<LiveTarget> TargetsOf(string connectionId)
    {
        lock (_Lock)
            return _Connections.TryGetValue(connectionId, out var connection) ? [.. connection.Targets] : [];
    }

    public LiveLoad Load(string datacenterId)
    {
        lock (_Lock)
            return _Load.TryGetValue(datacenterId, out var load) ? new LiveLoad(load.Ticks, load.Calls) : new LiveLoad(0, 0);
    }

    public void Dispose()
    {
        _Stopping.Cancel();
        _Stopping.Dispose();
        _Revalidation.Dispose();
    }

    /// <summary>Datacenter or node: the whole datacenter; VM: the VM (its pool included).</summary>
    private async Task<bool> AllowsAsync(AccessScope scope, LiveTarget target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(target.DatacenterId))
            return false;
        try
        {
            switch (target.Kind)
            {
                case LiveTargetKind.Datacenter:
                    return scope.CoversDatacenter(target.DatacenterId) && await inventory.GetDatacenterAsync(target.DatacenterId, ct) is not null;
                case LiveTargetKind.Node:
                    return ProxmoxValidator.NodeName(target.Node) is null && scope.CoversDatacenter(target.DatacenterId)
                                                                    && await inventory.GetDatacenterAsync(target.DatacenterId, ct) is not null;
                case LiveTargetKind.Guest:
                    if (target.VmId is not { } vmId || !scope.TouchesDatacenter(target.DatacenterId))
                        return false;
                    var guest = await inventory.FindGuestAsync(target.DatacenterId, vmId, ct);
                    return scope.CoversGuest(target.DatacenterId, vmId, guest.Guest.Pool);
                default:
                    return false;
            }
        }
        catch (ApiException)
        {
            // Unknown datacenter or VM (or datacenter unreachable at the first inventory reading): refused, as outside the rights.
            return false;
        }
    }

    private int Rhythm() => (int)Math.Clamp(settings.GetInteger(DirectSettings.RhythmSeconds), 1, 3600);

    private IReadOnlyList<LiveSampleDto> HistoryFor(IEnumerable<string> datacenters, IReadOnlyCollection<LiveTarget> targets)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
        {
            return
            [
                .. datacenters.SelectMany(dc => _Histories.TryGetValue(dc, out var history) ? Trimmed(history, now).For(targets) : []).OrderBy(s => s.At)
            ];
        }

        static LiveHistory Trimmed(LiveHistory history, DateTimeOffset now)
        {
            history.Trim(now);
            return history;
        }
    }

    /// <summary>Starts the reading of a datacenter (under the lock).</summary>
    private void Start(string datacenterId)
    {
        var loop = new Loop();
        _Loops[datacenterId] = loop;
        _Histories.TryAdd(datacenterId, new LiveHistory());
        loop.Task = Task.Run(() => RunAsync(datacenterId, loop, _Stopping.Token));
    }

    /// <summary>Current subscriptions to this datacenter; none: the reading stops (removed under the lock, a resumption starts one again).</summary>
    private LiveWants? WantsOrStop(string datacenterId, Loop loop)
    {
        lock (_Lock)
        {
            var targets = _Connections.Values.SelectMany(c => c.Targets).Where(t => t.DatacenterId == datacenterId).ToList();
            if (targets.Count > 0)
                return LiveWants.Of(targets);
            if (_Loops.GetValueOrDefault(datacenterId) == loop)
                _Loops.Remove(datacenterId);
            return null;
        }
    }

    private async Task RunAsync(string datacenterId, Loop loop, CancellationToken ct)
    {
        var state = new ReadState();
        try
        {
            while (!ct.IsCancellationRequested && WantsOrStop(datacenterId, loop) is { } wants)
            {
                var at = time.GetUtcNow();
                LiveSampleDto sample;
                var calls = 0;
                try
                {
                    sample = await ReadAsync(datacenterId, wants, state, at, () => Interlocked.Increment(ref calls), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogDebug("Direct : datacenter {DatacenterId} illisible, lecture en pause ({Message})", datacenterId, ex.Message);
                    sample = new LiveSampleDto { DatacenterId = datacenterId, At = at, Reachable = false };
                }

                lock (_Lock)
                {
                    var load = _Load.GetValueOrDefault(datacenterId);
                    _Load[datacenterId] = (load.Ticks + 1, load.Calls + calls);
                    if (_Histories.TryGetValue(datacenterId, out var history))
                        history.Add(sample);
                }

                await PushAsync(sample);
                if (sample.Reachable)
                {
                    // One reading at a time: the next starts at the next interval, or at the end of this one if it lasted longer.
                    // A page subscribing during the wait wakes it (long pace: no need to wait an hour for the first reading).
                    await SleepAsync(loop, LiveRhythm.Wait(Rhythm(), time.GetUtcNow() - at), ct);
                    continue;
                }

                // Unreachable: paused until the next connection check (header badges), or a page opening.
                Task wake;
                lock (_Lock)
                {
                    loop.Wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    loop.Paused = true;
                    wake = loop.Wake.Task;
                }

                await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(Math.Max(Rhythm(), settings.GetInteger(DashboardSettings.PingSeconds))), time, ct), wake);
                ct.ThrowIfCancellationRequested();
                lock (_Lock)
                    loop.Paused = false;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // API shutdown.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Direct : lecture du datacenter {DatacenterId} arrêtée", datacenterId);
            lock (_Lock)
            {
                if (_Loops.GetValueOrDefault(datacenterId) == loop)
                    _Loops.Remove(datacenterId);
            }
        }
    }

    /// <summary>Waits <paramref name="delay" /> or the waking of the reading (new subscription), without leaving a timer behind.</summary>
    private async Task SleepAsync(Loop loop, TimeSpan delay, CancellationToken ct)
    {
        Task wake;
        lock (_Lock)
        {
            loop.Wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            loop.Paused = true;
            wake = loop.Wake.Task;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await Task.WhenAny(Task.Delay(delay, time, stop.Token), wake);
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            await stop.CancelAsync();
            lock (_Lock)
                loop.Paused = false;
        }
    }

    private async Task<LiveSampleDto> ReadAsync(string datacenterId, LiveWants wants, ReadState state, DateTimeOffset at, Action count, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        count();
        var resources = await reader.GetAsync<List<PveResource>>("cluster/resources", ct: ct);
        var guests = state.Counters.Next(resources, at);
        var nodes = LiveReadings.NodesToRead(resources, wants);

        var ioWaits = new Dictionary<string, double?>(StringComparer.Ordinal);
        var reads = nodes.Select(async node =>
        {
            count();
            try
            {
                var status = await reader.GetAsync<JsonElement>($"nodes/{node}/status", ct: ct);
                return (node, NodeParsers.Status(status).IoWait);
            }
            catch (ApiException)
            {
                // Node restarting (still "online" in the cluster list for a few seconds): its measure is missing, the datacenter
                // is not said to be unreachable for all that (only the cluster list says so).
                return (node, (double?)null);
            }
        }).ToList();
        foreach (var (node, wait) in await Task.WhenAll(reads))
            ioWaits[node] = wait;

        var stale = nodes.Where(n => !state.Networks.TryGetValue(n, out var net) || at - net.At >= _NodeRrdStep).ToList();
        var rrds = stale.Select(async node =>
        {
            count();
            try
            {
                var points = await reader.GetAsync<List<PveNodeRrdSample>>($"nodes/{node}/rrddata",
                    new Dictionary<string, string?> { ["timeframe"] = "hour", ["cf"] = "AVERAGE" }, ct);
                return (node, Read: true, Net: LiveReadings.Network(points));
            }
            catch (ApiException)
            {
                // Same tolerance: the previous network reading is kept, re-read in the next round.
                return (node, Read: false, Net: default((double? In, double? Out)));
            }
        }).ToList();
        foreach (var (node, read, net) in await Task.WhenAll(rrds))
        {
            if (read)
                state.Networks[node] = (at, net);
        }

        var ceph = wants.Ceph && !state.CephAbsent ? await ReadCephAsync(reader, resources, state, count, ct) : null;
        var details = await ReadDetailsAsync(reader, resources, wants, state, at, count, ct);
        return LiveReadings.Build(datacenterId, at, resources, guests, wants, ioWaits,
            state.Networks.Where(n => nodes.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value.Net, StringComparer.Ordinal), ceph, details,
            StorageOf(datacenter, nodes, state, at));
    }

    /// <summary>
    ///     Non-Ceph storage of the watched nodes (ZFS pools, disks), read over SSH on each node beside the reading: the reading does not wait for it
    ///     (it attaches the last finished read), and the measure takes a bit less than the pace so that there is one at each reading.
    /// </summary>
    private IReadOnlyDictionary<string, StorageIoReading> StorageOf(DatacenterRecord datacenter, IReadOnlyList<string> nodes, ReadState state, DateTimeOffset at)
    {
        var rhythm = Rhythm();
        var seconds = Math.Clamp(rhythm - 1, NodeSshRules.StorageIoMinSeconds, NodeSshRules.StorageIoMaxSeconds);
        var retry = TimeSpan.FromSeconds(Math.Max(30, settings.GetInteger(DashboardSettings.PingSeconds)) * 2);
        return state.Storage.Collect(nodes, at, node => storageReader.ReadAsync(datacenter, node, seconds, _Stopping.Token), TimeSpan.FromSeconds(Math.Max(rhythm, seconds) * 2), retry);
    }

    /// <summary>
    ///     Per-interface and per-disk detail of only the VMs with an open detail window: one "status/current" each, in
    ///     parallel. An unreadable VM (migrated, stopped in the meantime) has no detail in this reading, the others follow.
    /// </summary>
    private static async Task<IReadOnlyDictionary<int, LiveGuestDetail>> ReadDetailsAsync(ProxmoxClient reader, IReadOnlyList<PveResource> resources, LiveWants wants,
        ReadState state, DateTimeOffset at, Action count, CancellationToken ct)
    {
        var reads = LiveReadings.DetailsToRead(resources, wants).Select(async vm =>
        {
            try
            {
                count();
                var status = await reader.GetAsync<JsonElement>($"nodes/{vm.Node}/qemu/{vm.VmId}/status/current", ct: ct);
                return (vm.VmId, Reading: (GuestLiveDto?)GuestLiveParser.Parse(status, at, false));
            }
            catch (ApiException)
            {
                return (vm.VmId, Reading: null);
            }
        }).ToList();
        var readings = (await Task.WhenAll(reads)).Where(r => r.Reading is not null).ToDictionary(r => r.VmId, r => r.Reading!);
        return state.Details.Next(readings);
    }

    /// <summary>
    ///     Ceph: status then OSD tree, asked of the node that answered last time; a node without pveceph moves to the next; none:
    ///     Ceph absent, no longer asked for as long as the reading runs.
    /// </summary>
    internal static async Task<LiveCephMeasures?> ReadCephAsync(ProxmoxClient reader, IReadOnlyList<PveResource> resources, ReadState state, Action count,
        CancellationToken ct)
    {
        var online = resources.Where(r => r.Type == "node" && r.Status == "online" && r.Node is not null).Select(r => r.Node!).Order(StringComparer.Ordinal)
            .OrderBy(n => n == state.CephNode ? 0 : 1).ToList();
        var failed = false;
        foreach (var node in online)
        {
            JsonElement status;
            try
            {
                count();
                status = await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/status", ct: ct);
            }
            catch (ApiException ex) when (CephReader.IsNotInstalled(ex))
            {
                continue;
            }
            catch (ApiException ex) when (ex.StatusCode == 403)
            {
                // Token without a Ceph right: permanent, like "not installed" (Ceph is no longer asked for at each reading).
                continue;
            }
            catch (ApiException)
            {
                // Monitors without quorum, node restarting, token without a Ceph right: the next node tries; Ceph is still re-read at the next reading.
                failed = true;
                continue;
            }

            state.CephNode = node;
            JsonElement? tree = null;
            try
            {
                count();
                tree = await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/osd", ct: ct);
            }
            catch (ApiException)
            {
                // Unreadable tree (rights): throughput and IOPS without latency.
            }

            return LiveReadings.Ceph(status, tree);
        }

        state.CephAbsent = online.Count > 0 && !failed;
        return null;
    }

    private async Task PushAsync(LiveSampleDto sample)
    {
        List<(string Id, LiveSampleDto Sample)> sends;
        lock (_Lock)
        {
            sends =
            [
                .. _Connections.Select(c => (c.Key, Sample: LiveFilter.For(sample, c.Value.Targets)))
                    .Where(c => c.Sample is not null && (!c.Sample.Reachable || c.Sample.Nodes.Count > 0 || c.Sample.Guests.Count > 0 || c.Sample.Ceph is not null))
                    .Select(c => (c.Key, c.Sample!))
            ];
        }

        foreach (var (id, filtered) in sends)
        {
            try
            {
                await hub.Clients.Client(id).LiveSample(filtered);
            }
            catch (Exception ex)
            {
                logger.LogDebug("Direct : relevé non envoyé à {ConnectionId} ({Message})", id, ex.Message);
            }
        }
    }

    private sealed class Connection(LiveViewer viewer)
    {
        public LiveViewer Viewer { get; set; } = viewer;
        public HashSet<LiveTarget> Targets { get; } = [];
    }

    /// <summary>Reading of a datacenter; paused (unreachable), <see cref="Wake" /> restarts it (fields read under the lock).</summary>
    private sealed class Loop
    {
        public Task? Task { get; set; }
        public bool Paused { get; set; }
        public TaskCompletionSource Wake { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Memory of a reading: counters of the VMs (and of their detail), node network (re-read every minute), node answering for Ceph.</summary>
    internal sealed class ReadState
    {
        public LiveCounterMemory Counters { get; } = new();
        public LiveDetailMemory Details { get; } = new();
        public LiveStorageMemory Storage { get; } = new();
        public Dictionary<string, (DateTimeOffset At, (double? In, double? Out) Net)> Networks { get; } = new(StringComparer.Ordinal);
        public string? CephNode { get; set; }
        public bool CephAbsent { get; set; }
    }
}
