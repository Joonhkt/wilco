using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Localization;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>VM services (Reports › Services, inventory, VM page): last reading made in the background, or an immediate reading for one VM.</summary>
public interface IGuestServicesService
{
    /// <summary>Services of the visible, running VMs of a datacenter, from the last reading (no reading on call).</summary>
    Task<DatacenterServicesDto> GetDatacenterAsync(string datacenterId, CancellationToken ct);

    /// <summary>Services of the visible VMs of all the datacenters (Reports › Services).</summary>
    Task<IReadOnlyList<DatacenterServicesDto>> GetAllAsync(CancellationToken ct);

    /// <summary>
    ///     Like <see cref="GetAllAsync(CancellationToken)" />, new and gone ones of the period (bounds checked again); without bounds: the delay
    ///     "Services: new or gone" up to now.
    /// </summary>
    Task<IReadOnlyList<DatacenterServicesDto>> GetAllAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct);

    /// <summary>Services of a VM from the last reading; null if it has not been read yet.</summary>
    GuestServicesDto? GetGuest(string datacenterId, int vmId);

    /// <summary>Reading in progress (bar of the Services page).</summary>
    ServicesProgressDto Progress { get; }

    /// <summary>Reads the VM at once (Refresh button); a failure is returned in <see cref="GuestServicesDto.Error" />.</summary>
    Task<GuestServicesDto> RefreshGuestAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Reads the running VMs of the enabled datacenters (in the background); <paramref name="onlyNew" />: those not read yet, or unreadable
    /// for longer than the retry delay.</summary>
    Task RefreshAllAsync(bool onlyNew, CancellationToken ct);

    /// <summary>SSH key created or accepted: the VMs left unreadable are read again the next minute, without waiting for the retry delay.</summary>
    void RetryUnreadable();

    /// <summary>
    ///     "Scan all VMs and LXCs" (Reports › Vulnerabilities): the running VMs and LXCs that the caller sees, by datacenter whose services
    ///     reading is enabled; computed within the request (the person's scope), then read by <see cref="ScanAsync" />.
    /// </summary>
    Task<IReadOnlyList<GuestScanPlan>> PlanScanAsync(CancellationToken ct);

    /// <summary>
    ///     Reads again the software of the VMs of a datacenter, a few nodes at a time (Services: parallel readings); all unreadable: failure,
    ///     with the first reason (each VM keeps its own in "Not read").
    /// </summary>
    Task ScanAsync(GuestScanPlan plan, CancellationToken ct);
}

/// <summary>System read for a VM or a container: short name (icon), full name and kernel; each part may be missing.</summary>
internal sealed record GuestOsInfo(string? Name, string? Full, string? Kernel);

/// <summary>VMs and LXCs of a datacenter to read again (scan of the Vulnerabilities report).</summary>
public sealed record GuestScanPlan(DatacenterRecord Datacenter, IReadOnlyList<GuestSummary> Guests, IReadOnlyList<string>? Nodes = null)
{
    /// <summary>Online nodes of the datacenter, whose packages are read too (host vulnerabilities).</summary>
    public IReadOnlyList<string> HostNodes => Nodes ?? [];
}

