namespace Entities.Models;

/// <summary>
///     Wanted site for a Ceph node (CRUSH bucket of type datacenter); null or empty: outside any site. Optional zone (room, rack: CRUSH
///     bucket of type room under the site); null or empty: directly under the site.
/// </summary>
public sealed record CephSiteAssignment
{
    public required string Node { get; init; }
    public string? Site { get; init; }
    public string? Zone { get; init; }
}

/// <summary>
///     "Ceph sites" (Ceph page, OSD tab): the site (and zone) of each node, then, on request, the pool copies spread across the sites.
///     Two sites: 3 copies (2 + 1) or 4 (2 per site); three sites or more: one copy per site.
/// </summary>
public sealed record CephSitesRequest
{
    public IReadOnlyList<CephSiteAssignment> Nodes { get; init; } = [];

    /// <summary>Rule that spreads copies across sites applied to the pools.</summary>
    public bool SpreadPools { get; init; } = true;

    /// <summary>Two sites: 4 copies, 2 per site (otherwise 3: 2 + 1).</summary>
    public bool FourCopies { get; init; }
}

/// <summary>Node that must change site or zone (null: outside any site, no zone).</summary>
public sealed record CephSiteMove(string Node, string? From, string? To, string? FromZone = null, string? ToZone = null);

/// <summary>Pool to spread across sites: rule, wanted copies, data that may move (raw bytes).</summary>
public sealed record CephPoolSpread(string Pool, string Rule, int Size, int MinSize, long Bytes);

/// <summary>
///     What "Ceph sites" will do: nodes to move, number of sites, maximum copies per site, pools to spread (or to put back on a per-node
///     rule), whether the 2 copies of a site go to 2 different zones ("2z" rule), and whether the pools change before the nodes
///     (back to fewer than 2 sites: otherwise their PGs would have nowhere to go).
/// </summary>
public sealed record CephSitesPlan(
    IReadOnlyList<CephSiteMove> Moves,
    int Sites,
    int? PerSite,
    IReadOnlyList<CephPoolSpread> Pools,
    bool ByZone = false,
    bool PoolsFirst = false)
{
    /// <summary>Data that may be copied again (pools to spread), raw bytes.</summary>
    public long BytesMoved => Pools.Sum(p => p.Bytes);

    public bool IsEmpty => Moves.Count == 0 && Pools.Count == 0;
}

/// <summary>"step take" of a CRUSH rule: starting bucket, disk class (null: all), type of the first choose/chooseleaf step that follows.</summary>
public sealed record CephRuleTake(string Bucket, string? DeviceClass, string? Domain)
{
    /// <summary>Maximum copies per bucket of the spreading level (next step, "chooseleaf firstn 2 type host": 2; 0: as many as the pool).</summary>
    public int? PerBucket { get; init; }
}

/// <summary>OSD of the CRUSH tree: its class and the buckets crossed from the root (included) to the OSD (included), type and name.</summary>
public sealed record CephOsdChain(string? DeviceClass, IReadOnlyList<(string Type, string Name)> Chain)
{
    /// <summary>The OSD can receive a copy: "up", "in" and CRUSH weight above 0 (unknown weight: yes).</summary>
    public bool Places { get; init; } = true;
}

/// <summary>Whether a rule spreads the copies across sites, and if not why (one sentence: rule, level, site, buckets).</summary>
public sealed record CephSpreadVerdict(bool Spreads, string? Why = null);

/// <summary>
///     Wait between two spread pools: Ceph has not taken the rule yet (Waiting), is moving data (Moving), clean (Clean), or stop
///     (Stop: HEALTH_ERR, PGs inactive for too long).
/// </summary>
public enum CephSpreadWaitState { Waiting, Moving, Clean, Stop }

/// <summary>One reading of the wait: state, reason to show, and whether PGs are inactive (the caller measures since when).</summary>
public sealed record CephSpreadWait(CephSpreadWaitState State, string? Why = null, bool Inactive = false);

/// <summary>Pools to spread from the Health page: target rule (existing or to create), pools (one line each), volume to move.</summary>
public sealed record CephSpreadPlan(IReadOnlyList<CephPoolSpread> Pools, IReadOnlyList<string> RulesToCreate)
{
    public long Bytes => Pools.Sum(p => p.Bytes);
}
