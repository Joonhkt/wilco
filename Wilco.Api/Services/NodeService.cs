using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

public interface INodeService
{
    /// <summary>Visible datacenters and their hosts (Datacenters page); <paramref name="refresh" /> reads the versions and updates again.</summary>
    Task<IReadOnlyList<DatacenterNodesDto>> GetAllAsync(AppUser user, bool refresh, CancellationToken ct);

    /// <summary>A datacenter and its hosts (node table of the datacenter page).</summary>
    Task<DatacenterNodesDto> GetDatacenterAsync(string datacenterId, AppUser user, bool refresh, CancellationToken ct);

    /// <summary>
    ///     Background re-read of the cards of the Datacenters page (<see cref="DatacentersWarmer" />): the views opened within the hour, then the
    ///     card
    ///     of each datacenter not yet kept (first display after a startup).
    /// </summary>
    Task WarmAsync(CancellationToken ct);

    /// <summary>
    ///     Page of a node: detailed status, versions, updates, subscription, certificates, VMs, storages, HA (everything read again).
    /// </summary>
    Task<NodeDetailDto> GetNodeAsync(string datacenterId, string node, AppUser user, bool refresh, CancellationToken ct);

    /// <summary>Hardware console of the node (iDRAC, iLO…): address validated, saved (empty: removed), audited; the kept address.</summary>
    Task<string?> SetConsoleAsync(string datacenterId, string node, NodeConsoleRequest request, AppUser user, CancellationToken ct);

    Task<IReadOnlyList<NodeRrdPointDto>> GetRrdAsync(string datacenterId, string node, string timeframe, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<NodeInterfaceDto>> GetNetworkAsync(string datacenterId, string node, AppUser user, CancellationToken ct);
    Task<NodeDisksDto> GetDisksAsync(string datacenterId, string node, AppUser user, CancellationToken ct);
    Task<NodeServicesDto> GetServicesAsync(string datacenterId, string node, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<TaskDto>> GetTasksAsync(string datacenterId, string node, AppUser user, CancellationToken ct);
}

/// <summary>
///     Datacenters and hosts, read-only (GET only): the list relies on the inventory (<see cref="IInventoryService" />), the
///     updates report (<see cref="IReportsService.UpdatesReadAsync" />, read again in the background) and the presence of Ceph; the page of a
///     node reads its own API endpoints, each unreadable part being reported without failing the others (<see cref="NodeParsers" />).
///     Packages, versions, subscription, certificates and graphs are kept (<see cref="NodeReadRules" />) and preloaded when a
///     datacenter is opened: the page only waits for the node status (very slow hosts).
/// </summary>
internal sealed class NodeService(
    IDatacenterService datacenters,
    IInventoryService inventory,
    IReportsService reports,
    ICephService ceph,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    ISettingsService settings,
    INodeConsoleStore consoles,
    IAuditService audit,
    TimeProvider time,
    ILogger<NodeService> logger,
    Modules.Prometheus.IPrometheusHistory? prometheus = null,
    IAccessContext? access = null) : INodeService
{
    /// <summary>
    ///     Cards of the Datacenters page and node table of the page (slow to read): the last reading of
    ///     each datacenter served right away and read again in the background; only the first opening, an opening after a change (inventory
    ///     generation) and Refresh wait. One view per datacenter, never per person: read without anyone's rights, served
    ///     only to whoever reads the whole datacenter, under their own datacenter (arming, addresses).
    /// </summary>
    private readonly Prefetch.ViewSnapshot<DatacenterNodesDto> _Cards = new(time, card => !card.Health.Reachable);

    private readonly LatestReadCache<Stamped<NodeSlowParts>> _Slow = new();
    private readonly LatestReadCache<Stamped<IReadOnlyList<NodeRrdPointDto>>> _Rrd = new();

    /// <summary>
    ///     Disks tab: the last reading served right away and read again in the background at each opening; only the first
    ///     one waits. Bounded to the nodes opened within the hour.
    /// </summary>
    private readonly Prefetch.ViewSnapshot<NodeDisksDto> _Disks = new(time, disks => disks.DisksError is not null);

    public async Task<IReadOnlyList<DatacenterNodesDto>> GetAllAsync(AppUser user, bool refresh, CancellationToken ct)
    {
        var visible = await datacenters.GetAllAsync(user, ct);
        var scope = access?.Scope(Capabilities.Infrastructure) ?? AccessScope.Nothing;
        var list = await Task.WhenAll(visible.Select(async dc =>
        {
            try
            {
                // Rights checked before any snapshot: the whole datacenter, otherwise its partial view read for the caller.
                return DatacenterSnapshotRules.Kept(scope, dc.Id)
                    ? await KeptCardAsync(dc, refresh, false, ct)
                    : await BuildAsync(dc.Id, user, refresh, false, ct);
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status404NotFound or StatusCodes.Status403Forbidden)
            {
                // Deleted between the list and its reading, or outside the caller's scope: it simply does not appear.
                return null;
            }
        }));
        return DatacenterCardRules.Ordered(list.OfType<DatacenterNodesDto>());
    }

    public async Task<DatacenterNodesDto> GetDatacenterAsync(string datacenterId, AppUser user, bool refresh, CancellationToken ct)
    {
        if (access is not null && DatacenterSnapshotRules.Kept(access.Scope(Capabilities.Infrastructure), datacenterId))
            return await KeptCardAsync(await datacenters.GetAsync(datacenterId, user, ct), refresh, true, ct);

        // Ceph of this datacenter only, read while the nodes are being read.
        var cephTask = CephPresenceAsync(datacenterId, ct);
        var result = await BuildAsync(datacenterId, user, refresh, true, ct);
        return result with { Ceph = await cephTask };
    }

    public async Task WarmAsync(CancellationToken ct)
    {
        await _Cards.WarmAsync(time.GetUtcNow() - TimeSpan.FromHours(1), CardsMaxAge, ct);
        IReadOnlyList<DatacenterDto> all;
        using (access?.Unrestricted())
            all = await datacenters.GetAllAsync(AppUser.System, ct);
        foreach (var dc in all)
        {
            ct.ThrowIfCancellationRequested();
            var view = DatacenterSnapshotRules.View(false, inventory.Generation(dc.Id));
            if (_Cards.ReadAt(dc.Id, view) is not null)
                continue;
            try
            {
                await _Cards.GetAsync(dc.Id, view, token => ReadCardAsync(dc.Id, false, false, token), CardsMaxAge, false, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // An unreadable datacenter does not prevent reading the others; its card will be read when opened.
                logger.LogInformation("Datacenters : carte de {Datacenter} pas lue d'avance : {Message}", dc.Name, ex.Message);
            }
        }
    }

    /// <summary>Age beyond which a served card goes for re-read: that of the inventory (Settings).</summary>
    private TimeSpan CardsMaxAge => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.ResourcesCacheSeconds)));

