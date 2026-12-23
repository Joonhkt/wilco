namespace Entities.Models;

/// <summary>
///     Home of the Reports page: one tile per report, taken from the last background read (never from a
///     read when the page opens). A null tile: report not read yet since startup.
/// </summary>
public sealed record ReportsSummaryDto
{
    /// <summary>Time of the oldest read served (shown once at the top), null if nothing has been read yet.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Datacenters the user can read in full: 0 (new installation), the tiles say "No datacenter", not "reading".</summary>
    public int Datacenters { get; init; }

    public CapacityTileDto? Capacity { get; init; }
    public UpdatesTileDto? Updates { get; init; }
    public CephTileDto? Ceph { get; init; }

    /// <summary>Ceph not read yet for all visible datacenters: the tile waits for the read, it does not say "No Ceph".</summary>
    public bool CephUnread { get; init; }
    public NetworkTileDto? Network { get; init; }
}

/// <summary>Outcome of the loss of a host, in plain words.</summary>
public enum CapacityTileOutcome
{
    /// <summary>All running VMs restart elsewhere, whichever host is lost.</summary>
    AllRestart,

    /// <summary>Everything that can restart fits, but VMs that cannot be relocated (local disk, device) would stay stopped.</summary>
    SomeStay,

    /// <summary>Some VMs find no room on any other host.</summary>
    NoRoom
}

/// <summary>DR capacity: the worst case among the datacenters read, and the used RAM of each host (bars of the tile).</summary>
public sealed record CapacityTileDto
{
    public CapacityTileOutcome Outcome { get; init; }

    /// <summary>VMs affected in the worst case (no room, or would stay stopped).</summary>
    public int Guests { get; init; }

    public string? WorstNode { get; init; }
    public string? WorstDatacenter { get; init; }
    public int Datacenters { get; init; }

    /// <summary>Hosts of each datacenter and their used RAM, without simulation.</summary>
    public IReadOnlyList<PraTileClusterDto> Clusters { get; init; } = [];
}

/// <summary>
///     Hosts of a datacenter and its overall used RAM (0 to 1, used RAM over total RAM of its hosts); datacenter identifier
///     (link from each host to its page).
/// </summary>
public sealed record PraTileClusterDto(string Name, IReadOnlyList<PraTileHostDto> Hosts, double Ram, string? DatacenterId = null);

/// <summary>Used RAM of a host (0 to 1).</summary>
public sealed record PraTileHostDto(string Node, double Ram);

/// <summary>Updates: hosts up to date, to update, with many updates (or a security fix), waiting for a reboot.</summary>
public sealed record UpdatesTileDto
{
    public int UpToDate { get; init; }
    public int ToUpdate { get; init; }
    public int Many { get; init; }
    public int Reboots { get; init; }
    public int HostsTotal { get; init; }

    /// <summary>Hosts offline or unreadable (the fifth box "not read", so that everything adds up).</summary>
    public int Unread { get; init; }
}

/// <summary>Ceph and PGs: health alerts (0: "OK"), pools to adjust, and the used space of each cluster (half gauges).</summary>
public sealed record CephTileDto
{
    public int Clusters { get; init; }
    public int Alerts { get; init; }
    public int PoolsToAdjust { get; init; }
    public IReadOnlyList<CephTileClusterDto> Gauges { get; init; } = [];

    /// <summary>Gauge marks (Ceph raw capacity thresholds, Parameters).</summary>
    public double Warning { get; init; }

    public double Critical { get; init; }
}

/// <summary>Raw used space of a Ceph cluster (0 to 1).</summary>
public sealed record CephTileClusterDto(string Name, double Used);

/// <summary>Network: sites, typed links (VPN, direct, ping) with their state and latency, tunnels established out of the total.</summary>
public sealed record NetworkTileDto
{
    public IReadOnlyList<SiteDto> Sites { get; init; } = [];
    public IReadOnlyList<SiteLinkDto> Links { get; init; } = [];
    public int Established { get; init; }
    public int Tunnels { get; init; }

    /// <summary>A single site (or none), no tunnel or link: the diagram would only have one dot, the tile gives the number of sites and why.</summary>
    public bool SingleSite => Sites.Count <= 1 && Links.Count == 0 && Tunnels == 0;
}

/// <summary>Kind of a link between two sites: declared VPN tunnel, direct link (hops to the gateway on the other side), or ping only (no declared tunnel).</summary>
public enum SiteLinkKind
{
    Vpn,
    Direct,
    Ping
}

/// <summary>State of a link: established or reachable, negotiating, down (or no response), unknown (tunnel not read).</summary>
public enum SiteLinkState
{
    Down,
    Negotiating,
    Unknown,
    Up
}

/// <summary>Site of the diagram: a datacenter, or the end of a tunnel that is not a datacenter ("firewall only").</summary>
public sealed record SiteDto(string Id, string Name, bool FirewallOnly);

/// <summary>A link between two sites; several links are possible between the same two sites (VPN and direct, in parallel).</summary>
public sealed record SiteLinkDto(string FromId, string ToId, SiteLinkKind Kind, SiteLinkState State, double? Ms, string? Name, string? Detail);

/// <summary>"Ignore…" a VM that would stay stopped if its host went down (DR capacity): reason required, duration among those offered.</summary>
public sealed record PraIgnoreRequest
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }

    /// <summary>Why this risk is accepted (required).</summary>
    public string? Comment { get; init; }

    /// <summary>Duration in days (one of the Health durations), null: always.</summary>
    public int? Days { get; init; }
}
