using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>VM known by one of its addresses: datacenter, number, name, visible to the user.</summary>
internal sealed record LinkVm(string DatacenterId, int VmId, string Name, bool Visible);

/// <summary>Addresses of the VMs of all datacenters (links): those read by the Network report and by the service read.</summary>
internal interface ILinkAddressBook
{
    /// <summary>VM by address; <paramref name="scope" /> says which ones the user sees (null: all).</summary>
    Task<IReadOnlyDictionary<string, LinkVm>> BuildAsync(AccessScope? scope, CancellationToken ct);
}

internal sealed class LinkAddressBook(
    IGuestServicesService services,
    IInventoryService inventory,
    INetworkService network,
    IDatacenterRepository repository,
    IAccessContext access,
    ILogger<LinkAddressBook> logger) : ILinkAddressBook
{
    public async Task<IReadOnlyDictionary<string, LinkVm>> BuildAsync(AccessScope? scope, CancellationToken ct)
    {
        var book = new Dictionary<string, LinkVm>(StringComparer.OrdinalIgnoreCase);
        // An address carried by two VMs (two datacenters with the same private ranges) is assigned to neither: never the wrong VM.
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var unrestricted = access.Unrestricted();
        foreach (var datacenter in await repository.GetAllAsync(ct))
        {
            try
            {
                var guests = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate).ToDictionary(g => g.VmId);
                var ips = network.LatestGuestIps(datacenter.Id).SelectMany(g => g.Ips.Select(ip => (g.VmId, Ip: ip.Split('/')[0].Trim())));
                var read = guests.Keys.Select(id => (VmId: id, Ip: services.GetGuest(datacenter.Id, id)?.Address ?? ""));
                foreach (var (id, ip) in read.Concat(ips).Where(x => x.Ip.Length > 0))
                {
                    if (!guests.TryGetValue(id, out var guest))
                        continue;
                    if (book.TryGetValue(ip, out var known) && (known.DatacenterId != datacenter.Id || known.VmId != id))
                        ambiguous.Add(ip);
                    else
                        book.TryAdd(ip, new LinkVm(datacenter.Id, id, guest.Name, scope?.CoversGuest(datacenter.Id, id, guest.Pool) ?? true));
                }
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException)
            {
                logger.LogDebug("Liens : VM de {Datacenter} non nommées ({Message})", datacenter.Name, ex.Message);
            }
        }

        foreach (var ip in ambiguous)
            book.Remove(ip);
        return book;
    }
}

/// <summary>Last read of a firewall's connections: when, links kept, reason of a failure, missing right.</summary>
internal sealed record FirewallLinkState(string FirewallId, string Name, DateTimeOffset ReadAt, int Count, string? Problem, bool NeedsRight);

/// <summary>Links seen by the firewalls (current connections), read in the background.</summary>
internal interface IFirewallLinkReader
{
    IReadOnlyList<FirewallLinkState> Latest { get; }

    /// <summary>Reads the connections of each saved firewall and retains the links that touch a VM.</summary>
    Task RefreshAsync(CancellationToken ct);
}

/// <summary>
///     Current connections of the saved firewalls (Network report), read-only: Stormshield (MONITOR CONNECTION), pfSense (firewall
///     states), Shorewall and Linux (conntrack, with sudo -n if the account is not root). Only those that touch a known VM become
///     links.
/// </summary>
internal sealed class FirewallLinkReader(
    INetworkAccessStore store,
    IFirewallTunnelReader appliances,
    ILinkAddressBook addresses,
    IGuestLinkRepository links,
    ISettingsService settings,
    TimeProvider time,
    ILogger<FirewallLinkReader> logger) : IFirewallLinkReader
{
    private readonly Lock _Lock = new();
    private IReadOnlyList<FirewallLinkState> _Latest = [];

    public IReadOnlyList<FirewallLinkState> Latest
    {
        get
        {
            lock (_Lock)
                return _Latest;
        }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        var targets = await store.GetFirewallTargetsAsync(ct);
        if (targets.Count == 0)
        {
            lock (_Lock)
                _Latest = [];
            return;
        }

        var book = await addresses.BuildAsync(null, ct);
        var max = (int)Math.Max(100, settings.GetInteger(ServicesSettings.LinksFirewallMax));
        var keep = TimeSpan.FromDays(Math.Max(1, settings.GetInteger(ServicesSettings.LinksForgetDays)));
        var states = new List<FirewallLinkState>();
        foreach (var target in targets)
        {
            try
            {
                var reading = await appliances.ReadConnectionsAsync(target, max, ct);
                var seen = GuestLinkRules.FromFirewall(target.Name, reading.Connections, book.ContainsKey);
                if (reading.Problem is null)
                    await links.RecordAsync(seen, time.GetUtcNow(), keep, ct);
                else
                    logger.LogInformation("Liens : connexions de {Firewall} non lues ({Problem})", target.Name, reading.Problem);
                states.Add(new FirewallLinkState(target.Id, target.Name, time.GetUtcNow(), seen.Count, reading.Problem, reading.NeedsRight));
            }
            // A failing firewall (unexpected response, database) does not prevent reading the following ones.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Liens : connexions de {Firewall} non retenues", target.Name);
                states.Add(new FirewallLinkState(target.Id, target.Name, time.GetUtcNow(), 0, Messages.Links_FirewallUnreadable, false));
            }
        }

        lock (_Lock)
            _Latest = states;
    }
}

/// <summary>Background read of the firewall connections: two minutes after startup, then at the Settings interval (0: never).</summary>
internal sealed class FirewallLinkScheduler(IFirewallLinkReader reader, ISettingsService settings, TimeProvider time, ILogger<FirewallLinkScheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var next = time.GetUtcNow() + TimeSpan.FromMinutes(2);
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
                var minutes = settings.GetInteger(ServicesSettings.LinksFirewallMinutes);
                if (minutes <= 0 || time.GetUtcNow() < next)
                    continue;
                try
                {
                    await reader.RefreshAsync(stoppingToken);
                }
                // An exception escaping from here would stop the API: new attempt at the next interval.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Liens : lecture des pare-feu en échec");
                }

                next = time.GetUtcNow() + TimeSpan.FromMinutes(minutes);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }
}