    /// <summary>
    ///     Kept card of a datacenter that the caller reads in full, under the datacenter as they see it (<paramref name="caller" />: its
    ///     arming, its addresses). <paramref name="refresh" /> reads everything again right away, and the node versions this time only.
    /// </summary>
    private async Task<DatacenterNodesDto> KeptCardAsync(DatacenterDto caller, bool refresh, bool curves, CancellationToken ct)
    {
        var forced = new System.Runtime.CompilerServices.StrongBox<bool>(refresh);
        var card = await _Cards.GetAsync(caller.Id, DatacenterSnapshotRules.View(curves, inventory.Generation(caller.Id)),
            token => ReadCardAsync(caller.Id, Interlocked.Exchange(ref forced.Value, false), curves, token), CardsMaxAge, refresh, ct);
        return card with { Datacenter = caller };
    }

    /// <summary>Reading of a card for the snapshot: the whole datacenter, without anyone's rights or arming, Ceph at the same time.</summary>
    private async Task<DatacenterNodesDto> ReadCardAsync(string datacenterId, bool refresh, bool curves, CancellationToken ct)
    {
        using (access?.Unrestricted())
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var cephTask = CephPresenceAsync(datacenterId, ct);
            var card = await BuildAsync(datacenterId, AppUser.System, refresh, curves, ct);
            var ceph = await cephTask;
            if (DatacenterSnapshotRules.Slow(clock.Elapsed))
                logger.LogInformation("Datacenters : carte de {Datacenter} lue en {Milliseconds} ms (Ceph compris)", card.Datacenter.Name, clock.ElapsedMilliseconds);
            return card with { Ceph = ceph };
        }
    }

    public async Task<NodeDetailDto> GetNodeAsync(string datacenterId, string node, AppUser user, bool refresh, CancellationToken ct)
    {
        // Ceph of this datacenter only, read during the node readings.
        var cephTask = CephPresenceAsync(datacenterId, ct);
        var (record, overview, summary) = await ResolveAsync(datacenterId, node, user, ct);
        // The status goes before the guests and the console (read at the same time), not after.
        var statusTask = summary.Online
            ? TryAsync(() => clients.CreateReader(record).GetAsync<JsonElement>($"nodes/{summary.Name}/status", ct: ct))
            : null;
        var guestsTask = inventory.GetGuestsAsync(record, ct);
        var consoleTask = consoles.GetAsync(record.Id, summary.Name, ct);
        var nodesTask = inventory.GetNodesAsync(record, ct);
        await Task.WhenAll(guestsTask, consoleTask, nodesTask);
        var (guests, console, cluster) = (guestsTask.Result, consoleTask.Result, nodesTask.Result);
        // Member node of an object group: its VMs are only named if the person already sees them; the node always counts them.
        var onNode = NodeMemberRules.Guests(ReadScope, record.Id, guests.Where(g => g.Node == summary.Name));
        var detail = new NodeDetailDto
        {
            Datacenter = overview.Datacenter,
            Node = NodeParsers.Overview(summary, guests, null, overview.Ha),
            ConsoleUrl = console,
            Guests = onNode,
            Storages = overview.Storages.Where(s => s.Node == summary.Name).ToList(),
            HaResources = overview.HaResources.Count(h => h.Node == summary.Name),
            ClusterNodes = overview.Nodes.Select(n => n.Name).ToList(),
            Members = overview.Nodes.Select(n => new ClusterMemberDto { Name = n.Name, Online = n.Online }).ToList(),
            ClusterName = overview.Health.ClusterName,
            QuorumOnline = cluster.Count(n => n.Online),
            QuorumTotal = cluster.Count,
            Quorate = overview.Health.Quorate ?? overview.Ha.Quorate,
            HaMasterNode = overview.Ha.MasterNode,
            Marks = Marks(record)
        };
        if (statusTask is null)
            return detail with { StatusError = F(Messages.Noeuds_Offline, summary.Name), Ceph = await cephTask };

        // The status (CPU, load, memory) is read every time; the rest, slow to answer and slow to change, comes from the kept reading.
        var slowTask = KeptAsync(_Slow, NodeKey(record.Id, summary.Name), NoeudsSettings.DetailKeepSeconds, refresh, parts => parts.Failed,
            ReadSlowParts(record, summary.Name), ct);
        await Task.WhenAll(statusTask, slowTask);

        var (status, statusError) = statusTask.Result;
        var (packages, packagesError, versions, versionsError, subscription, subscriptionError, certificates, certificatesError) = slowTask.Result;

        var statusDto = statusError is null ? NodeParsers.Status(status) : null;
        // "KVM missing": the same rule as maintenance (hvm read as 0, or last VM start refused for lack of KVM), not only cpuinfo.hvm.
        if (statusDto is { NoKvm: false } && statusError is null
            && await ClusterFacts.NodeNoKvmAsync(clients.CreateReader(record), summary.Name, status, time.GetUtcNow(), ct))
            statusDto = statusDto with { NoKvm = true };
        var pending = (packages ?? []).OrderBy(p => p.Package, StringComparer.Ordinal).ToList();
        var installed = versions is null ? null : KernelVersions.NewestInstalled(versions);
        // Same rules as the updates report: restart required as long as the running kernel is not the most recent installed.
        var facts = new NodeUpdatesDto
        {
            Node = summary.Name,
            Online = true,
            Error = packagesError,
            RunningKernel = statusDto?.KernelRelease,
            PveVersion = statusDto?.PveVersion,
            Packages = pending.Select(p => new PackageUpdateDto { Package = p.Package, OldVersion = p.OldVersion, Version = p.Version, Title = p.Title,
                Security = UpdateTriage.IsSecurityOrigin(p.Origin) }).ToList(),
            RebootRequired = KernelVersions.RebootRequired(statusDto?.KernelRelease, installed),
            KernelUpdatePending = pending.Any(p => UpdatesAnalyzer.IsKernel(p.Package)),
            InstalledKernel = installed,
            KernelError = versionsError is null ? null : F(Messages.N3_Updates_KernelUnreadable, versionsError)
        };

        return detail with
        {
            Node = NodeParsers.Overview(summary, guests, facts, overview.Ha),
            Status = statusDto,
            StatusError = statusError,
            Updates = facts.Packages,
            UpdatesError = packagesError,
            Subscription = subscriptionError is null ? NodeParsers.Subscription(subscription) : null,
            SubscriptionError = subscriptionError,
            Certificates = certificatesError is null
                ? NodeParsers.Certificates(certificates, time.GetUtcNow(), settings)
                : [],
            CertificatesError = certificatesError,
            Ceph = await cephTask
        };
    }

    public async Task<IReadOnlyList<NodeRrdPointDto>> GetRrdAsync(string datacenterId, string node, string timeframe, AppUser user, CancellationToken ct)
    {
        if (NodeValidator.Timeframe(timeframe) is { } error)
            throw ApiException.Validation(error);
        var (record, _, summary) = await ResolveOnlineAsync(datacenterId, node, user, ct);
        return await KeptAsync(_Rrd, RrdKey(record.Id, summary.Name, timeframe), NoeudsSettings.RrdKeepSeconds, false, _ => false,
            ReadRrd(record, summary.Name, timeframe), ct);
    }

    public async Task<IReadOnlyList<NodeInterfaceDto>> GetNetworkAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var (record, _, summary) = await ResolveOnlineAsync(datacenterId, node, user, ct);
        var reader = clients.CreateReader(record);
        var interfaces = NodeParsers.Network(await reader.GetAsync<JsonElement>($"nodes/{summary.Name}/network", ct: ct));
        // Proxmox only puts the SDN VNets (applied only) in this list on request (type=vnet; any_bridge = bridges and VNets): separate reading,
        // tolerant (SDN absent or right refused: the list remains that of the node bridges), then addition of the missing VNets, read-only.
        var (applied, _) = await TryAsync(() => reader.GetAsync<JsonElement>($"nodes/{summary.Name}/network",
            new Dictionary<string, string?> { ["type"] = "vnet" }, ct));
        var known = interfaces.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var vnetInterfaces = NodeParsers.Network(applied).Where(i => i.Type == "vnet" && known.Add(i.Name)).ToList();
        if (vnetInterfaces.Count > 0)
            interfaces = [.. interfaces, .. vnetInterfaces];
        if (interfaces.All(i => i.Type != "vnet"))
            return interfaces;
        // SDN bridges: VLAN and aliases read on the cluster; right or SDN absent: the lines stay without VLAN (tolerant reading).
        var (vnets, _) = await TryAsync(() => reader.GetAsync<JsonElement>("cluster/sdn/vnets", ct: ct));
        return NodeParsers.WithVnets(interfaces, SdnParsers.VnetsAsListed(vnets));
    }

    public async Task<NodeDisksDto> GetDisksAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        // Scope and node checked within the request, before the kept value; the disks of a node are the same for all who see it.
        // The background re-read reads the datacenter again (token changed in between).
        var (record, _, summary) = await ResolveOnlineAsync(datacenterId, node, user, ct);
        _Disks.Prune(time.GetUtcNow() - TimeSpan.FromHours(1));
        return await _Disks.GetAsync(record.Id, summary.Name, async token => await ReadDisksAsync(await inventory.GetDatacenterAsync(record.Id, token), node: summary.Name, token), TimeSpan.Zero, false, ct);
    }

    private async Task<NodeDisksDto> ReadDisksAsync(DatacenterRecord record, string node, CancellationToken ct)
    {
        var reader = clients.CreateReader(record);
        var path = $"nodes/{node}/disks";
        // Same readings as the Health page (disks, ZFS, LVM-thin), in parallel, each one tolerant.
        var disksTask = TryAsync(() => reader.GetAsync<List<PveDisk>>($"{path}/list", ct: ct));
        var zfsTask = TryAsync(() => reader.GetAsync<List<PveZfsPool>>($"{path}/zfs", ct: ct));
        var thinTask = TryAsync(() => reader.GetAsync<List<PveLvmThinPool>>($"{path}/lvmthin", ct: ct));
        var cephTask = NodeCephAsync(record, node, ct);
        await Task.WhenAll(disksTask, zfsTask, thinTask, cephTask);

        var (disks, disksError) = disksTask.Result;
        var (zfs, zfsError) = zfsTask.Result;
        var (thin, thinError) = thinTask.Result;
        // Wear and metadata thresholds of Health (settings): the colors of the tab say the same thing as the Health page.
        var thresholds = DiskHealthThresholds.From(settings.GetInteger);
        return cephTask.Result with
        {
            Disks = (disks ?? []).Select(d => NodeParsers.Disk(d, thresholds)).OrderBy(d => d.DevPath, StringComparer.Ordinal).ToList(),
            DisksError = disksError,
            ZfsPools = (zfs ?? []).Select(NodeParsers.Zfs).ToList(),
            ZfsError = zfsError,
            ThinPools = (thin ?? []).Select(p => NodeParsers.Thin(p, thresholds)).ToList(),
            ThinError = thinError
        };
    }

    public async Task<NodeServicesDto> GetServicesAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var (record, overview, summary) = await ResolveOnlineAsync(datacenterId, node, user, ct);
        var clustered = overview.Health.ClusterName is not null;
        var services = await clients.CreateReader(record).GetAsync<JsonElement>($"nodes/{summary.Name}/services", ct: ct);
        return new NodeServicesDto
        {
            Services = NodeParsers.Services(services, clustered),
            LrmState = overview.Ha.Lrm.TryGetValue(summary.Name, out var lrm) ? lrm : null,
            HaMaster = string.Equals(overview.Ha.MasterNode, summary.Name, StringComparison.Ordinal),
            Clustered = clustered
        };
    }

    /// <summary>Read scope of the caller; without a rights context (background processing): everything, as before.</summary>
    private AccessScope ReadScope => access?.Scope(Capabilities.Infrastructure) ?? AccessScope.Everything;

    public async Task<IReadOnlyList<TaskDto>> GetTasksAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var (record, _, summary) = await ResolveOnlineAsync(datacenterId, node, user, ct);
        var limit = settings.GetInteger(NoeudsSettings.NodeTaskCount);
        // Member node: mask before the limit, the window read goes up to the bound of the setting.
        var read = NodeMemberRules.TaskReadCount(ReadScope, record.Id, (int)limit, (int)(NoeudsSettings.NodeTaskCount.Max ?? limit));
        var tasks = await clients.CreateReader(record).GetAsync<List<PveTaskListItem>>($"nodes/{summary.Name}/tasks",
            new Dictionary<string, string?> { ["limit"] = read.ToString(CultureInfo.InvariantCulture), ["source"] = "all" }, ct);

        // Tasks launched from the application carry the author and a label: they take precedence over the raw Proxmox line. Target:
        // the VM name ("Backup · web-01"), read from the inventory, rather than its number.
        var tracked = tracker.GetRecent().Where(t => t.DatacenterId == record.Id).ToDictionary(t => t.Upid, StringComparer.Ordinal);
        var guests = await inventory.GetGuestsAsync(record, ct);
        var names = guests.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        // Member node of an object group: the tasks of a VM they do not see stay hidden.
        var merged = NodeMemberRules.Tasks(ReadScope, record.Id, tasks.Where(t => t.Upid is not null)
            .Select(t => TaskQueryService.ToDto(record, t))
            .Select(t => tracked.TryGetValue(t.Upid, out var ours) ? TaskDisplay.Merge(t, ours) : t), guests);
        // Today's VM name only goes to the tasks that are its own: a reused VMID keeps the old name until it is deleted.
        return GuestTaskHistory.NameCurrentGuests(merged,
                t => GuestTaskHistory.NameIn(t, names))
            .OrderByDescending(t => t.StartedAt)
            .Take((int)limit)
            .ToList();
    }

    // ============================================================================ aides

    /// <summary>
    ///     Reference marks of the page: Health thresholds (CPU, RAM, storages) and I/O wait mark (Interface); RAM at the datacenter
    ///     warning if it has one (same threshold as Health and placements).
    /// </summary>
    private NodeMarksDto Marks(DatacenterRecord datacenter) => new()
    {
        CpuPercent = (int)settings.GetInteger(HealthSettings.NodeCpuPercent),
        IoWaitPercent = (int)settings.GetInteger(NoeudsSettings.IoWaitMarkPercent),
        RamPercent = settings.RamThresholds(datacenter).Warning,
        StorageWarningPercent = (int)settings.GetInteger(HealthSettings.StorageWarningPercent),
        StorageCriticalPercent = (int)settings.GetInteger(HealthSettings.StorageCriticalPercent)
    };

    /// <summary>
    ///     Requested datacenter and node, checked: valid name, datacenter known and reachable, node a cluster member (otherwise a clear 404).
    ///     Single point of passage for the readings of a node (rights on the datacenter included, through the inventory).
    /// </summary>
    public async Task<string?> SetConsoleAsync(string datacenterId, string node, NodeConsoleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProxmoxValidator.ConsoleUrl(request.Url) is { } error)
            throw ApiException.Validation(error);
        // Cluster node (read again) and datacenter in the caller's scope; the address is application data, nothing is written to Proxmox.
        var (record, _, summary) = await ResolveAsync(datacenterId, node, user, ct);
        var url = TextRules.NullIfBlank(request.Url);
        await consoles.SetAsync(record.Id, summary.Name, url, user.Email, ct);
        await audit.LogAsync(user, AuditActions.Update, AuditEntityTypes.Node, summary.Name, new AuditContext
        {
            EntityName = summary.Name, Datacenter = record,
            Details = url is null
                ? F(Messages.NodeConsole_AuditCleared, summary.Name)
                : F(Messages.NodeConsole_Audit, summary.Name, url)
        });
        return url;
    }

    private async Task<(DatacenterRecord Record, DatacenterOverviewDto Overview, NodeSummary Node)> ResolveAsync(string datacenterId, string node, AppUser user,
        CancellationToken ct)
    {
        if (NodeValidator.Name(node) is { } error)
            throw ApiException.Validation(error);

        var overview = await inventory.GetOverviewAsync(datacenterId, user, ct);
        if (!overview.Health.Reachable)
        {
            var reason = overview.Health.Error;
            throw new ApiException(reason?.Code ?? ApiErrorCodes.ProxmoxUnreachable, reason?.Message ?? Messages.Noeuds_DatacenterUnreachable,
                StatusCodes.Status502BadGateway, reason?.TechnicalDetails, reason?.Context);
        }

        var summary = overview.Nodes.FirstOrDefault(n => string.Equals(n.Name, node, StringComparison.Ordinal))
                      ?? throw ApiException.NotFound(ReadScope.CoversDatacenter(datacenterId)
                          ? F(Messages.Noeuds_Error_NotFound, node, overview.Datacenter.Name)
                          : F(Messages.Noeuds_Error_NotFoundOrHidden, overview.Datacenter.Name));
        return (await inventory.GetDatacenterAsync(datacenterId, ct), overview, summary);
    }

    /// <summary>
    ///     Node resolved and online: its graphs, network, disks, services and tasks are read on the node itself
    ///     (Proxmox relays the request); offline, a clear refusal rather than the network error of the relay.
    /// </summary>
    private async Task<(DatacenterRecord Record, DatacenterOverviewDto Overview, NodeSummary Node)> ResolveOnlineAsync(string datacenterId, string node,
        AppUser user, CancellationToken ct)
    {
        var resolved = await ResolveAsync(datacenterId, node, user, ct);
        return resolved.Node.Online
            ? resolved
            : throw ApiException.InvalidState(F(Messages.Noeuds_PartOffline, resolved.Node.Name));
    }

    /// <summary>
    ///     A datacenter and its hosts; unreachable, it comes back with its error and without a node, without failing the list. The pages of its
    ///     online nodes are preloaded in the background, and their 24 h graphs for the datacenter page (<paramref name="curves" />).
    /// </summary>
    private async Task<DatacenterNodesDto> BuildAsync(string datacenterId, AppUser user, bool refresh, bool curves, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var overview = await inventory.GetOverviewAsync(datacenterId, user, ct);
        var overviewMs = clock.ElapsedMilliseconds;
        var result = new DatacenterNodesDto
        {
            Datacenter = overview.Datacenter,
            Health = overview.Health,
            Version = overview.Version,
            Totals = overview.Totals,
            Ha = overview.Ha
        };
        if (!overview.Health.Reachable)
            return result;

        var record = await inventory.GetDatacenterAsync(datacenterId, ct);
        Prefetch(record, overview.Nodes.Where(n => n.Online).Select(n => n.Name), curves);
        var guestsTask = inventory.GetGuestsAsync(record, ct);
        var (facts, factsError) = await FactsAsync(record, refresh, ct);
        var guests = await guestsTask;
        if (DatacenterSnapshotRules.Slow(clock.Elapsed))
            logger.LogInformation("Datacenters : {Datacenter} lu en {Milliseconds} ms (inventaire, HA et version : {Overview} ms)", overview.Datacenter.Name,
                clock.ElapsedMilliseconds, overviewMs);
        var byNode = (facts?.Nodes ?? []).ToDictionary(n => n.Node, StringComparer.Ordinal);
        return result with
        {
            Nodes = overview.Nodes.Select(n => NodeParsers.Overview(n, guests, byNode.GetValueOrDefault(n.Name), overview.Ha, factsError)).ToList(),
            FactsReadAt = facts?.ReadAt
        };
    }

    /// <summary>
    ///     Versions, kernels and updates of each node: the last reading of the updates report (read again in the background at startup then at
    ///     the interval from Settings), read again only by Refresh.
    /// </summary>
    private async Task<(NodeFacts? Facts, string? Error)> FactsAsync(DatacenterRecord record, bool refresh, CancellationToken ct)
    {
        try
        {
            var (nodes, readAt) = await reports.UpdatesReadAsync(record.Id, refresh, ct);
            return (new NodeFacts(readAt, nodes), null);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Versions des nœuds de {Datacenter} illisibles : {Message}", record.Name, ex.Message);
            return (null, F(Messages.Noeuds_FactsUnreadable, ex.Message));
        }
    }

    /// <summary>Presence and summary of Ceph of a single datacenter (same memory as the list); if unreadable, the page is shown without.</summary>
    private async Task<CephDatacenterDto?> CephPresenceAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            return await ceph.GetDatacenterAsync(datacenterId, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Présence de Ceph illisible : {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Ceph seen from the node: its OSDs, its monitor, its manager role. Without Ceph (known presence), nothing is read. Same reading as the
    ///     Ceph page (memory of the Ceph view, read again beyond "Node page: Ceph re-read"): latencies and states identical on both sides.
    /// </summary>
    private async Task<NodeDisksDto> NodeCephAsync(DatacenterRecord record, string node, CancellationToken ct)
    {
        var presence = await CephPresenceAsync(record.Id, ct);
        if (presence is { Installed: false, Error: null })
            return new NodeDisksDto();

        var overview = await ceph.GetOverviewAsync(record.Id, false, ct);
        if (CephPageRules.IsStale(overview.CheckedAt, time.GetUtcNow(), settings.GetInteger(FicheDatacenterSettings.CephStaleSeconds)))
            overview = await ceph.GetOverviewAsync(record.Id, true, ct);
        if (!overview.Installed || overview.Error is not null)
            return new NodeDisksDto { CephInstalled = overview.Installed, CephError = overview.Error };

        var (osds, monitor, role) = NodeParsers.Ceph(overview, node);
        return new NodeDisksDto
        {
            CephInstalled = true,
            CephError = overview.Unread.Count > 0 ? string.Join(Words.Semicolon, overview.Unread) : null,
            Osds = osds,
            Monitor = monitor,
            ManagerRole = role
        };
    }

    /// <summary>
    ///     Kept reading: served, served and read again in the background, or read again and awaited (<see cref="NodeReadRules.Decide" />).
    /// </summary>
    private async Task<T> KeptAsync<T>(LatestReadCache<Stamped<T>> cache, string key, SettingDefinition keep, bool refresh, Func<T, bool> failed,
        Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        var latest = cache.Latest(key);
        var use = NodeReadRules.Decide(latest?.At, latest is not null && failed(latest.Value), time.GetUtcNow(), settings.GetInteger(keep), refresh);
        if (use == NodeReadUse.ServeAndRefresh)
            Warm(cache, key, read);
        return use == NodeReadUse.Read || latest is null ? (await cache.RefreshAsync(key, Stamp(read), ct)).Value : latest.Value;
    }

    /// <summary>Node pages (and 24 h graphs) read again in the background when they are no longer fresh: the page opens right away.</summary>
    private void Prefetch(DatacenterRecord record, IEnumerable<string> nodes, bool curves)
    {
        var now = time.GetUtcNow();
        var slowKeep = settings.GetInteger(NoeudsSettings.DetailKeepSeconds);
        var rrdKeep = settings.GetInteger(NoeudsSettings.RrdKeepSeconds);
        foreach (var node in nodes)
        {
            var slowKey = NodeKey(record.Id, node);
            if (NodeReadRules.Prefetches(_Slow.Latest(slowKey)?.At, now, slowKeep))
                Warm(_Slow, slowKey, ReadSlowParts(record, node));
            var rrdKey = RrdKey(record.Id, node, "day");
            if (curves && NodeReadRules.Prefetches(_Rrd.Latest(rrdKey)?.At, now, rrdKeep))
                Warm(_Rrd, rrdKey, ReadRrd(record, node, "day"));
        }
    }

    /// <summary>Background re-read (two at the same time make only one); a failure keeps the previous reading and surfaces nowhere.</summary>
    private void Warm<T>(LatestReadCache<Stamped<T>> cache, string key, Func<CancellationToken, Task<T>> read) =>
        _ = cache.RefreshAsync(key, Stamp(read), CancellationToken.None).ContinueWith(
            t => logger.LogInformation("Préchargement de {Key} en échec : {Message}", key, t.Exception?.GetBaseException().Message),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private Func<CancellationToken, Task<Stamped<T>>> Stamp<T>(Func<CancellationToken, Task<T>> read) =>
        async token => new Stamped<T>(await read(token), time.GetUtcNow());

    /// <summary>
    ///     Pending packages, installed versions, subscription and certificates, read together; each unreadable part keeps its reason.
    /// </summary>
    private Func<CancellationToken, Task<NodeSlowParts>> ReadSlowParts(DatacenterRecord record, string node) => async token =>
    {
        var reader = clients.CreateReader(record);
        var path = $"nodes/{node}";
        var packagesTask = TryAsync(() => reader.GetAsync<List<PveAptPackage>>($"{path}/apt/update", ct: token));
        var versionsTask = TryAsync(() => reader.GetAsync<List<PveAptVersion>>($"{path}/apt/versions", ct: token));
        var subscriptionTask = TryAsync(() => reader.GetAsync<JsonElement>($"{path}/subscription", ct: token));
        var certificatesTask = TryAsync(() => reader.GetAsync<JsonElement>($"{path}/certificates/info", ct: token));
        await Task.WhenAll(packagesTask, versionsTask, subscriptionTask, certificatesTask);
        var (packages, packagesError) = packagesTask.Result;
        var (versions, versionsError) = versionsTask.Result;
        var (subscription, subscriptionError) = subscriptionTask.Result;
        var (certificates, certificatesError) = certificatesTask.Result;
        // Kept beyond the request: copied out of their document (a failed part has no value to copy).
        return new NodeSlowParts(packages, packagesError, versions, versionsError, subscriptionError is null ? subscription.Clone() : default,
            subscriptionError, certificatesError is null ? certificates.Clone() : default, certificatesError);
    };

    private Func<CancellationToken, Task<IReadOnlyList<NodeRrdPointDto>>> ReadRrd(DatacenterRecord record, string node, string timeframe) =>
        async token =>
        {
            var proxmox = NodeParsers.Rrd(await clients.CreateReader(record).GetAsync<List<PveNodeRrdSample>>($"nodes/{node}/rrddata",
                new Dictionary<string, string?> { ["timeframe"] = timeframe, ["cf"] = "AVERAGE" }, token));
            // Fine-grained Prometheus history (CPU, RAM, disk) when it answers; what it does not have (I/O wait, load, swap, network) comes from Proxmox.
            return prometheus is not null && await prometheus.NodeAsync(record.Id, node, timeframe, token) is { } fine
                ? Modules.Prometheus.PrometheusRules.MergeNode(fine, proxmox)
                : proxmox;
        };

    private static string NodeKey(string datacenterId, string node) => $"{datacenterId}/{node}";

    private static string RrdKey(string datacenterId, string node, string timeframe) => $"{datacenterId}/{node}/{timeframe}";

    private sealed record NodeFacts(DateTimeOffset ReadAt, IReadOnlyList<NodeUpdatesDto> Nodes);

    private sealed record Stamped<T>(T Value, DateTimeOffset At);

    /// <summary>Slow parts of a node page; a failed part makes everything be read again at the next opening.</summary>
    private sealed record NodeSlowParts(
        List<PveAptPackage>? Packages,
        string? PackagesError,
        List<PveAptVersion>? Versions,
        string? VersionsError,
        JsonElement Subscription,
        string? SubscriptionError,
        JsonElement Certificates,
        string? CertificatesError)
    {
        public bool Failed => PackagesError is not null || VersionsError is not null || SubscriptionError is not null || CertificatesError is not null;
    }
}
