namespace Entities.Services;

/// <summary>
///     Ceph actions on PGs and pools: "ceph-pg-repair ID" repairs a damaged PG; "ceph-deep-scrub pg:ID" or
///     "ceph-deep-scrub pool:NAME" starts a deep scrub (refused if noscrub or nodeep-scrub is set); "ceph-pool-quota NAME:bytes" sets
///     the size quota of a pool (0: removed); "ceph-pool-quotas" (read only) returns the quota of each pool that has one
///     (<c>quota=NAME:bytes</c>). The script validates the PG identifier, the pool name and the bytes again; everything else is
///     refused. Pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-pg-repair", "ceph-deep-scrub", "ceph-pool-quota" and "ceph-pool-quotas".</summary>
    public const int CephPoolSince = 52;

    /// <summary>Largest accepted size quota (bytes): 1 PiB, beyond that it is a typo.</summary>
    public const long CephPoolQuotaMaxBytes = 1L << 50;
}
