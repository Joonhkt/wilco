using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What the core of the Network report assembles: facts read, kept data, settings.</summary>
public sealed record NetworkReportInput
{
    public DateTimeOffset ReadAt { get; init; }
    public IReadOnlyList<NetworkDatacenterFacts> Datacenters { get; init; } = [];
    public IReadOnlyList<NetworkPbsFacts> PbsServers { get; init; } = [];
    public IReadOnlyList<NetworkDeviceDto> Devices { get; init; } = [];
    public IReadOnlyList<NetworkTunnelRecordDto> Tunnels { get; init; } = [];
    public IReadOnlyList<NetworkVlanSettingDto> VlanSettings { get; init; } = [];

    /// <summary>Clients of the registry: a zone whose VMs all start with the same letters takes the client name.</summary>
    public IReadOnlyList<NetworkClientRef> Clients { get; init; } = [];

    /// <summary>Number of letters of VM names that give the client (Metz: 3); 0: no client name.</summary>
    public int ClientPrefixLength { get; init; }

    /// <summary>Ports flagged "to check" when a rule opens them to all sources.</summary>
    public IReadOnlyList<int> SensitivePorts { get; init; } = [];

    /// <summary>Hops recorded on the nodes with the SSH key ("route" command), and when.</summary>
    public IReadOnlyList<NetworkRoutesDto> Routes { get; init; } = [];

    public DateTimeOffset? RoutesReadAt { get; init; }

    /// <summary>Firewall accesses entered on the cards of their gateway, and their last tunnel reading.</summary>
    public IReadOnlyList<NetworkFirewallDto> Firewalls { get; init; } = [];

    public IReadOnlyList<FirewallReadingDto> FirewallReadings { get; init; } = [];

    /// <summary>UniFi controllers and their last reading (devices, clients, networks, site-to-site VPN).</summary>
    public IReadOnlyList<NetworkUnifiControllerDto> UnifiControllers { get; init; } = [];

    public IReadOnlyList<UnifiReadingDto> UnifiReadings { get; init; } = [];

    /// <summary>
    ///     Reader who only sees some of the datacenters (those of <see cref="Datacenters" />): tunnels with no endpoint in them and
    ///     devices outside their networks are neither listed nor counted.
    /// </summary>
    public bool LimitedToDatacenters { get; init; }
}

/// <summary>
///     Network report (pure core, tested): for each node and each PBS, its address, its network and the gateway through which it goes out;
///     what this gateway is (known VM, node, PBS, added device, unknown); the networks of each datacenter (diagram), the links
///     between datacenters, the points to watch; the VMs sorted by VLAN and the open ports deduced from the configuration.
/// </summary>
public static partial class NetworkReport
{
    public static NetworkReportDto Build(NetworkReportInput input)
    {
        var datacenters = input.Datacenters.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var names = datacenters.ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);

        // Hosts: nodes of each datacenter, then the PBS attached to the datacenter they are closest to.
        var nodes = datacenters.SelectMany(d => d.Nodes.Select(n => Placed.Of(n with { DatacenterId = d.Id }))).ToList();
        var servers = input.PbsServers.Select(p => Placed.Of(p.Host)).ToList();
        servers = servers.Select(p => p with { DatacenterId = Attach(p, nodes, datacenters) }).ToList();
        var hosts = nodes.Concat(servers).ToList();

        var unifiGateways = UnifiGateways(input.UnifiReadings.Where(r => input.UnifiControllers.Any(c => c.Id == r.ControllerId)).ToList());
        var resolver = new GatewayResolver(datacenters, hosts, input.Devices, input.Firewalls, unifiGateways);
        var vlans = Vlans(datacenters, input, resolver);
        var flows = Flows(datacenters, input.PbsServers, servers, nodes, vlans, input.SensitivePorts);
        var networks = DatacenterNetworks(datacenters, hosts, vlans);
        var declared = Tunnels(input.Tunnels, datacenters, networks, resolver);
        IReadOnlyList<NetworkDeviceDto> devices = input.Devices;
        if (input.LimitedToDatacenters)
        {
            declared = [.. declared.Where(t => t.DatacenterA is not null || t.DatacenterB is not null)];
            devices = [.. devices.Where(d => networks.Values.Any(list => list.Any(n => NetworkAddress.Contains(n, d.Ip))))];
        }

