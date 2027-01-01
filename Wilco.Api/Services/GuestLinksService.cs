using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Links between services (Links view, VM page): seen in the VMs, in Docker and by the firewalls, named on reading.</summary>
public interface IGuestLinksService
{
    /// <summary>Links whose every VM is visible, and their sources (VM, Docker, firewall).</summary>
    Task<LinksDto> GetAllAsync(CancellationToken ct);

    /// <summary>Links of a VM (inbound and outbound, its containers included).</summary>
    Task<LinksDto> GetGuestAsync(string datacenterId, int vmId, CancellationToken ct);
}

/// <summary>
///     Names the links kept in the database: an address becomes a VM (addresses read by the Network report and by the service read),
///     Internet, a name from Settings ("Links: named addresses"), "wilco" (address of the wilco server), otherwise it
///     stays an address; the targeted service is the one read in the
///     target, otherwise that of the port. The same link seen by several sources counts as one.
/// </summary>
internal sealed class GuestLinksService(
    IGuestLinkRepository links,
    IGuestServicesService services,
    IInventoryService inventory,
    ILinkAddressBook addresses,
    IFirewallLinkReader firewalls,
    IAccessContext access,
    ISettingsService settings,
    IWilcoAddress wilcoAddress,
    INetworkService network,
    IReverseProxyService proxies,
    TimeProvider time,
    ILogger<GuestLinksService> logger) : IGuestLinksService
{
    public async Task<LinksDto> GetAllAsync(CancellationToken ct)
    {
        var book = await addresses.BuildAsync(access.Scope(Capabilities.Infrastructure), ct);
        var judged = Judge(await LinksAsync(book, ct), book);
        // Reverse proxies: for whoever sees the whole infrastructure, like their page; read without declaring anything by default.
        var everything = access.Scope(Capabilities.Infrastructure).IsEverything;
        var readings = everything ? await ReadingsAsync(ct) : [];
        var (all, boxes) = LinkSiteRules.Publish(judged, readings, RunsProxy);
        var sources = Sources(all);
        sources.Add(FirewallSource(all));
        if (everything)
            sources.Add(ProxySource(readings));
        return new LinksDto { Links = all, Sources = sources, ForgetDays = ForgetDays, Sites = Sites(readings, all, boxes, book), Proxies = boxes };
    }

    public async Task<LinksDto> GetGuestAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var book = await addresses.BuildAsync(access.Scope(Capabilities.Infrastructure), ct);
        bool Mine(LinkEndDto end) => end.Kind == LinkEndKind.Vm && end.DatacenterId == context.Datacenter.Id && end.VmId == vmId;
        var mine = Judge([.. (await LinksAsync(book, ct)).Where(l => Mine(l.From) || Mine(l.To))], book);
        return new LinksDto { Links = mine, Sources = Sources(mine), ForgetDays = ForgetDays };
    }

    // ============================================================================ Proxmox firewall and reverse proxies

    /// <summary>Proxmox firewall verdict of each link, from the last read of the Network report (nothing is re-read here).</summary>
    private List<GuestLinkDto> Judge(IReadOnlyList<GuestLinkDto> links, IReadOnlyDictionary<string, LinkVm> book)
    {
        var facts = new Dictionary<string, NetworkDatacenterFacts?>(StringComparer.Ordinal);
        string? Name(string address) =>
            book.TryGetValue(address, out var vm) && vm.Visible ? vm.Name
            : string.Equals(address, wilcoAddress.Current, StringComparison.OrdinalIgnoreCase) ? Messages.Links_Wilco
            : null;
        return [.. links.Select(l => l with { Firewall = Verdict(l.From, l.To, l.Port, facts, Name) })];
    }

    /// <summary>Verdict of a link from <paramref name="from" /> to <paramref name="to" />:port; null: no VM, nothing to judge.</summary>
    private LinkFirewallDto? Verdict(LinkEndDto from, LinkEndDto to, int port, Dictionary<string, NetworkDatacenterFacts?> facts, Func<string, string?> names)
    {
        if (from.Kind != LinkEndKind.Vm && to.Kind != LinkEndKind.Vm)
            return null;
        var (source, target) = (Side(from, facts), Side(to, facts));
        // A VM of the link without a Network report read: unknown, rather than judging the other end alone.
        if ((to.Kind == LinkEndKind.Vm && target is null) || (from.Kind == LinkEndKind.Vm && source is null))
        {
            var unread = to.Kind == LinkEndKind.Vm ? to : from;
            return new LinkFirewallDto
            {
                Verdict = LinkVerdict.Unknown, Reason = LinkVerdictReason.Unread, VmName = unread.Name, DatacenterId = unread.DatacenterId, VmId = unread.VmId
            };
        }

        return LinkFirewallRules.Evaluate(source, target, Address(from), Address(to), port, names);
    }

    private LinkSide? Side(LinkEndDto end, Dictionary<string, NetworkDatacenterFacts?> facts)
    {
        if (end is not { Kind: LinkEndKind.Vm, DatacenterId: { } dc, VmId: { } vmId })
            return null;
        if (!facts.TryGetValue(dc, out var read))
            facts[dc] = read = network.LatestFacts(dc);
        return read?.Guests.FirstOrDefault(g => g.VmId == vmId) is { } guest ? new LinkSide(read, guest) : null;
    }

    /// <summary>Address of an end for the firewall: null for Internet (any address).</summary>
    private static string? Address(LinkEndDto end) => end.Kind == LinkEndKind.Internet ? null : end.Address;

    /// <summary>Read of the proxies; on failure, none (the Links view stays readable).</summary>
    private async Task<IReadOnlyList<ReverseProxyReadingDto>> ReadingsAsync(CancellationToken ct)
    {
        try
        {
            return await proxies.GetReadingsAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Liens : reverse proxys illisibles");
            return [];
        }
    }

    /// <summary>Do the services read from the VM show the proxy software (Traefik, HAProxy)?</summary>
    private bool RunsProxy(LinkEndDto end, ReverseProxyKind kind) =>
        end is { DatacenterId: { } dc, VmId: { } vmId }
        && services.GetGuest(dc, vmId)?.Services.Any(s => s.Name == (kind == ReverseProxyKind.HaProxy ? "HAProxy" : "Traefik")) == true;

    /// <summary>
    ///     "Published sites" table: each site read, its target VM, and that VM's firewall as regards the proxy (the link seen if it exists, otherwise
    ///     computed from the proxy's box, or from its address).
    /// </summary>
    private List<LinkSiteDto> Sites(IReadOnlyList<ReverseProxyReadingDto> readings, IReadOnlyList<GuestLinkDto> links, IReadOnlyList<LinkProxyBoxDto> boxes,
        IReadOnlyDictionary<string, LinkVm> book)
    {
        var facts = new Dictionary<string, NetworkDatacenterFacts?>(StringComparer.Ordinal);
        string? Name(string address) => book.TryGetValue(address, out var vm) && vm.Visible ? vm.Name : null;
        var sites = new List<LinkSiteDto>();
        foreach (var reading in readings.Where(r => r.State == ReverseProxyReadState.Read))
        {
            var proxyEnd = links.SelectMany(l => new[] { l.From, l.To }).Select(e => e with { Container = null })
                .FirstOrDefault(e => boxes.Any(b => b.Key == e.Key && b.Name == reading.Proxy.Name));
            foreach (var (site, host, port) in LinkSiteRules.Sites(reading))
            {
                var target = book.TryGetValue(host, out var vm) && vm.Visible
                    ? new LinkEndDto { Kind = LinkEndKind.Vm, DatacenterId = vm.DatacenterId, VmId = vm.VmId, Name = vm.Name, Address = host }
                    : null;
                var seen = links.FirstOrDefault(l => l.Published?.Site == site && l.Published.ProxyName == reading.Proxy.Name);
                var firewall = seen?.Firewall;
                if (seen is null && target is not null)
                {
                    var from = proxyEnd
                               ?? (ClusterFirewallRules.ParseRange(ReverseProxySites.Host(reading.Proxy.Address)) is not null
                                   ? new LinkEndDto { Kind = LinkEndKind.Address, Name = reading.Proxy.Name, Address = ReverseProxySites.Host(reading.Proxy.Address) }
                                   : null);
                    firewall = from is null
                        ? new LinkFirewallDto { Verdict = LinkVerdict.Unknown, Reason = LinkVerdictReason.Unread, VmName = target.Name }
                        : Verdict(from, target, port, facts, Name);
                }

                sites.Add(new LinkSiteDto
                {
                    Site = site, ProxyName = reading.Proxy.Name, ProxyKind = reading.Proxy.Kind, LetsEncrypt = reading.LetsEncrypt, Target = target,
                    Firewall = firewall
                });
            }
        }

        return sites;
    }

    /// <summary>
    ///     "Proxmox firewall" of the "Seen by" bar: VMs of the links whose firewall can be judged; to authorize if a read is refused; not
    ///     read yet if the Network report has read nothing.
    /// </summary>
    private LinkSourceDto FirewallSource(IReadOnlyList<GuestLinkDto> links)
    {
        var judged = links.Select(l => l.Firewall).Where(f => f is not null).ToList();
        var read = links.Where(l => l.Firewall is { Reason: not LinkVerdictReason.Unread }).SelectMany(l => new[] { l.From, l.To })
            .Where(e => e.Kind == LinkEndKind.Vm).Select(e => (e.DatacenterId, e.VmId)).Distinct().Count();
        var unread = judged.Count > 0 && judged.All(f => f!.Reason == LinkVerdictReason.Unread);
        var refused = unread && judged.Any(f => f!.DatacenterId is { } dc && network.LatestFacts(dc) is { } facts
                                                && (facts.FirewallEnabled is null || facts.Guests.Any(g => g.FirewallEnabled is null && g.Nics.Any(n => n.Firewall))));
        return new LinkSourceDto
        {
            Kind = LinkSource.ProxmoxFirewall, Name = Messages.Links_Source_ProxmoxFirewall, Count = read, NeedsRight = refused,
            Problem = refused ? Messages.Links_ProxmoxFirewallNeedsRight : null, Missing = unread && !refused
        };
    }

    /// <summary>"Reverse proxy" of the "Seen by" bar: the proxy read (its name) or their number, and their sites; none declared.</summary>
    private static LinkSourceDto ProxySource(IReadOnlyList<ReverseProxyReadingDto> readings)
    {
        var read = readings.Where(r => r.State == ReverseProxyReadState.Read).ToList();
        return new LinkSourceDto
        {
            Kind = LinkSource.ReverseProxy, Name = read.Count == 1 ? read[0].Proxy.Name : "", Count = read.Sum(r => r.Sites.Count),
            ReadAt = read.Select(r => r.ReadAt).Min(), Missing = readings.Count == 0,
            Problem = readings.Count > 0 && read.Count == 0 ? readings[0].Error ?? "" : null
        };
    }

    private int ForgetDays => (int)Math.Max(1, settings.GetInteger(ServicesSettings.LinksForgetDays));

    private async Task<IReadOnlyList<GuestLinkDto>> LinksAsync(IReadOnlyDictionary<string, LinkVm> book, CancellationToken ct)
    {
        var names = GuestLinkRules.NamedAddresses(settings.GetText(ServicesSettings.LinksNamedAddresses));
        var self = wilcoAddress.Current;
        var since = time.GetUtcNow() - TimeSpan.FromDays(ForgetDays);
        var rows = await links.GetAsync(since, ct);

        LinkEndDto? End(string address, string container)
        {
            if (address == GuestLinkRules.Internet)
                return new LinkEndDto { Kind = LinkEndKind.Internet, Name = Messages.Links_Internet };
            if (book.TryGetValue(address, out var vm))
            {
                return vm.Visible
                    ? new LinkEndDto
                    {
                        Kind = LinkEndKind.Vm, DatacenterId = vm.DatacenterId, VmId = vm.VmId, Name = vm.Name, Address = address,
                        Container = container.Length > 0 ? container : null
                    }
                    : null;
            }

            var isWilco = string.Equals(address, self, StringComparison.OrdinalIgnoreCase);
            if (names.TryGetValue(address, out var name) || isWilco)
                return new LinkEndDto { Kind = LinkEndKind.Named, Name = name ?? Messages.Links_Wilco, Address = address, IsWilco = isWilco };
            return new LinkEndDto { Kind = LinkEndKind.Address, Name = address, Address = address };
        }

        var built = new List<(GuestLinkDto Link, LinkObservation Seen, DateTimeOffset LastSeen)>();
        foreach (var (seen, lastSeen) in rows)
        {
            var toContainer = PublishedBy(book, seen.ToAddress, seen.ToContainer, seen.Port);
            if (End(seen.FromAddress, seen.FromContainer) is not { } from || End(seen.ToAddress, toContainer) is not { } to || from.Key == to.Key)
                continue;
            // A link without a VM (two addresses outside the inventory) says nothing useful.
            if (from.Kind != LinkEndKind.Vm && to.Kind != LinkEndKind.Vm)
                continue;
            var (service, family) = Service(to, toContainer, seen.Port);
            built.Add((new GuestLinkDto
            {
                From = from, To = to, Port = seen.Port, Service = service, Family = family, Database = seen.Database, Source = seen.Source,
                SourceName = seen.SourceName.Length > 0 ? seen.SourceName : null, NatPort = seen.NatPort, LastSeen = lastSeen
            }, seen, lastSeen));
        }

        return
        [
            .. built.GroupBy(b => (b.Link.From.Key, b.Link.To.Key, b.Link.Port))
                .Select(g =>
                {
                    var best = g.OrderBy(b => b.Link.Source).First().Link;
                    return best with
                    {
                        LastSeen = g.Max(b => b.LastSeen), Database = g.Select(b => b.Link.Database).FirstOrDefault(d => d is not null),
                        NatPort = g.Select(b => b.Link.NatPort).FirstOrDefault(n => n is not null),
                        SourceName = g.Select(b => b.Link.SourceName).FirstOrDefault(n => n is not null),
                        SeenBy = [.. g.OrderBy(b => b.Link.Source).Select(b => SourceLabel(b.Link.Source, b.Link.SourceName)).Distinct(StringComparer.Ordinal)]
                    };
                })
                .OrderBy(l => l.From.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.To.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Port)
        ];
    }

    /// <summary>
    ///     Container that publishes the targeted port on the VM (link seen on the VM to 8080, held by the "guacamole" container): a single box, that of the
    ///     container; otherwise the already known container.
    /// </summary>
    private string PublishedBy(IReadOnlyDictionary<string, LinkVm> book, string address, string container, int port) =>
        container.Length == 0 && book.TryGetValue(address, out var vm)
                              && services.GetGuest(vm.DatacenterId, vm.VmId)?.Services.FirstOrDefault(s => s.Port == port && s is { Internal: false, Container: not null })
                                  is { Container: { } published }
            ? published
            : container;

    /// <summary>Targeted service: the one read in the target VM (container included), otherwise that of the port.</summary>
    private (string Name, GuestServiceFamily Family) Service(LinkEndDto to, string container, int port)
    {
        if (to is { Kind: LinkEndKind.Vm, DatacenterId: { } dc, VmId: { } vmId }
            && services.GetGuest(dc, vmId)?.Services.FirstOrDefault(s => s.Port == port && (container.Length == 0 ? !s.Internal : s.Container == container)) is { } read)
            return (read.Name, read.Family);
        var known = GuestServiceRules.Describe(null, new GuestListener(port, "", null));
        return (known.Name, known.Family);
    }

    private static string SourceLabel(LinkSource source, string? name) => source switch
    {
        LinkSource.Vm => Messages.Links_Source_Vm,
        LinkSource.Docker => Messages.Links_Source_Docker,
        _ => name ?? Messages.Links_Source_Firewall
    };

    /// <summary>
    ///     Sources: VM and Docker (VMs that saw a link), then each firewall (last read, count, reason of a failure). A limited account only knows the
    ///     firewalls that saw one of its links, without the reason of a failure (address, account).
    /// </summary>
    private List<LinkSourceDto> Sources(IReadOnlyList<GuestLinkDto> shown)
    {
        int Vms(LinkSource source) => shown.Where(l => l.SeenBy.Contains(SourceLabel(source, null)))
            .SelectMany(l => new[] { l.From, l.To }).Where(e => e.Kind == LinkEndKind.Vm).Select(e => (e.DatacenterId, e.VmId)).Distinct().Count();
        var list = new List<LinkSourceDto>
        {
            new() { Kind = LinkSource.Vm, Name = Messages.Links_Source_Vm, Count = Vms(LinkSource.Vm) },
            new() { Kind = LinkSource.Docker, Name = Messages.Links_Source_Docker, Count = Vms(LinkSource.Docker) }
        };
        var everything = access.Scope(Capabilities.Infrastructure).IsEverything;
        int Seen(string firewall) => shown.Count(l => l.SeenBy.Contains(firewall));
        list.AddRange(firewalls.Latest.Where(f => everything || Seen(f.Name) > 0).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => new LinkSourceDto
        {
            Kind = LinkSource.Firewall, Name = f.Name, Count = everything ? f.Count : Seen(f.Name), ReadAt = f.ReadAt, Problem = everything ? f.Problem : null,
            NeedsRight = everything && f.NeedsRight
        }));
        return list;
    }
}
