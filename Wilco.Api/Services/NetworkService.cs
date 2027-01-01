using System.Collections.Concurrent;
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

namespace Wilco.Api.Services;

public interface INetworkService
{
    /// <summary>
    ///     Network report of the datacenters that the caller reads in full, and of the PBS if they read them, on the last reading (done in the
    ///     background by <see cref="NetworkScheduler" />); <paramref name="refresh" /> reads everything again right away.
    /// </summary>
    Task<NetworkReportDto> GetReportAsync(bool refresh, CancellationToken ct);

    /// <summary>Reads all datacenters and all PBS again (API startup, then at the interval from Settings), then the node hops.</summary>
    Task RefreshAllAsync(CancellationToken ct);

    /// <summary>Adds (<paramref name="id" /> null) or modifies a device: an address names only one device.</summary>
    Task<NetworkDeviceDto> SaveDeviceAsync(string? id, NetworkDeviceRequest request, AppUser user, CancellationToken ct);

    Task DeleteDeviceAsync(string id, AppUser user, CancellationToken ct);
    Task<NetworkTunnelRecordDto> SaveTunnelAsync(string? id, NetworkTunnelRequest request, AppUser user, CancellationToken ct);
    Task DeleteTunnelAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     All the IP addresses of the visible VMs of a datacenter (QEMU agent, interfaces of a container, configuration), taken from the
    ///     last background reading of the Network report: no read from Proxmox (empty as long as the datacenter has not been read).
    ///     For the inventory search.
    /// </summary>
    Task<IReadOnlyList<GuestIpsDto>> GetGuestIpsAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     SDN VNets of the visible VMs of a datacenter, taken from the last background reading of the Network report, like
    ///     <see cref="GetGuestIpsAsync" />: no read from Proxmox. For the VNet filter of the inventory.
    /// </summary>
    /// <remarks>null as long as the Network report of the datacenter has never been read: unknown number, not "0".</remarks>
    Task<IReadOnlyList<GuestVnetsDto>?> GetGuestVnetsAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     VMs without a QEMU agent (option disabled, or silent agent) of a datacenter, taken from the last reading of the Network report like
    ///     <see cref="GetGuestVnetsAsync" />: no read from Proxmox. For the "Without QEMU agent" filter of the inventory.
    /// </summary>
    Task<IReadOnlyList<GuestAgentGapDto>> GetGuestAgentGapsAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     "Guest agent" tool: the QEMU VMs of a datacenter without an agent that answers (option disabled, does not answer, stopped),
    ///     according to the Network report, which this reading completes if the datacenter has not been read yet (or reads again with
    ///     <paramref name="refresh" />). No more calls than those of the report; only the VMs in the caller's scope.
    /// </summary>
    Task<GuestAgentTriageDto> GetGuestAgentTriageAsync(string datacenterId, bool refresh, CancellationToken ct);

    /// <summary>Addresses of all the VMs of a datacenter in the last reading, without scope (test of the background services).</summary>
    IReadOnlyList<GuestIpsDto> LatestGuestIps(string datacenterId);

    /// <summary>When the last reading of the Network report of a datacenter started; null if it has not been read yet.</summary>
    DateTimeOffset? LatestStart(string datacenterId);

    /// <summary>
    ///     Last reading of the Network report of a datacenter as is (without re-reading), null if it has not been read yet: addresses of the
    ///     other datacenters discarded by "New VM…", without waiting or failing for them.
    /// </summary>
    NetworkDatacenterFacts? LatestFacts(string datacenterId);

    /// <summary>
    ///     Last reading of the Network report of a datacenter, read again once if it is missing or not reliable (still not reliable:
    ///     <see cref="ApiException" />):
    ///     VNets, subnets, VMs and addresses, from which "New VM…" derives the network of each VNet and the addresses taken.
    /// </summary>
    Task<NetworkDatacenterFacts> GetSureFactsAsync(DatacenterRecord datacenter, CancellationToken ct);

    /// <summary>
    ///     Reads the Network report of a datacenter again in the background, without waiting or failing (error logged), after an SDN write by
    ///     wilco: "New VM…" reopened sees the VNet right away. A running re-read is awaited then followed by only one more.
    /// </summary>
    void RefreshDatacenterInBackground(DatacenterRecord datacenter);

    /// <summary>Like <see cref="RefreshDatacenterInBackground" />, awaited: finished when the reading is (without ever failing).</summary>
    Task RefreshDatacenterQuietlyAsync(DatacenterRecord datacenter);