        var unifiIndex = new UnifiIndex(input.UnifiReadings.Where(r => input.UnifiControllers.Any(c => c.Id == r.ControllerId)).ToList());

        var targets = RouteTargets(datacenters, nodes, servers);
        var routes = input.Routes.GroupBy(r => (r.DatacenterId, r.Node)).ToDictionary(g => g.Key, g => g.Last());
        var hostRows = hosts.Select(h => Row(h, names, resolver) with
        {
            Routes = h.IsPbs || h.DatacenterId is not { } dcId ? null : Labelled(routes.GetValueOrDefault((dcId, h.Name)), targets.GetValueOrDefault(dcId) ?? []),
            UnifiPort = HostPort(h.Facts, h.Ip, unifiIndex)
        }).ToList();
        var gateways = Gateways(hosts, resolver, flows, datacenters, names).Select(g => g with
        {
            Unifi = unifiGateways.TryGetValue(g.Ip, out var unifi) ? UnifiGatewayText(unifi.Device) : null,
            FirewallId = input.Firewalls.FirstOrDefault(f => NetworkAddress.Ip(f.GatewayIp)?.ToString() == g.Ip)?.Id
        }).ToList();
        var sites = Sites(datacenters, hosts, resolver).ToList();
        if (servers.Any(s => s.DatacenterId is null))
            sites.Add(new NetworkSiteDto { Id = "", Name = Messages.Network_Site_NoDatacenter, Segments = Segments(Messages.Network_Site_NoDatacenter, servers.Where(s => s.DatacenterId is null).ToList(), resolver) });
        var sources = TunnelSources(input, unifiGateways);
        var (tunnels, observed) = TunnelStates(declared, sources, input, sites, gateways, networks);
        var (unifiControllers, unifiDevices) = Unifi(input, datacenters, networks, gateways, unifiGateways, hosts.Select(h => h.Facts).ToList());

