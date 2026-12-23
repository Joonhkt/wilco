namespace Entities.Models;

/// <summary>
///     ZFS cache (ARC) of a node read by "boot-facts" (zfs module loaded): current size, maximum and minimum in force (arcstats c_max, c_min),
///     values set on the module (0: ZFS default), RAM of the node, persistent settings found in /etc/modprobe.d, file system of
///     the root and size of the pools. Bytes; null: unreadable, never "zero".
/// </summary>
public sealed record NodeZfsArc(long? Size, long? CMax, long? CMin, long? ParamMax, long? ParamMin, long? MemTotal, IReadOnlyList<ZfsArcConf> Configured,
    string? RootFs, long PoolBytes)
{
    /// <summary>The root of the node is on ZFS: the initramfs must be rebuilt for a new maximum to persist at boot.</summary>
    public bool RootOnZfs => RootFs == "zfs";

    /// <summary>"zpool list" unreadable or too slow ("zpool-size=?"): the floor per TB of pool is unknown, neither alert nor action.</summary>
    public bool PoolsUnread { get; init; }
}

/// <summary>"options zfs zfs_arc_max=…" option found in a file of /etc/modprobe.d (null value: unreadable).</summary>
public sealed record ZfsArcConf(string File, long? Value);

/// <summary>Health settings for the ARC: alert threshold (% of the RAM), target (% of the RAM, cap), Proxmox floor (base + per TB of pool).</summary>
public sealed record ZfsArcPolicy(int ThresholdPercent, int TargetPercent, long CapGib, long BaseGib, long PerTibGib);
