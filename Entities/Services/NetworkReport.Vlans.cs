using System.Globalization;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

public static partial class NetworkReport
{
    /// <summary>Colours assigned by default to VLANs, in the order of their numbers (editable per VLAN).</summary>
    public static IReadOnlyList<string> VlanPalette { get; } = ["#E07070", "#10979D", "#E8895A", "#4895EF", "#8B5CF6", "#2BA84A", "#D946A8", "#B08900"];

    /// <summary>Colour of NICs without a VLAN.</summary>
    public const string NoVlanColor = "#8A95A5";

    /// <summary>
    ///     VMs of each datacenter sorted by VLAN (number of the NIC, or that of the SDN VNet it is plugged into), then the NICs without a
    ///     VLAN by bridge. Name: given by hand, otherwise the client whose first letters all the VMs of the zone carry (clients'
    ///     datacenter), otherwise the alias of the SDN VNet, otherwise "VLAN n"; colour: given by hand, otherwise by default. Network and gateway: those
    ///     of the SDN subnet, otherwise of a node interface on this VLAN; failing that, network deduced from the VM addresses (a common /24) and
    ///     the gateway most declared by them. Bridges: those of the NICs, and the node bridge that carries the SDN zone.
    /// </summary>
    private static IReadOnlyList<NetworkVlanDto> Vlans(IReadOnlyList<NetworkDatacenterFacts> datacenters, NetworkReportInput input, GatewayResolver resolver)
    {
        // Colour of a VLAN: its rank among all VLANs (those of the VMs and those of the still empty VNets), a single formula for all.
        var tags = datacenters.SelectMany(d => d.Guests.SelectMany(g => g.Nics.Select(n => TagOf(d, n))).Concat(d.Vnets.Select(v => v.Tag)))
            .OfType<int>().Distinct().Order().ToList();
        var result = new List<NetworkVlanDto>();
        foreach (var dc in datacenters)
        {
            var nodeNetworks = NodeVlanNetworks(dc);
            var clients = input.Clients.Where(c => c.DatacenterId == dc.Id).ToList();
            var groups = dc.Guests.SelectMany(g => g.Nics.Where(n => n.Bridge is not null || n.VlanTag is not null).Select(n => (Guest: g, Nic: n)))
                .GroupBy(x => (Tag: TagOf(dc, x.Nic), Bridge: TagOf(dc, x.Nic) is null ? x.Nic.Bridge : null))
                .OrderBy(g => g.Key.Tag is null)
                .ThenBy(g => g.Key.Tag)
                .ThenBy(g => g.Key.Bridge, StringComparer.Ordinal)
                .ToList();

            // First pass: name, colour and network of each zone (the rule sources are recognised by these networks).
            var zones = groups.Select(group =>
            {
                var tag = group.Key.Tag;
                var setting = tag is null ? null : input.VlanSettings.FirstOrDefault(s => s.DatacenterId == dc.Id && s.Tag == tag);
                // SDN VNet: that of the NIC bridge (bridge=vnet20), otherwise the one carrying this VLAN number.
                var vnet = dc.Vnets.FirstOrDefault(v => v.Name == group.Key.Bridge || (tag is not null && group.Any(x => x.Nic.Bridge == v.Name)))
                           ?? (tag is null ? null : dc.Vnets.FirstOrDefault(v => v.Tag == tag));
                var client = ClientOf(group.Select(x => x.Guest.Name).ToList(), clients, input.ClientPrefixLength);
                var (name, source) = setting?.Name is { Length: > 0 } custom ? (custom, "manual")
                    : client is not null ? (client, "client")
                    : vnet is not null ? (string.IsNullOrWhiteSpace(vnet.Alias) ? vnet.Name : vnet.Alias.Trim(), "sdn")
                    : (tag is null ? string.Format(CultureInfo.CurrentCulture, Messages.Network_Vlan_Untagged, group.Key.Bridge)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Network_Vlan_Default, tag), (string?)null);

                var subnet = vnet is null ? null : SubnetOf(dc, vnet.Name);
                var (network, guessed, gateway) = ZoneNetwork(subnet, tag is { } t ? nodeNetworks.GetValueOrDefault(t) : default,
                    group.Select(x => (x.Guest, x.Nic)).ToList());
                var label = gateway is null ? null : resolver.Label(gateway);
                var uplink = vnet?.Zone is { } zone ? dc.Zones.FirstOrDefault(z => z.Zone == zone)?.Bridge : null;
                return new NetworkVlanDto
                {
                    DatacenterId = dc.Id,
                    Tag = tag,
                    Vnet = vnet?.Name,
                    Bridge = group.Select(x => x.Nic.Bridge).OfType<string>().Distinct(StringComparer.Ordinal).FirstOrDefault(),
                    Bridges = group.Select(x => x.Nic.Bridge).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                        .Select(b => b == vnet?.Name && uplink is not null ? $"{b} → {uplink}" : b)
                        .ToList(),
                    Name = name,
                    NameSource = source,
                    Color = setting?.Color is { Length: > 0 } color ? color : tag is { } n ? VlanPalette[tags.IndexOf(n) % VlanPalette.Count] : NoVlanColor,
                    CustomColor = setting?.Color is { Length: > 0 },
                    Network = network,
                    NetworkGuessed = guessed,
                    Gateway = gateway,
                    GatewayName = GatewayName(label, gateway),
                    Firewall = ""
                };
            }).ToList();

            for (var i = 0; i < groups.Count; i++)
            {
                var zone = zones[i];
                var members = groups[i].ToList();
                result.Add(zone with
                {
                    Firewall = FirewallSummary(dc, members, zones),
                    Guests = ZoneGuests(dc, zone, members)
                });
            }

            AddEmptyVnets(result, dc, input, resolver, tags);
        }

