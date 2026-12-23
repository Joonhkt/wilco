using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Network report: tunnels read on the firewalls and through UniFi, matched with the tunnels declared by hand (by the linked networks, otherwise
///     by the endpoints); a declared tunnel absent from a read firewall that carries one of its endpoints is flagged, a tunnel read but not
///     declared is shown. UniFi devices and clients matched with gateways, hosts and VMs.
/// </summary>
public static partial class NetworkReport
{
    /// <summary>Who read tunnels: a firewall (access entered) or a UniFi controller, the addresses it carries, and the outcome of its reading.</summary>
    private sealed record TunnelSource(string Id, string Name, string? Method, IReadOnlySet<string> Addresses, bool Read, string? Error,
        IReadOnlyList<TunnelReading> Tunnels);

    private sealed record Sighting(TunnelSource Source, TunnelReading Tunnel)
    {
        public IReadOnlyList<string> Local { get; } = LocalNetworks(Tunnel);
        public IReadOnlyList<string> Remote { get; } = RemoteNetworks(Tunnel);

        public NetworkTunnelSightingDto Dto => new() { SourceId = Source.Id, SourceName = Source.Name, Method = Source.Method, Tunnel = Tunnel };
    }

    /// <summary>Networks on the side of the firewall that read it.</summary>
    public static IReadOnlyList<string> LocalNetworks(TunnelReading tunnel) =>
        tunnel.Children.SelectMany(c => c.LocalNetworks).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Networks on the other side.</summary>
    public static IReadOnlyList<string> RemoteNetworks(TunnelReading tunnel) =>
        tunnel.Children.SelectMany(c => c.RemoteNetworks).Distinct(StringComparer.Ordinal).ToList();

    public static string TunnelStateText(TunnelState state) => state switch
    {
        TunnelState.Up => Messages.Network_TunnelState_Up,
        TunnelState.Connecting => Messages.Network_TunnelState_Connecting,
        TunnelState.Down => Messages.Network_TunnelState_Down,
        _ => Messages.Network_TunnelState_Unknown
    };

    public static string FirewallKindText(FirewallKind kind) => kind switch
    {
        FirewallKind.Stormshield => Messages.Network_FirewallKind_Stormshield,
        FirewallKind.StrongSwan => Messages.Network_FirewallKind_StrongSwan,
        _ => Messages.Network_FirewallKind_PfSense
    };

    public static string UnifiKindText(UnifiDeviceKind kind) => kind switch
    {
        UnifiDeviceKind.Gateway => Messages.Network_Unifi_Kind_Gateway,
        UnifiDeviceKind.Switch => Messages.Network_Unifi_Kind_Switch,
        UnifiDeviceKind.AccessPoint => Messages.Network_Unifi_Kind_AccessPoint,
        _ => Messages.Network_Unifi_Kind_Other
    };

    // ============================================================================ sources

    private static IReadOnlyList<TunnelSource> TunnelSources(NetworkReportInput input, IReadOnlyDictionary<string, (UnifiDeviceReading Device, string ControllerId)> unifiGateways)
    {
        var sources = new List<TunnelSource>();
        foreach (var access in input.Firewalls)
        {
            var reading = input.FirewallReadings.FirstOrDefault(r => r.FirewallId == access.Id);
            var addresses = new HashSet<string>(StringComparer.Ordinal) { Normal(access.GatewayIp), Normal(NetworkAddress.HostOf(access.Address)) };
            sources.Add(new TunnelSource(access.Id, access.Name, MethodInLanguage(reading?.Method), addresses, reading is { Error: null },
                reading is null ? Messages.Network_Firewall_NotYetRead : reading.Error, reading?.Tunnels ?? []));
        }

        foreach (var controller in input.UnifiControllers)
        {
            var reading = input.UnifiReadings.FirstOrDefault(r => r.ControllerId == controller.Id);
            var addresses = unifiGateways.Where(g => g.Value.ControllerId == controller.Id).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            sources.Add(new TunnelSource(UnifiSourceId(controller.Id), (controller.Name.Contains("UniFi", StringComparison.OrdinalIgnoreCase) ? controller.Name : F(Messages.Network_Unifi_Source, controller.Name)), Messages.Network_Unifi_Method, addresses,
                reading is { Error: null } && addresses.Count > 0, reading is null ? Messages.Network_Firewall_NotYetRead : reading.Error, reading?.Vpns ?? []));
        }

        return sources;
    }

    public static string UnifiSourceId(string controllerId) => "unifi:" + controllerId;

    // ============================================================================ declared tunnels: matched state

    /// <summary>
    ///     State of each declared tunnel and list of all tunnels read: matched with a declared tunnel (<see cref="NetworkObservedTunnelDto.DeclaredId" />),
    ///     or undeclared (two readings of a same tunnel, one at each end, count as only one).
    /// </summary>
    private static (IReadOnlyList<NetworkTunnelDto> Declared, IReadOnlyList<NetworkObservedTunnelDto> Observed) TunnelStates(
        IReadOnlyList<NetworkTunnelDto> declared, IReadOnlyList<TunnelSource> sources, NetworkReportInput input, IReadOnlyList<NetworkSiteDto> sites,
        IReadOnlyList<NetworkGatewayDto> gateways, IReadOnlyDictionary<string, List<string>> networks)
    {
        var sightings = sources.SelectMany(s => s.Tunnels.Select(t => new Sighting(s, t))).ToList();
        var used = new HashSet<Sighting>();
        var mainGateways = sites.Where(s => s.MainGateway is not null).ToDictionary(s => s.Id, s => Normal(s.MainGateway!), StringComparer.Ordinal);
        var result = new List<NetworkTunnelDto>();
        var observed = new List<NetworkObservedTunnelDto>();

        foreach (var tunnel in declared)
        {
            var record = tunnel.Record;
            var endA = Endpoint(record.EndpointA, input);
            var endB = Endpoint(record.EndpointB, input);
            bool Covers(TunnelSource s, string? end, string? datacenter) =>
                (end is not null && s.Addresses.Contains(end))
                || (datacenter is not null && mainGateways.TryGetValue(datacenter, out var main) && s.Addresses.Contains(main));
            bool CoversA(TunnelSource s) => Covers(s, endA, tunnel.DatacenterA) || string.Equals(s.Name, record.EndpointA.Trim(), StringComparison.OrdinalIgnoreCase);
            bool CoversB(TunnelSource s) => Covers(s, endB, tunnel.DatacenterB) || string.Equals(s.Name, record.EndpointB.Trim(), StringComparison.OrdinalIgnoreCase);

            var found = sightings.Where(s => Matches(s, record, endA, endB, CoversA(s.Source), CoversB(s.Source))).ToList();
            used.UnionWith(found);
            var covering = sources.Where(s => CoversA(s) || CoversB(s)).ToList();
            var (status, detail) = found.Count > 0
                ? Found(found)
                : covering.Where(s => s.Read).ToList() is { Count: > 0 } read
                    ? (NetworkTunnelStatus.Absent, F(Messages.Network_Tunnel_AbsentFrom, Join(read.Select(s => s.Name).ToList())))
                    : covering.Count > 0
                        ? (NetworkTunnelStatus.Unread, string.Join(Words.Semicolon, covering.Select(s => F(Messages.Network_Tunnel_NotRead, s.Name, s.Error ?? "?"))))
                        : (NetworkTunnelStatus.Unread, (string?)null);
            result.Add(tunnel with { Status = status, StatusDetail = detail, Sightings = found.Select(s => s.Dto).ToList() });
            if (found.Count > 0)
                observed.Add(Observed(found, networks, gateways) with { DeclaredId = record.Id });
        }

        // Read but not declared: a reading at each end of the same tunnel counts as only one.
        var groups = new List<List<Sighting>>();
        foreach (var sighting in sightings.Where(s => !used.Contains(s)))
        {
            var group = groups.FirstOrDefault(g => g.All(other => other.Source.Id != sighting.Source.Id) && Mirrors(g[0], sighting));
            if (group is null)
                groups.Add([sighting]);
            else
                group.Add(sighting);
        }

        observed.AddRange(groups.Select(g => Observed(g, networks, gateways)));
        return (result, observed);
    }

    private static (NetworkTunnelStatus, string?) Found(IReadOnlyList<Sighting> found)
    {
        var known = found.Select(s => s.Tunnel.State).Where(s => s != TunnelState.Unknown).ToList();
        var status = known.Count == 0 ? NetworkTunnelStatus.Unread
            : known.Contains(TunnelState.Down) ? NetworkTunnelStatus.Down
            : known.Contains(TunnelState.Connecting) ? NetworkTunnelStatus.Connecting
            : NetworkTunnelStatus.Up;
        var detail = string.Join(Words.Semicolon, found.Select(s => s.Source.Method is { } method
            ? F(Messages.Network_Tunnel_SeenOnBy, TunnelStateText(s.Tunnel.State), s.Source.Name, method)
            : F(Messages.Network_Tunnel_SeenOn, TunnelStateText(s.Tunnel.State), s.Source.Name)));
        return (status, detail);
    }

    /// <summary>
    ///     Is a read tunnel this declared tunnel? By the linked networks (one side of each, in one direction or the other; only the
    ///     remote networks if the appliance only gives those, on the side opposite to the one it carries); without a network, by the remote address.
    /// </summary>
    private static bool Matches(Sighting sighting, NetworkTunnelRecordDto record, string? endA, string? endB, bool coversA, bool coversB)
    {
        if (sighting.Local.Count > 0 && sighting.Remote.Count > 0)
            return (Overlap(sighting.Local, record.NetworksA) && Overlap(sighting.Remote, record.NetworksB))
                   || (Overlap(sighting.Local, record.NetworksB) && Overlap(sighting.Remote, record.NetworksA));
        if (sighting.Remote.Count > 0)
            return (coversA && Overlap(sighting.Remote, record.NetworksB)) || (coversB && Overlap(sighting.Remote, record.NetworksA));
        return sighting.Tunnel.RemoteAddress is { } remote && NetworkAddress.Ip(remote) is not null
                                                          && ((coversA && Normal(remote) == endB) || (coversB && Normal(remote) == endA));
    }

    /// <summary>Two readings, one at each end, of the same tunnel: crossed networks, otherwise crossed addresses.</summary>
    private static bool Mirrors(Sighting a, Sighting b)
    {
        if (a.Local.Count > 0 && a.Remote.Count > 0 && b.Local.Count > 0 && b.Remote.Count > 0)
            return Overlap(a.Local, b.Remote) && Overlap(a.Remote, b.Local);
        return a.Tunnel.RemoteAddress is { } ra && b.Tunnel.RemoteAddress is { } rb
                                                && b.Source.Addresses.Contains(Normal(ra)) && a.Source.Addresses.Contains(Normal(rb));
    }

    private static NetworkObservedTunnelDto Observed(IReadOnlyList<Sighting> group, IReadOnlyDictionary<string, List<string>> networks,
        IReadOnlyList<NetworkGatewayDto> gateways)
    {
        var first = group[0];
        var states = group.Select(s => s.Tunnel.State).ToList();
        var state = states.Contains(TunnelState.Down) ? TunnelState.Down
            : states.Contains(TunnelState.Connecting) ? TunnelState.Connecting
            : states.Contains(TunnelState.Up) ? TunnelState.Up
            : TunnelState.Unknown;
        string? SideOf(IReadOnlyList<string> nets, string? except) =>
            networks.Where(n => n.Key != except && n.Value.Any(v => nets.Any(x => NetworkAddress.Overlaps(v, x)))).Select(n => n.Key).FirstOrDefault();
        string? GatewayDc(IEnumerable<string> addresses) =>
            gateways.Where(g => addresses.Contains(g.Ip) && g.DatacenterIds.Count > 0).Select(g => g.DatacenterIds[0]).FirstOrDefault();

        var a = GatewayDc(first.Source.Addresses) ?? SideOf(first.Local, null);
        var b = SideOf(first.Remote, a) ?? (first.Tunnel.RemoteAddress is { } remote ? GatewayDc([Normal(remote)]) : null);
        if (b == a)
            b = null;
        return new NetworkObservedTunnelDto
        {
            Name = first.Tunnel.Description ?? first.Tunnel.Name,
            State = state,
            LocalNetworks = first.Local,
            RemoteNetworks = first.Remote.Count > 0 ? first.Remote : group.Skip(1).Select(s => s.Local).FirstOrDefault(l => l.Count > 0) ?? [],
            DatacenterA = a,
            DatacenterB = b,
            Sightings = group.Select(s => s.Dto).ToList()
        };
    }

    /// <summary>Address of an entered endpoint: an IP, or the name of a device or of a firewall access; null if unknown.</summary>
    private static string? Endpoint(string endpoint, NetworkReportInput input)
    {
        var text = endpoint.Trim();
        if (NetworkAddress.Ip(text) is { } ip)
            return ip.ToString();
        return input.Devices.FirstOrDefault(d => string.Equals(d.Name, text, StringComparison.OrdinalIgnoreCase))?.Ip is { } device
            ? Normal(device)
            : input.Firewalls.FirstOrDefault(f => string.Equals(f.Name, text, StringComparison.OrdinalIgnoreCase))?.GatewayIp is { } firewall
                ? Normal(firewall)
                : null;
    }

    private static bool Overlap(IReadOnlyList<string> a, IReadOnlyList<string> b) => a.Any(x => b.Any(y => NetworkAddress.Overlaps(x, y)));

    private static string Normal(string ip) => NetworkAddress.Ip(ip)?.ToString() ?? ip.Trim();

    private static NetworkTunnelStatus? LinkStatus(TunnelState state) => state switch
    {
        TunnelState.Up => NetworkTunnelStatus.Up,
        TunnelState.Connecting => NetworkTunnelStatus.Connecting,
        TunnelState.Down => NetworkTunnelStatus.Down,
        _ => null
    };

    /// <summary>Worst of two states: absent, not established, negotiating, established; not read does not count.</summary>
    private static NetworkTunnelStatus? Worst(NetworkTunnelStatus? a, NetworkTunnelStatus? b)
    {
        static int Rank(NetworkTunnelStatus? s) => s switch
        {
            NetworkTunnelStatus.Absent => 0,
            NetworkTunnelStatus.Down => 1,
            NetworkTunnelStatus.Connecting => 2,
            NetworkTunnelStatus.Up => 3,
            _ => 4
        };

        return Rank(a) <= Rank(b) ? a is NetworkTunnelStatus.Unread ? b : a : b is NetworkTunnelStatus.Unread ? a : b;
    }

    private static readonly string[] _Methods =
    [
        nameof(Messages.Network_Firewall_Method_PfSense), nameof(Messages.Network_Firewall_Method_Stormshield),
        nameof(Messages.Network_Firewall_Method_Swanctl), nameof(Messages.Network_Firewall_Method_StatusAll)
    ];

    /// <summary>
    ///     Reading method of a firewall in the viewer's language: the background reading writes it in that of the server ("API REST
    ///     pfSense" even in the English interface); the French and English come from Messages, another text stays as is.
    /// </summary>
    public static string? MethodInLanguage(string? method) =>
        method is not null && _Methods.FirstOrDefault(key => Languages.Cultures.Any(c => Messages.ResourceManager.GetString(key, c) == method)) is { } known
            ? Messages.ResourceManager.GetString(known, CultureInfo.CurrentUICulture) ?? method
            : method;

    private static IReadOnlyList<NetworkFirewallStatusDto> FirewallStatuses(NetworkReportInput input) =>
        input.Firewalls.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(access =>
        {
            var reading = input.FirewallReadings.FirstOrDefault(r => r.FirewallId == access.Id);
            return new NetworkFirewallStatusDto
            {
                Access = access, ReadAt = reading?.ReadAt, Method = MethodInLanguage(reading?.Method), Error = reading?.Error, Tunnels = reading?.Tunnels.Count ?? 0,
                TunnelsUp = reading?.Tunnels.Count(t => t.State == TunnelState.Up) ?? 0
            };
        }).ToList();

    private static IEnumerable<NetworkAttentionDto> TunnelAttention(IReadOnlyList<NetworkTunnelDto> declared, IReadOnlyList<NetworkObservedTunnelDto> observed,
        IReadOnlyList<TunnelSource> sources, NetworkReportInput input)
    {
        foreach (var tunnel in declared.Where(t => t.Status is NetworkTunnelStatus.Down or NetworkTunnelStatus.Absent or NetworkTunnelStatus.Connecting))
        {
            yield return new NetworkAttentionDto
            {
                Level = tunnel.Status == NetworkTunnelStatus.Connecting ? NetworkAttentionLevel.Info : NetworkAttentionLevel.Warning,
                Title = tunnel.Record.Name, DatacenterId = tunnel.DatacenterA ?? tunnel.DatacenterB,
                Text = F(tunnel.Status switch
                {
                    NetworkTunnelStatus.Absent => Messages.Network_Attention_TunnelAbsent,
                    NetworkTunnelStatus.Connecting => Messages.Network_Attention_TunnelConnecting,
                    _ => Messages.Network_Attention_TunnelDown
                }, tunnel.Record.Name, tunnel.StatusDetail ?? "?")
            };
        }

        foreach (var tunnel in observed.Where(t => t.DeclaredId is null && t.State == TunnelState.Down))
        {
            yield return new NetworkAttentionDto
            {
                Level = NetworkAttentionLevel.Info, Title = tunnel.Name, DatacenterId = tunnel.DatacenterA ?? tunnel.DatacenterB,
                Text = F(Messages.Network_Attention_ObservedDown, tunnel.Name, Join(tunnel.Sightings.Select(s => s.SourceName).Distinct().ToList()))
            };
        }

        foreach (var source in sources.Where(s => s.Error is not null && s.Error != Messages.Network_Firewall_NotYetRead))
        {
            var unifi = source.Id.StartsWith("unifi:", StringComparison.Ordinal);
            var gateway = unifi ? null : input.Firewalls.FirstOrDefault(f => f.Id == source.Id)?.GatewayIp;
            yield return new NetworkAttentionDto
            {
                Level = NetworkAttentionLevel.Info, Title = source.Name,
                Text = unifi ? F(Messages.Network_Attention_UnifiUnread, source.Name, source.Error) : F(Messages.Network_Attention_FirewallUnread, source.Name, gateway, source.Error)
            };
        }
    }

    // ============================================================================ UniFi

    /// <summary>
    ///     UniFi gateways of each controller read, by address: that of the device, and the gateway of each network of the site
    ///     ("ip_subnet"), when the site has a UniFi gateway.
    /// </summary>
    private static Dictionary<string, (UnifiDeviceReading Device, string ControllerId)> UnifiGateways(IReadOnlyList<UnifiReadingDto> readings)
    {
        var map = new Dictionary<string, (UnifiDeviceReading, string)>(StringComparer.Ordinal);
        foreach (var reading in readings.Where(r => r.Error is null))
        {
            var gateway = reading.Devices.FirstOrDefault(d => d.Kind == UnifiDeviceKind.Gateway);
            if (gateway is null)
                continue;
            foreach (var device in reading.Devices.Where(d => d.Kind == UnifiDeviceKind.Gateway && NetworkAddress.Ip(d.Ip) is not null))
                map.TryAdd(Normal(device.Ip!), (device, reading.ControllerId));
            foreach (var network in reading.Networks)
            {
                if (NetworkAddress.TryParse(network.Subnet, out var address, out _))
                    map.TryAdd(address.ToString(), (gateway, reading.ControllerId));
            }
        }

        return map;
    }

    public static string UnifiGatewayText(UnifiDeviceReading device) =>
        device.Version is { } version ? F(Messages.Network_Unifi_GatewayText, device.Model ?? device.Name, version) : F(Messages.Network_Unifi_Gateway, device.Model ?? device.Name);

    /// <summary>UniFi clients matched by IP address (hosts, VMs).</summary>
    private sealed class UnifiIndex
    {
        private readonly Dictionary<string, (UnifiClientReading Client, UnifiReadingDto Reading)> _ByIp = new(StringComparer.Ordinal);

        public UnifiIndex(IReadOnlyList<UnifiReadingDto> readings)
        {
            foreach (var reading in readings.Where(r => r.Error is null))
            foreach (var client in reading.Clients)
            {
                if (NetworkAddress.Ip(client.Ip) is { } ip)
                    _ByIp.TryAdd(ip.ToString(), (client, reading));
            }
        }

        public (UnifiClientReading Client, UnifiReadingDto Reading)? ByIp(string? ip) =>
            NetworkAddress.Ip(ip) is { } address && _ByIp.TryGetValue(address.ToString(), out var found) ? found : null;
    }

    /// <summary>"usw-baie · port 3", "port 3", "Wi-Fi · ap-bureau", "usw-baie".</summary>
    public static string? UnifiPortText(UnifiClientReading client, IReadOnlyList<UnifiDeviceReading> devices)
    {
        var uplink = devices.FirstOrDefault(d => client.UplinkDeviceId is not null && d.Id == client.UplinkDeviceId)
                     ?? devices.FirstOrDefault(d => client.UplinkMac is not null && d.Mac == client.UplinkMac);
        if (!client.Wired)
            return uplink is null ? Messages.Network_Unifi_WifiOnly : F(Messages.Network_Unifi_Wifi, uplink.Name);
        return (uplink, client.Port) switch
        {
            ({ } device, { } port) => F(Messages.Network_Unifi_Port, device.Name, port),
            (null, { } port) => F(Messages.Network_Unifi_PortOnly, port),
            ({ } device, null) => device.Name,
            _ => null
        };
    }

    /// <summary>UniFi port of a host: the UniFi client that carries one of its addresses.</summary>
    private static string? HostPort(NetworkHostFacts facts, string? ip, UnifiIndex index)
    {
        var addresses = facts.Interfaces.Select(i => i.Cidr?.Split('/')[0]).Prepend(facts.ManagementIp).Prepend(ip);
        foreach (var address in addresses)
        {
            if (index.ByIp(address) is { } found)
                return UnifiPortText(found.Client, found.Reading.Devices);
        }

        return null;
    }

    private static (IReadOnlyList<NetworkUnifiStatusDto> Controllers, IReadOnlyList<NetworkUnifiDeviceDto> Devices) Unifi(NetworkReportInput input,
        IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyDictionary<string, List<string>> networks, IReadOnlyList<NetworkGatewayDto> gateways,
        IReadOnlyDictionary<string, (UnifiDeviceReading Device, string ControllerId)> unifiGateways, IReadOnlyList<NetworkHostFacts> hosts)
    {
        var hostIps = hosts.SelectMany(h => h.Interfaces.Select(i => i.Cidr?.Split('/')[0]).Append(h.ManagementIp))
            .Select(NetworkAddress.Ip).OfType<System.Net.IPAddress>().Select(a => a.ToString()).ToHashSet(StringComparer.Ordinal);
        var guestIps = datacenters.SelectMany(d => d.Guests.SelectMany(g => g.Ips)).Select(NetworkAddress.Ip).OfType<System.Net.IPAddress>()
            .Select(a => a.ToString()).ToHashSet(StringComparer.Ordinal);
        var guestMacs = datacenters.SelectMany(d => d.Guests.SelectMany(g => g.Nics.Select(n => UnifiParsers.Mac(n.Mac)))).OfType<string>().ToHashSet(StringComparer.Ordinal);

        var controllers = input.UnifiControllers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(controller =>
        {
            var reading = input.UnifiReadings.FirstOrDefault(r => r.ControllerId == controller.Id);
            var clients = reading is { Error: null } ? reading.Clients : [];
            return new NetworkUnifiStatusDto
            {
                Controller = controller, ReadAt = reading?.ReadAt, Error = reading?.Error, Unread = reading?.Unread ?? [], Devices = reading?.Devices.Count ?? 0,
                Clients = clients.Count,
                Matched = clients.Count(c => (NetworkAddress.Ip(c.Ip) is { } ip && (hostIps.Contains(ip.ToString()) || guestIps.Contains(ip.ToString()))) || guestMacs.Contains(c.Mac))
            };
        }).ToList();

        var devices = input.UnifiReadings.Where(r => r.Error is null && input.UnifiControllers.Any(c => c.Id == r.ControllerId))
            .SelectMany(r => r.Devices.Select(d => (Reading: r, Device: d)))
            .Select(x => new NetworkUnifiDeviceDto
            {
                Device = x.Device,
                ControllerId = x.Reading.ControllerId,
                DatacenterId = networks.Where(n => n.Value.Any(v => NetworkAddress.Contains(v, x.Device.Ip))).Select(n => n.Key).FirstOrDefault()
                               ?? gateways.FirstOrDefault(g => unifiGateways.TryGetValue(g.Ip, out var u) && u.Device.Id == x.Device.Id && g.DatacenterIds.Count > 0)?.DatacenterIds[0],
                GatewayIp = gateways.FirstOrDefault(g => unifiGateways.TryGetValue(g.Ip, out var u) && u.Device.Id == x.Device.Id && u.ControllerId == x.Reading.ControllerId)?.Ip,
                Clients = x.Reading.Clients.Count(c => c.UplinkDeviceId == x.Device.Id || (c.UplinkMac is not null && c.UplinkMac == x.Device.Mac))
            })
            .OrderBy(d => d.Device.Kind)
            .ThenBy(d => d.Device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return (controllers, devices);
    }
}
