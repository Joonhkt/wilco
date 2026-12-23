namespace Entities.Models;

// ============================================================================ firewalls: access entered on the card of its gateway

/// <summary>Firewall whose IPsec tunnels are read by the Network report.</summary>
public enum FirewallKind
{
    /// <summary>pfSense: REST API (pfSense-pkg-RESTAPI package, or pfSense Plus), otherwise SSH (swanctl).</summary>
    PfSense,

    /// <summary>Stormshield SNS: its HTTPS API (MONITOR GETSPD and MONITOR GETSA commands).</summary>
    Stormshield,

    /// <summary>strongSwan (Shorewall, Linux): SSH, swanctl --list-sas, otherwise ipsec statusall.</summary>
    StrongSwan
}

/// <summary>How the firewall is read.</summary>
public enum FirewallAccessMode
{
    /// <summary>REST API of the appliance, with its key (or account) kept encrypted.</summary>
    Api,

    /// <summary>SSH with wilco's SSH key (Integrations › Proxmox nodes › Maintenance SSH key), on a read-only account.</summary>
    Ssh
}

/// <summary>State of a tunnel (or of one of its connected networks) read from a firewall or by UniFi.</summary>
public enum TunnelState
{
    /// <summary>Established (IKE established, networks installed).</summary>
    Up,

    /// <summary>Negotiating (IKE in progress, networks not installed yet).</summary>
    Connecting,

    /// <summary>Configured on the firewall but not established.</summary>
    Down,

    /// <summary>Configured, state not read.</summary>
    Unknown
}

/// <summary>Networks connected by a tunnel (child SA, phase 2) and their state.</summary>
public sealed record TunnelChildReading
{
    public string? Name { get; init; }
    public IReadOnlyList<string> LocalNetworks { get; init; } = [];
    public IReadOnlyList<string> RemoteNetworks { get; init; } = [];
    public TunnelState State { get; init; }
    public long? BytesIn { get; init; }
    public long? BytesOut { get; init; }
}

/// <summary>IPsec tunnel as read: ends, state, connected networks, bytes and last activity if the appliance provides them.</summary>
public sealed record TunnelReading
{
    /// <summary>Name of the connection on the appliance (con1, metz-paris…).</summary>
    public required string Name { get; init; }

    /// <summary>Description given on the appliance (pfSense: "descr" of phase 1).</summary>
    public string? Description { get; init; }

    public string? LocalAddress { get; init; }
    public string? RemoteAddress { get; init; }
    public TunnelState State { get; init; }
    public IReadOnlyList<TunnelChildReading> Children { get; init; } = [];
    public long? BytesIn { get; init; }
    public long? BytesOut { get; init; }

    /// <summary>Established for, in seconds (null: unknown or not established).</summary>
    public long? EstablishedSeconds { get; init; }

    /// <summary>Dernier paquet, il y a tant de secondes (null : inconnu).</summary>
    public long? IdleSeconds { get; init; }
}

/// <summary>Reading of a firewall's tunnels: what was read, by what means, or why nothing was.</summary>
public sealed record FirewallReadingDto
{
    public required string FirewallId { get; init; }
    public DateTimeOffset ReadAt { get; init; }

    /// <summary>"pfSense REST API", "swanctl --list-sas, through SSH"…</summary>
    public string? Method { get; init; }

    public string? Error { get; init; }
    public IReadOnlyList<TunnelReading> Tunnels { get; init; } = [];
}

/// <summary>Access to a firewall (without its secret: only <see cref="HasSecret" /> leaves the API).</summary>
public sealed record NetworkFirewallDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Gateway of the diagram whose firewall it is.</summary>
    public required string GatewayIp { get; init; }

    public FirewallKind Kind { get; init; }
    public FirewallAccessMode Mode { get; init; }

    /// <summary>API URL (https://fw:443) or SSH host.</summary>
    public required string Address { get; init; }

    /// <summary>Port SSH (null : 22).</summary>
    public int? Port { get; init; }

    /// <summary>SSH account, or Stormshield API account.</summary>
    public string? Username { get; init; }

    /// <summary>An API key (pfSense) or a password (Stormshield) is stored, encrypted.</summary>
    public bool HasSecret { get; init; }

    public bool SkipTlsVerification { get; init; }

    /// <summary>Fingerprint of the SSH host key remembered at the first read, required afterwards.</summary>
    public string? HostKey { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Input of a firewall access; empty secret: the stored one is kept (if the address does not change).</summary>
public sealed record NetworkFirewallRequest
{
    public string Name { get; init; } = "";
    public string GatewayIp { get; init; } = "";
    public FirewallKind Kind { get; init; } = FirewallKind.PfSense;
    public FirewallAccessMode Mode { get; init; } = FirewallAccessMode.Api;
    public string Address { get; init; } = "";
    public int? Port { get; init; }
    public string? Username { get; init; }
    public string? Secret { get; init; }
    public bool SkipTlsVerification { get; init; }

    public override string ToString() =>
        $"{nameof(NetworkFirewallRequest)} {{ Name = {Name}, GatewayIp = {GatewayIp}, Kind = {Kind}, Mode = {Mode}, Address = {Address}, Port = {Port}, " +
        $"Username = {Username}, Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")}, SkipTlsVerification = {SkipTlsVerification} }}";
}

/// <summary>Result of "Read now" on a firewall or a UniFi controller.</summary>
public sealed record NetworkAccessTestDto
{
    public bool Success { get; init; }
    public required string Message { get; init; }
}

// ============================================================================ UniFi

public enum UnifiDeviceKind
{
    Gateway,
    Switch,
    AccessPoint,
    Other
}