        return result;
    }

    /// <summary>VMs of a zone, one row per VM (its address in the zone network first), sorted by name.</summary>
    private static List<NetworkGuestDto> ZoneGuests(NetworkDatacenterFacts dc, NetworkVlanDto zone, List<(NetworkGuestFacts Guest, GuestNetwork Nic)> members) =>
        members.GroupBy(m => m.Guest.VmId)
            .Select(g =>
            {
                var guest = g.First().Guest;
                return new NetworkGuestDto
                {
                    VmId = guest.VmId,
                    Type = guest.Type,
                    Name = guest.Name,
                    Node = guest.Node,
                    Running = guest.Running,
                    Ip = guest.Ips.FirstOrDefault(ip => NetworkAddress.Contains(zone.Network, ip)) ?? FirstIpv4(guest.Ips) ?? (guest.Ips.Count > 0 ? guest.Ips[0] : null),
                    Firewall = g.Any(m => FirewallActive(dc, guest, m.Nic)),
                    Detail = guest.Tags.Count > 0 ? string.Join(" · ", guest.Tags) : null
                };
            })
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>SDN VNets without any VM: VLANs declared but empty (shown "empty" in the VLAN block of the report).</summary>
    private static void AddEmptyVnets(List<NetworkVlanDto> result, NetworkDatacenterFacts dc, NetworkReportInput input, GatewayResolver resolver, List<int> tags)
    {
        var shown = result.Where(v => v.DatacenterId == dc.Id && v.Tag is not null).Select(v => v.Tag!.Value).ToHashSet();
        foreach (var vnet in dc.Vnets.Where(v => v.Tag is { } t && !shown.Contains(t)).OrderBy(v => v.Tag))
        {
            var tag = vnet.Tag!.Value;
            shown.Add(tag);
            var setting = input.VlanSettings.FirstOrDefault(x => x.DatacenterId == dc.Id && x.Tag == tag);
            var subnet = SubnetOf(dc, vnet.Name);
            var gateway = NetworkAddress.Ip(subnet?.Gateway)?.ToString();
            var uplink = vnet.Zone is { } zone ? dc.Zones.FirstOrDefault(z => z.Zone == zone)?.Bridge : null;
            result.Add(new NetworkVlanDto
            {
                DatacenterId = dc.Id,
                Tag = tag,
                Vnet = vnet.Name,
                Bridge = vnet.Name,
                Bridges = [uplink is null ? vnet.Name : $"{vnet.Name} → {uplink}"],
                Name = setting?.Name is { Length: > 0 } custom ? custom : string.IsNullOrWhiteSpace(vnet.Alias) ? vnet.Name : vnet.Alias.Trim(),
                NameSource = setting?.Name is { Length: > 0 } ? "manual" : "sdn",
                Color = setting?.Color is { Length: > 0 } color ? color : VlanPalette[tags.IndexOf(tag) % VlanPalette.Count],
                CustomColor = setting?.Color is { Length: > 0 },
                Network = NetworkAddress.NetworkOf(subnet?.Cidr),
                Gateway = gateway,
                GatewayName = GatewayName(gateway is null ? null : resolver.Label(gateway), gateway),
                Firewall = ""
            });
        }
    }

    /// <summary>
    ///     Network of each SDN VNet of the datacenter, deduced like that of its zone in the VLAN block (<see cref="ZoneNetwork" />) from the VMs
    ///     plugged into its VLAN (or into it, without a VLAN); number of these VMs. Used by "New VM…": a VNet without a declared SDN subnet
    ///     keeps the network of its VMs.
    /// </summary>
    public static IReadOnlyList<NetworkVnetNetwork> VnetNetworks(NetworkDatacenterFacts dc)
    {
        var nodeNetworks = NodeVlanNetworks(dc);
        var nics = dc.Guests.SelectMany(g => g.Nics.Select(n => (Guest: g, Nic: n, Tag: TagOf(dc, n)))).ToList();
        return
        [
            .. dc.Vnets.Select(vnet =>
            {
                var members = nics.Where(x => vnet.Tag is { } tag ? x.Tag == tag : x.Tag is null && x.Nic.Bridge == vnet.Name).Select(x => (x.Guest, x.Nic)).ToList();
                var (network, guessed, gateway) = ZoneNetwork(SubnetOf(dc, vnet.Name, ipv4Only: true),
                    vnet.Tag is { } t ? nodeNetworks.GetValueOrDefault(t) : default, members);
                return new NetworkVnetNetwork(vnet, network, guessed, gateway, members.Select(m => m.Guest.VmId).Distinct().Count());
            })
        ];
    }

    /// <summary>
    ///     SDN subnet of a VNet: the IPv4 first (a dual-stack VNet may list its IPv6 first), otherwise the first one;
    ///     <paramref name="ipv4Only" />: the IPv4 only ("New VM…": an IPv6-only VNet keeps the node network or that of its VMs).
    /// </summary>
    private static NetworkVnetSubnet? SubnetOf(NetworkDatacenterFacts dc, string vnet, bool ipv4Only = false)
    {
        var subnets = dc.Subnets.Where(n => n.Vnet == vnet).ToList();
        return subnets.FirstOrDefault(n => NetworkAddress.Ip(n.Cidr.Split('/')[0]) is { AddressFamily: AddressFamily.InterNetwork })
               ?? (ipv4Only ? null : subnets.FirstOrDefault());
    }

    /// <summary>
    ///     Network and gateway of a zone: those of the SDN subnet, otherwise of a node interface on its VLAN; failing that, network deduced from the
    ///     addresses of its VMs (a common /24, <c>Guessed</c>) and the gateway most declared by them. <paramref name="members" />: each
    ///     NIC of the zone with its VM.
    /// </summary>
    private static (string? Network, bool Guessed, string? Gateway) ZoneNetwork(NetworkVnetSubnet? subnet, (string? Network, string? Gateway) node,
        IReadOnlyList<(NetworkGuestFacts Guest, GuestNetwork Nic)> members)
    {
        var network = NetworkAddress.NetworkOf(subnet?.Cidr) ?? node.Network;
        var guessed = network is null ? Guess(members.Select(NicAddress)) : null;
        var gateway = NetworkAddress.Ip(subnet?.Gateway)?.ToString()
                      ?? DeclaredGateway(members.Select(m => m.Guest).DistinctBy(g => g.VmId), network ?? guessed) ?? node.Gateway;
        return (network ?? guessed, network is null && guessed is not null, gateway);
    }

    /// <summary>
    ///     IPv4 address of the VM on the NIC of a zone: the one declared on the NIC, otherwise the one read from the VM if it has only one NIC;
    ///     null for a VM with several NICs without an address per NIC (we do not know which one is in the zone).
    /// </summary>
    private static string? NicAddress((NetworkGuestFacts Guest, GuestNetwork Nic) member)
    {
        if (member.Nic.Ip?.Split('/')[0] is { } declared && NetworkAddress.Ip(declared) is { AddressFamily: AddressFamily.InterNetwork })
            return declared;
        return member.Guest.Nics.Count(n => n.Bridge is not null || n.VlanTag is not null) > 1 ? null : FirstIpv4(member.Guest.Ips);
    }

    /// <summary>
    ///     VLAN of a NIC: its number (tag), otherwise that of the SDN VNet it is plugged into (bridge=vnet20, the VLAN is carried by
    ///     the VNet); null: no VLAN.
    /// </summary>
    private static int? TagOf(NetworkDatacenterFacts dc, GuestNetwork nic) =>
        nic.VlanTag ?? (nic.Bridge is { } bridge ? dc.Vnets.FirstOrDefault(v => v.Name == bridge)?.Tag : null);

    /// <summary>Networks of the VLANs carried by a node interface (vmbr0.20, vlan20: vlan-id 20): number → network and gateway.</summary>
    private static Dictionary<int, (string? Network, string? Gateway)> NodeVlanNetworks(NetworkDatacenterFacts dc)
    {
        var networks = new Dictionary<int, (string? Network, string? Gateway)>();
        foreach (var iface in dc.Nodes.SelectMany(n => n.Interfaces).Where(i => i.Cidr is not null))
        {
            var tag = iface.VlanId ?? (iface.Name.LastIndexOf('.') is var dot and > 0 && int.TryParse(iface.Name[(dot + 1)..], NumberStyles.None,
                CultureInfo.InvariantCulture, out var parsed) ? parsed : null);
            if (tag is { } t && NetworkAddress.NetworkOf(iface.Cidr) is { } network)
                networks.TryAdd(t, (network, NetworkAddress.Ip(iface.Gateway)?.ToString()));
        }

        return networks;
    }

    /// <summary>
    ///     Client of a zone (clients' datacenter): all its VMs start with the same <paramref name="length" /> letters, which
    ///     designate the client of the registry whose code or company name starts with them (otherwise these letters, in capitals). Null:
    ///     no client on this datacenter, prefix disabled (0) or VMs of different clients.
    /// </summary>
    public static string? ClientOf(IReadOnlyList<string> guestNames, IReadOnlyList<NetworkClientRef> clients, int length)
    {
        if (length <= 0 || clients.Count == 0 || guestNames.Count == 0 || guestNames.Any(n => n.Length < length))
            return null;
        var prefixes = guestNames.Select(n => n[..length]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (prefixes.Count != 1 || !prefixes[0].All(char.IsLetterOrDigit))
            return null;
        var prefix = prefixes[0];
        return clients.FirstOrDefault(c => c.Code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Name
               ?? clients.FirstOrDefault(c => c.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Name
               ?? prefix.ToUpperInvariant();
    }

    /// <summary>Gateway most declared by the VMs of a zone (within its network if known); null if none declares one.</summary>
    private static string? DeclaredGateway(IEnumerable<NetworkGuestFacts> guests, string? network) =>
        guests.SelectMany(g => g.Gateways)
            .Select(g => NetworkAddress.Ip(g)?.ToString())
            .OfType<string>()
            .Where(g => network is null || NetworkAddress.Contains(network, g))
            .GroupBy(g => g, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

    /// <summary>/24 common to all the known IPv4 addresses of a zone; null if there are none or if they differ.</summary>
    private static string? Guess(IEnumerable<string?> ips)
    {
        var networks = ips.OfType<string>().Select(ip => NetworkAddress.NetworkOf(ip + "/24")).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return networks.Count == 1 ? networks[0] : null;
    }

    private static string? FirstIpv4(IEnumerable<string> ips) =>
        ips.FirstOrDefault(ip => NetworkAddress.Ip(ip) is { AddressFamily: AddressFamily.InterNetwork });

    /// <summary>
    ///     PVE firewall of a zone, summarised: ports accepted inbound by the VMs whose firewall is active, grouped by source
    ///     ("80, 443 inbound", "3306 from back"); VMs without a firewall are counted.
    /// </summary>
    private static string FirewallSummary(NetworkDatacenterFacts dc, IReadOnlyList<(NetworkGuestFacts Guest, GuestNetwork Nic)> members,
        IReadOnlyList<NetworkVlanDto> zones)
    {
        var guests = members.GroupBy(m => m.Guest.VmId).Select(g => (g.First().Guest, Active: g.Any(m => FirewallActive(dc, m.Guest, m.Nic)))).ToList();
        var active = guests.Where(g => g.Active).Select(g => g.Guest).ToList();
        if (active.Count == 0)
            return Messages.Network_Vlan_FirewallOff;

        var parts = new List<string>();
        if (active.Any(g => string.Equals(g.PolicyIn, "ACCEPT", StringComparison.OrdinalIgnoreCase)))
            parts.Add(Messages.Network_Vlan_PolicyAccept);
        var bySource = active.SelectMany(g => InboundRules(g.Rules, dc, g))
            .Where(r => r.Enabled && string.Equals(r.Action, "ACCEPT", StringComparison.OrdinalIgnoreCase))
            .Select(r => (Source: ZoneSource(r.Source, zones), Ports: PortLabel(r)))
            .GroupBy(r => r.Source, StringComparer.Ordinal);
        foreach (var group in bySource)
        {
            var ports = string.Join(", ", group.Select(r => r.Ports).Distinct(StringComparer.Ordinal));
            parts.Add(group.Key.Length == 0
                ? string.Format(CultureInfo.CurrentCulture, Messages.Network_Vlan_Inbound, ports)
                : string.Format(CultureInfo.CurrentCulture, Messages.Network_Vlan_From, ports, group.Key));
        }

        if (parts.Count == 0)
            parts.Add(Messages.Network_Vlan_NoInbound);
        var without = guests.Count - active.Count;
        if (without > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Messages.Network_Vlan_WithoutFirewall, without));
        return string.Join(Words.Semicolon, parts);
    }

    /// <summary>Source of a rule seen from a zone: name of the VLAN whose network contains it, otherwise the text as is; empty: all.</summary>
    private static string ZoneSource(string? source, IReadOnlyList<NetworkVlanDto> zones)
    {
        if (string.IsNullOrWhiteSpace(source))
            return "";
        var text = source.Trim();
        return zones.FirstOrDefault(z => z.Network is not null && NetworkAddress.Overlaps(z.Network, text))?.Name ?? text;
    }

    /// <summary>
    ///     Name of a VLAN gateway, without its address ("udm-paris (10.0.120.1)" → "udm-paris"): the address is already written next to it;
    ///     null if the name is only the address.
    /// </summary>
    internal static string? GatewayName(string? label, string? gateway)
    {
        if (label is null || gateway is null || label == gateway)
            return null;
        var suffix = $" ({gateway})";
        return label.EndsWith(suffix, StringComparison.Ordinal) ? label[..^suffix.Length] : label;
    }
}
