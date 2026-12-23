namespace Entities.Models;

/// <summary>"Make room" action (Ceph): one per tickable row of the window.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CephCleanupKind>))]
public enum CephCleanupKind
{
    /// <summary>RBD trash of a pool emptied ("rbd trash purge", SSH key): permanent.</summary>
    TrashPurge,

    /// <summary>Rebalancing by the balancer in upmap mode ("ceph balancer mode upmap" then "on", SSH key): causes I/O.</summary>
    Balancer,

    /// <summary>Database of a monitor compacted ("ceph tell mon.N compact", SSH key, on the monitor's node).</summary>
    MonCompact,

    /// <summary>Old logs of a monitor's node reduced ("sys-clean", SSH key).</summary>
    MonLogs
}

/// <summary>Space alert displayed at the top of the window (orange badge, red if <see cref="Danger" />).</summary>
public sealed record CephCleanupSignalDto
{
    public required string Text { get; init; }
    public bool Danger { get; init; }
}

/// <summary>Pool as seen by "Who takes the room": usage, quota, RBD images, trash and old snapshots.</summary>
public sealed record CephCleanupPoolDto
{
    public required string Name { get; init; }
    public long BytesUsed { get; init; }

    /// <summary>Usage, fraction 0..1 (as given by Ceph).</summary>
    public double PercentUsed { get; init; }

    public long? QuotaBytes { get; init; }

    /// <summary>RBD images read through the Proxmox storage of this pool; null: no RBD storage shows it.</summary>
    public int? ImageCount { get; init; }

    public long ImageBytes { get; init; }

    /// <summary>Images in the RBD trash; null: not read (SSH key missing, pool without RBD).</summary>
    public int? TrashImages { get; init; }

    /// <summary>Beyond the Ceph nearfull threshold (usage or quota).</summary>
    public bool Nearfull { get; init; }

    /// <summary>Beyond the Ceph full threshold (writes blocked).</summary>
    public bool Full { get; init; }

    /// <summary>Old snapshots of the VMs that have a disk in this pool.</summary>
    public int OldSnapshots { get; init; }
}

/// <summary>Old snapshot of a VM or container with a Ceph disk: only listed, deleted from its page.</summary>
public sealed record CephCleanupSnapshotDto
{
    public int VmId { get; init; }
    public required string Guest { get; init; }
    public required string Snapshot { get; init; }
    public int Days { get; init; }
    public required string Link { get; init; }
}

/// <summary>Monitor: its node, the size of its database (store.db) and the usage of its disk, read with the SSH key.</summary>
public sealed record CephCleanupMonDto
{
    public required string Name { get; init; }

    /// <summary>Node of the monitor (same name, pveceph); null: not found among the nodes.</summary>
    public string? Node { get; init; }

    public long? StoreBytes { get; init; }

    /// <summary>Usage of /var/lib/ceph/mon, in percent.</summary>
    public int? DiskUsedPercent { get; init; }

    /// <summary>System journal of the node (what "old logs" reduces).</summary>
    public long? JournalBytes { get; init; }

    /// <summary>Reason why a reading is impossible (SSH key, silent node), without the node name at the start.</summary>
    public string? Error { get; init; }

    /// <summary>Reading refused because the node's maintenance script is too old: the window leads to its update.</summary>
    public bool ScriptOld { get; init; }
}

/// <summary>Suggested action: identifier sent back at launch, risk, estimated gain, reason for greying it out.</summary>
public sealed record CephCleanupGestureDto
{
    /// <summary>"trash:pool", "balancer", "compact:mon", "logs:node".</summary>
    public required string Id { get; init; }

    public CephCleanupKind Kind { get; init; }

    /// <summary>Targeted pool, monitor or node; null for the rebalancing (whole cluster).</summary>
    public string? Target { get; init; }

    public required string Label { get; init; }

    /// <summary>Estimated gain ("3 images", "store 18 GiB"), null if it is not known.</summary>
    public string? Gain { get; init; }

    public required string Risk { get; init; }

    /// <summary>Nothing can be recovered afterwards (trash emptied): in red.</summary>
    public bool Definitive { get; init; }

    public string? DisabledReason { get; init; }
}

/// <summary>"Make room" window (Ceph): diagnosis (read-only) and suggested actions.</summary>
public sealed record CephCleanupDto
{
    public required DatacenterRef Datacenter { get; init; }
    public string? Health { get; init; }
    public Entities.Services.CephLevel Level { get; init; }
    public IReadOnlyList<CephCleanupSignalDto> Signals { get; init; } = [];
    public IReadOnlyList<CephCleanupPoolDto> Pools { get; init; } = [];
    public IReadOnlyList<CephCleanupMonDto> Monitors { get; init; } = [];
    public IReadOnlyList<CephCleanupSnapshotDto> Snapshots { get; init; } = [];
    public IReadOnlyList<CephCleanupGestureDto> Gestures { get; init; } = [];

    /// <summary>Age (days) from which a snapshot is considered old (Health setting).</summary>
    public int SnapshotDays { get; init; }

    /// <summary>Balancer mode (upmap, crush-compat, none) and whether it is running; null: not read.</summary>
    public string? BalancerMode { get; init; }

    public bool? BalancerActive { get; init; }

    /// <summary>Parts not read and why (SSH key, storages, snapshots).</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];

    public string? RunningJobId { get; init; }
    public string? RunningJobTitle { get; init; }
}

/// <summary>"Clean up": the ticked actions (identifiers from <see cref="CephCleanupGestureDto.Id" />), validated again by the API.</summary>
public sealed record CephCleanupRequest
{
    public IReadOnlyList<string> Gestures { get; init; } = [];
}