/// <summary>
///     Services reading ("Services: datacenters read" setting): listening ports read in each running VM through the node that
///     hosts it ("listen" of the SSH key: pct exec for a container, QEMU agent for a VM), a few nodes at a time and a few VMs
///     per call; system read by the agent; ports seen retained in the database (new, gone); Uptime Kuma probes (monitored); public address
///     of the VM (exposed). No traffic to the VMs, no write to Proxmox.
/// </summary>
internal sealed class GuestServicesService(
    IInventoryService inventory,
    INetworkService network,
    IGuestOperationsService guests,
    IDatacenterRepository repository,
    IGuestServicePortRepository ports,
    IGuestLinkRepository links,
    IUptimeKumaClient kuma,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    IAccessContext access,
    ISettingsService settings,
    DockerWebProbe webs,
    IGuestSoftwareStore software,
    IGuestPendingReader pending,
    IHostSoftwareReader hosts,
    TimeProvider time,
    ILogger<GuestServicesService> logger) : IGuestServicesService, IGuestStateKeeper
{
    // VMs per "listen" call: the bar advances in small steps, each call stays short.
    private const int Chunk = 8;

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, GuestServicesDto>> _Reads = new(StringComparer.Ordinal);
    private int _Done;
    private int _Total;
    private volatile bool _Running;

    /// <summary>Read the unreadable VMs again without waiting for the delay (once): SSH key created or accepted.</summary>
    private volatile bool _RetryNow;

    public void RetryUnreadable() => _RetryNow = true;

    public ServicesProgressDto Progress => new() { Running = _Running, Done = Volatile.Read(ref _Done), Total = Volatile.Read(ref _Total) };

    public async Task<DatacenterServicesDto> GetDatacenterAsync(string datacenterId, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        var datacenter = scope.TouchesDatacenter(datacenterId)
            ? await inventory.GetDatacenterAsync(datacenterId, ct)
            : throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, datacenterId));
        return await VisibleAsync(datacenter, scope, Period(null, null), ct);
    }

    public Task<IReadOnlyList<DatacenterServicesDto>> GetAllAsync(CancellationToken ct) => GetAllAsync(null, null, ct);

    public async Task<IReadOnlyList<DatacenterServicesDto>> GetAllAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var period = Period(from, to);
        var scope = access.Scope(Capabilities.Infrastructure);
        var list = new List<DatacenterServicesDto>();
        foreach (var datacenter in (await repository.GetAllAsync(ct)).Where(d => scope.TouchesDatacenter(d.Id)))
        {
            try
            {
                list.Add(await VisibleAsync(datacenter, scope, period, ct));
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException)
            {
                // An unreachable datacenter does not deprive the page of the others.
                logger.LogDebug("Services de {Datacenter} non montrés : {Message}", datacenter.Name, ex.Message);
            }
        }

        return list;
    }

    public GuestServicesDto? GetGuest(string datacenterId, int vmId)
    {
        if (Raw(datacenterId, vmId) is not { } read)
            return null;
        var (from, to) = Period(null, null);
        return GuestServiceRules.ForPeriod(read, from, to);
    }

    /// <summary>
    ///     Finished VMs (<see cref="GuestLives" />): their last reading, made before the end, forgotten; otherwise the new VM with the number
    ///     showed the services of the old one until its own reading. The ports seen in the database: <c>GuestRowsKeeper</c>.
    /// </summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        if (_Reads.TryGetValue(datacenterId, out var reads))
        {
            foreach (var vmId in vmIds)
            {
                if (reads.TryGetValue(vmId, out var read) && read.ReadAt < before)
                    reads.TryRemove(new KeyValuePair<int, GuestServicesDto>(vmId, read));
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>Readings of the numbers absent from the inventory, forgotten.</summary>
    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        if (_Reads.TryGetValue(datacenterId, out var reads))
        {
            foreach (var vmId in reads.Keys.Where(id => GuestLifeRules.IsGuest(id) && !alive.Contains(id)))
                reads.TryRemove(vmId, out _);
        }

        return Task.CompletedTask;
    }

    /// <summary>Last kept reading, all gone ones retained, without "new".</summary>
    private GuestServicesDto? Raw(string datacenterId, int vmId) =>
        _Reads.TryGetValue(datacenterId, out var reads) && reads.TryGetValue(vmId, out var read) ? read : null;

    /// <summary>
    ///     Period of new and gone ones: the requested one, checked again (same rule as the interface); without bounds, the delay "Services: new
    ///     or gone" up to now.
    /// </summary>
    private (DateTimeOffset From, DateTimeOffset To) Period(DateTimeOffset? from, DateTimeOffset? to)
    {
        var now = time.GetUtcNow();
        var period = (From: from ?? now - NewWindow, To: to ?? now);
        return ServicePeriods.Validate(period.From, period.To, now) is { } error ? throw ApiException.Validation(error) : period;
    }

    private TimeSpan NewWindow => TimeSpan.FromHours(Math.Max(1, settings.GetInteger(ServicesSettings.NewHours)));

    public async Task<GuestServicesDto> RefreshGuestAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (!GuestServiceRules.IsEnabled(settings.GetText(ServicesSettings.Datacenters), context.Datacenter.Id, context.Datacenter.Name))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Services_Disabled, context.Datacenter.Name));
        var ips = context.Guest.IsRunning ? (await guests.GetAddressesAsync(datacenterId, vmId, ct)).Select(a => a.Address).ToList() : [];
        await ReadNodeAsync(context.Datacenter, context.Guest.Node, [context.Guest], await ssh.IsReadyAsync(ct), await ssh.JoinedAsync(datacenterId, ct),
            new Dictionary<int, IReadOnlyList<string>> { [vmId] = ips }, await MonitorsAsync(ct), ct);
        return GetGuest(datacenterId, vmId) ?? Store(datacenterId, context.Guest, "", error: Messages.Services_Unreadable);
    }

    public async Task RefreshAllAsync(bool onlyNew, CancellationToken ct)
    {
        using var unrestricted = access.Unrestricted();
        var enabled = settings.GetText(ServicesSettings.Datacenters);
        var plans = new List<(DatacenterRecord Datacenter, string Node, List<GuestSummary> Guests)>();
        var hostPlans = new List<(DatacenterRecord Datacenter, List<string> Nodes)>();
        var retryNow = onlyNew && _RetryNow;
        _RetryNow = false;
        foreach (var datacenter in (await repository.GetAllAsync(ct)).Where(d => GuestServiceRules.IsEnabled(enabled, d.Id, d.Name)))
        {
            try
            {
                var running = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.IsRunning && !g.IsTemplate).ToList();
                if (_Reads.TryGetValue(datacenter.Id, out var reads))
                {
                    // VMs stopped or deleted: their services are no longer shown, from the next minute on.
                    foreach (var gone in reads.Keys.Where(id => running.All(g => g.VmId != id)))
                        reads.TryRemove(gone, out _);
                }

                // Between two full readings: the VMs that appeared, those whose address changed since (their web links would lead
                // nowhere until the next full reading), and those still unreadable after the retry delay.
                var (addresses, addressesAt) = (Addresses(datacenter.Id), network.LatestStart(datacenter.Id));
                var retryBefore = retryNow ? DateTimeOffset.MaxValue : time.GetUtcNow() - TimeSpan.FromMinutes(Math.Max(5, settings.GetInteger(ServicesSettings.RetryMinutes)));
                plans.AddRange(running.Where(g => !onlyNew || Raw(datacenter.Id, g.VmId) is not { } read || (read.Error is not null && read.ReadAt < retryBefore)
                                                || (read.Error is null && GuestServiceRules.AddressChanged(read.Address, read.ReadAt, addresses.GetValueOrDefault(g.VmId) ?? [], addressesAt)))
                    .GroupBy(g => g.Node, StringComparer.Ordinal)
                    .Select(n => (datacenter, n.Key, n.OrderBy(g => g.VmId).ToList())));

                // Host vulnerabilities: the online nodes read again at the same pace as the VMs (those that appeared or became unreadable in the meantime).
                var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal)
                    .Where(n => !onlyNew || software.Get(datacenter.Id, HostSoftwareRules.NodeKey(n)) is not { } host || (host.Read is null && host.ReadAt < retryBefore)).ToList();
                if (online.Count > 0)
                    hostPlans.Add((datacenter, online));
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException)
            {
                logger.LogWarning("Services de {Datacenter} non lus : {Message}", datacenter.Name, ex.Message);
            }
        }

        if (plans.Count == 0 && hostPlans.Count == 0)
            return;

        Volatile.Write(ref _Done, 0);
        Volatile.Write(ref _Total, plans.Sum(p => p.Guests.Count));
        _Running = true;
        try
        {
            var hasKey = await ssh.IsReadyAsync(ct);
            var monitors = await MonitorsAsync(ct);
            var joined = new ConcurrentDictionary<string, IReadOnlyDictionary<string, int?>>(StringComparer.Ordinal);
            var parallel = (int)Math.Clamp(settings.GetInteger(ServicesSettings.Parallel), 1, 20);
            await Parallel.ForEachAsync(plans, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (plan, token) =>
            {
                var nodes = joined.TryGetValue(plan.Datacenter.Id, out var found) ? found : joined[plan.Datacenter.Id] = await ssh.JoinedAsync(plan.Datacenter.Id, token);
                await ReadNodeAsync(plan.Datacenter, plan.Node, plan.Guests, hasKey, nodes, Addresses(plan.Datacenter.Id), monitors, token, counts: true);
            });
            foreach (var (datacenter, nodes) in hostPlans)
                await hosts.ReadAsync(datacenter, nodes, ct);
        }
        finally
        {
            _Running = false;
        }
    }

    public async Task<IReadOnlyList<GuestScanPlan>> PlanScanAsync(CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        var enabled = settings.GetText(ServicesSettings.Datacenters);
        var plans = new List<GuestScanPlan>();
        foreach (var datacenter in (await repository.GetAllAsync(ct)).Where(d => scope.TouchesDatacenter(d.Id) && GuestServiceRules.IsEnabled(enabled, d.Id, d.Name))
                     .OrderBy(d => d.Name, StringComparer.CurrentCulture))
        {
            var running = scope.Filter(await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.IsRunning && !g.IsTemplate).OrderBy(g => g.VmId).ToList();
            // Host vulnerabilities: the online nodes, for whoever sees the whole datacenter.
            List<string> nodes = scope.CoversDatacenter(datacenter.Id)
                ? [.. (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal)]
                : [];
            if (running.Count > 0 || nodes.Count > 0)
                plans.Add(new GuestScanPlan(datacenter, running, nodes));
        }

        return plans;
    }

    public async Task ScanAsync(GuestScanPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Guests.Count == 0)
            return;
        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = await ssh.JoinedAsync(plan.Datacenter.Id, ct);
        var monitors = await MonitorsAsync(ct);
        var addresses = Addresses(plan.Datacenter.Id);
        var parallel = (int)Math.Clamp(settings.GetInteger(ServicesSettings.Parallel), 1, 20);
        await Parallel.ForEachAsync(plan.Guests.GroupBy(g => g.Node, StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct },
            async (node, token) => await ReadNodeAsync(plan.Datacenter, node.Key, [.. node], hasKey, joined, addresses, monitors, token));
        var reads = plan.Guests.Select(g => Raw(plan.Datacenter.Id, g.VmId)).ToList();
        if (reads.All(r => r?.Error is not null))
            throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, Messages.Vuln_Scan_AllUnread, plan.Guests.Count, reads[0]?.Error ?? Messages.Services_Unreadable));
    }

    /// <summary>Addresses of each VM, from the last reading of the Network report (web link, public address).</summary>
    private Dictionary<int, IReadOnlyList<string>> Addresses(string datacenterId) =>
        network.LatestGuestIps(datacenterId).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.SelectMany(x => x.Ips)]);

    /// <summary>Addresses of a VM asked to itself; none if it does not give them: its services are kept, without links.</summary>
    private async Task<IReadOnlyList<string>> OwnAddressesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            return [.. (await guests.GetAddressesAsync(datacenterId, vmId, ct)).Select(a => a.Address)];
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Adresses de la VM {VmId} non lues : {Message}", vmId, ex.Message);
            return [];
        }
    }

    /// <summary>Uptime Kuma probes (name, address); none if Uptime Kuma is not configured or unreadable.</summary>
    private async Task<IReadOnlyList<(string Name, string? Url)>> MonitorsAsync(CancellationToken ct)
    {
        try
        {
            return await kuma.IsConfiguredAsync(ct) ? [.. (await kuma.GetMonitorsAsync(ct)).Select(m => (m.Name, m.Url))] : [];
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogDebug("Services : sondes Uptime Kuma illisibles ({Message})", ex.Message);
            return [];
        }
    }

    /// <summary>One "listen" on a node: what was read, the reason of a failure, and whether the output went past the limit.</summary>
    private async Task<(IReadOnlyList<GuestListenRead> Reads, LocalText? Error, bool TooLarge)> ListenAsync(DatacenterRecord datacenter, string node,
        IReadOnlyList<GuestSummary> guests, CancellationToken ct)
    {
        if (NodeSshRules.ListenArgument([.. guests.Select(g => g.VmId)]) is not { } argument)
            return ([], null, false);
        var lines = new List<string>();
        Task Keep(IReadOnlyList<string> received)
        {
            lock (lines)
                lines.AddRange(received);
            return Task.CompletedTask;
        }

        try
        {
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.Listen, AppUser.System, Keep, ct, argument);
            if (!run.Success)
                return ([], run.ErrorText ?? (run.Error is { } error ? error : new LocalText(() => Messages.Services_Unreadable)), run.OutputTooLarge);
            lock (lines)
                return (GuestListenParser.Parse(string.Join('\n', lines)), null, false);
        }
        catch (ApiException ex)
        {
            return ([], ex.Message, false);
        }
    }

    /// <summary>VMs of a node read by "listen", a few per call; a failure is retained for each VM concerned, with its reason.</summary>
    private async Task ReadNodeAsync(DatacenterRecord datacenter, string node, IReadOnlyList<GuestSummary> vms, bool hasKey,
        IReadOnlyDictionary<string, int?> joined, IReadOnlyDictionary<int, IReadOnlyList<string>> addresses, IReadOnlyList<(string Name, string? Url)> monitors,
        CancellationToken ct, bool counts = false)
    {
        string? nodeKernel = null;
        var nodeKernelRead = false;
        foreach (var chunk in vms.Chunk(Chunk))
        {
            // The reason is written in both languages: the page reads it in that of each person, not in that of the reading.
            LocalText? error = !hasKey ? new LocalText(() => Messages.NodeSsh_NoKey)
                : !joined.ContainsKey(node) ? LocalText.Format(() => Messages.NodeSsh_NotJoined, node)
                : null;
            IReadOnlyList<GuestListenRead> reads = [];
            var alone = new Dictionary<int, LocalText>();
            if (error is null)
            {
                (reads, error, var tooLarge) = await ListenAsync(datacenter, node, chunk, ct);
                // One VM that writes without end must not hide the others of its group: each one is read alone.
                if (tooLarge && chunk.Length > 1)
                {
                    error = null;
                    var each = new List<GuestListenRead>();
                    foreach (var guest in chunk)
                    {
                        var (read, failure, _) = await ListenAsync(datacenter, node, [guest], ct);
                        each.AddRange(read);
                        if (failure is not null)
                            alone[guest.VmId] = failure;
                    }

                    reads = each;
                }
            }

            foreach (var guest in chunk)
            {
                var unread = error ?? alone.GetValueOrDefault(guest.VmId);
                var ips = addresses.GetValueOrDefault(guest.VmId) ?? [];
                var address = GuestServiceRules.ServiceAddress(ips);
                var read = reads.FirstOrDefault(r => r.VmId == guest.VmId);
                if (read?.Failure == GuestListenFailure.Absent)
                    continue;
                if (unread is not null || read is null || read.Failure != GuestListenFailure.None)
                {
                    var reason = unread ?? new LocalText(() => Failure(read?.Failure));
                    Store(datacenter.Id, guest, address ?? "", error: reason.ToString(), errorTexts: reason.InEachLanguage());
                    software.Record(new GuestSoftwareRecord(datacenter.Id, guest.VmId, guest.Name, null, null, [], new HashSet<int>(), time.GetUtcNow(), reason.ToString(), Type: guest.Type));
                    continue;
                }

                // Not in the Network report yet (datacenter just added, new VM): its address is asked now, with its services.
                if (!addresses.ContainsKey(guest.VmId))
                {
                    ips = await OwnAddressesAsync(datacenter.Id, guest.VmId, ct);
                    address = GuestServiceRules.ServiceAddress(ips);
                }

                var described = GuestServiceRules.Describe(address, read.Listeners, GuestServiceRules.PublicAddress(ips));
                var monitored = GuestServiceRules.Monitored(monitors, guest.Name, ips);
                var (current, gone, firstRead) = await HistoryAsync(datacenter.Id, guest.VmId, described, ct);
                var named = await WebContainersAsync(address, GuestServiceNaming.Name(current, read.Probe), ct);
                GuestOsInfo? osInfo = null;
                if (guest.Type == GuestType.Qemu)
                    osInfo = await OsAsync(datacenter, guest, ct);
                else if (read.Software?.Os?.Pretty is { } pretty && GuestServiceRules.OsFull(pretty, null, null) is { } full)
                {
                    // Container: the system comes from /etc/os-release (already read), the kernel is that of the node (a single call per node and per pass).
                    if (!nodeKernelRead)
                    {
                        nodeKernel = await NodeKernelAsync(datacenter, node, ct);
                        nodeKernelRead = true;
                    }

                    osInfo = new GuestOsInfo(null, full, nodeKernel);
                }

                var stored = Store(datacenter.Id, guest, address ?? "", [.. named.Select(s => s with { Monitored = monitored && !s.Internal })], gone: gone, firstRead: firstRead,
                    os: osInfo, probe: read.Probe, listening: [.. read.Listeners.Select(l => l.Port).Distinct().Order()]);
                RecordSoftware(datacenter.Id, guest, stored, read, joined.GetValueOrDefault(node), node);
                await LinksAsync(address, ips, read, ct);
            }

            // Pending updates, with the software, at their interval; a failure does not hinder the services reading.
            if (error is null)
            {
                try
                {
                    await pending.ReadPendingAsync(datacenter, node, chunk, ct);
                }
                catch (Exception ex) when (ex is ApiException or InvalidOperationException)
                {
                    logger.LogDebug("Paquets en attente non lus sur {Node} : {Message}", node, ex.Message);
                }
            }

            // Progress of the full reading only: a "Refresh" or a scan during it does not make it exceed its total.
            if (counts)
                Interlocked.Add(ref _Done, chunk.Length);
        }
    }

    /// <summary>
    ///     Container published on the VM without a web link (any port: 8081, 8082…, or web image without an address): its port tried in https then
    ///     http; a web interface makes it a link, instead of an address to copy.
    /// </summary>
    private async Task<IReadOnlyList<GuestServiceDto>> WebContainersAsync(string? address, IReadOnlyList<GuestServiceDto> services, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(address))
            return services;
        var result = new List<GuestServiceDto>(services.Count);
        foreach (var service in services)
        {
            if (GuestServiceRules.NeedsWebProbe(service) && await webs.WebAsync(address, service.Port, ct) is { } web)
            {
                result.Add(service with
                {
                    Kind = GuestServiceKind.Web, Family = GuestServiceFamily.Web, Protocol = web.ToUpperInvariant(),
                    Url = GuestServiceRules.WebUrl(address, service.Port, web == "https")
                });
            }
            else
                result.Add(service);
        }

        return GuestServiceRules.Order(result);
    }

    /// <summary>
    ///     Ports seen retained in the database: each service carries its first reading, the VM its own (to say "new" over a period); a
    ///     port absent now is gone, kept without limit (no purge). Database unreadable: neither new nor gone.
    /// </summary>
    private async Task<(IReadOnlyList<GuestServiceDto> Current, IReadOnlyList<GuestServiceDto> Gone, DateTimeOffset? FirstRead)> HistoryAsync(
        string datacenterId, int vmId, IReadOnlyList<GuestServiceDto> services, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        try
        {
            var seen = await ports.RecordAsync(datacenterId, vmId, [.. services.Select(s => (s.Port, s.Name))], now, ct);
            var first = seen.Count == 0 ? now : seen.Min(s => s.FirstSeen);
            var current = services.Select(s => seen.FirstOrDefault(p => p.Port == s.Port) is { } p ? s with { FirstSeen = p.FirstSeen } : s).ToList();
            var gone = seen.Where(p => p.LastSeen < now && services.All(s => s.Port != p.Port))
                .Select(p => new GuestServiceDto { Port = p.Port, Name = p.Name, LastSeen = p.LastSeen, GoneAt = p.GoneAt })
                .OrderBy(p => p.Port).ToList();
            return (current, gone, first);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Services : historique des ports de la VM {VmId} illisible", vmId);
            return (services, [], null);
        }
    }

    /// <summary>Links seen inside the VM (established connections) and in Docker (Compose project), retained in the database; an unreadable
    /// database stops nothing.</summary>
    private async Task LinksAsync(string? address, IReadOnlyList<string> ips, GuestListenRead read, CancellationToken ct)
    {
        var own = ips.Select(NetworkAddress.Bare).Where(ip => ip.Length > 0).ToList();
        var seen = GuestLinkRules.FromVm(address, own, read.Listeners.Select(l => l.Port).ToHashSet(), read.Probe)
            .Concat(GuestLinkRules.FromDocker(address, read.Probe)).ToList();
        if (seen.Count == 0)
            return;
        try
        {
            await links.RecordAsync(seen, time.GetUtcNow(), TimeSpan.FromDays(Math.Max(1, settings.GetInteger(ServicesSettings.LinksForgetDays))), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Liens : lecture de {Address} non retenue", address);
        }
    }

    /// <summary>Running kernel of a node (nodes/{node}/status), for its containers; null if it is unreadable.</summary>
    private async Task<string?> NodeKernelAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            return KernelVersions.Running(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/status", ct: ct));
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>VM system read by the agent (agent/get-osinfo): short name, full name, kernel; null if it does not answer.</summary>
    private async Task<GuestOsInfo?> OsAsync(DatacenterRecord datacenter, GuestSummary guest, CancellationToken ct)
    {
        try
        {
            var timeout = settings.AgentTimeout();
            var info = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{guest.Node}/qemu/{guest.VmId}/agent/get-osinfo", null, timeout, ct);
            var result = info.TryGetProperty("result", out var r) ? r : info;
            string? Text(string name) => JsonRead.Str(result, name);
            var windows = Text("id") == "mswindows" || Text("pretty-name")?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true;
            return new GuestOsInfo(GuestServiceRules.OsName(Text("pretty-name"), Text("name"), Text("version-id")),
                GuestServiceRules.OsFull(Text("pretty-name"), Text("name"), Text("version-id")),
                GuestServiceRules.Kernel(Text("kernel-release"), Text("kernel-version"), Text("machine"), windows));
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Software read with the services: retained with the ports and those of the sites; otherwise the reason
    ///     (<see cref="GuestServiceRules.SoftwareError" />).
    /// </summary>
    private void RecordSoftware(string datacenterId, GuestSummary guest, GuestServicesDto stored, GuestListenRead read, int? scriptVersion, string node)
    {
        var error = GuestServiceRules.SoftwareError(read.Software is not null, scriptVersion, read.SoftwareTimedOut, node);
        var webPorts = stored.Services.Where(s => s.Family == GuestServiceFamily.Web && !s.Internal).Select(s => s.Port).ToHashSet();
        software.Record(new GuestSoftwareRecord(datacenterId, guest.VmId, guest.Name, stored.Os, read.Software, read.Listeners, webPorts, stored.ReadAt, error, stored.OsFull, stored.Kernel, Type: guest.Type));
    }

    private static string Failure(GuestListenFailure? failure) => failure switch
    {
        GuestListenFailure.NoAgent => Messages.Services_NoAgent,
        GuestListenFailure.ExecBlocked => Messages.Services_ExecBlocked,
        _ => Messages.Services_Unreadable
    };

    private GuestServicesDto Store(string datacenterId, GuestSummary guest, string address, IReadOnlyList<GuestServiceDto>? services = null, string? error = null,
        IReadOnlyList<GuestServiceDto>? gone = null, GuestOsInfo? os = null, GuestProbe? probe = null, DateTimeOffset? firstRead = null,
        IReadOnlyList<int>? listening = null, IReadOnlyDictionary<string, string>? errorTexts = null)
    {
        var read = new GuestServicesDto
        {
            VmId = guest.VmId, Name = guest.Name, Node = guest.Node, Type = guest.Type, OsType = guest.OsType, OsLabel = guest.OsLabel, Address = address, ReadAt = time.GetUtcNow(), Services = services ?? [], Error = error, ErrorTexts = errorTexts,
            Gone = gone ?? [], FirstRead = firstRead, ListeningPorts = listening ?? [], Os = os?.Name ?? Raw(datacenterId, guest.VmId)?.Os,
            OsFull = os?.Full ?? Raw(datacenterId, guest.VmId)?.OsFull, Kernel = os?.Kernel ?? Raw(datacenterId, guest.VmId)?.Kernel, Containers = probe?.Containers.Count ?? 0,
            DockerProject = probe?.Containers.Select(c => c.Project).FirstOrDefault(p => !string.IsNullOrEmpty(p)),
            DockerProjects = [.. (probe?.Containers ?? []).Select(c => c.Project).OfType<string>().Where(p => p.Length > 0).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)]
        };
        _Reads.GetOrAdd(datacenterId, _ => new ConcurrentDictionary<int, GuestServicesDto>())[guest.VmId] = read;
        return read;
    }

    private async Task<DatacenterServicesDto> VisibleAsync(DatacenterRecord datacenter, AccessScope scope, (DateTimeOffset From, DateTimeOffset To) period,
        CancellationToken ct)
    {
        var visible = scope.Filter(await inventory.GetGuestsAsync(datacenter, ct)).ToList();
        var running = visible.Where(g => g.IsRunning && !g.IsTemplate).ToDictionary(g => g.VmId);
        var reads = _Reads.TryGetValue(datacenter.Id, out var found)
            ? found.Values.Where(r => running.ContainsKey(r.VmId))
                .Select(r => GuestServiceRules.ForPeriod(r, period.From, period.To) with { Name = running[r.VmId].Name, Pool = running[r.VmId].Pool, Node = running[r.VmId].Node, Type = running[r.VmId].Type, OsType = running[r.VmId].OsType, OsLabel = running[r.VmId].OsLabel })
                .OrderBy(r => r.Name, StringComparer.Ordinal).ToList()
            : [];
        return new DatacenterServicesDto
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, Guests = reads, Running = running.Count,
            Stopped = [.. visible.Where(g => g is { IsStopped: true, IsTemplate: false }).OrderBy(g => g.Name, StringComparer.Ordinal)
                .Select(g => new StoppedGuestDto { VmId = g.VmId, Name = g.Name, Type = g.Type, OsType = g.OsType, OsLabel = g.OsLabel })],
            Enabled = GuestServiceRules.IsEnabled(settings.GetText(ServicesSettings.Datacenters), datacenter.Id, datacenter.Name)
        };
    }
}

/// <summary>
///     Services reading in the background: all VMs one minute after startup (Network report read), then at the Settings interval
///     (24 h by default); in between, every minute, only the VMs that appeared or whose address changed are read, and the unreadable ones after
///     the retry delay.
/// </summary>
internal sealed class GuestServicesScheduler(IGuestServicesService services, IJobRunner jobs, ISettingsService settings, TimeProvider time,
    ILogger<GuestServicesScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var nextFull = DateTimeOffset.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
                var full = time.GetUtcNow() >= nextFull;
                try
                {
                    // Reading of all the VMs: a "System" job, seen in Tasks; that of only the new VMs (every minute) creates none.
                    if (full)
                    {
                        using var french = new LanguageScope(Languages.French);
                        await jobs.RunReadAsync(Messages.ReportRead_Services, AppUser.System,
                            [(Messages.ReportRead_ServicesStep, token => services.RefreshAllAsync(onlyNew: false, token))], stoppingToken);
                    }
                    else
                        await services.RefreshAllAsync(onlyNew: true, stoppingToken);
                }
                // An exception escaping from here would stop the API: new attempt at the next interval.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Services des VM : lecture en fond en échec");
                }

                if (full)
                    nextFull = time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(ServicesSettings.RefreshHours)));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }
}