    /// <summary>Name and color of a VLAN of a datacenter that the caller reads in full; empty: the default ones.</summary>
    Task<NetworkVlanSettingDto> SaveVlanAsync(string datacenterId, int tag, NetworkVlanRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Network report, read-only (GET only, to Proxmox, the PBS, the firewalls and UniFi): network of each node and each PBS, configuration,
///     addresses and firewall of
///     each VM, firewalls, PBS storages, migration and SDN of each datacenter. Read in the background at startup then at the interval set in
///     Settings (<see cref="NetworkScheduler" />); the page serves the last reading (shared between people, filtered afterwards),
///     assembled by <see cref="NetworkReport" /> with the devices, tunnels and VLANs kept in the database. Each unreadable part is reported,
///     without failing the rest.
/// </summary>
internal sealed class NetworkService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    INetworkStore store,
    INetworkRouteReader routes,
    INetworkAccessStore accessStore,
    IFirewallTunnelReader firewalls,
    IUnifiReader unifi,
    IClientRegistry clientRegistry,
    IAuditService audit,
    IAccessContext access,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NetworkService> logger) : INetworkService, IGuestStateKeeper
{
    private readonly LatestReadCache<Read<NetworkDatacenterFacts>> _Datacenters = new();
    private readonly LatestReadCache<Read<NetworkPbsFacts>> _Servers = new();

    /// <summary>
    ///     End of the last finished VM of each number (<see cref="GuestLives" />): a reading started before says nothing about the new VM of the
    ///     number
    ///     (addresses of the old one still in the Inventory 4 min later); the next reading replaces it.
    /// </summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), DateTimeOffset> _Ended = new();

    public async Task<IReadOnlyList<GuestIpsDto>> GetGuestIpsAsync(string datacenterId, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        if (!scope.TouchesDatacenter(datacenterId) || _Datacenters.Latest(datacenterId) is not { } read)
            return [];
        var visible = await VisibleIdsAsync(scope, datacenterId, ct);
        return read.Facts.Guests.Where(g => visible.Contains(g.VmId) && g.Ips.Count > 0 && Current(datacenterId, g.VmId, read))
            .Select(g => new GuestIpsDto(g.VmId, g.Ips))
            .ToList();
    }

    /// <summary>Numbers of the datacenter machines that the person sees.</summary>
    private async Task<HashSet<int>> VisibleIdsAsync(AccessScope scope, string datacenterId, CancellationToken ct) =>
        scope.Filter(await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct)).Select(g => g.VmId).ToHashSet();

    public async Task<IReadOnlyList<GuestVnetsDto>?> GetGuestVnetsAsync(string datacenterId, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        if (!scope.TouchesDatacenter(datacenterId))
            return [];
        if (_Datacenters.Latest(datacenterId) is not { } read)
            return null;
        var visible = await VisibleIdsAsync(scope, datacenterId, ct);
        return [.. GuestVnetRules.Of(read.Facts).Where(g => visible.Contains(g.VmId) && Current(datacenterId, g.VmId, read))];
    }

    public async Task<IReadOnlyList<GuestAgentGapDto>> GetGuestAgentGapsAsync(string datacenterId, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        if (!scope.TouchesDatacenter(datacenterId) || _Datacenters.Latest(datacenterId) is not { } read)
            return [];
        var visible = await VisibleIdsAsync(scope, datacenterId, ct);
        return [.. GuestAgentRules.Gaps(read.Facts).Where(g => visible.Contains(g.VmId) && Current(datacenterId, g.VmId, read))];
    }

    public async Task<GuestAgentTriageDto> GetGuestAgentTriageAsync(string datacenterId, bool refresh, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        if (!scope.TouchesDatacenter(datacenterId))
            return new GuestAgentTriageDto { ReadAt = time.GetUtcNow() };
        var record = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Like the Network report: datacenter not read in time, "slow, not read"; its reading continues in the background and serves the next one.
        var limit = SlowReads.Limit(settings);
        if (await SlowReads.WithinAsync(token => refresh ? RefreshDatacenterAsync(record, token) : _Datacenters.GetAsync(record.Id, inner => Timed(ReadDatacenterAsync(record, inner)), token),
                limit, time, keepReading: true, ct) is not (true, { } read))
            return new GuestAgentTriageDto { ReadAt = time.GetUtcNow(), Error = SlowReads.Message(record, limit) };
        if (read.Facts.Error is { } error)
            return new GuestAgentTriageDto { ReadAt = read.At, Error = error };
        var visible = scope.Filter(await inventory.GetGuestsAsync(record, ct)).Select(g => g.VmId).ToHashSet();
        return new GuestAgentTriageDto { ReadAt = read.At, Guests = [.. GuestAgentTriageRules.Triage(read.Facts).Where(g => visible.Contains(g.VmId) && Current(datacenterId, g.VmId, read))] };
    }

    public IReadOnlyList<GuestIpsDto> LatestGuestIps(string datacenterId) =>
        _Datacenters.Latest(datacenterId) is { } read
            ? [.. read.Facts.Guests.Where(g => g.Ips.Count > 0 && Current(datacenterId, g.VmId, read)).Select(g => new GuestIpsDto(g.VmId, g.Ips))]
            : [];

    public DateTimeOffset? LatestStart(string datacenterId) => _Datacenters.Latest(datacenterId) is { } read ? read.Started ?? read.At : null;

