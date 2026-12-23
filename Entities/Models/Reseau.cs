namespace Entities.Models;

// ============================================================================ facts read (input of the NetworkReport core)

/// <summary>Kind of a host in the Network report.</summary>
public enum NetworkHostKind
{
    Node,
    Pbs
}

/// <summary>What a gateway is, in the order in which it is looked up.</summary>
public enum NetworkGatewayKind
{
    /// <summary>A known VM or container (address read by the agent or from the configuration).</summary>
    Vm,

    Node,
    Pbs,

    /// <summary>A device added by hand (firewall, router…).</summary>
    Device,

    /// <summary>A UniFi gateway read from a controller (address of the device, or gateway of a network of the site).</summary>
    Unifi,

    Unknown
}

/// <summary>Role of a device added by hand.</summary>
public enum NetworkDeviceRole
{
    Gateway,
    Firewall,
    Router,
    Switch
}

/// <summary>Level of a point of attention in the Network report.</summary>
public enum NetworkAttentionLevel
{
    Danger,
    Warning,
    Info
}

/// <summary>PVE firewall rule (datacenter or VM), as read (GET …/firewall/rules).</summary>
public sealed record NetworkFirewallRule
{
    /// <summary>in, out, group.</summary>
    public string Type { get; init; } = "in";

    /// <summary>ACCEPT, DROP, REJECT, or the name of a security group.</summary>
    public string Action { get; init; } = "";

    public bool Enabled { get; init; }
    public string? Source { get; init; }
    public string? Dest { get; init; }
    public string? Dport { get; init; }
    public string? Proto { get; init; }
    public string? Macro { get; init; }
    public string? Comment { get; init; }
    public int Pos { get; init; }

    /// <summary>Source port (rule limited to an origin port), otherwise null.</summary>
    public string? Sport { get; init; }

    /// <summary>Target card ("net0") for a VM rule, otherwise null: all.</summary>
    public string? Iface { get; init; }
}

/// <summary>Host read: node (its datacenter) or PBS (attached by the core), with its network interfaces.</summary>
public sealed record NetworkHostFacts
{
    public required string Name { get; init; }
    public NetworkHostKind Kind { get; init; }

    /// <summary>Datacenter of the node; null for a PBS.</summary>
    public string? DatacenterId { get; init; }

    /// <summary>Identifier of the PBS server (link to its page).</summary>
    public string? ServerId { get; init; }

    public bool Online { get; init; } = true;
    public string? Version { get; init; }
    public int Cores { get; init; }
    public long MemTotal { get; init; }
    public long StorageUsed { get; init; }
    public long StorageTotal { get; init; }

    /// <summary>Address known without reading the network: IP of the node in the cluster, or host of the PBS address.</summary>
    public string? ManagementIp { get; init; }

    public IReadOnlyList<NodeInterfaceDto> Interfaces { get; init; } = [];

    /// <summary>Network unreadable (node offline, missing right…).</summary>
    public string? Error { get; init; }
}

/// <summary>VM or container read: network cards, addresses, PVE firewall.</summary>
/// <summary>Known IP addresses of a VM (QEMU agent, interfaces of a container, configuration), for the inventory search.</summary>
public sealed record GuestIpsDto(int VmId, IReadOnlyList<string> Ips);

/// <summary>
///     VM without a QEMU agent (inventory filter), from the last read of the Network report: <paramref name="Gap" /> is
///     <see cref="Entities.Services.InventoryFigures.AgentOff" /> (option disabled) or <see cref="Entities.Services.InventoryFigures.AgentSilent" />
///     (not responding).
/// </summary>
public sealed record GuestAgentGapDto(int VmId, string Gap);

/// <summary>
///     A QEMU VM with regard to the guest agent ("Guest agent" tool), from the last read of the Network report:
///     <paramref name="Group" /> is <see cref="Entities.Services.GuestAgentTriageRules.Absent" /> (option disabled),
///     <see cref="Entities.Services.GuestAgentTriageRules.Silent" /> (enabled, not responding) or <see cref="Entities.Services.GuestAgentTriageRules.Stopped" />
///     (VM stopped: response unknown).
/// </summary>
public sealed record GuestAgentStateDto(int VmId, string Group);

