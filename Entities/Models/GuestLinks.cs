namespace Entities.Models;

/// <summary>
///     Who saw a link: the VM (open connection), Docker (network of a project) or a firewall (current connection). The Proxmox firewall and
///     the reverse proxies do not see links: they are read to judge and name those of the others ("Seen by" bar only).
/// </summary>
public enum LinkSource
{
    Vm,
    Docker,
    Firewall,
    ProxmoxFirewall,
    ReverseProxy
}

/// <summary>Verdict of the Proxmox firewall on a link: unknown (not read), allowed, blocked, or no rule (firewall off, nothing is filtered).</summary>
public enum LinkVerdict
{
    Unknown,
    Allowed,
    Blocked,
    NoRule
}

/// <summary>
///     What decides the verdict: a rule, the policy (inbound of the target, outbound of the source), the datacenter or VM firewall being off,
///     no card with "firewall" ticked, or a missing reading.
/// </summary>
public enum LinkVerdictReason
{
    Rule,
    Policy,
    DatacenterOff,
    GuestOff,
    NicOff,
    Unread
}

/// <summary>A rule against the link: the one that applies, or why it does not count.</summary>
public enum LinkRuleMatch
{
    Applies,
    OtherPort,
    OtherSource,
    OtherDest,
    Disabled,

    /// <summary>Source, destination, macro or port that cannot be read (missing list, unknown service name): the rest is not judged.</summary>
    Unreadable
}

/// <summary>Rule of the deciding VM firewall, in order, with what it does to the link.</summary>
public sealed record LinkRuleCheckDto
{
    /// <summary>Position of the rule in the VM (that of the "group" rule for a rule from a group).</summary>
    public int Pos { get; init; }

    /// <summary>Security group the rule comes from, otherwise null.</summary>
    public string? Group { get; init; }

    /// <summary>ACCEPT, DROP or REJECT.</summary>
    public string Action { get; init; } = "ACCEPT";

    /// <summary>Macro, otherwise "tcp 3000", "tcp", or empty: everything.</summary>
    public string What { get; init; } = "";

    /// <summary>Source as written ("+proxy", "172.21.0.0/24"), otherwise null: all (destination for an outbound rule).</summary>
    public string? Peer { get; init; }

    /// <summary>Addresses of the list or alias mentioned ("172.21.0.41 (traefik-01)"), otherwise null.</summary>
    public string? PeerDetail { get; init; }

    public string? Comment { get; init; }
    public LinkRuleMatch Match { get; init; }
}

/// <summary>
///     Proxmox firewall against a link: the verdict, the VM whose firewall decides (the target for inbound, or the source for outbound when
///     its outbound blocks), the rule or policy that applies, and the rules read in order up to it.
/// </summary>
public sealed record LinkFirewallDto
{
    public LinkVerdict Verdict { get; init; }
    public LinkVerdictReason Reason { get; init; }

    /// <summary>VM whose firewall decides.</summary>
    public string VmName { get; init; } = "";

    public string? DatacenterId { get; init; }
    public int? VmId { get; init; }

    /// <summary>True: the outbound of the source decides; false: the inbound of the target.</summary>
    public bool Outgoing { get; init; }

    /// <summary>Rule that applies (its position in the VM), otherwise null.</summary>
    public int? RulePos { get; init; }

    /// <summary>Security group of the rule that applies, otherwise null.</summary>
    public string? Group { get; init; }

    public bool? GuestEnabled { get; init; }
    public bool? DatacenterEnabled { get; init; }
    public string PolicyIn { get; init; } = "DROP";
    public string PolicyOut { get; init; } = "ACCEPT";

    /// <summary>Rules of the judged direction, in order, up to the one that applies (all of them if the policy decides).</summary>
    public IReadOnlyList<LinkRuleCheckDto> Rules { get; init; } = [];
}

/// <summary>Site of a reverse proxy (public name → VM:port), the proxy that serves it, and the firewall of the target VM against the proxy.</summary>
public sealed record LinkSiteDto
{
    public required ReverseProxySiteDto Site { get; init; }
    public string ProxyName { get; init; } = "";
    public ReverseProxyKind ProxyKind { get; init; }

    /// <summary>Certificates requested from Let's Encrypt by the proxy.</summary>
    public bool LetsEncrypt { get; init; }

    /// <summary>Target VM (box of the diagram), otherwise null.</summary>
    public LinkEndDto? Target { get; init; }

