namespace Entities.Models;

/// <summary>
///     Datacenter firewall (Firewall tab of the page): options, rules in order, address lists (ipset), aliases, security
///     groups (read), and wilco's access to the nodes (interface 8006, SSH 22) as the rules leave it.
/// </summary>
public sealed record ClusterFirewallDto
{
    public required DatacenterRef Datacenter { get; init; }
    public bool Enabled { get; init; }

    /// <summary>Number of the modification just made (toast), null for a simple read.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Input policy (DROP by default in Proxmox), output policy (ACCEPT by default).</summary>
    public string PolicyIn { get; init; } = "DROP";

    public string PolicyOut { get; init; } = "ACCEPT";
    public IReadOnlyList<FirewallRuleDto> Rules { get; init; } = [];
    public IReadOnlyList<FirewallIpSetDto> IpSets { get; init; } = [];
    public IReadOnlyList<FirewallAliasDto> Aliases { get; init; } = [];
    public IReadOnlyList<FirewallGroupDto> Groups { get; init; } = [];

    /// <summary>wilco's access to the nodes according to the rules, if it enabled the firewall as is.</summary>
    public required FirewallAccessDto Access { get; init; }

    /// <summary>
    ///     Version of the firewall read with the list (Proxmox "digest"): sent back to modify or delete a rule, which is designated only by
    ///     its position; if the list has changed in the meantime, the modification is refused.
    /// </summary>
    public string? Digest { get; init; }

    /// <summary>Cluster network that Proxmox automatically opens to the interface and to SSH ("local_network"); null: unknown.</summary>
    public string? LocalNetwork { get; init; }

    /// <summary>Ceph is running and no rule opens it from the cluster network: a DROP input policy would cut it between the nodes.</summary>
    public bool CephRuleMissing { get; init; }

    /// <summary>Macros read from this Proxmox (cluster/firewall/macros), otherwise the default Proxmox VE list.</summary>
    public IReadOnlyList<string> Macros { get; init; } = Validation.FirewallMacros.Names;

    /// <summary>
    ///     Firewall of a node (Firewall tab of the node): its rules, its activation and its options; policies, lists, aliases and
    ///     groups remain those of the datacenter (Proxmox has no policy specific to a node). Null: the datacenter.
    /// </summary>
    public string? Node { get; init; }

    /// <summary>Firewall of a VNet (SDN): forward rules and forward policy. Null: the datacenter.</summary>
    public string? Vnet { get; init; }

    /// <summary>Node or VNet: datacenter firewall enabled (when off, nothing is filtered); null for the datacenter itself.</summary>
    public bool? DatacenterEnabled { get; init; }

    /// <summary>Node: positions of the rules that keep wilco's access (8006, 22); they can be neither deleted nor disabled.</summary>
    public IReadOnlyList<int> ProtectedRules { get; init; } = [];

    /// <summary>Node: nftables protection (new implementation of the Proxmox firewall).</summary>
    public bool Nftables { get; init; }

    /// <summary>Node: log level for input and output ("nolog": none).</summary>
    public string LogLevelIn { get; init; } = "nolog";

    public string LogLevelOut { get; init; } = "nolog";

    /// <summary>VNet: forward policy (ACCEPT by default) and forward log level.</summary>
    public string PolicyForward { get; init; } = "ACCEPT";

    public string LogLevelForward { get; init; } = "nolog";

    /// <summary>
    ///     Datacenter or node: reason why no modification is possible (automatic rollback of the firewall impossible to
    ///     set up: maintenance key missing, node without the key, script too old); null: can be modified. The buttons are greyed out with it.
    /// </summary>
    public string? WriteBlocked { get; init; }
}

/// <summary>wilco's access to the nodes: its address as seen from the nodes, the interface (8006) and SSH (22) allowed or not.</summary>
public sealed record FirewallAccessDto
{
    /// <summary>wilco's address as seen from the nodes (Settings, otherwise read through the SSH key); null: unknown.</summary>
    public string? WilcoAddress { get; init; }

    public bool Gui { get; init; }
    public bool Ssh { get; init; }

    /// <summary>Whether the two access rules are missing (either one): "Add the access rules" is offered.</summary>
    public bool Missing => !Gui || !Ssh;
}

/// <summary>Rule of the datacenter firewall (GET /cluster/firewall/rules), at its position.</summary>
public sealed record FirewallRuleDto
{
    public int Pos { get; init; }

    /// <summary>in, out or group (action = name of the group).</summary>
    public string Type { get; init; } = "in";

    /// <summary>ACCEPT, DROP, REJECT, or the name of a security group.</summary>
    public string Action { get; init; } = "ACCEPT";