/// <summary>UniFi device: gateway, switch, access point.</summary>
public sealed record UnifiDeviceReading
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Model { get; init; }
    public UnifiDeviceKind Kind { get; init; }
    public string? Ip { get; init; }
    public string? Mac { get; init; }
    public bool Online { get; init; }

    /// <summary>State as read (ONLINE, OFFLINE, UPDATING…).</summary>
    public string? State { get; init; }

    public string? Version { get; init; }
}

/// <summary>Client seen by UniFi: address, card, device and port it is connected to.</summary>
public sealed record UnifiClientReading
{
    public required string Mac { get; init; }
    public string? Ip { get; init; }
    public string? Name { get; init; }
    public bool Wired { get; init; } = true;
    public string? UplinkDeviceId { get; init; }

    /// <summary>MAC of the switch (classic API "sw_mac"), when the device is only known by it.</summary>
    public string? UplinkMac { get; init; }

    public int? Port { get; init; }
}

/// <summary>Network of a UniFi site ("ip_subnet": address of the UniFi gateway and mask).</summary>
public sealed record UnifiNetworkReading(string Name, string Subnet, int? Vlan);

/// <summary>Reading of a UniFi controller: devices, clients, networks and site-to-site VPNs, or why nothing was read.</summary>
public sealed record UnifiReadingDto
{
    public required string ControllerId { get; init; }
    public DateTimeOffset ReadAt { get; init; }
    public string? Error { get; init; }

    /// <summary>Parties non lues (API classique absente…), dites telles quelles.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];

    public IReadOnlyList<UnifiDeviceReading> Devices { get; init; } = [];
    public IReadOnlyList<UnifiClientReading> Clients { get; init; } = [];
    public IReadOnlyList<UnifiNetworkReading> Networks { get; init; } = [];
    public IReadOnlyList<TunnelReading> Vpns { get; init; } = [];
}

/// <summary>UniFi controller (without its key: only <see cref="HasApiKey" /> leaves the API).</summary>
public sealed record NetworkUnifiControllerDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Url { get; init; }

    /// <summary>Site read ("default").</summary>
    public required string Site { get; init; }

    public bool HasApiKey { get; init; }
    public bool SkipTlsVerification { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Input of a UniFi controller; empty key: the stored one is kept (if the address does not change).</summary>
public sealed record NetworkUnifiRequest
{
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Site { get; init; } = "default";
    public string? ApiKey { get; init; }
    public bool SkipTlsVerification { get; init; }

    public override string ToString() =>
        $"{nameof(NetworkUnifiRequest)} {{ Name = {Name}, Url = {Url}, Site = {Site}, ApiKey = {(string.IsNullOrEmpty(ApiKey) ? "(vide)" : "***")}, " +
        $"SkipTlsVerification = {SkipTlsVerification} }}";
}

// ============================================================================ rapport : tunnels lus, pare-feu, UniFi

/// <summary>State of a declared tunnel, matched with what the firewalls and UniFi say about it.</summary>
public enum NetworkTunnelStatus
{
    /// <summary>No firewall read carries it (no access, or failed read).</summary>
    Unread,

    Up,
    Connecting,

    /// <summary>Configured on a firewall that was read, but not established.</summary>
    Down,

    /// <summary>Absent from the firewall of one of its ends, although that firewall was read.</summary>
    Absent
}

/// <summary>A tunnel seen on a firewall or by UniFi.</summary>
public sealed record NetworkTunnelSightingDto
{
    /// <summary>Firewall (access identifier) or UniFi controller ("unifi:…").</summary>
    public required string SourceId { get; init; }

    public required string SourceName { get; init; }
    public string? Method { get; init; }
    public required TunnelReading Tunnel { get; init; }
}

/// <summary>Tunnel read from the firewalls (or by UniFi): declared (<see cref="DeclaredId" />) or not.</summary>
public sealed record NetworkObservedTunnelDto
{
    public required string Name { get; init; }
    public TunnelState State { get; init; }
    public IReadOnlyList<string> LocalNetworks { get; init; } = [];
    public IReadOnlyList<string> RemoteNetworks { get; init; } = [];
    public string? DatacenterA { get; init; }
    public string? DatacenterB { get; init; }

    /// <summary>Declared tunnel it is matched to; null: read but not declared.</summary>
    public string? DeclaredId { get; init; }

    public IReadOnlyList<NetworkTunnelSightingDto> Sightings { get; init; } = [];
}

/// <summary>Access to a firewall and its last read.</summary>
public sealed record NetworkFirewallStatusDto
{
    public required NetworkFirewallDto Access { get; init; }
    public DateTimeOffset? ReadAt { get; init; }
    public string? Method { get; init; }
    public string? Error { get; init; }
    public int Tunnels { get; init; }
    public int TunnelsUp { get; init; }
}

/// <summary>UniFi device in the report: its datacenter, the gateway of the diagram it is.</summary>
public sealed record NetworkUnifiDeviceDto
{
    public required UnifiDeviceReading Device { get; init; }
    public required string ControllerId { get; init; }
    public string? DatacenterId { get; init; }

    /// <summary>Gateway of the diagram it is (UniFi gateway matched to the default gateway).</summary>
    public string? GatewayIp { get; init; }

    /// <summary>Clients seen behind it.</summary>
    public int Clients { get; init; }
}

/// <summary>UniFi controller and its last read.</summary>
public sealed record NetworkUnifiStatusDto
{
    public required NetworkUnifiControllerDto Controller { get; init; }
    public DateTimeOffset? ReadAt { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<string> Unread { get; init; } = [];
    public int Devices { get; init; }
    public int Clients { get; init; }

    /// <summary>Clients matched to a host (node, PBS) or a VM of the report.</summary>
    public int Matched { get; init; }
}
