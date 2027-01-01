using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

/// <summary>VM/CT resolved in its datacenter: where to send the Proxmox requests that concern it.</summary>
public sealed record GuestContext(DatacenterRecord Datacenter, GuestSummary Guest)
{
    /// <summary>Proxmox path of the VM: nodes/{noeud}/{qemu|lxc}/{vmid}.</summary>
    public string Path => $"nodes/{Guest.Node}/{InventoryMapper.PathSegment(Guest.Type)}/{Guest.VmId}";

    public string DisplayName => $"{Guest.Name} ({Guest.VmId})";
}

public interface IInventoryService
{
    /// <summary>
    ///     Inventory (home, Inventory page): the last reading of each datacenter, without waiting for Proxmox (checked in the background by
    ///     <see cref="InventoryScheduler" />, forgotten on any change); <paramref name="refresh" /> re-reads.
    /// </summary>
    Task<DashboardDto> GetDashboardAsync(string? datacenterId, bool refresh, CancellationToken ct);

    /// <summary>Last known name of a VM, even deleted since (failed tasks); null if never seen.</summary>
    string? KnownGuestName(string datacenterId, int vmId) => null;

    /// <summary>VM or container, as last read with this name; null if never seen.</summary>
    GuestType? KnownGuestType(string datacenterId, int vmId) => null;

    /// <summary>Names the VMs of the datacenter have had since startup (deleted, renamed, reused IDs included), with their last ID.</summary>
    IReadOnlyList<(int VmId, string Name)> PastGuestNames(string datacenterId) => [];

    /// <summary>Re-reads a datacenter (scheduler) and returns the fingerprint of its list (<see cref="InventoryChangeRules.ListSignature" />).</summary>
    Task<string> CheckListAsync(DatacenterRecord datacenter, CancellationToken ct);
    Task<DatacenterOverviewDto> GetOverviewAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>Datacenter generation: advances on each <see cref="Invalidate" /> (a snapshot from before a change is no longer served).</summary>
    long Generation(string datacenterId);

    /// <summary>List changed in Proxmox without an action of the application (scheduler): the generation advances, the kept readings remain.</summary>
    void NoteListChanged(string datacenterId);

    /// <summary>Read-ahead of a datacenter for the next click (inventory, cluster state, HA, version).</summary>
    Task WarmAsync(DatacenterRecord datacenter, CancellationToken ct);

    Task<GuestContext> FindGuestAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     VM re-read in Proxmox right now (cluster/resources of the VMs, without touching the caches): its current node, for the console of a VM
    ///     just started elsewhere by HA or migrated.
    /// </summary>
    Task<GuestContext> FindFreshGuestAsync(string datacenterId, int vmId, CancellationToken ct);
    Task<IReadOnlyList<StorageSummary>> GetStoragesAsync(DatacenterRecord datacenter, CancellationToken ct);
    Task<IReadOnlyList<NodeSummary>> GetNodesAsync(DatacenterRecord datacenter, CancellationToken ct);

    /// <summary>
    ///     Node re-read in Proxmox right now (cluster/resources of the nodes and cluster/status, without touching the caches): online, uptime,
    ///     address; null if it is not in the cluster. For the repeated trials of a return from maintenance.
    /// </summary>
    Task<NodeSummary?> FindFreshNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct);
    Task<IReadOnlyList<GuestSummary>> GetGuestsAsync(DatacenterRecord datacenter, CancellationToken ct);
    Task<DatacenterRecord> GetDatacenterAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Totals of a datacenter (nodes, VMs, RAM, Ceph storage included), without the load maxima: light reading for the overview.
    ///     Throws an <see cref="ApiException" /> if it is unreachable.
    /// </summary>
    Task<ResourceTotals> GetTotalsAsync(DatacenterRecord datacenter, CancellationToken ct);

    /// <summary>To call after any change: the next reading starts again from Proxmox.</summary>
    void Invalidate(string datacenterId);

    /// <summary>Conversion to template succeeded: the VM is returned as a template as long as Proxmox still shows it as a VM, and the inventory is
    /// re-read.</summary>
    void NoteTemplated(string datacenterId, int vmId);

    /// <summary>Start or shutdown succeeded: the VM is returned in this new state until Proxmox publishes it (at most one minute).</summary>
    void NotePower(string datacenterId, int vmId, string status);

    /// <summary>Names of the datacenters, nodes, VMs and pools of the last kept reading (no call to Proxmox): masked before the AI.</summary>
    IReadOnlyList<string> CachedNames();

    /// <summary>True when another datacenter has a node of this name, according to the last kept readings (no call to Proxmox).</summary>
    bool NodeNameElsewhere(string datacenterId, string node);
}