    public bool Enabled { get; init; }
    public string? Macro { get; init; }
    public string? Source { get; init; }
    public string? Dest { get; init; }
    public string? Proto { get; init; }
    public string? Dport { get; init; }
    public string? Sport { get; init; }
    public string? Iface { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Rule added or modified; <see cref="MoveTo" />: new position (modification only).</summary>
public sealed record FirewallRuleRequest
{
    /// <summary>Direction (in, out, group, forward) and action: without a default value, an empty rule "{}" is refused instead of becoming "in ACCEPT any".</summary>
    public string Type { get; init; } = "";
    public string Action { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public string? Macro { get; init; }
    public string? Source { get; init; }
    public string? Dest { get; init; }
    public string? Proto { get; init; }
    public string? Dport { get; init; }
    public string? Iface { get; init; }
    public string? Comment { get; init; }
    public int? MoveTo { get; init; }

    /// <summary>Version read with the list (<see cref="ClusterFirewallDto.Digest" />), for a modification: refused if the list has changed.</summary>
    public string? Digest { get; init; }
}

/// <summary>Options of the datacenter firewall: enabled, input and output policies.</summary>
public sealed record FirewallOptionsRequest
{
    public bool Enabled { get; init; }
    public string PolicyIn { get; init; } = "DROP";
    public string PolicyOut { get; init; } = "ACCEPT";
}

/// <summary>Address list (ipset) and its entries.</summary>
public sealed record FirewallIpSetDto
{
    public required string Name { get; init; }
    public string? Comment { get; init; }
    public IReadOnlyList<FirewallIpSetEntryDto> Entries { get; init; } = [];
}

/// <summary>Entry of an address list: address or network, excluded ("nomatch") or not.</summary>
public sealed record FirewallIpSetEntryDto
{
    public required string Cidr { get; init; }
    public string? Comment { get; init; }
    public bool NoMatch { get; init; }
}

/// <summary>New address list.</summary>
public sealed record FirewallIpSetRequest
{
    public string Name { get; init; } = "";
    public string? Comment { get; init; }
}

/// <summary>Entry added to an address list.</summary>
public sealed record FirewallIpSetEntryRequest
{
    public string Cidr { get; init; } = "";
    public string? Comment { get; init; }
    public bool NoMatch { get; init; }
}

/// <summary>Alias: a name for an address or a network.</summary>
public sealed record FirewallAliasDto
{
    public required string Name { get; init; }
    public required string Cidr { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Alias added or modified (the name does not change on modification).</summary>
public sealed record FirewallAliasRequest
{
    public string Name { get; init; } = "";
    public string Cidr { get; init; } = "";
    public string? Comment { get; init; }
}

/// <summary>Security group (read): name, comment, its rules in order.</summary>
public sealed record FirewallGroupDto
{
    public required string Name { get; init; }
    public string? Comment { get; init; }
    public int RuleCount { get; init; }
    public IReadOnlyList<FirewallRuleDto> Rules { get; init; } = [];
}

/// <summary>Firewall of a VM or a container (Firewall tab of the page): enabled or not, policies, rules.</summary>
public sealed record GuestFirewallDto
{
    public bool Enabled { get; init; }

    /// <summary>Input policy (DROP by default in Proxmox: enabling without a rule cuts everything that comes in).</summary>
    public string PolicyIn { get; init; } = "DROP";

    public string PolicyOut { get; init; } = "ACCEPT";
    public IReadOnlyList<FirewallRuleDto> Rules { get; init; } = [];

    /// <summary>Version read with the list: sent back to modify or delete a rule designated by its position (refused if it has changed).</summary>
    public string? Digest { get; init; }

    /// <summary>
    ///     Datacenter firewall enabled (null: unreadable). When off, Proxmox applies no rule, those of the VMs included: the firewall of
    ///     the VM, even if enabled, then has no effect.
    /// </summary>
    public bool? DatacenterEnabled { get; init; }

    /// <summary>Macros read from this Proxmox (cluster/firewall/macros), otherwise the default Proxmox VE list.</summary>
    public IReadOnlyList<string> Macros { get; init; } = Validation.FirewallMacros.Names;

    /// <summary>Aliases known to the VM (its own and those of the datacenter): a named source must be one of them; null: unreadable, nothing is checked.</summary>
    public IReadOnlyList<string>? Aliases { get; init; }

    /// <summary>IPSets known to the VM (its own and those of the datacenter): a "+name" source must be one of them; null: unreadable, nothing is checked.</summary>
    public IReadOnlyList<string>? IpSets { get; init; }

    /// <summary>MAC filter (on by default in Proxmox), IP filter (off by default), log levels.</summary>
    public bool MacFilter { get; init; } = true;

    public bool IpFilter { get; init; }
    public string LogLevelIn { get; init; } = "nolog";
    public string LogLevelOut { get; init; } = "nolog";
}

/// <summary>Enable or disable the firewall of a VM.</summary>
public sealed record GuestFirewallEnableRequest
{
    public bool Enabled { get; init; }
}