    /// <summary>Firewall of the target VM against the proxy ("Published sites" table), null on the line of a link.</summary>
    public LinkFirewallDto? Firewall { get; init; }
}

/// <summary>Reverse proxy recognized in the diagram: its box (endpoint key), its name and the number of its sites.</summary>
public sealed record LinkProxyBoxDto(string Key, string Name, int Sites);

/// <summary>Nature of a link endpoint: a VM, the Internet, a named address (Settings, or wilco's), or a plain address.</summary>
public enum LinkEndKind
{
    Vm,
    Internet,
    Named,
    Address
}

/// <summary>A link endpoint: VM (datacenter, number), container if any, name shown, address.</summary>
public sealed record LinkEndDto
{
    public LinkEndKind Kind { get; init; }
    public string? DatacenterId { get; init; }
    public int? VmId { get; init; }

    /// <summary>Name shown: VM, "Internet", name given in the Settings, otherwise the address.</summary>
    public string Name { get; init; } = "";

    /// <summary>Docker container of the VM, otherwise null.</summary>
    public string? Container { get; init; }

    public string? Address { get; init; }

    /// <summary>The server that hosts wilco (address forced or read with the SSH key): its address is shown under its name.</summary>
    public bool IsWilco { get; init; }

    /// <summary>Key of the endpoint (VM and container, or address): box of the diagram.</summary>
    public string Key => Kind == LinkEndKind.Vm ? $"{DatacenterId}/{VmId}/{Container}" : $"{Kind}/{Address}/{Container}";
}

/// <summary>A link: who uses which service of whom, seen by whom, and when for the last time.</summary>
public sealed record GuestLinkDto
{
    public LinkEndDto From { get; init; } = new();
    public LinkEndDto To { get; init; } = new();
    public int Port { get; init; }

    /// <summary>Target service ("PostgreSQL", "nginx"), from the services read on the target or the port.</summary>
    public string Service { get; init; } = "";

    /// <summary>Family of the target service (place in the diagram, colour).</summary>
    public GuestServiceFamily Family { get; init; } = GuestServiceFamily.Other;

    /// <summary>Database used ("crm"), otherwise null.</summary>
    public string? Database { get; init; }

    public LinkSource Source { get; init; }

    /// <summary>Firewall that saw it (its name), otherwise null.</summary>
    public string? SourceName { get; init; }

    /// <summary>Port seen before address translation ("443" for NAT 443 → 80), otherwise null.</summary>
    public int? NatPort { get; init; }

    /// <summary>All the sources that saw it ("VM", "Docker", firewall name).</summary>
    public IReadOnlyList<string> SeenBy { get; init; } = [];

    public DateTimeOffset LastSeen { get; init; }

    /// <summary>Proxmox firewall against the link, null: not read ("Seen by" bar: to authorize, not read yet).</summary>
    public LinkFirewallDto? Firewall { get; init; }

    /// <summary>Site published by the proxy that makes this link (proxy → VM:port), otherwise null.</summary>
    public LinkSiteDto? Published { get; init; }
}

/// <summary>A source of the links and its state: VMs read, Docker, or a firewall (read at, count, reason for a failure).</summary>
public sealed record LinkSourceDto
{
    public LinkSource Kind { get; init; }
    public string Name { get; init; } = "";
    public int Count { get; init; }
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Reading refused or failed: the reason, otherwise null.</summary>
    public string? Problem { get; init; }

    /// <summary>The firewall account does not have the right to read the connections: "to authorize".</summary>
    public bool NeedsRight { get; init; }

    /// <summary>Nothing to read: Proxmox firewall not read yet, no reverse proxy declared.</summary>
    public bool Missing { get; init; }
}

/// <summary>Links seen within the expiry delay of the Settings, and their sources.</summary>
public sealed record LinksDto
{
    public IReadOnlyList<GuestLinkDto> Links { get; init; } = [];
    public IReadOnlyList<LinkSourceDto> Sources { get; init; } = [];

    /// <summary>Delay after which a link not seen again is forgotten, in days.</summary>
    public int ForgetDays { get; init; } = 7;

    /// <summary>Sites of the reverse proxies read, cross-checked with the firewall of the target VM ("Published sites" table).</summary>
    public IReadOnlyList<LinkSiteDto> Sites { get; init; } = [];

    /// <summary>Boxes of the diagram recognized as a reverse proxy ("reverse proxy · 4 sites").</summary>
    public IReadOnlyList<LinkProxyBoxDto> Proxies { get; init; } = [];
}