    /// <summary>
    ///     Is the reading about the current VM of the number? No if it started before the end of the previous VM (<see cref="_Ended" />).
    /// </summary>
    private bool Current(string datacenterId, int vmId, Read<NetworkDatacenterFacts> read) =>
        !_Ended.TryGetValue((datacenterId, vmId), out var ended) || (read.Started ?? read.At) > ended;

    /// <summary>
    ///     VM ends that are no longer useful: datacenter removed, or last reading started afterwards (it no longer speaks of the old VM of the
    ///     number). Without this, one entry per number ended since startup stayed forever.
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<(string DatacenterId, int VmId), DateTimeOffset>> StaleEnds(
        IEnumerable<KeyValuePair<(string DatacenterId, int VmId), DateTimeOffset>> ended, IReadOnlySet<string> datacenters, Func<string, DateTimeOffset?> lastReadStarted) =>
    [
        .. ended.Where(e => !datacenters.Contains(e.Key.DatacenterId) || lastReadStarted(e.Key.DatacenterId) is { } started && started > e.Value)
    ];

    /// <summary>
    ///     Finished VMs (<see cref="GuestLives" />): what the last reading says about their number belongs to the old VM, no longer served.
    /// </summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        foreach (var vmId in vmIds.Where(GuestLifeRules.IsGuest))
            _Ended.AddOrUpdate((datacenterId, vmId), before, (_, known) => known > before ? known : before);
        return Task.CompletedTask;
    }

    /// <summary>Readings kept in memory only (none before startup): nothing more to forget.</summary>
    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;

    public NetworkDatacenterFacts? LatestFacts(string datacenterId) => _Datacenters.Latest(datacenterId)?.Facts;

    public async Task<NetworkDatacenterFacts> GetSureFactsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        // Last reading missing or not reliable (unreachable, VM unreadable): read again once; still not reliable, refusal rather than an empty set.
        if (_Datacenters.Latest(datacenter.Id) is { } latest && NewVmRules.UsedIps(latest.Facts) is not null)
            return latest.Facts;
        var read = await RefreshDatacenterAsync(datacenter, ct);
        if (NewVmRules.UsedIps(read.Facts) is not null)
            return read.Facts;
        logger.LogWarning("Nouvelle VM : adresses de {Datacenter} illisibles ({Error})", datacenter.Name, read.Facts.Error ?? string.Join(" ; ", read.Facts.Unread));
        throw ApiException.InvalidState(Messages.NewVm_Refusal_UsedIpsUnread);
    }

    public async Task<NetworkReportDto> GetReportAsync(bool refresh, CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        var visible = (await datacenters.GetAllAsync(ct)).Where(d => read.CoversDatacenter(d.Id)).ToList();
        var servers = access.Scope(Capabilities.Pbs).IsEverything ? await pbsServers.GetAllAsync(ct) : [];
        // Datacenter not read in time ("Wait for a datacenter before calling it slow"): "slow, not read", the others without waiting for it; its reading
        // continues in the background and serves the next one.
        var limit = SlowReads.Limit(settings);
        var dcTask = Task.WhenAll(visible.Select(async d =>
            await SlowReads.WithinAsync(token => refresh ? RefreshDatacenterAsync(d, token) : _Datacenters.GetAsync(d.Id, inner => Timed(ReadDatacenterAsync(d, inner)), token),
                limit, time, keepReading: true, ct) is (true, { } facts)
                ? facts
                : new Read<NetworkDatacenterFacts>(new NetworkDatacenterFacts { Id = d.Id, Name = d.Name, Reachable = false, Error = SlowReads.Message(d, limit) },
                    time.GetUtcNow())));
        var parallel = settings.GetInteger(ReseauSettings.ParallelReads);
        var pbsTask = BoundedReads.WhenAllAsync(servers, parallel,
            s => refresh ? RefreshServerAsync(s, ct) : _Servers.GetAsync(s.Id, token => Timed(ReadServerAsync(s, token)), ct), ct);
        var (devices, tunnels, vlans) = (await store.GetDevicesAsync(ct), await store.GetTunnelsAsync(ct), await store.GetVlansAsync(ct));
        // Firewalls and UniFi: read again on request ("Refresh") with the rest, otherwise their last background reading.
        if (refresh)
            await Task.WhenAll(firewalls.RefreshAsync(ct), unifi.RefreshAsync(ct));
        // Access to the firewalls and UniFi controllers: only for whoever reads the whole infrastructure (appliance addresses).
        var everything = read.IsEverything;
        var facts = await dcTask;
        var pbs = await pbsTask;

        return NetworkReport.Build(new NetworkReportInput
        {
            ReadAt = facts.Select(f => f.At).Concat(pbs.Select(p => p.At)).DefaultIfEmpty(time.GetUtcNow()).Min(),
            Datacenters = facts.Select(f => f.Facts).ToList(),
            PbsServers = pbs.Select(p => p.Facts).ToList(),
            Devices = devices,
            Tunnels = tunnels,
            LimitedToDatacenters = !everything,
            VlanSettings = vlans,
            Clients = (await ClientsAsync(ct)).Where(c => visible.Any(d => d.Id == c.DatacenterId)).ToList(),
            ClientPrefixLength = (int)settings.GetInteger(ReseauSettings.ClientPrefixLength),
            SensitivePorts = NetworkReport.PortList(settings.GetText(ReseauSettings.SensitivePorts)),
            Routes = routes.Latest,
            RoutesReadAt = routes.ReadAt,
            Firewalls = everything ? await accessStore.GetFirewallsAsync(ct) : [],
            FirewallReadings = everything ? firewalls.Latest : [],
            UnifiControllers = everything ? await accessStore.GetUnifiAsync(ct) : [],
            UnifiReadings = everything ? unifi.Latest : []
        });
    }

    // ============================================================================ appareils, tunnels, VLAN

    public async Task<NetworkDeviceDto> SaveDeviceAsync(string? id, NetworkDeviceRequest request, AppUser user, CancellationToken ct)
    {
        if (NetworkValidator.Device(request) is { } error)
            throw ApiException.Validation(error);
        var ip = NetworkAddress.Ip(request.Ip)!.ToString();
        if ((await store.GetDevicesAsync(ct)).FirstOrDefault(d => d.Ip == ip && d.Id != id) is { } taken)
            throw ApiException.Conflict(F(Messages.Error_Network_DeviceIpTaken, ip, taken.Name));
        var saved = await store.SaveDeviceAsync(id, request, user.Email, ct)
                    ?? throw ApiException.NotFound(Messages.Error_Network_DeviceNotFound);
        await audit.LogAsync(user, id is null ? AuditActions.Create : AuditActions.Update, AuditEntityTypes.Network, $"appareil/{saved.Id}",
            new AuditContext { EntityName = saved.Name, Detail = $"{saved.Ip} · {NetworkReport.RoleText(saved.Role)}" });
        return saved;
    }

    public async Task DeleteDeviceAsync(string id, AppUser user, CancellationToken ct)
    {
        var deleted = await store.DeleteDeviceAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Network_DeviceNotFound);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Network, $"appareil/{id}",
            new AuditContext { EntityName = deleted.Name, Detail = deleted.Ip });
    }

    public async Task<NetworkTunnelRecordDto> SaveTunnelAsync(string? id, NetworkTunnelRequest request, AppUser user, CancellationToken ct)
    {
        if (NetworkValidator.Tunnel(request) is { } error)
            throw ApiException.Validation(error);
        var saved = await store.SaveTunnelAsync(id, request, user.Email, ct) ?? throw ApiException.NotFound(Messages.Error_Network_TunnelNotFound);
        await audit.LogAsync(user, id is null ? AuditActions.Create : AuditActions.Update, AuditEntityTypes.Network, $"tunnel/{saved.Id}",
            new AuditContext
            {
                EntityName = saved.Name,
                Detail = $"{saved.EndpointA} ({string.Join(", ", saved.NetworksA)}) ⇄ {saved.EndpointB} ({string.Join(", ", saved.NetworksB)})"
            });
        return saved;
    }

    public async Task DeleteTunnelAsync(string id, AppUser user, CancellationToken ct)
    {
        var deleted = await store.DeleteTunnelAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Network_TunnelNotFound);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Network, $"tunnel/{id}", new AuditContext { EntityName = deleted.Name });
    }

    public async Task<NetworkVlanSettingDto> SaveVlanAsync(string datacenterId, int tag, NetworkVlanRequest request, AppUser user, CancellationToken ct)
    {
        if (NetworkValidator.Vlan(tag, request) is { } error)
            throw ApiException.Validation(error);
        if (await datacenters.GetAsync(datacenterId, ct) is not { } datacenter || !access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId))
            throw ApiException.NotFound(F(Messages.Error_Network_DatacenterNotFound, datacenterId));
        var saved = await store.SaveVlanAsync(datacenterId, tag, request, ct);
        await audit.LogAsync(user, AuditActions.Update, AuditEntityTypes.Network, $"vlan/{datacenterId}/{tag}",
            new AuditContext { EntityName = $"VLAN {tag}", Datacenter = datacenter, Detail = $"{saved.Name ?? "—"} · {saved.Color ?? "—"}" });
        return saved;
    }

    public async Task RefreshAllAsync(CancellationToken ct)
    {
        var (all, servers) = (await datacenters.GetAllAsync(ct), await pbsServers.GetAllAsync(ct));
        _Datacenters.Keep([.. all.Select(d => d.Id)]);
        _Servers.Keep([.. servers.Select(s => s.Id)]);
        foreach (var stale in StaleEnds(_Ended, all.Select(d => d.Id).ToHashSet(StringComparer.Ordinal), id => _Datacenters.Latest(id) is { } read ? read.Started ?? read.At : null))
            _Ended.TryRemove(stale);
        var parallel = settings.GetInteger(ReseauSettings.ParallelReads);
        var dcTask = BoundedReads.WhenAllAsync(all, parallel, d => RefreshDatacenterAsync(d, ct), ct);
        var pbsTask = BoundedReads.WhenAllAsync(servers, parallel, s => RefreshServerAsync(s, ct), ct);
        var facts = await dcTask;
        var pbs = await pbsTask;

        // Hops: read afterwards through the SSH key, towards the gateways and PBS that this reading has just given; tunnels of the firewalls
        // and UniFi controllers read at the same time.
        await Task.WhenAll(routes.RefreshAsync([.. facts.Select(f => f.Facts)], [.. pbs.Select(p => p.Facts)], ct), firewalls.RefreshAsync(ct), unifi.RefreshAsync(ct));
    }

    public void RefreshDatacenterInBackground(DatacenterRecord datacenter) => _ = Task.Run(() => RefreshDatacenterQuietlyAsync(datacenter));

    public async Task RefreshDatacenterQuietlyAsync(DatacenterRecord datacenter)
    {
        try
        {
            await _Datacenters.RefreshAfterRunningAsync(datacenter.Id, token => Timed(ReadDatacenterAsync(datacenter, token)));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Rapport Réseau : relecture de {Datacenter} après une écriture en échec", datacenter.Name);
        }
    }

    private Task<Read<NetworkDatacenterFacts>> RefreshDatacenterAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        _Datacenters.RefreshAsync(datacenter.Id, token => Timed(ReadDatacenterAsync(datacenter, token)), ct);

    private Task<Read<NetworkPbsFacts>> RefreshServerAsync(DatacenterRecord server, CancellationToken ct) =>
        _Servers.RefreshAsync(server.Id, token => Timed(ReadServerAsync(server, token)), ct);

    private async Task<Read<T>> Timed<T>(Task<T> read)
    {
        var started = time.GetUtcNow();
        var facts = await read;
        return new Read<T>(facts, time.GetUtcNow(), started);
    }

    // ============================================================================ datacenter

    private async Task<NetworkDatacenterFacts> ReadDatacenterAsync(DatacenterRecord record, CancellationToken ct)
    {
        // Reading shared between people: without a scope filter (the report is filtered per datacenter afterwards).
        using var unrestricted = access.Unrestricted();
        IReadOnlyList<NodeSummary> nodes;
        IReadOnlyList<GuestSummary> guests;
        try
        {
            nodes = await inventory.GetNodesAsync(record, ct);
            guests = await inventory.GetGuestsAsync(record, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Rapport Réseau : {Datacenter} injoignable ({Message})", record.Name, ex.Message);
            return new NetworkDatacenterFacts { Id = record.Id, Name = record.Name, Reachable = false, Error = ex.Message };
        }

        var reader = clients.CreateReader(record);
        var unread = new Unread();
        var versionTask = TryAsync(() => reader.GetAsync<PveVersion>("version", ct: ct), unread, null);
        var firewallTask = TryAsync(() => reader.GetAsync<JsonElement>("cluster/firewall/options", ct: ct), unread, Messages.Network_Unread_ClusterFirewall);
        var rulesTask = TryAsync(() => reader.GetAsync<JsonElement>("cluster/firewall/rules", ct: ct), unread, Messages.Network_Unread_ClusterFirewall);
        var storagesTask = TryAsync(() => reader.GetAsync<List<PveStorageConfig>>("storage", new Dictionary<string, string?> { ["type"] = "pbs" }, ct),
            unread, Messages.Network_Unread_Storages);
        var optionsTask = TryAsync(() => reader.GetAsync<JsonElement>("cluster/options", ct: ct), unread, null);
        // SDN absent (package not installed, old PVE): not a missed reading, simply no VLAN aliases. "pending=1": pending
        // state (VNet created not yet applied, greyed out in "New VM…"; deleted not yet applied, removed).
        var vnetsTask = TryAsync(() => reader.GetAsync<JsonElement>("cluster/sdn/vnets", new Dictionary<string, string?> { ["pending"] = "1" }, ct),
            unread, null);
        var zonesTask = TryAsync(() => reader.GetAsync<JsonElement>("cluster/sdn/zones", ct: ct), unread, null);
        var parallel = settings.GetInteger(ReseauSettings.ParallelReads);
        var nodesTask = BoundedReads.WhenAllAsync(nodes, parallel, n => ReadNodeAsync(reader, n, ct), ct);
        var guestsTask = ReadGuestsAsync(record, reader, guests.Where(g => !g.IsTemplate).ToList(), unread, ct);

        var version = await versionTask;
        var firewall = await firewallTask;
        var rules = await rulesTask;
        // Aliases, lists and groups of the datacenter: only if it is enabled (off, no rule is applied); used for the verdict of the links.
        var firewallOn = firewall.ValueKind == JsonValueKind.Object && NetworkParsers.Options(firewall).Enabled;
        var (fwAliases, fwSets, fwGroups) = firewallOn ? await ReadFirewallObjectsAsync(reader, "cluster/firewall", groups: true, unread, Messages.Network_Unread_ClusterFirewall, ct) : ([], [], []);
        var storages = await storagesTask;
        var options = await optionsTask;
        var vnets = NetworkParsers.PendingVnets(await vnetsTask);
        var zones = NetworkParsers.Zones(await zonesTask);
        // Subnets of each VNet (network and gateway of the VLAN): one read per VNet, absent without SDN.
        var subnets = await BoundedReads.WhenAllAsync(vnets, parallel, async vnet =>
            await TryAsync(() => reader.GetAsync<JsonElement>($"cluster/sdn/vnets/{Uri.EscapeDataString(vnet.Name)}/subnets", ct: ct), unread, null) is { } json
                ? NetworkParsers.Subnets(vnet.Name, json)
                : [], ct);

        return new NetworkDatacenterFacts
        {
            Id = record.Id,
            Name = record.Name,
            Version = version?.Version,
            Nodes = (await nodesTask).Select(n => n with { Version = n.Version ?? version?.Version }).ToList(),
            Guests = await guestsTask,
            // Unreadable options (missing right): unknown firewall, not "disabled".
            FirewallEnabled = firewall.ValueKind == JsonValueKind.Object ? NetworkParsers.Options(firewall).Enabled : null,
            ClusterRules = rules is { } r ? NetworkParsers.Rules(r) : [],
            FirewallAliases = fwAliases,
            FirewallIpSets = fwSets,
            FirewallGroups = fwGroups.ToDictionary(g => g.Name, g => g.Rules, StringComparer.Ordinal),
            PbsStorages = (storages ?? []).Where(s => s.Type is null or "pbs" && !string.IsNullOrWhiteSpace(s.Server))
                .Select(s => new NetworkPbsStorage(s.Storage, s.Server!, s.Port, s.Datastore))
                .ToList(),
            MigrationNetwork = options is { } o ? NetworkParsers.MigrationNetwork(o) : null,
            Vnets = vnets,
            Subnets = [.. subnets.SelectMany(s => s)],
            Zones = zones,
            Unread = unread.Items
        };
    }

    private static async Task<NetworkHostFacts> ReadNodeAsync(ProxmoxClient reader, NodeSummary node, CancellationToken ct)
    {
        var host = new NetworkHostFacts
        {
            Name = node.Name, Kind = NetworkHostKind.Node, Online = node.Online, Cores = node.CpuCores, MemTotal = node.MemTotal, ManagementIp = node.Ip
        };
        if (!node.Online)
            return host with { Error = F(Messages.Network_NodeOffline, node.Name) };
        try
        {
            // Version of each node (pve-manager of nodes/{n}/status): a cluster being updated mixes 9.0.10 and 9.0.11; if unreadable,
            // that of the entry node serves as fallback (GET /version).
            var statusTask = TryReadVersionAsync(reader, node.Name, ct);
            var interfaces = NodeParsers.Network(await reader.GetAsync<JsonElement>($"nodes/{node.Name}/network", ct: ct));
            return host with { Interfaces = interfaces, Version = await statusTask };
        }
        catch (ApiException ex)
        {
            return host with { Error = ex.Message };
        }
    }

    private static async Task<string?> TryReadVersionAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            var status = await reader.GetAsync<JsonElement>($"nodes/{node}/status", ct: ct);
            return status.ValueKind == JsonValueKind.Object && status.TryGetProperty("pveversion", out var version) && version.ValueKind == JsonValueKind.String
                ? NodeParsers.ManagerVersion(version.GetString())
                : null;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>VMs and containers, a few at a time (set in Settings): configuration, addresses, firewall.</summary>
    private async Task<IReadOnlyList<NetworkGuestFacts>> ReadGuestsAsync(DatacenterRecord record, ProxmoxClient reader, IReadOnlyList<GuestSummary> guests,
        Unread unread, CancellationToken ct)
    {
        var agentTimeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.AgentTimeoutSeconds)));
        var read = await BoundedReads.WhenAllAsync(guests, settings.GetInteger(ReseauSettings.ParallelReads),
            guest => ReadGuestAsync(record, reader, guest, agentTimeout, unread, ct), ct);
        return read.OrderBy(g => g.VmId).ToList();
    }

    private async Task<NetworkGuestFacts> ReadGuestAsync(DatacenterRecord record, ProxmoxClient reader, GuestSummary guest, TimeSpan agentTimeout, Unread unread,
        CancellationToken ct)
    {
        var path = $"nodes/{guest.Node}/{(guest.Type == GuestType.Lxc ? "lxc" : "qemu")}/{guest.VmId}";
        var facts = new NetworkGuestFacts
        {
            DatacenterId = record.Id, VmId = guest.VmId, Type = guest.Type, Name = guest.Name, Node = guest.Node, Running = guest.IsRunning, Tags = guest.Tags
        };

        Dictionary<string, string> raw;
        try
        {
            raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{path}/config", ct: ct));
        }
        catch (ApiException ex)
        {
            unread.Add(F(Messages.Network_Unread_Guests, ex.Message));
            return facts with { ConfigUnread = true };
        }

        var config = GuestConfigParser.Parse(guest.Type, raw);
        var declared = GuestIpParser.FromConfig(config.Networks.Select(n => n.Ip).Concat(NetworkParsers.CloudInitIps(raw)));
        var gateways = NetworkParsers.DeclaredGateways(raw);
        var (live, agentSilent) = guest.IsRunning ? await LiveIpsAsync(reader, path, guest.Type, config.Agent == true, agentTimeout, ct) : ([], false);

        bool? enabled = null;
        string? policy = null;
        string? policyOut = null;
        IReadOnlyList<NetworkFirewallRule> rules = [];
        IReadOnlyList<FirewallAliasDto> aliases = [];
        IReadOnlyList<FirewallIpSetDto> sets = [];
        // The firewall of a VM only filters the cards with "firewall" checked: without them, nothing to read.
        if (config.Networks.Any(n => n.Firewall))
        {
            try
            {
                var options = await reader.GetAsync<JsonElement>($"{path}/firewall/options", ct: ct);
                (enabled, policy) = NetworkParsers.Options(options);
                policyOut = NetworkParsers.PolicyOut(options);
                if (enabled == true)
                    rules = NetworkParsers.Rules(await reader.GetAsync<JsonElement>($"{path}/firewall/rules", ct: ct));
                // Aliases and lists specific to the VM: only if a rule quotes a name (link verdict).
                if (rules.Any(r => CitesName(r.Source) || CitesName(r.Dest)))
                    (aliases, sets, _) = await ReadFirewallObjectsAsync(reader, $"{path}/firewall", groups: false, unread, Messages.Network_Unread_GuestFirewall, ct);
            }
            catch (ApiException ex)
            {
                unread.Add(F(Messages.Network_Unread_GuestFirewall, ex.Message));
            }
        }

        return facts with
        {
            Name = config.Name ?? guest.Name,
            Ips = live.Concat(declared).Distinct(StringComparer.Ordinal).ToList(),
            Gateways = gateways,
            Nics = config.Networks,
            // Read with the addresses, without an extra call: "Without QEMU agent" / "Silent QEMU agent" filter of the inventory.
            Agent = guest.Type == GuestType.Qemu ? config.Agent == true : null,
            AgentSilent = agentSilent,
            FirewallEnabled = enabled,
            PolicyIn = policy,
            PolicyOut = policyOut,
            Rules = rules,
            FirewallAliases = aliases,
            FirewallIpSets = sets
        };
    }

    /// <summary>Does a rule source or destination quote an alias or a list ("+proxy", "admins") rather than an address.</summary>
    private static bool CitesName(string? field) =>
        !string.IsNullOrWhiteSpace(field)
        && field.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(i => ClusterFirewallRules.ParseRange(i, allowDash: true) is null);

    /// <summary>
    ///     Aliases, address lists (and their entries), security groups (and their rules) of a firewall ("cluster/firewall" or that of a
    ///     VM, without groups); an unreadable part is reported, the rest is still used.
    /// </summary>
    private async Task<(IReadOnlyList<FirewallAliasDto> Aliases, IReadOnlyList<FirewallIpSetDto> Sets, IReadOnlyList<(string Name, IReadOnlyList<NetworkFirewallRule> Rules)> Groups)>
        ReadFirewallObjectsAsync(ProxmoxClient reader, string path, bool groups, Unread unread, string what, CancellationToken ct)
    {
        var aliases = await TryAsync(() => reader.GetAsync<JsonElement>($"{path}/aliases", ct: ct), unread, what);
        var setNames = await TryAsync(() => reader.GetAsync<JsonElement>($"{path}/ipset", ct: ct), unread, what);
        var sets = await BoundedReads.WhenAllAsync([.. ClusterFirewallParsers.Names(setNames, "name")], settings.GetInteger(ReseauSettings.ParallelReads), async set =>
        {
            var entries = await TryAsync(() => reader.GetAsync<JsonElement>($"{path}/ipset/{Uri.EscapeDataString(set.Name)}", ct: ct), unread,
                what);
            return new FirewallIpSetDto { Name = set.Name, Comment = set.Comment, Entries = ClusterFirewallParsers.Entries(entries) };
        }, ct);
        if (!groups)
            return (ClusterFirewallParsers.Aliases(aliases), sets, []);
        var groupNames = await TryAsync(() => reader.GetAsync<JsonElement>($"{path}/groups", ct: ct), unread, what);
        var read = await BoundedReads.WhenAllAsync([.. ClusterFirewallParsers.Names(groupNames, "group")], settings.GetInteger(ReseauSettings.ParallelReads), async group =>
            (group.Name, (IReadOnlyList<NetworkFirewallRule>)NetworkParsers.Rules(
                await TryAsync(() => reader.GetAsync<JsonElement>($"{path}/groups/{Uri.EscapeDataString(group.Name)}", ct: ct), unread,
                    what))), ct);
        return (ClusterFirewallParsers.Aliases(aliases), sets, read);
    }

    /// <summary>
    ///     Addresses read on the running VM (QEMU agent, interfaces of a container); agent absent or silent: none. <c>Silent</c>: the agent
    ///     of a QEMU VM, enabled, did not answer.
    /// </summary>
    private async Task<(IReadOnlyList<string> Ips, bool Silent)> LiveIpsAsync(ProxmoxClient reader, string path, GuestType type, bool agent, TimeSpan timeout,
        CancellationToken ct)
    {
        try
        {
            if (type == GuestType.Lxc)
                return (GuestIpParser.FromLxc(await reader.GetAsync<JsonElement>($"{path}/interfaces", null, timeout, ct)), false);
            return (agent ? GuestIpParser.FromAgent(await reader.GetAsync<JsonElement>($"{path}/agent/network-get-interfaces", null, timeout, ct)) : [], false);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Rapport Réseau : adresses de {Path} illisibles ({Message})", path, ex.Message);
            return ([], type == GuestType.Qemu && agent);
        }
    }

    // ============================================================================ PBS

    private async Task<NetworkPbsFacts> ReadServerAsync(DatacenterRecord server, CancellationToken ct)
    {
        var reader = clients.CreateReader(server);
        var host = new NetworkHostFacts { Name = server.Name, Kind = NetworkHostKind.Pbs, ServerId = server.Id, ManagementIp = NetworkAddress.HostOf(server.ApiUrl) };
        PveVersion version;
        try
        {
            version = await reader.GetAsync<PveVersion>("version", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Rapport Réseau : PBS {Server} injoignable ({Message})", server.Name, ex.Message);
            return new NetworkPbsFacts { Host = host with { Error = ex.Message }, Reachable = false };
        }

        var unread = new Unread();
        var statusTask = TryAsync(() => reader.GetAsync<PbsNodeStatus>("nodes/localhost/status", ct: ct), unread, null);
        var usageTask = TryAsync(() => reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct), unread, null);
        var remotesTask = TryAsync(() => reader.GetAsync<JsonElement>("config/remote", ct: ct), unread, null);
        string? error = null;
        IReadOnlyList<NodeInterfaceDto> interfaces = [];
        try
        {
            interfaces = NodeParsers.Network(await reader.GetAsync<JsonElement>("nodes/localhost/network", ct: ct));
        }
        catch (ApiException ex)
        {
            error = ex.Message;
        }

        var status = await statusTask;
        var usage = await usageTask ?? [];
        var remotes = await remotesTask;
        return new NetworkPbsFacts
        {
            Host = host with
            {
                Version = version.Version,
                Cores = status?.Cpuinfo?.Cpus ?? 0,
                MemTotal = status?.Memory?.Total ?? 0,
                StorageUsed = usage.Sum(u => u.Used ?? 0),
                StorageTotal = usage.Sum(u => u.Total ?? 0),
                Interfaces = interfaces,
                Error = error
            },
            Remotes = remotes is { } r ? NetworkParsers.Remotes(r) : []
        };
    }

    // ============================================================================ aides

    /// <summary>Clients of the registry (name of the VLAN zones by VM prefix); registry unreadable: without a client name.</summary>
    private async Task<IReadOnlyList<NetworkClientRef>> ClientsAsync(CancellationToken ct)
    {
        try
        {
            return [.. (await clientRegistry.GetAllAsync(ct)).Select(c => new NetworkClientRef(c.DatacenterId, c.Code, c.Name))];
        }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException)
        {
            logger.LogInformation("Rapport Réseau : registre des clients illisible ({Message})", ex.Message);
            return [];
        }
    }

    /// <summary>Reading of a part: an error is recorded (if <paramref name="what" /> names it) and returned as null, never thrown.</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> read, Unread unread, string? what)
    {
        try
        {
            return await read();
        }
        catch (ApiException ex)
        {
            if (what is not null)
                unread.Add(F(what, ex.Message));
            return default;
        }
    }

    /// <summary>Unread parts of a datacenter, each one only once (one refused VM is enough to say they all are).</summary>
    private sealed class Unread
    {
        private readonly List<string> _Items = [];
        private readonly HashSet<string> _Kinds = new(StringComparer.Ordinal);

        public IReadOnlyList<string> Items
        {
            get
            {
                lock (_Items)
                    return [.. _Items];
            }
        }

        public void Add(string text)
        {
            lock (_Items)
            {
                if (_Kinds.Add(text.Split(':')[0]))
                    _Items.Add(text);
            }
        }
    }

    /// <summary>Reading finished at <paramref name="At" />, started at <paramref name="Started" /> (unknown: replacement reading).</summary>
    private sealed record Read<T>(T Facts, DateTimeOffset At, DateTimeOffset? Started = null);
}