/// <summary>Multi-datacenter inventory, read from /cluster/resources (one call per datacenter for all its VMs).</summary>
internal sealed class InventoryService(
    IDatacenterRepository repository,
    IProxmoxClientFactory clients,
    IArmingService arming,
    ISettingsService settings,
    IAccessContext access,
    UsagePeakCache peaks,
    NodeDownClock downClock,
    IServiceProvider services,
    PendingConfigStore pendingConfig,
    IGuestSoftwareStore softwareStore,
    TimeProvider time,
    ILogger<InventoryService> logger) : IInventoryService
{
    private readonly AsyncTtlCache<IReadOnlyList<PveResource>> _Resources = new(time);
    private readonly AsyncTtlCache<IReadOnlyList<PveClusterStatusItem>> _Status = new(time);
    private readonly AsyncTtlCache<HaRead> _Ha = new(time);
    private readonly AsyncTtlCache<string?> _Version = new(time);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _Generations = new(StringComparer.Ordinal);
    private readonly KnownGuestNames _Names = new(time, () => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(InventaireSettings.TemplatedGraceMinutes))));

    public string? KnownGuestName(string datacenterId, int vmId) => _Names.Known(datacenterId, vmId);

    public GuestType? KnownGuestType(string datacenterId, int vmId) => _Names.KnownType(datacenterId, vmId);

    public IReadOnlyList<(int VmId, string Name)> PastGuestNames(string datacenterId) => _Names.Past(datacenterId);

    /// <summary>Last reading of each datacenter and its time: served by the inventory, forgotten on any change.</summary>
    private readonly GuardedLatest<(DatacenterSnapshot Snapshot, DateTimeOffset ReadAt)> _Latest = new();

    private TimeSpan ResourcesTtl => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.ResourcesCacheSeconds)));

    /// <summary>
    ///     Reading for displaying a page (GET request): a reading made ahead (background check, next click) is served
    ///     while it is being re-read, within the "Read-ahead kept" window; any other earlier reading, after "Wait for a re-read inventory". Writes,
    ///     actions and
    ///     background tasks (other requests, no request): never.
    /// </summary>
    private TimeSpan DisplayStale => services.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().ReadLive(c => Microsoft.AspNetCore.Http.HttpMethods.IsGet(c.Request.Method))
        ? TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(PerformanceSettings.PrefetchWindowSeconds)))
        : TimeSpan.Zero;

    /// <summary>Reading made ahead (background check, next click): its entries may serve a page while they are being re-read.</summary>
    private static readonly AsyncLocal<bool> _Warming = new();

    /// <summary>Wait of a page (with <see cref="DisplayStale" />) before receiving the earlier inventory while it is being re-read.</summary>
    private TimeSpan DisplayPatience => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.DisplayPatienceSeconds)));

    private TimeSpan StatusTtl => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.ClusterStatusCacheSeconds)));

    public async Task<DashboardDto> GetDashboardAsync(string? datacenterId, bool refresh, CancellationToken ct)
    {
        // Caller's scope: datacenters where they see something; on a pool or a VM, those VMs only (neither nodes nor storages).
        var scope = access.Scope(Capabilities.Infrastructure);
        var datacenters = string.IsNullOrEmpty(datacenterId)
            ? (await repository.GetAllAsync(ct)).Where(dc => scope.TouchesDatacenter(dc.Id)).ToList()
            : [await GetVisibleDatacenterAsync(datacenterId, scope, ct)];

        // Datacenter not read in time ("Wait for a datacenter before calling it slow"): "slow, not read", the others without waiting for it; its reading
        // continues in the background and serves the next one.
        var limit = SlowReads.Limit(settings);
        var reads = await Task.WhenAll(datacenters.Select(async dc =>
        {
            if (refresh)
                Invalidate(dc.Id);
            if (_Latest.TryGet(dc.Id, out var latest))
                return (Snapshot: Restrict(latest.Snapshot, dc, scope), latest.ReadAt);
            var readAt = time.GetUtcNow();
            var (read, snapshot) = await SlowReads.WithinAsync(token => ReadSnapshotAsync(dc, token), limit, time, keepReading: true, ct);
            return (Snapshot: Restrict(read ? snapshot! : SlowSnapshot(dc, limit), dc, scope), ReadAt: readAt);
        }));
        var snapshots = reads.Select(r => r.Snapshot).ToList();
        var reachable = snapshots.Where(s => s.Health.Reachable).ToList();

        // Maxima already read in the background (UsagePeakCache): the total of all datacenters has its own, taken from the aggregated series of their nodes.
        return new DashboardDto
        {
            Totals = peaks.Totals(InventoryMapper.Sum(reachable.Select(s => s.Totals)),
                reachable.Select(s => new PeakScope(s.Health.Datacenter.Id, s.Nodes, s.Storages)).ToList()),
            Datacenters = snapshots.Select(s => s.Health).ToList(),
            Nodes = snapshots.SelectMany(s => s.Nodes).ToList(),
            PeakHours = peaks.Hours,
            // Pending config changes re-read in the background (PendingConfigStore): "pending config" on the VM row.
            Guests = snapshots.SelectMany(s => s.Guests).Select(pendingConfig.Apply).Select(WithOs).OrderBy(g => g.DatacenterName, StringComparer.Ordinal).ThenBy(g => g.VmId).ToList(),
            ReadAt = reads.Length == 0 ? null : reads.Min(r => r.ReadAt)
        };
    }

    public async Task<string> CheckListAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        _Warming.Value = true;
        var snapshot = await ReadSnapshotAsync(datacenter, ct);
        return InventoryChangeRules.ListSignature(snapshot.Guests, snapshot.Nodes);
    }

    public async Task<DatacenterOverviewDto> GetOverviewAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        var datacenter = await GetVisibleDatacenterAsync(datacenterId, scope, ct);
        var snapshot = await ReadSnapshotAsync(datacenter, ct);
        if (!scope.CoversDatacenter(datacenter.Id))
            return PartialOverview(datacenter, user, Restrict(snapshot, datacenter, scope));

        IReadOnlyList<HaResourceDto> ha = [];
        IReadOnlyList<HaPlacementDto> placements = [];
        var haSummary = new HaSummaryDto();
        string? version = null;
        if (snapshot.Health.Reachable)
        {
            // Version and HA kept like the cluster state and the inventory (Settings): pages opened together do not re-read them.
            var versionTask = _Version.GetOrAddAsync(datacenter.Id, StatusTtl,
                async token => (await clients.CreateReader(datacenter).GetAsync<PveVersion>("version", ct: token)).Version, ct, DisplayStale, _Warming.Value);
            var haTask = ReadHaAsync(datacenter, ct);
            try
            {
                version = await versionTask;
            }
            catch (ProxmoxApiException ex)
            {
                logger.LogWarning("Version de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            }

            (ha, haSummary, placements) = await haTask;
        }

        return new DatacenterOverviewDto
        {
            // After the readings: the state of the entry nodes (active URL, failed URL) is the one they have just observed.
            Datacenter = EndpointService.ForCaller(EndpointService.ToDto(datacenter, arming.Status(user.ArmingId, datacenter), clients.EntryPoints(datacenter)), access),
            Health = snapshot.Health,
            Version = version,
            Totals = snapshot.Totals,
            // Nodes in maintenance (HA or application): badge and target refused. The maintenance registry is resolved at call time (it
            // depends on jobs, which depend on the inventory).
            Nodes = NodeReceiveRules.Mark(snapshot.Nodes, haSummary.Lrm, services.GetService<MaintenanceRegistry>()?.TitlesIn(datacenter.Id)),
            Storages = snapshot.Storages,
            HaResources = ha,
            Ha = haSummary,
            HaPlacements = placements
        };
    }

    /// <summary>
    ///     Read-ahead of a datacenter for the next click (its page, that of one of its nodes): inventory, cluster state, HA and
    ///     version, kept as made ahead.
    /// </summary>
    public async Task WarmAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        _Warming.Value = true;
        var snapshot = await ReadSnapshotAsync(datacenter, ct);
        if (!snapshot.Health.Reachable)
            return;
        var version = _Version.GetOrAddAsync(datacenter.Id, StatusTtl,
            async token => (await clients.CreateReader(datacenter).GetAsync<PveVersion>("version", ct: token)).Version, ct, TimeSpan.Zero, true);
        await ReadHaAsync(datacenter, ct);
        try
        {
            await version;
        }
        catch (ProxmoxApiException)
        {
            // Unreadable version: the page will re-read it (a failed reading is never kept).
        }
    }

    public async Task<GuestContext> FindGuestAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var datacenter = await GetDatacenterAsync(datacenterId, ct);
        var guest = FindIn(datacenter, await GetResourcesAsync(datacenter, ct), vmId);
        if (guest is null || KnownGuestNames.IsFallbackName(guest))
        {
            // VM just created, migrated or restored: re-read without cache before concluding. Without a name read ("qemu-141056", Proxmox does not
            // name it yet), the re-read avoids writing this fallback name in a task ("Start qemu-141056").
            // The VM list is re-read on its own, beside the caches: an ID that does not exist (deleted VM whose page stayed open, old
            // link, dead IDs of a bulk action) no longer empties the datacenter caches for everyone on each call. They are only
            // emptied if the re-read learns something (VM appeared, or finally named).
            var cached = guest;
            var fresh = FindIn(datacenter, await clients.CreateReader(datacenter).GetAsync<List<PveResource>>("cluster/resources",
                new Dictionary<string, string?> { ["type"] = "vm" }, ct), vmId);
            if (KnownGuestNames.LearnsFromReRead(cached, fresh))
                Invalidate(datacenter.Id);
            guest = fresh ?? cached;
            // The cluster list keeps this fallback name for a while after a clone: the configuration already has the name (clone then start).
            if (guest is not null && KnownGuestNames.IsFallbackName(guest))
                guest = KnownGuestNames.WithConfiguredName(guest, await ConfiguredNameAsync(datacenter, guest, ct));
        }

        return guest is null
            ? throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, datacenter.Name))
            : new GuestContext(datacenter, guest);
    }

    /// <summary>Name (or hostname) from the VM configuration, read at the source; null if unreadable.</summary>
    private async Task<string?> ConfiguredNameAsync(DatacenterRecord datacenter, GuestSummary guest, CancellationToken ct)
    {
        try
        {
            var config = await clients.CreateReader(datacenter).GetAsync<JsonElement>(
                $"nodes/{Uri.EscapeDataString(guest.Node)}/{InventoryMapper.PathSegment(guest.Type)}/{guest.VmId.ToString(CultureInfo.InvariantCulture)}/config", ct: ct);
            var key = guest.Type == GuestType.Lxc ? "hostname" : "name";
            return JsonRead.Str(config, key);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nom de {VmId} illisible dans sa configuration : {Message}", guest.VmId, ex.Message);
            return null;
        }
    }

    public async Task<GuestContext> FindFreshGuestAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var datacenter = await GetDatacenterAsync(datacenterId, ct);
        var resources = await clients.CreateReader(datacenter).GetAsync<List<PveResource>>("cluster/resources",
            new Dictionary<string, string?> { ["type"] = "vm" }, ct);
        return FindIn(datacenter, resources, vmId) is { } guest
            ? new GuestContext(datacenter, guest)
            : throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, datacenter.Name));
    }

    public async Task<IReadOnlyList<StorageSummary>> GetStoragesAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        peaks.Storages(datacenter.Id, InventoryMapper.Storages(datacenter, await GetResourcesAsync(datacenter, ct)));

    public async Task<NodeSummary?> FindFreshNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var resources = reader.GetAsync<List<PveResource>>("cluster/resources", new Dictionary<string, string?> { ["type"] = "node" }, ct);
        var status = reader.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct);
        await Task.WhenAll(resources, status);
        return InventoryMapper.Nodes(datacenter, await resources, await status, []).FirstOrDefault(n => n.Name == node);
    }

    public async Task<IReadOnlyList<NodeSummary>> GetNodesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var resourcesTask = GetResourcesAsync(datacenter, ct);
        var statusTask = GetClusterStatusAsync(datacenter, ct);
        var resources = await resourcesTask;
        var status = await statusTask;
        var nodes = peaks.Nodes(datacenter.Id, InventoryMapper.Nodes(datacenter, resources, status, GuestsOf(datacenter, resources)));
        downClock.Observe(datacenter.Id, nodes);
        return nodes;
    }

    public async Task<IReadOnlyList<GuestSummary>> GetGuestsAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        [.. peaks.Guests(datacenter.Id, GuestsOf(datacenter, await GetResourcesAsync(datacenter, ct))).Select(WithOs)];

    public async Task<ResourceTotals> GetTotalsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var snapshot = await ReadSnapshotAsync(datacenter, ct);
        return snapshot.Health is { Reachable: false, Error: { } error }
            ? throw new ApiException(error.Code, error.Message, StatusCodes.Status503ServiceUnavailable, error.TechnicalDetails, error.Context)
            : snapshot.Totals;
    }

    public void NoteTemplated(string datacenterId, int vmId)
    {
        _Names.MarkTemplated(datacenterId, vmId);
        Invalidate(datacenterId);
    }

    public void NotePower(string datacenterId, int vmId, string status) => _Names.MarkPower(datacenterId, vmId, status);

    public long Generation(string datacenterId) => _Generations.GetValueOrDefault(datacenterId);

    public void NoteListChanged(string datacenterId) => _Generations.AddOrUpdate(datacenterId, 1, (_, generation) => generation + 1);

    public void Invalidate(string datacenterId)
    {
        // Caches emptied BEFORE forgetting the last reading: a reading started after the forgetting can no longer join an entry from before
        // the operation and keep it as the "last reading".
        _Resources.Invalidate(datacenterId);
        _Status.Invalidate(datacenterId);
        _Ha.Invalidate(datacenterId);
        _Version.Invalidate(datacenterId);
        _Latest.Forget(datacenterId);
        services.GetService<Prefetch.PrefetchStore>()?.Forget(datacenterId);
        // Last: an opening that follows re-reads everything; served in the meantime, it only saw the earlier snapshot, once.
        _Generations.AddOrUpdate(datacenterId, 1, (_, generation) => generation + 1);
    }

    public async Task<DatacenterRecord> GetDatacenterAsync(string datacenterId, CancellationToken ct) =>
        await repository.GetAsync(datacenterId, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId));

    /// <summary>Datacenter where the caller sees something; otherwise unknown to them (same answer as a datacenter that does not exist).</summary>
    private async Task<DatacenterRecord> GetVisibleDatacenterAsync(string datacenterId, AccessScope scope, CancellationToken ct) =>
        scope.TouchesDatacenter(datacenterId)
            ? await GetDatacenterAsync(datacenterId, ct)
            : throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId));

    /// <summary>
    ///     Reading reduced to the scope: a datacenter seen in full stays as is; seen through a pool or a VM, it only keeps those VMs, without
    ///     nodes, storages or maxima (the totals only count those VMs). Node member of an object group: that node and its storages
    ///     in addition (counted in the totals), never its VMs (<see cref="NodeMemberRules" />).
    /// </summary>
    private static DatacenterSnapshot Restrict(DatacenterSnapshot snapshot, DatacenterRecord datacenter, AccessScope scope)
    {
        if (scope.CoversDatacenter(datacenter.Id))
            return snapshot;
        if (!snapshot.Health.Reachable)
            return snapshot with { Health = WithoutDetails(snapshot.Health) };
        var guests = scope.Filter(snapshot.Guests);
        var names = NodeMemberRules.Nodes(scope, datacenter.Id, snapshot.Nodes.Select(n => n.Name)).ToHashSet(StringComparer.Ordinal);
        var nodes = snapshot.Nodes.Where(n => names.Contains(n.Name)).ToList();
        var storages = snapshot.Storages.Where(s => names.Contains(s.Node)).ToList();
        // Maxima of the whole datacenter discarded: they also measure what they do not see.
        return new DatacenterSnapshot(snapshot.Health with { CpuPeak = null, MemPeak = null }, InventoryMapper.Totals(nodes, guests, storages), nodes, guests,
            storages);
    }

    /// <summary>State of a datacenter not read, for a person who does not see it in full: the message, without the technical detail (addresses).</summary>
    internal static DatacenterHealth WithoutDetails(DatacenterHealth health) =>
        health with { Error = health.Error is { } error ? error with { TechnicalDetails = null, Context = null } : null };

    /// <summary>View of a datacenter for a person who only sees a pool or some VMs: identity, state and totals of their VMs; no nodes, storages or
    /// HA.</summary>
    private DatacenterOverviewDto PartialOverview(DatacenterRecord datacenter, AppUser user, DatacenterSnapshot snapshot) => new()
    {
        Datacenter = EndpointService.ForCaller(EndpointService.ToDto(datacenter, arming.Status(user.ArmingId, datacenter), clients.EntryPoints(datacenter)), access),
        Health = snapshot.Health,
        Totals = snapshot.Totals,
        Nodes = snapshot.Nodes,
        Storages = snapshot.Storages,
        Partial = true
    };

    private GuestSummary? FindIn(DatacenterRecord datacenter, IEnumerable<PveResource> resources, int vmId) =>
        peaks.Guests(datacenter.Id, GuestsOf(datacenter, resources.Where(r => r.VmId == vmId))) is [var guest, ..] ? WithOs(guest) : null;

    /// <summary>
    ///     The VM with its system for the small icon: the ostype re-read in the background (<see cref="PendingConfigStore" />) and the name read by the
    ///     QEMU agent along with the services, already in memory; no call to Proxmox.
    /// </summary>
    private GuestSummary WithOs(GuestSummary guest)
    {
        var named = pendingConfig.WithBalloon(pendingConfig.WithOs(guest));
        // Reading of a VM of another type with the same ID (deleted container, new VM): never its own.
        if (softwareStore.Get(guest.DatacenterId, guest.VmId) is { AgentOs: { Length: > 0 } name } record && (record.Type is null || record.Type == guest.Type)
            && name != named.OsName)
            named = named with { OsName = name };
        if (services.GetService<IVulnerabilityService>() is not { } vulnerabilities)
            return named;
        var (label, support) = vulnerabilities.OsOf(guest.DatacenterId, guest.VmId, named.OsType, pendingConfig.UuidOf(guest.DatacenterId, guest.VmId), guest.Type);
        return named with { OsLabel = label, OsSupport = support };
    }

    /// <summary>VMs read, a VM of an unreachable node keeping its last known name.</summary>
    private IReadOnlyList<GuestSummary> GuestsOf(DatacenterRecord datacenter, IEnumerable<PveResource> resources) =>
        _Names.Apply(InventoryMapper.Guests(datacenter, resources));

    private Task<IReadOnlyList<PveResource>> GetResourcesAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        _Resources.GetOrAddAsync(datacenter.Id, ResourcesTtl,
            async token =>
            {
                var read = await clients.CreateReader(datacenter).GetAsync<List<PveResource>>("cluster/resources", ct: token);
                // A VM that changes pool writes audit line 92·84 (who gains or loses sight of it); never awaited by
                // the readers (the state is taken before any wait, the order of the readings is kept).
                if (services.GetService<PoolChangeWatcher>() is { } watcher)
                    _ = watcher.ObserveAsync(datacenter, read, CancellationToken.None);
                return read;
            }, ct, DisplayStale, _Warming.Value, patience: DisplayPatience);

    private Task<IReadOnlyList<PveClusterStatusItem>> GetClusterStatusAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        _Status.GetOrAddAsync(datacenter.Id, StatusTtl,
            async token => await clients.CreateReader(datacenter).GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: token), ct, DisplayStale, _Warming.Value,
            patience: DisplayPatience);

    /// <summary>
    ///     Reading of a datacenter, kept as its last reading (served by the inventory), unless it was changed during the reading.
    /// </summary>
    private async Task<DatacenterSnapshot> ReadSnapshotAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var started = time.GetUtcNow();
        var generation = _Latest.Begin(datacenter.Id);
        var snapshot = await ReadSnapshotUncachedAsync(datacenter, ct);
        _Latest.TrySet(datacenter.Id, generation, (snapshot, started));
        return snapshot;
    }

    /// <summary>
    ///     Server and share of the inactive storages, read from the configuration (one reading, only if there is one); unreadable
    ///     configuration (missing right): the list stays as is, without server.
    /// </summary>
    private async Task<IReadOnlyList<StorageSummary>> WithInactiveTargetsAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages, CancellationToken ct)
    {
        if (!storages.Any(s => !s.Active))
            return storages;
        try
        {
            var configs = (await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", ct: ct)).ToDictionary(c => c.Storage, StringComparer.Ordinal);
            return storages.Select(s => !s.Active && configs.TryGetValue(s.Storage, out var c)
                ? s with { Target = StorageProbeRules.Target(c.Type, c.Server, c.Export, c.Share, c.Datastore) }
                : s).ToList();
        }
        catch (ApiException)
        {
            return storages;
        }
    }

    private async Task<DatacenterSnapshot> ReadSnapshotUncachedAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            var resourcesTask = GetResourcesAsync(datacenter, ct);
            var statusTask = GetClusterStatusAsync(datacenter, ct);
            var resources = await resourcesTask;
            var status = await statusTask;

            var mapped = GuestsOf(datacenter, resources);
            // Finished VMs (ID absent or of another type): what wilco kept of them is forgotten, without waiting.
            _ = services.GetService<GuestLives>()?.ObserveAsync(datacenter.Id, mapped, (vmId, token) => VmIds.IsFreeAsync(clients.CreateReader(datacenter), vmId, token));
            var nodes = peaks.Nodes(datacenter.Id, InventoryMapper.Nodes(datacenter, resources, status, mapped));
            downClock.Observe(datacenter.Id, nodes);
            var guests = peaks.Guests(datacenter.Id, mapped);
            var storages = peaks.Storages(datacenter.Id, InventoryMapper.Storages(datacenter, resources));
            storages = await WithInactiveTargetsAsync(datacenter, storages, ct);
            var (clusterName, quorate) = InventoryMapper.Cluster(status);
            // Datacenter maxima: aggregated series of its nodes and storages (read in the background), never the sum of their maxima.
            var totals = peaks.Totals(InventoryMapper.Totals(nodes, guests, storages), [new PeakScope(datacenter.Id, nodes, storages)]);

            return new DatacenterSnapshot(
                new DatacenterHealth
                {
                    Datacenter = datacenter.ToRef(), Color = DatacenterColors.Of(datacenter.Number, datacenter.Color), Reachable = true, ClusterName = clusterName, Quorate = quorate, CpuPeak = totals.CpuPeak,
                    MemPeak = totals.MemPeak
                },
                totals, nodes, guests, storages);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Datacenter {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            var error = new ErrorDetail { Code = ex.Code, Message = ex.Message, TechnicalDetails = ex.TechnicalDetails, Context = ex.Context };
            return new DatacenterSnapshot(
                new DatacenterHealth { Datacenter = datacenter.ToRef(), Color = DatacenterColors.Of(datacenter.Number, datacenter.Color), Reachable = false, Error = error },
                new ResourceTotals(), [], [], []);
        }
    }

    /// <summary>Datacenter not read in time: "slow, not read", without nodes or VMs (never kept as its last reading).</summary>
    private static DatacenterSnapshot SlowSnapshot(DatacenterRecord datacenter, TimeSpan limit) => new(
        new DatacenterHealth
        {
            Datacenter = datacenter.ToRef(), Color = DatacenterColors.Of(datacenter.Number, datacenter.Color), Reachable = false, Slow = true,
            Error = SlowReads.Error(datacenter, limit)
        },
        new ResourceTotals(), [], [], []);

    private async Task<(IReadOnlyList<HaResourceDto> Resources, HaSummaryDto Summary, IReadOnlyList<HaPlacementDto> Placements)> ReadHaAsync(
        DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            var read = await _Ha.GetOrAddAsync(datacenter.Id, ResourcesTtl, token => ReadHaUncachedAsync(clients.CreateReader(datacenter), token), ct, DisplayStale, _Warming.Value);
            return (read.Resources, read.Summary, read.Placements);
        }
        catch (ProxmoxApiException ex)
        {
            // HA absent (isolated node) or insufficient rights: the view remains useful without it (a failed reading is not kept).
            logger.LogInformation("HA de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            return ([], new HaSummaryDto(), []);
        }
    }

    private static async Task<HaRead> ReadHaUncachedAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var resourcesTask = reader.GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct);
        var statusTask = reader.GetAsync<List<PveHaStatusItem>>("cluster/ha/status/current", ct: ct);
        // Groups (PVE 8), rules (PVE 9) and shutdown policy: each read if it exists on this version and if the token allows it.
        var groupsTask = OptionalAsync(() => reader.GetAsync<List<PveHaGroup>>("cluster/ha/groups", ct: ct));
        var rulesTask = OptionalAsync(() => reader.GetAsync<List<PveHaRule>>("cluster/ha/rules", ct: ct));
        var policyTask = ClusterFacts.ReadHaShutdownPolicyAsync(reader, ct);
        var resources = await resourcesTask;
        var status = await statusTask;
        var placements = HaAffinityRules.Placements(await groupsTask ?? [], await rulesTask ?? []);
        var policy = await policyTask;
        var services = status.Where(s => s.Type == "service" && s.Sid is not null)
            .GroupBy(s => s.Sid!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var mapped = resources
            .Select(r =>
            {
                services.TryGetValue(r.Sid, out var service);
                var id = r.Sid.Split(':');
                return new HaResourceDto
                {
                    Sid = r.Sid,
                    VmId = id.Length == 2 && int.TryParse(id[1], CultureInfo.InvariantCulture, out var vmid) ? vmid : 0,
                    State = r.State ?? "started",
                    Group = r.Group,
                    Comment = r.Comment,
                    Node = service?.Node,
                    CrmState = service?.CrmState ?? service?.State,
                    MaxRestart = r.MaxRestart,
                    MaxRelocate = r.MaxRelocate
                };
            })
            .OrderBy(r => r.VmId)
            .ToList();
        return new HaRead(mapped, HaStatusParser.Summarize(status, mapped) with { ShutdownPolicy = policy }, placements);
    }

    /// <summary>
    ///     HA resources of a datacenter, manager summary (CRM, LRM of each node, shutdown policy), groups and rules, kept for
    ///     the lifetime of the inventory.
    /// </summary>
    private sealed record HaRead(IReadOnlyList<HaResourceDto> Resources, HaSummaryDto Summary, IReadOnlyList<HaPlacementDto> Placements);

    public IReadOnlyList<string> CachedNames() =>
    [
        .. _Latest.Values().SelectMany(l => l.Snapshot.Nodes.SelectMany(n => new[] { n.Name, n.DatacenterName })
            .Concat(l.Snapshot.Guests.SelectMany(g => new[] { g.Name, g.Node, g.Pool ?? "" })))
    ];

    public bool NodeNameElsewhere(string datacenterId, string node) =>
        _Latest.Values().Any(l => l.Snapshot.Nodes.Any(n => n.DatacenterId != datacenterId && string.Equals(n.Name, node, StringComparison.OrdinalIgnoreCase)));

    private sealed record DatacenterSnapshot(
        DatacenterHealth Health,
        ResourceTotals Totals,
        IReadOnlyList<NodeSummary> Nodes,
        IReadOnlyList<GuestSummary> Guests,
        IReadOnlyList<StorageSummary> Storages);
}