/// <summary>Guest agent reading of a datacenter: the VMs to handle, the time of the read (Proxmox does not keep "last seen responding on…").</summary>
public sealed record GuestAgentTriageDto
{
    /// <summary>Time of the Network report read these states come from.</summary>
    public DateTimeOffset ReadAt { get; init; }

    /// <summary>Datacenter unreachable or unreadable: no state, the text says why.</summary>
    public string? Error { get; init; }

    public IReadOnlyList<GuestAgentStateDto> Guests { get; init; } = [];
}

/// <summary>Enable the "agent" option of several VMs of a datacenter ("Guest agent" tool: one job, one step per VM).</summary>
public sealed record BulkAgentRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
}

/// <summary>SDN VNets where a VM has a card (VNet filter of the inventory) and its MAC addresses, from the last read of the Network report.</summary>
public sealed record GuestVnetsDto(int VmId, IReadOnlyList<string> Vnets)
{
    /// <summary>MAC addresses of the VM's cards (inventory search).</summary>
    public IReadOnlyList<GuestMac> Macs { get; init; } = [];
}

/// <summary>MAC address of a card ("net0") of a VM.</summary>
public sealed record GuestMac(string Card, string Mac);

public sealed record NetworkGuestFacts
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public GuestType Type { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public bool Running { get; init; }
    public IReadOnlyList<string> Ips { get; init; } = [];

    /// <summary>Configuration unreadable: its addresses are unknown.</summary>
    public bool ConfigUnread { get; init; }

    /// <summary>"agent" option in the configuration of a QEMU VM (true: enabled); null for a container or an unreadable configuration.</summary>
    public bool? Agent { get; init; }

    /// <summary>VM running, option enabled, but the agent did not respond when the addresses were read.</summary>
    public bool AgentSilent { get; init; }

    /// <summary>Gateways declared in its configuration (cloud-init "gw=", card of a container "gw=").</summary>
    public IReadOnlyList<string> Gateways { get; init; } = [];

    public IReadOnlyList<GuestNetwork> Nics { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Firewall enabled in the VM options (null: not read).</summary>
    public bool? FirewallEnabled { get; init; }

    /// <summary>Inbound policy of the VM's firewall options (ACCEPT, DROP, REJECT); null: not read or default.</summary>
    public string? PolicyIn { get; init; }

    /// <summary>Outbound policy of the VM's firewall options; null: not read or default (ACCEPT).</summary>
    public string? PolicyOut { get; init; }

    public IReadOnlyList<NetworkFirewallRule> Rules { get; init; } = [];

    /// <summary>Aliases specific to the VM (GET …/firewall/aliases), read only if a rule references a name.</summary>
    public IReadOnlyList<FirewallAliasDto> FirewallAliases { get; init; } = [];

    /// <summary>Address lists specific to the VM (GET …/firewall/ipset), read only if a rule references a list.</summary>
    public IReadOnlyList<FirewallIpSetDto> FirewallIpSets { get; init; } = [];
}

/// <summary>PBS storage of a datacenter (GET /storage, type pbs).</summary>
public sealed record NetworkPbsStorage(string Id, string Server, int? Port, string? Datastore);

/// <summary>
///     SDN VNet (GET /cluster/sdn/vnets?pending=1): its VLAN number and its alias; <paramref name="NotApplied" />: created but SDN not
///     applied yet ("state" new), its bridge does not exist on the nodes yet. A VNet whose deletion is pending does not count as one.
/// </summary>
public sealed record NetworkVnet(string Name, string? Alias, int? Tag, string? Zone, bool NotApplied = false);

/// <summary>Subnet of an SDN VNet (GET /cluster/sdn/vnets/{vnet}/subnets): network and gateway.</summary>
public sealed record NetworkVnetSubnet(string Vnet, string Cidr, string? Gateway);

/// <summary>
///     Network of an SDN VNet inferred by the Network report (subnet, node interface, otherwise addresses of its VMs: <c>Guessed</c>), its
///     gateway and the number of VMs connected to its VLAN; Network null: no known network.
/// </summary>
public sealed record NetworkVnetNetwork(NetworkVnet Vnet, string? Network, bool Guessed, string? Gateway, int Guests);

/// <summary>SDN zone (GET /cluster/sdn/zones): the node bridge that carries its VNets (VLAN, QinQ zone).</summary>
public sealed record NetworkSdnZone(string Zone, string? Type, string? Bridge);

/// <summary>Hosted customers of the register: their datacenter, code and company name (VLAN names by VM prefix).</summary>
public sealed record NetworkClientRef(string DatacenterId, string Code, string Name);

/// <summary>Remote of a PBS (GET /config/remote): sync from another PBS.</summary>
public sealed record NetworkPbsRemote(string Name, string Host, int? Port);

/// <summary>Everything the report reads from a datacenter.</summary>
public sealed record NetworkDatacenterFacts
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Reachable { get; init; } = true;
    public string? Error { get; init; }
    public string? Version { get; init; }
    public IReadOnlyList<NetworkHostFacts> Nodes { get; init; } = [];
    public IReadOnlyList<NetworkGuestFacts> Guests { get; init; } = [];

    /// <summary>PVE firewall enabled at datacenter level (null: not read).</summary>
    public bool? FirewallEnabled { get; init; }

    public IReadOnlyList<NetworkFirewallRule> ClusterRules { get; init; } = [];

    /// <summary>Datacenter aliases (GET /cluster/firewall/aliases), read if its firewall is enabled.</summary>
    public IReadOnlyList<FirewallAliasDto> FirewallAliases { get; init; } = [];

    /// <summary>Datacenter address lists and their entries (GET /cluster/firewall/ipset), read if its firewall is enabled.</summary>
    public IReadOnlyList<FirewallIpSetDto> FirewallIpSets { get; init; } = [];

    /// <summary>Security groups and their rules (GET /cluster/firewall/groups), read if its firewall is enabled.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<NetworkFirewallRule>> FirewallGroups { get; init; } =
        new Dictionary<string, IReadOnlyList<NetworkFirewallRule>>(StringComparer.Ordinal);
    public IReadOnlyList<NetworkPbsStorage> PbsStorages { get; init; } = [];

    /// <summary>Network of the cluster migration setting ("migration" option, network=…), null: management network.</summary>
    public string? MigrationNetwork { get; init; }

    public IReadOnlyList<NetworkVnet> Vnets { get; init; } = [];
    public IReadOnlyList<NetworkVnetSubnet> Subnets { get; init; } = [];
    public IReadOnlyList<NetworkSdnZone> Zones { get; init; } = [];

    /// <summary>Parties non lues (droit manquant…), dites telles quelles.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>Everything the report reads from a PBS server.</summary>
public sealed record NetworkPbsFacts
{
    public required NetworkHostFacts Host { get; init; }
    public bool Reachable { get; init; } = true;
    public IReadOnlyList<NetworkPbsRemote> Remotes { get; init; } = [];
}

// ============================================================================ stored data (devices, tunnels, VLANs)

/// <summary>Device added by hand: gateway, firewall, router or switch that Proxmox does not see.</summary>
public sealed record NetworkDeviceDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Ip { get; init; }
    public NetworkDeviceRole Role { get; init; }
    public string? Description { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record NetworkDeviceRequest
{
    public string Name { get; init; } = "";
    public string Ip { get; init; } = "";
    public NetworkDeviceRole Role { get; init; } = NetworkDeviceRole.Gateway;
    public string? Description { get; init; }
}

/// <summary>IPsec VPN tunnel declared by hand: two ends and the networks it connects (state: V2).</summary>
public sealed record NetworkTunnelRecordDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string EndpointA { get; init; }
    public required string EndpointB { get; init; }
    public IReadOnlyList<string> NetworksA { get; init; } = [];
    public IReadOnlyList<string> NetworksB { get; init; } = [];
    public string? Notes { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record NetworkTunnelRequest
{
    public string Name { get; init; } = "";
    public string EndpointA { get; init; } = "";
    public string EndpointB { get; init; } = "";

    /// <summary>Networks on side A, in CIDR, separated by commas or spaces.</summary>
    public string NetworksA { get; init; } = "";

    public string NetworksB { get; init; } = "";
    public string? Notes { get; init; }
}

/// <summary>Name and color given by hand to a VLAN of a datacenter.</summary>
public sealed record NetworkVlanSettingDto(string DatacenterId, int Tag, string? Name, string? Color);

public sealed record NetworkVlanRequest
{
    public string? Name { get; init; }

    /// <summary>Color #RRGGBB; null: the one assigned automatically.</summary>
    public string? Color { get; init; }
}

// ============================================================================ report (output of the core)

/// <summary>What a gateway is, and what goes through it.</summary>
public sealed record NetworkGatewayDto
{
    public required string Ip { get; init; }
    public NetworkGatewayKind Kind { get; init; }

    /// <summary>Name: VM, node, PBS or device; null if unknown.</summary>
    public string? Name { get; init; }

    /// <summary>"VM 101 · on pve-02", "FortiGate 60F · firewall"…</summary>
    public string? Detail { get; init; }

    /// <summary>VM: its datacenter, its number and its node.</summary>
    public string? DatacenterId { get; init; }

    public int? VmId { get; init; }
    public string? Node { get; init; }
    public string? DeviceId { get; init; }
    public NetworkDeviceRole? Role { get; init; }

    /// <summary>Datacenters with hosts that go out through it.</summary>
    public IReadOnlyList<string> DatacenterIds { get; init; } = [];

    /// <summary>Hosts that go out through it.</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];

    /// <summary>Flows between datacenters that cross it: "→ Lyon 8007", "← Paris 8007".</summary>
    public IReadOnlyList<string> Badges { get; init; } = [];

    /// <summary>UniFi device it is: "UDM Pro · UniFi 4.0.6"; null: not seen by UniFi.</summary>
    public string? Unifi { get; init; }

    /// <summary>Firewall access entered on its card (tunnels read from it); null: none.</summary>
    public string? FirewallId { get; init; }
}

/// <summary>Row of the hosts table.</summary>
public sealed record NetworkHostDto
{
    public required string Name { get; init; }
    public NetworkHostKind Kind { get; init; }
    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }
    public string? ServerId { get; init; }
    public string? Ip { get; init; }

    /// <summary>Network of the outgoing interface, in CIDR (198.51.100.0/24).</summary>
    public string? Network { get; init; }

    public string? Interface { get; init; }
    public string? Gateway { get; init; }
    public NetworkGatewayKind? GatewayKind { get; init; }
    public string? Version { get; init; }
    public int Cores { get; init; }
    public long MemTotal { get; init; }
    public long StorageUsed { get; init; }
    public long StorageTotal { get; init; }

    /// <summary>Node that hosts a gateway VM.</summary>
    public bool CarriesGateway { get; init; }

    public string? Error { get; init; }

    /// <summary>Hops collected through the SSH key (nodes only); null: not collected yet.</summary>
    public NetworkRoutesDto? Routes { get; init; }

    /// <summary>UniFi port it is connected to: "usw-baie · port 3", "Wi-Fi · ap-bureau"; null: not seen by UniFi.</summary>
    public string? UnifiPort { get; init; }
}

/// <summary>Network of a datacenter on the diagram: a block of squares (main network, other network, off site).</summary>
public sealed record NetworkSegmentDto
{
    /// <summary>Title of the block (datacenter name for the main network).</summary>
    public required string Title { get; init; }

    public bool Main { get; init; }
    public string? Network { get; init; }
    public string? Interface { get; init; }
    public string? Gateway { get; init; }
    public NetworkGatewayKind? GatewayKind { get; init; }
    public IReadOnlyList<string> Hosts { get; init; } = [];
}

/// <summary>Column of a datacenter on the diagram: its main gateway, its networks, its VLANs.</summary>
public sealed record NetworkSiteDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Reachable { get; init; } = true;
    public string? Error { get; init; }
    public string? MainGateway { get; init; }
    public IReadOnlyList<NetworkSegmentDto> Segments { get; init; } = [];
}

/// <summary>Link between two datacenters: declared tunnel, or flows inferred from the configuration.</summary>
public sealed record NetworkLinkDto
{
    public required string FromId { get; init; }
    public required string ToId { get; init; }

    /// <summary>Tunnels declared between the two (names); empty: link inferred from the flows alone.</summary>
    public IReadOnlyList<string> Tunnels { get; init; } = [];

    /// <summary>Ports of the flows between the two.</summary>
    public IReadOnlyList<string> Ports { get; init; } = [];

    /// <summary>Worst state of the tunnels between the two (null: no tunnel, or none read).</summary>
    public NetworkTunnelStatus? Status { get; init; }
}

public sealed record NetworkAttentionDto
{
    public NetworkAttentionLevel Level { get; init; }
    public required string Title { get; init; }
    public required string Text { get; init; }
    public string? DatacenterId { get; init; }

    /// <summary>VM to open (gateway VM).</summary>
    public int? VmId { get; init; }

    /// <summary>Address to suggest in "Add a device".</summary>
    public string? AddDeviceIp { get; init; }
}

/// <summary>VM placed in a VLAN.</summary>
public sealed record NetworkGuestDto
{
    public int VmId { get; init; }
    public GuestType Type { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public string? Ip { get; init; }
    public bool Running { get; init; }

    /// <summary>PVE firewall actually active on its card (datacenter, VM and card).</summary>
    public bool Firewall { get; init; }

    /// <summary>Tags of the VM, joined ("prod · app").</summary>
    public string? Detail { get; init; }
}

/// <summary>VLAN of a datacenter (or cards without a VLAN on a bridge) and its VMs.</summary>
public sealed record NetworkVlanDto
{
    public required string DatacenterId { get; init; }

    /// <summary>VLAN number; null: cards without a VLAN.</summary>
    public int? Tag { get; init; }

    public string? Bridge { get; init; }

    /// <summary>SDN VNet of the zone (the one its VMs are connected to, otherwise the one with this number); null: none (count on a datacenter page).</summary>
    public string? Vnet { get; init; }

    public required string Name { get; init; }

    /// <summary>Where the name comes from: "manual", "client" (prefix of the VM names), "sdn" or null (default name).</summary>
    public string? NameSource { get; init; }

    public required string Color { get; init; }
    public bool CustomColor { get; init; }
    public string? Network { get; init; }

    /// <summary>Network inferred from the VM addresses (neither SDN subnet nor node interface).</summary>
    public bool NetworkGuessed { get; init; }

    /// <summary>Gateway of the VLAN: that of the SDN subnet, otherwise the one most declared by its VMs, otherwise that of a node interface.</summary>
    public string? Gateway { get; init; }

    /// <summary>What the gateway is, if known: "pfsense-lyon (VM 101)", "fw-paris (198.51.100.1)".</summary>
    public string? GatewayName { get; init; }

    /// <summary>Bridges its VMs go out through: "vnet20 → vmbr0" (SDN VNet and bridge of its zone), "vmbr0".</summary>
    public IReadOnlyList<string> Bridges { get; init; } = [];

    /// <summary>Summary of the PVE firewall of the zone: "80, 443 inbound", "3306 from back"…</summary>
    public required string Firewall { get; init; }

    public IReadOnlyList<NetworkGuestDto> Guests { get; init; } = [];
}

/// <summary>Open port inferred from the configuration, and where it leads.</summary>
public sealed record NetworkFlowDto
{
    public required string From { get; init; }
    public required string To { get; init; }
    public required string Port { get; init; }
    public required string Purpose { get; init; }

    /// <summary>How it is known.</summary>
    public required string Origin { get; init; }

    public string? FromDatacenterId { get; init; }
    public string? ToDatacenterId { get; init; }

    /// <summary>Target VM (inbound rule of a VM's PVE firewall), otherwise null: cross-checked with its services ("nobody listens").</summary>
    public int? ToVmId { get; init; }

    /// <summary>To check: sensitive port open to all sources.</summary>
    public bool ToCheck { get; init; }
}

/// <summary>Declared tunnel, with its recognized ends and the datacenters it connects.</summary>
public sealed record NetworkTunnelDto
{
    public required NetworkTunnelRecordDto Record { get; init; }
    public required string EndpointALabel { get; init; }
    public required string EndpointBLabel { get; init; }
    public string? DatacenterA { get; init; }
    public string? DatacenterB { get; init; }

    /// <summary>State matched with what the firewalls and UniFi say about it.</summary>
    public NetworkTunnelStatus Status { get; init; }

    /// <summary>Where the state comes from: "established on fw-lyon (pfSense REST API)", "absent from fw-metz", read error…</summary>
    public string? StatusDetail { get; init; }

    public IReadOnlyList<NetworkTunnelSightingDto> Sightings { get; init; } = [];
}

/// <summary>Security measures found.</summary>
public sealed record NetworkSecurityDto
{
    public int GuestsWithFirewall { get; init; }
    public int Guests { get; init; }
    public int Vlans { get; init; }
    public int Tunnels { get; init; }

    /// <summary>Datacenters whose PVE firewall is disabled at datacenter level.</summary>
    public IReadOnlyList<string> FirewallOff { get; init; } = [];
}

/// <summary>Network report (Reports › Network).</summary>
public sealed record NetworkReportDto
{
    public DateTimeOffset ReadAt { get; init; }
    public IReadOnlyList<NetworkSiteDto> Sites { get; init; } = [];
    public IReadOnlyList<NetworkHostDto> Hosts { get; init; } = [];
    public IReadOnlyList<NetworkGatewayDto> Gateways { get; init; } = [];
    public IReadOnlyList<NetworkLinkDto> Links { get; init; } = [];
    public IReadOnlyList<NetworkAttentionDto> Attention { get; init; } = [];
    public IReadOnlyList<NetworkVlanDto> Vlans { get; init; } = [];
    public IReadOnlyList<NetworkFlowDto> Flows { get; init; } = [];
    public IReadOnlyList<NetworkTunnelDto> Tunnels { get; init; } = [];
    public IReadOnlyList<NetworkDeviceDto> Devices { get; init; } = [];
    public NetworkSecurityDto Security { get; init; } = new();

    /// <summary>Hops from each datacenter to the gateways of the others and to the PBS servers (diagram).</summary>
    public IReadOnlyList<NetworkRouteSummaryDto> Routes { get; init; } = [];

    /// <summary>Last collection of the hops (null: never collected since startup).</summary>
    public DateTimeOffset? RoutesReadAt { get; init; }

    /// <summary>Firewall accesses and their last read.</summary>
    public IReadOnlyList<NetworkFirewallStatusDto> Firewalls { get; init; } = [];

    /// <summary>Tunnels read from the firewalls and by UniFi (matched to a declared tunnel or not).</summary>
    public IReadOnlyList<NetworkObservedTunnelDto> ObservedTunnels { get; init; } = [];

    public IReadOnlyList<NetworkUnifiStatusDto> UnifiControllers { get; init; } = [];
    public IReadOnlyList<NetworkUnifiDeviceDto> UnifiDevices { get; init; } = [];
}

// ============================================================================ search (report already built)

public enum NetworkSearchKind
{
    Guest,
    Node,
    Pbs,
    Device,
    Gateway,
    Vlan,
    Network,
    Tunnel,
    Unifi
}

/// <summary>Search result of the Network report: what is found, its address and where it is.</summary>
public sealed record NetworkSearchHit
{
    public NetworkSearchKind Kind { get; init; }
    public required string Name { get; init; }
    public string? Ip { get; init; }

    /// <summary>"Paris · dmz (VLAN 20) · vnet20 → vmbr0 · on pve-02".</summary>
    public string? Where { get; init; }

    public string? DatacenterId { get; init; }
    public int? VmId { get; init; }
    public GuestType? GuestType { get; init; }
    public string? ServerId { get; init; }

    /// <summary>VLAN zone of the diagram that shows it (VM, VLAN): <c>NetworkSearch.ZoneKey</c>.</summary>
    public string? Zone { get; init; }

    /// <summary>Found because the searched address is in its network, not by its text.</summary>
    public bool Contains { get; init; }
}
