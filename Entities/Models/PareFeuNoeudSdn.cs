namespace Entities.Models;

/// <summary>Firewall options of a node (Firewall tab of the node): enabled, nftables, log levels.</summary>
public sealed record NodeFirewallOptionsRequest
{
    public bool Enabled { get; init; }
    public bool Nftables { get; init; }
    public string LogLevelIn { get; init; } = "nolog";
    public string LogLevelOut { get; init; } = "nolog";
}

/// <summary>Firewall options of a VM ("Firewall options" card): policies, MAC and IP filters, log.</summary>
public sealed record GuestFirewallOptionsRequest
{
    public bool Enabled { get; init; }
    public string PolicyIn { get; init; } = "DROP";
    public string PolicyOut { get; init; } = "ACCEPT";
    public bool MacFilter { get; init; } = true;
    public bool IpFilter { get; init; }
    public string LogLevelIn { get; init; } = "nolog";
    public string LogLevelOut { get; init; } = "nolog";
}

/// <summary>Firewall options of a VNet: enabled, forward policy, forward log.</summary>
public sealed record VnetFirewallOptionsRequest
{
    public bool Enabled { get; init; }
    public string PolicyForward { get; init; } = "ACCEPT";
    public string LogLevelForward { get; init; } = "nolog";
}

/// <summary>Security group of the datacenter: name (fixed once created) and comment.</summary>
public sealed record FirewallGroupRequest
{
    public string Name { get; init; } = "";
    public string? Comment { get; init; }
}

/// <summary>Where a security group is referenced: datacenter rules (positions), nodes, VMs and containers (names).</summary>
public sealed record FirewallGroupUsageDto
{
    public required string Group { get; init; }
    public IReadOnlyList<int> DatacenterRules { get; init; } = [];
    public IReadOnlyList<string> Nodes { get; init; } = [];
    public IReadOnlyList<string> Guests { get; init; } = [];

    /// <summary>Some VMs could not be read: the count may be below the real one.</summary>
    public bool Partial { get; init; }

    /// <summary>A node firewall is unreadable (it could reference the group): group read-only, with this reason.</summary>
    public string? ReadOnly { get; init; }

    public bool Used => DatacenterRules.Count > 0 || Nodes.Count > 0 || Guests.Count > 0;
}

/// <summary>A line of the firewall log (node or VM), read and split; Raw: the line as Proxmox gives it.</summary>
public sealed record FirewallLogLineDto
{
    public int N { get; init; }
    public string? Time { get; init; }
    public string? Action { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Proto { get; init; }
    public required string Raw { get; init; }
}

/// <summary>Address in the IPAM of a VNet: reserved by hand, used by a VM, or gateway of the subnet.</summary>
public sealed record SdnIpDto
{
    public required string Ip { get; init; }
    public string? Subnet { get; init; }
    public string? Mac { get; init; }
    public string? Hostname { get; init; }
    public int? VmId { get; init; }
    public bool Gateway { get; init; }

    /// <summary>Can be released: reserved by hand (neither a gateway nor a VM).</summary>
    public bool Releasable => !Gateway && VmId is null;
}

/// <summary>Addresses of a VNet ("VNet addresses" window): IPAM of its zone, subnets, addresses, first free one.</summary>
public sealed record SdnVnetIpsDto
{
    public required string Vnet { get; init; }
    public string Zone { get; init; } = "";
    public string? Ipam { get; init; }
    public IReadOnlyList<SdnSubnetDto> Subnets { get; init; } = [];
    public IReadOnlyList<SdnIpDto> Ips { get; init; } = [];

    /// <summary>First free address proposed (null: no IPv4 subnet, or full).</summary>
    public string? FirstFree { get; init; }

    /// <summary>IPAM unreadable or not supported (other than the Proxmox one): the reason, the list is then empty.</summary>
    public string? Error { get; init; }

    /// <summary>
    ///     Zone without DHCP: GET cluster/sdn/ipams/pve/status lists none of its addresses (not even the gateway); a reservation is
    ///     kept there by Proxmox but invisible, and is then released by typing its address.
    /// </summary>
    public bool Unlisted { get; init; }
}

/// <summary>Reserve or release an address in the IPAM of a VNet: address, optional MAC.</summary>
public sealed record SdnIpRequest
{
    public string Ip { get; init; } = "";
    public string? Mac { get; init; }
}
