using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Pending change of an SDN object (GET …?pending=1, "state" field): nothing, created, modified or deleted, not applied yet.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SdnChange>))]
public enum SdnChange
{
    None,
    New,
    Changed,
    Deleted
}

/// <summary>SDN object type: zone, VNet, subnet.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SdnKind>))]
public enum SdnKind
{
    Zone,
    Vnet,
    Subnet
}

/// <summary>SDN zone (GET /cluster/sdn/zones?pending=1): values to apply, and the pending change.</summary>
public sealed record SdnZoneDto
{
    public string Name { get; init; } = "";

    /// <summary>simple, vlan, qinq, vxlan, evpn… (only simple, vlan and vxlan can be created from wilco).</summary>
    public string Type { get; init; } = "";

    /// <summary>Bridge of the nodes (vlan, qinq zone).</summary>
    public string? Bridge { get; init; }

    /// <summary>VXLAN peers (node addresses, separated by commas).</summary>
    public string? Peers { get; init; }

    public int? Mtu { get; init; }

    /// <summary>Automatic DHCP (simple zone, "dhcp=dnsmasq").</summary>
    /// <summary>QinQ: service VLAN and its protocol.</summary>
    public int? Tag { get; init; }

    public string? VlanProtocol { get; init; }

    /// <summary>Nodes where the zone exists ("nodes"); empty: all.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>IPAM of the zone ("pve" by default), DNS server, reverse DNS and DNS zone; null: none.</summary>
    public string? Ipam { get; init; }

    public string? Dns { get; init; }
    public string? ReverseDns { get; init; }
    public string? DnsZone { get; init; }

    public bool Dhcp { get; init; }

    public SdnChange Change { get; init; }
}

/// <summary>VNet SDN (GET /cluster/sdn/vnets?pending=1).</summary>
public sealed record SdnVnetDto
{
    public string Name { get; init; } = "";
    public string Zone { get; init; } = "";
    public int? Tag { get; init; }
    public string? Alias { get; init; }
    public SdnChange Change { get; init; }
}

/// <summary>Subnet of a VNet (GET /cluster/sdn/vnets/{vnet}/subnets?pending=1).</summary>
public sealed record SdnSubnetDto
{
    /// <summary>Proxmox identifier ("zone-10.0.0.0-24").</summary>
    public string Id { get; init; } = "";

    public string Vnet { get; init; } = "";
    public string Cidr { get; init; } = "";
    public string? Gateway { get; init; }
    public bool Snat { get; init; }

    /// <summary>DHCP ranges ("10.0.0.10 - 10.0.0.99").</summary>
    public IReadOnlyList<SdnDhcpRange> DhcpRanges { get; init; } = [];

    public SdnChange Change { get; init; }

    /// <summary>Free and usable addresses; null: taken addresses unknown or network unreadable.</summary>
    public int? FreeIps { get; init; }

    public int? TotalIps { get; init; }

    /// <summary>Below the configurable threshold of free IPs.</summary>
    public bool FreeLow { get; init; }
}

public sealed record SdnDhcpRange(string Start, string End);

/// <summary>A node as seen by the SDN page: online, its bridges, the state of its zones (GET /nodes/{n}/sdn/zones).</summary>
public sealed record SdnNodeDto
{
    public string Name { get; init; } = "";
    public bool Online { get; init; }

    /// <summary>Bridges of the node (GET /nodes/{n}/network, type bridge or OVSBridge).</summary>
    public IReadOnlyList<string> Bridges { get; init; } = [];

    /// <summary>Networks the node itself is on (its interfaces with an address): a simple or EVPN zone taking one of them would cut the node off.</summary>
    public IReadOnlyList<SdnNodeNetwork> Networks { get; init; } = [];

    /// <summary>Zones still "pending" (configuration not applied on this node).</summary>
    public IReadOnlyList<string> PendingZones { get; init; } = [];

    /// <summary>Zones in error on this node.</summary>
    public IReadOnlyList<string> ErrorZones { get; init; } = [];

    /// <summary>Changes of the node's own network wait to be applied: applying the SDN reloads the network and would apply them too.</summary>
    public bool NetworkPending { get; init; }

    /// <summary>A network change applied on the node still waits for "Keep" (automatic rollback running).</summary>
    public bool NetworkGuarded { get; init; }

    /// <summary>Node unreadable (bridges or zones): the reason.</summary>
    public string? Error { get; init; }
}

/// <summary>Interface of a node and its address ("vmbr0", "10.0.0.1/24").</summary>
public sealed record SdnNodeNetwork(string Iface, string Cidr);

/// <summary>SDN page of a datacenter: zones, VNets, subnets, pending changes, nodes and what prevents applying.</summary>
public sealed record SdnPageDto
{
    public required DatacenterRef Datacenter { get; init; }
    /// <summary>Declared IPAMs and DNS servers (/cluster/sdn/ipams, /cluster/sdn/dns), for the options of a zone.</summary>
    public IReadOnlyList<string> Ipams { get; init; } = [];

