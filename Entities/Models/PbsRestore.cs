namespace Entities.Models;

/// <summary>
///     Restore from PBS › Contents: what the datacenter offers for a backup in a datastore it writes to through a
///     PBS storage: volume as seen by Proxmox, free number, nodes, storages, machine that still has this number (restore "in its place").
/// </summary>
public sealed record PbsRestoreOptionsDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }

    /// <summary>PBS storage of the datacenter that writes to this datastore (and this namespace).</summary>
    public required string Storage { get; init; }

    /// <summary>Volume of the backup as seen by Proxmox ("pbs:backup/vm/104/2026-10-17T20:00:00Z").</summary>
    public required string VolId { get; init; }

    /// <summary>First free number of the cluster (restore to a new VM).</summary>
    public int NextVmId { get; init; }

    /// <summary>
    ///     First free number of the cluster, even when <see cref="NextVmId" /> takes over that of the backup: the number offered for
    ///     "New VM", next to "Take its place"; 0: not provided (<see cref="NextVmId" /> is used).
    /// </summary>
    public int FirstFreeVmId { get; init; }

    /// <summary>Numbers of the "vm/N" and "ct/N" groups kept by the datacenter's PBS servers (backups, even of a deleted machine).</summary>
    public IReadOnlyList<int> PbsGroupIds { get; init; } = [];

    /// <summary>Name of the backed up machine, read from its configuration (empty: unreadable).</summary>
    public string BackupName { get; init; } = "";

    /// <summary>vCPUs (cores × sockets) of the backed up machine, read from its configuration; null: unknown.</summary>
    public int? Cores { get; init; }

    /// <summary>RAM in MB of the backed up machine, read from its configuration; null: unknown.</summary>
    public long? MemoryMb { get; init; }

    /// <summary>Names already used by a VM or container of the datacenter: the window warns when the chosen name is one of them.</summary>
    public IReadOnlyList<string> UsedNames { get; init; } = [];

    /// <summary>Name suggested for the new VM: that of the backup, otherwise the known name of the machine, otherwise "vm-104".</summary>
    public string NewName { get; init; } = "";

    /// <summary>Nodes online and not in maintenance: the original host first (if present), then the most free RAM.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>The RAM of the nodes in <see cref="Nodes" />, in the same order ("name, free RAM" squares of the window).</summary>
    public IReadOnlyList<PbsRestoreNodeDto> NodeLoads { get; init; } = [];

    /// <summary>Node that still holds the backed up machine (original host); null: deleted, or not among the choices (offline, maintenance).</summary>
    public string? OriginNode { get; init; }

    /// <summary>Active storages of the offered nodes that accept the machine's disks (most free space first).</summary>
    public IReadOnlyList<StorageSummary> Storages { get; init; } = [];

    /// <summary>Storages of the backup's disks, read from its configuration (empty: unreadable): "Original storages" of a node that has them.</summary>
    public IReadOnlyList<string> OriginStorages { get; init; } = [];

    /// <summary>
    ///     Machine that still has the number of the backup under the same name; null: deleted, or number taken over by another machine (only the
    ///     new VM is possible, the other machine is never overwritten).
    /// </summary>
    public GuestSummary? Existing { get; init; }

    /// <summary>"To a new VM" allowed: the "VM creation" feature on this datacenter.</summary>
    public bool CanCreate { get; init; }

    /// <summary>"In its place" allowed: the machine exists and the "VM backups" feature covers it.</summary>
    public bool CanRestoreInPlace { get; init; }

    /// <summary>
    ///     The PBS storage has a key and the backup is not encrypted: Proxmox will refuse to restore it through that storage; only the
    ///     path through a temporary storage without a key remains (<see cref="KeylessRefusal" />).
    /// </summary>
    public bool KeyRefused { get; init; }

    /// <summary>
    ///     Why "Restore through a temporary storage without a key" is not possible (no wilco token reads this datastore: the manual
    ///     path); null when it is possible, or not applicable (<see cref="KeyRefused" /> false).
    /// </summary>
    public string? KeylessRefusal { get; init; }
}

/// <summary>RAM of a node offered for the restore ("name, free RAM" square).</summary>
public sealed record PbsRestoreNodeDto(string Name, long MemTotal, long MemUsed)
{
    /// <summary>Free RAM, in bytes (never negative).</summary>
    public long MemFree => Math.Max(0, MemTotal - MemUsed);
}

/// <summary>Restore of a PBS backup to a new VM (free number), on a chosen node.</summary>
public sealed record PbsRestoreRequest
{
    public required string Storage { get; init; }
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }
    public DateTimeOffset Time { get; init; }
    public required string Node { get; init; }
    public int NewVmId { get; init; }
    public bool StartAfter { get; init; }

    /// <summary>Name of the new VM; empty: that of the backup.</summary>
    public string Name { get; init; } = "";

    /// <summary>Storage where all disks are recreated; empty: the original ones of the backup.</summary>
    public string TargetStorage { get; init; } = "";

    /// <summary>Network cards of the copy unplugged (link_down) by default: it does not take the original's IP.</summary>
    public bool LinkDown { get; init; } = true;

    /// <summary>New MAC addresses (Proxmox "unique"): unchecked by default, the restore always keeps the original MACs.</summary>
    public bool RegenerateMac { get; init; }

    /// <summary>Archive on a file storage ("nas:backup/vzdump-qemu-104-…") restored by <c>backup-restore</c>; empty: PBS backup.</summary>
    public string VolId { get; init; } = "";

    /// <summary>Start the new VM while the disks are being copied (<c>live-restore</c>): VM from a PBS backup only.</summary>
    public bool LiveRestore { get; init; }

    /// <summary>Bandwidth limit of the restore in MB/s (<c>bwlimit</c>); null: none.</summary>
    public int? BwlimitMbps { get; init; }

    /// <summary>
    ///     Restore through a temporary PBS storage without a key: unencrypted backup on a storage that has a key; the storage is
    ///     added, used for the restore, then always removed.
    /// </summary>
    public bool Keyless { get; init; }
}