        return new NetworkReportDto
        {
            ReadAt = input.ReadAt,
            Sites = sites,
            Hosts = hostRows,
            Gateways = gateways,
            Links = Links(tunnels, observed, flows),
            Attention = Attention(datacenters, input.PbsServers, hosts, gateways).Concat(TunnelAttention(tunnels, observed, sources, input)).ToList(),
            Vlans = vlans,
            Flows = flows,
            Tunnels = tunnels,
            Devices = devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            Routes = RouteSummaries(datacenters, hostRows, targets),
            RoutesReadAt = input.RoutesReadAt,
            Firewalls = FirewallStatuses(input),
            ObservedTunnels = observed,
            UnifiControllers = unifiControllers,
            UnifiDevices = unifiDevices,
            Security = new NetworkSecurityDto
            {
                Guests = datacenters.Sum(d => d.Guests.Count),
                GuestsWithFirewall = datacenters.Sum(d => d.Guests.Count(g => g.Nics.Any(n => FirewallActive(d, g, n)))),
                Vlans = vlans.Count(v => v.Tag is not null),
                Tunnels = declared.Count,
                FirewallOff = datacenters.Where(d => d.FirewallEnabled == false).Select(d => d.Name).ToList()
            }
        };
    }

    /// <summary>PVE firewall actually active on a NIC: datacenter (if read), VM options, and the NIC checkbox.</summary>
    public static bool FirewallActive(NetworkDatacenterFacts datacenter, NetworkGuestFacts guest, GuestNetwork nic) =>
        datacenter.FirewallEnabled != false && guest.FirewallEnabled == true && nic.Firewall;

    // ============================================================================ hosts

    /// <summary>Host and its outgoing interface: the one carrying the default gateway, otherwise that of its known address.</summary>
    private sealed record Placed(NetworkHostFacts Facts, string? DatacenterId, string? Ip, string? Network, string? Interface, string? Gateway)
    {
        public string Name => Facts.Name;
        public bool IsPbs => Facts.Kind == NetworkHostKind.Pbs;

        public static Placed Of(NetworkHostFacts host)
        {
            var addressed = host.Interfaces.Where(i => NetworkAddress.TryParse(i.Cidr, out _, out _)).ToList();
            var exit = addressed.FirstOrDefault(i => NetworkAddress.Ip(i.Gateway) is not null)
                       ?? addressed.FirstOrDefault(i => host.ManagementIp is not null && i.Cidr!.Split('/')[0] == host.ManagementIp)
                       ?? addressed.FirstOrDefault(i => i.Type is "bridge" or "OVSBridge")
                       ?? addressed.FirstOrDefault();
            return exit is null
                ? new Placed(host, host.DatacenterId, host.ManagementIp, null, null, null)
                : new Placed(host, host.DatacenterId, exit.Cidr!.Split('/')[0], NetworkAddress.NetworkOf(exit.Cidr), exit.Name,
                    NetworkAddress.Ip(exit.Gateway) is not null ? exit.Gateway!.Trim() : null);
        }
    }

    /// <summary>
    ///     Datacenter of a PBS: the one that has a node on its network; otherwise, among those that back up to it (PBS storage), the closest
    ///     by address; without a storage, the closest if it shares at least a /16. Null: attached to none.
    /// </summary>
    private static string? Attach(Placed pbs, IReadOnlyList<Placed> nodes, IReadOnlyList<NetworkDatacenterFacts> datacenters)
    {
        if (NetworkAddress.Ip(pbs.Ip) is not { } ip)
            return null;
        var sameNetwork = nodes.FirstOrDefault(n => n.Network is not null && NetworkAddress.Contains(n.Network, pbs.Ip));
        if (sameNetwork is not null)
            return sameNetwork.DatacenterId;

        var writers = datacenters.Where(d => d.PbsStorages.Any(s => Targets(s.Server, pbs))).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        var candidates = nodes.Where(n => writers.Count == 0 || writers.Contains(n.DatacenterId!))
            .Select(n => (n.DatacenterId, Bits: NetworkAddress.Ip(n.Ip) is { } other ? NetworkAddress.CommonPrefix(ip, other) : 0))
            .OrderByDescending(c => c.Bits)
            .FirstOrDefault();
        return candidates.DatacenterId is not null && (writers.Count > 0 || candidates.Bits >= 16) ? candidates.DatacenterId : null;
    }

    /// <summary>Does the server of a PBS storage (name or address) designate this PBS?</summary>
    private static bool Targets(string server, Placed pbs)
    {
        var host = NetworkAddress.HostOf(server);
        return string.Equals(host, pbs.Facts.ManagementIp, StringComparison.OrdinalIgnoreCase)
               || string.Equals(host, pbs.Name, StringComparison.OrdinalIgnoreCase)
               || pbs.Facts.Interfaces.Any(i => i.Cidr?.Split('/')[0] == host);
    }

    private static NetworkHostDto Row(Placed host, IReadOnlyDictionary<string, string> names, GatewayResolver resolver)
    {
        var facts = host.Facts;
        return new NetworkHostDto
        {
            Name = facts.Name,
            Kind = facts.Kind,
            DatacenterId = host.DatacenterId,
            DatacenterName = host.DatacenterId is { } id ? names.GetValueOrDefault(id) : null,
            ServerId = facts.ServerId,
            Ip = host.Ip,
            Network = host.Network,
            Interface = host.Interface,
            Gateway = host.Gateway,
            GatewayKind = host.Gateway is null ? null : resolver.Resolve(host.Gateway).Kind,
            Version = facts.Version,
            Cores = facts.Cores,
            MemTotal = facts.MemTotal,
            StorageUsed = facts.StorageUsed,
            StorageTotal = facts.StorageTotal,
            CarriesGateway = facts.Kind == NetworkHostKind.Node && resolver.CarriesGateway(host.DatacenterId, facts.Name),
            Error = facts.Error
        };
    }

    // ============================================================================ passerelles

    /// <summary>
    ///     What a gateway address is, looked up in order: a known VM, a node, a PBS, a device added by hand; otherwise
    ///     unknown.
    /// </summary>
    private sealed class GatewayResolver
    {
        private readonly Dictionary<string, (NetworkDatacenterFacts Datacenter, NetworkGuestFacts Guest)> _Guests = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Placed> _Hosts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, NetworkDeviceDto> _Devices = new(StringComparer.Ordinal);
        private readonly Dictionary<string, NetworkFirewallDto> _Firewalls = new(StringComparer.Ordinal);
        private readonly HashSet<string> _Used = new(StringComparer.Ordinal);
        private readonly IReadOnlyDictionary<string, (UnifiDeviceReading Device, string ControllerId)> _Unifi;

        public GatewayResolver(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<Placed> hosts, IReadOnlyList<NetworkDeviceDto> devices,
            IReadOnlyList<NetworkFirewallDto> firewalls, IReadOnlyDictionary<string, (UnifiDeviceReading Device, string ControllerId)> unifi)
        {
            _Unifi = unifi;
            foreach (var dc in datacenters)
            foreach (var guest in dc.Guests)
            foreach (var ip in guest.Ips)
                _Guests.TryAdd(Normal(ip), (dc, guest));
            foreach (var host in hosts.OrderBy(h => h.IsPbs))
            foreach (var cidr in host.Facts.Interfaces.Select(i => i.Cidr).OfType<string>().Append(host.Facts.ManagementIp ?? ""))
            {
                if (NetworkAddress.TryParse(cidr, out var address, out _))
                    _Hosts.TryAdd(address.ToString(), host);
            }

            foreach (var device in devices)
                _Devices.TryAdd(Normal(device.Ip), device);
            foreach (var firewall in firewalls)
                _Firewalls.TryAdd(Normal(firewall.GatewayIp), firewall);
            foreach (var host in hosts.Where(h => h.Gateway is not null))
                _Used.Add(Normal(host.Gateway!));
        }

        public NetworkGatewayDto Resolve(string gateway)
        {
            var ip = Normal(gateway);
            if (_Guests.TryGetValue(ip, out var vm))
            {
                return new NetworkGatewayDto
                {
                    Ip = ip, Kind = NetworkGatewayKind.Vm, Name = vm.Guest.Name, DatacenterId = vm.Datacenter.Id, VmId = vm.Guest.VmId, Node = vm.Guest.Node,
                    Detail = string.Format(CultureInfo.CurrentCulture, Messages.Network_Gateway_VmDetail, vm.Guest.Type == GuestType.Lxc ? "CT" : "VM",
                        vm.Guest.VmId, vm.Guest.Node)
                };
            }

            if (_Hosts.TryGetValue(ip, out var host))
            {
                return new NetworkGatewayDto
                {
                    Ip = ip, Kind = host.IsPbs ? NetworkGatewayKind.Pbs : NetworkGatewayKind.Node, Name = host.Name, DatacenterId = host.DatacenterId,
                    Detail = host.IsPbs ? Messages.Network_Kind_Pbs : Messages.Network_Kind_Node
                };
            }

            if (_Devices.TryGetValue(ip, out var device))
            {
                return new NetworkGatewayDto
                {
                    Ip = ip, Kind = NetworkGatewayKind.Device, Name = device.Name, DeviceId = device.Id, Role = device.Role,
                    Detail = string.IsNullOrWhiteSpace(device.Description) ? RoleText(device.Role) : $"{device.Description.Trim()} · {RoleText(device.Role)}"
                };
            }

            // Firewall whose access is entered (its gateway): known, even without a device added by hand.
            if (_Firewalls.TryGetValue(ip, out var firewall))
            {
                return new NetworkGatewayDto
                {
                    Ip = ip, Kind = NetworkGatewayKind.Device, Name = firewall.Name, Role = NetworkDeviceRole.Firewall,
                    Detail = $"{FirewallKindText(firewall.Kind)} · {RoleText(NetworkDeviceRole.Firewall)}"
                };
            }

            if (_Unifi.TryGetValue(ip, out var unifi))
                return new NetworkGatewayDto { Ip = ip, Kind = NetworkGatewayKind.Unifi, Name = unifi.Device.Name, Detail = UnifiGatewayText(unifi.Device) };

            return new NetworkGatewayDto { Ip = ip, Kind = NetworkGatewayKind.Unknown };
        }

        /// <summary>Does the node host a VM that serves as a gateway to a host?</summary>
        public bool CarriesGateway(string? datacenterId, string node) =>
            _Used.Any(g => _Guests.TryGetValue(Normal(g), out var vm) && vm.Datacenter.Id == datacenterId && vm.Guest.Node == node);

        /// <summary>Readable name of an endpoint entered by hand (name or address of a device, a VM, a host).</summary>
        public string Label(string endpoint)
        {
            var text = endpoint.Trim();
            if (NetworkAddress.Ip(text) is not null)
            {
                var gateway = Resolve(text);
                return gateway.Kind switch
                {
                    NetworkGatewayKind.Vm => $"{gateway.Name} ({(gateway.Detail ?? "").Split(" · ")[0]})",
                    NetworkGatewayKind.Unknown => text,
                    _ => $"{gateway.Name} ({text})"
                };
            }

            var vm = _Guests.Values.FirstOrDefault(g => string.Equals(g.Guest.Name, text, StringComparison.OrdinalIgnoreCase));
            return vm.Guest is not null ? $"{vm.Guest.Name} ({(vm.Guest.Type == GuestType.Lxc ? "CT" : "VM")} {vm.Guest.VmId})" : text;
        }
    }

    public static string RoleText(NetworkDeviceRole role) => role switch
    {
        NetworkDeviceRole.Firewall => Messages.Network_Role_Firewall,
        NetworkDeviceRole.Router => Messages.Network_Role_Router,
        NetworkDeviceRole.Switch => Messages.Network_Role_Switch,
        _ => Messages.Network_Role_Gateway
    };

    private static IReadOnlyList<NetworkGatewayDto> Gateways(IReadOnlyList<Placed> hosts, GatewayResolver resolver, IReadOnlyList<NetworkFlowDto> flows,
        IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyDictionary<string, string> names)
    {
        // Main gateway of each datacenter: that of its main network; the flows between datacenters are pinned to it.
        var main = datacenters.ToDictionary(d => d.Id, d => MainGateway(hosts.Where(h => h.DatacenterId == d.Id).ToList()), StringComparer.Ordinal);
        var badges = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        void Pin(string? datacenterId, string badge)
        {
            if (datacenterId is null || main.GetValueOrDefault(datacenterId) is not { } gateway)
                return;
            if (!badges.TryGetValue(gateway, out var list))
                badges[gateway] = list = [];
            if (!list.Contains(badge, StringComparer.Ordinal))
                list.Add(badge);
        }

        foreach (var flow in flows.Where(f => f.FromDatacenterId is not null && f.ToDatacenterId is not null && f.FromDatacenterId != f.ToDatacenterId))
        {
            var port = flow.Port.Split('/')[0];
            Pin(flow.FromDatacenterId, $"→ {names[flow.ToDatacenterId!]} {port}");
            Pin(flow.ToDatacenterId, $"← {names[flow.FromDatacenterId!]} {port}");
        }

        return hosts.Where(h => h.Gateway is not null)
            .GroupBy(h => resolver.Resolve(h.Gateway!).Ip, StringComparer.Ordinal)
            .Select(g => resolver.Resolve(g.Key) with
            {
                Hosts = g.Select(h => h.Name).ToList(),
                DatacenterIds = g.Select(h => h.DatacenterId).OfType<string>().Distinct(StringComparer.Ordinal).ToList(),
                Badges = badges.GetValueOrDefault(g.Key) ?? []
            })
            .OrderBy(g => g.Kind)
            .ThenBy(g => g.Ip, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Gateway most used by the nodes (failing that, by the hosts) of a datacenter.</summary>
    private static string? MainGateway(IReadOnlyList<Placed> hosts)
    {
        var pool = hosts.Any(h => !h.IsPbs && h.Gateway is not null) ? hosts.Where(h => !h.IsPbs) : hosts;
        return pool.Where(h => h.Gateway is not null)
            .GroupBy(h => NetworkAddress.Ip(h.Gateway)!.ToString(), StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();
    }

    // ============================================================================ diagram

    private static IEnumerable<NetworkSiteDto> Sites(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<Placed> hosts, GatewayResolver resolver) =>
        datacenters.Select(dc =>
        {
            var members = hosts.Where(h => h.DatacenterId == dc.Id).ToList();
            return new NetworkSiteDto
            {
                Id = dc.Id,
                Name = dc.Name,
                Reachable = dc.Reachable,
                Error = dc.Error,
                MainGateway = MainGateway(members),
                Segments = Segments(dc.Name, members, resolver)
            };
        });

    /// <summary>
    ///     Networks of a datacenter: one block per outgoing network, the main one (most nodes) first, under the datacenter name; a
    ///     network with only PBS is "off-site".
    /// </summary>
    private static IReadOnlyList<NetworkSegmentDto> Segments(string title, IReadOnlyList<Placed> members, GatewayResolver resolver)
    {
        var groups = members.GroupBy(h => h.Network ?? "", StringComparer.Ordinal)
            .OrderByDescending(g => g.Count(h => !h.IsPbs))
            .ThenByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        return groups.Select((group, index) =>
        {
            var gateway = group.Where(h => h.Gateway is not null).GroupBy(h => h.Gateway!, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            return new NetworkSegmentDto
            {
                Title = index == 0 ? title : group.All(h => h.IsPbs) ? Messages.Network_Segment_OffSite : Messages.Network_Segment_Other,
                Main = index == 0,
                Network = group.Key.Length > 0 ? group.Key : null,
                Interface = string.Join(", ", group.Select(h => h.Interface).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) is { Length: > 0 } i
                    ? i
                    : null,
                Gateway = gateway,
                GatewayKind = gateway is null ? null : resolver.Resolve(gateway).Kind,
                Hosts = group.OrderBy(h => h.IsPbs).ThenBy(h => h.Name, StringComparer.Ordinal).Select(h => h.Name).ToList()
            };
        }).ToList();
    }

    // ============================================================================ liens entre datacenters

    private static IReadOnlyList<NetworkLinkDto> Links(IReadOnlyList<NetworkTunnelDto> tunnels, IReadOnlyList<NetworkObservedTunnelDto> observed,
        IReadOnlyList<NetworkFlowDto> flows)
    {
        var links = new Dictionary<(string, string), (List<string> Tunnels, List<string> Ports)>();
        var statuses = new Dictionary<(string, string), NetworkTunnelStatus?>();

        (List<string> Tunnels, List<string> Ports) Pair(string a, string b)
        {
            var key = string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
            if (!links.TryGetValue(key, out var value))
                links[key] = value = ([], []);
            return value;
        }

        void State(string a, string b, NetworkTunnelStatus? status)
        {
            var key = string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
            statuses[key] = Worst(statuses.GetValueOrDefault(key), status);
        }

        foreach (var tunnel in tunnels.Where(t => t.DatacenterA is not null && t.DatacenterB is not null && t.DatacenterA != t.DatacenterB))
        {
            Pair(tunnel.DatacenterA!, tunnel.DatacenterB!).Tunnels.Add(tunnel.Record.Name);
            State(tunnel.DatacenterA!, tunnel.DatacenterB!, tunnel.Status);
        }

        // Tunnels read but not declared between two datacenters: on the diagram too.
        foreach (var tunnel in observed.Where(t => t.DeclaredId is null && t.DatacenterA is not null && t.DatacenterB is not null && t.DatacenterA != t.DatacenterB))
        {
            Pair(tunnel.DatacenterA!, tunnel.DatacenterB!).Tunnels.Add(tunnel.Name);
            State(tunnel.DatacenterA!, tunnel.DatacenterB!, LinkStatus(tunnel.State));
        }
        foreach (var flow in flows.Where(f => f.FromDatacenterId is not null && f.ToDatacenterId is not null && f.FromDatacenterId != f.ToDatacenterId))
        {
            var ports = Pair(flow.FromDatacenterId!, flow.ToDatacenterId!).Ports;
            if (!ports.Contains(flow.Port, StringComparer.Ordinal))
                ports.Add(flow.Port);
        }

        return links.Select(l => new NetworkLinkDto
        {
            FromId = l.Key.Item1, ToId = l.Key.Item2, Tunnels = l.Value.Tunnels, Ports = l.Value.Ports,
            Status = statuses.GetValueOrDefault(l.Key) is { } status and not NetworkTunnelStatus.Unread ? status : null
        }).ToList();
    }

    /// <summary>Networks of each datacenter: those of its hosts and of its VLANs.</summary>
    private static Dictionary<string, List<string>> DatacenterNetworks(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<Placed> hosts,
        IReadOnlyList<NetworkVlanDto> vlans) =>
        datacenters.ToDictionary(d => d.Id,
            d => hosts.Where(h => h.DatacenterId == d.Id).Select(h => h.Network)
                .Concat(vlans.Where(v => v.DatacenterId == d.Id).Select(v => v.Network))
                .OfType<string>().Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

    private static IReadOnlyList<NetworkTunnelDto> Tunnels(IReadOnlyList<NetworkTunnelRecordDto> records, IReadOnlyList<NetworkDatacenterFacts> datacenters,
        IReadOnlyDictionary<string, List<string>> networks, GatewayResolver resolver)
    {
        string? Side(IReadOnlyList<string> side) =>
            datacenters.Select(d => d.Id).FirstOrDefault(id => networks[id].Any(n => side.Any(s => NetworkAddress.Overlaps(n, s))));

        return records.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new NetworkTunnelDto
            {
                Record = r,
                EndpointALabel = resolver.Label(r.EndpointA),
                EndpointBLabel = resolver.Label(r.EndpointB),
                DatacenterA = Side(r.NetworksA),
                DatacenterB = Side(r.NetworksB)
            })
            .ToList();
    }

    // ============================================================================ points d'attention

    private static IEnumerable<NetworkAttentionDto> Attention(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<NetworkPbsFacts> servers,
        IReadOnlyList<Placed> hosts, IReadOnlyList<NetworkGatewayDto> gateways)
    {
        var byIp = gateways.ToDictionary(g => g.Ip, StringComparer.Ordinal);
        foreach (var dc in datacenters)
        {
            if (!dc.Reachable)
            {
                yield return new NetworkAttentionDto
                {
                    Level = NetworkAttentionLevel.Info, Title = dc.Name, DatacenterId = dc.Id,
                    Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_Unreachable, dc.Error ?? "?")
                };
                continue;
            }

            var members = hosts.Where(h => h.DatacenterId == dc.Id).ToList();
            var used = members.Where(h => h.Gateway is not null).Select(h => byIp[NetworkAddress.Ip(h.Gateway)!.ToString()]).DistinctBy(g => g.Ip).ToList();

            foreach (var vm in used.Where(g => g.Kind == NetworkGatewayKind.Vm))
            {
                yield return new NetworkAttentionDto
                {
                    Level = NetworkAttentionLevel.Warning, Title = dc.Name, DatacenterId = vm.DatacenterId, VmId = vm.VmId,
                    Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_VmGateway, vm.Ip, vm.Name, vm.VmId, vm.Node)
                };
            }

            var unknown = used.Where(g => g.Kind == NetworkGatewayKind.Unknown).Select(g => g.Ip).ToList();
            if (unknown.Count > 0)
            {
                yield return new NetworkAttentionDto
                {
                    Level = NetworkAttentionLevel.Warning, Title = dc.Name, DatacenterId = dc.Id, AddDeviceIp = unknown[0],
                    Text = string.Format(CultureInfo.CurrentCulture, unknown.Count == 1 ? Messages.Network_Attention_UnknownGateway : Messages.Network_Attention_UnknownGateways,
                        Join(unknown))
                };
            }

            var nodeGateways = members.Where(h => !h.IsPbs && h.Gateway is not null).Select(h => NetworkAddress.Ip(h.Gateway)!.ToString())
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (nodeGateways.Count > 1)
            {
                yield return new NetworkAttentionDto
                {
                    Level = NetworkAttentionLevel.Info, Title = dc.Name, DatacenterId = dc.Id,
                    Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_MixedGateways, Join(nodeGateways))
                };
            }

            foreach (var host in members.Where(h => h.Gateway is null && h.Facts.Error is null && h.Facts.Interfaces.Count > 0))
            {
                yield return new NetworkAttentionDto
                {
                    Level = NetworkAttentionLevel.Info, Title = dc.Name, DatacenterId = dc.Id,
                    Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_NoGateway, host.Name)
                };
            }

            var unread = members.Where(h => h.Facts.Error is not null).Select(h => $"{h.Name} : {h.Facts.Error}").Concat(dc.Unread).ToList();
            if (unread.Count > 0)
            {
                yield return new NetworkAttentionDto
                {
                    Level = NetworkAttentionLevel.Info, Title = dc.Name, DatacenterId = dc.Id,
                    Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_Unread, string.Join(Words.Semicolon, unread))
                };
            }
        }

        foreach (var server in servers.Where(s => !s.Reachable || s.Host.Error is not null))
        {
            yield return new NetworkAttentionDto
            {
                Level = NetworkAttentionLevel.Info, Title = server.Host.Name,
                Text = string.Format(CultureInfo.CurrentCulture, server.Reachable ? Messages.Network_Attention_Unread : Messages.Network_Attention_Unreachable,
                    server.Host.Error ?? "?")
            };
        }

    }

    /// <summary>"a", "a and b", "a, b and c".</summary>
    internal static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " " + Messages.Network_And + " " + items[^1]
    };
}