    public IReadOnlyList<string> DnsServers { get; init; } = [];
    public IReadOnlyList<SdnZoneDto> Zones { get; init; } = [];
    public IReadOnlyList<SdnVnetDto> Vnets { get; init; } = [];
    public IReadOnlyList<SdnSubnetDto> Subnets { get; init; } = [];
    public IReadOnlyList<SdnNodeDto> Nodes { get; init; } = [];

    /// <summary>SDN unreadable (datacenter unreachable, rights, SDN absent): the reason.</summary>
    public string? Error { get; init; }

    /// <summary>SDN job in progress on this datacenter (Apply, New VNet).</summary>
    public string? RunningJobId { get; init; }

    public string? RunningJobTitle { get; init; }

    /// <summary>"Align names" or maintenance in progress on this datacenter: the SDN is not applied over it.</summary>
    public string? NetworkJobTitle { get; init; }

    public DateTimeOffset CheckedAt { get; init; }

    /// <summary>
    ///     No zone or VNet read and the token does not have SDN.Audit: Proxmox returns empty lists without an error, the page says "SDN.Audit
    ///     right missing" rather than "0 VNet".
    /// </summary>
    public bool AuditMissing { get; init; }

    /// <summary>The token does not have SDN.Allocate: it reads the SDN but cannot create anything in it; "New VNet" and the menus are greyed out.</summary>
    public bool AllocateMissing { get; init; }
}

/// <summary>Create or edit a zone (name and type fixed at creation).</summary>
public sealed record SdnZoneRequest
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "vlan";
    public string? Bridge { get; init; }
    public string? Peers { get; init; }
    public int? Mtu { get; init; }
    /// <summary>QinQ: service VLAN (outer, 1 to 4094).</summary>
    public int? Tag { get; init; }

    /// <summary>QinQ: protocol of the service VLAN, "802.1q" or "802.1ad"; null: 802.1q (Proxmox default).</summary>
    public string? VlanProtocol { get; init; }

    /// <summary>Nodes where the zone exists; empty: all.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>IPAM of the zone ("pve" by default), DNS server, reverse DNS and DNS zone; null: none.</summary>
    public string? Ipam { get; init; }

    public string? Dns { get; init; }
    public string? ReverseDns { get; init; }
    public string? DnsZone { get; init; }

    public bool Dhcp { get; init; }
}

/// <summary>Create or edit a VNet (name fixed at creation).</summary>
public sealed record SdnVnetRequest
{
    public string Name { get; init; } = "";
    public string Zone { get; init; } = "";
    public int? Tag { get; init; }
    public string? Alias { get; init; }
}

/// <summary>Create or edit a subnet (CIDR fixed at creation).</summary>
public sealed record SdnSubnetRequest
{
    public string Cidr { get; init; } = "";
    public string? Gateway { get; init; }
    public bool Snat { get; init; }
    public string? DhcpStart { get; init; }
    public string? DhcpEnd { get; init; }
}

/// <summary>"Apply" of the SDN: fingerprint of the pending changes shown (<c>SdnRules.PendingFingerprint</c>); null: not compared.</summary>
public sealed record SdnApplyRequest
{
    public string? Shown { get; init; }
}

/// <summary>Delete an SDN object: its name retyped (checked again by the API).</summary>
public sealed record SdnDeleteRequest
{
    public string Confirm { get; init; } = "";
}

/// <summary>
///     "New VNet": in one window, the zone (existing <see cref="Zone" />, or <see cref="NewZone" /> created),
///     the VNet, its mandatory subnet, then applied to all nodes (one job). The host network is never touched: a new zone
///     uses a bridge already present on all nodes.
/// </summary>
public sealed record SdnNewVnetRequest
{
    /// <summary>Existing zone; ignored if <see cref="NewZone" /> is given.</summary>
    public string? Zone { get; init; }

    /// <summary>Zone to create first (name, type vlan, simple or vxlan, bridge or peers).</summary>
    public SdnZoneRequest? NewZone { get; init; }

    public string Vnet { get; init; } = "";

    /// <summary>VNet already created ("Add a subnet" on a VNet that has none): only the subnet is created, then applied.</summary>
    public bool ExistingVnet { get; init; }

    /// <summary>VLAN (vlan zone) or VXLAN number; none in a simple zone.</summary>
    public int? Tag { get; init; }

    public string? Alias { get; init; }

    /// <summary>Network of the subnet ("10.0.140.0/24"), required.</summary>
    public string Cidr { get; init; } = "";

    public string? Gateway { get; init; }

    /// <summary>Plage DHCP (zone simple seulement).</summary>
    public string? DhcpStart { get; init; }

    public string? DhcpEnd { get; init; }
}
