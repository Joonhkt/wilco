namespace Entities.Models;

/// <summary>Note and protection of a backup on a storage outside PBS, written together by the "Note and protection" window.</summary>
public sealed record BackupVolumeRequest
{
    public required string VolId { get; init; }

    /// <summary>Note of the backup; empty: removed.</summary>
    public string Notes { get; init; } = "";

    /// <summary>Protected: neither retention nor "Prune" deletes it.</summary>
    public bool Protected { get; init; }
}

/// <summary>What a backup contains, read from its configuration before restoring it.</summary>
public sealed record BackupContentDto
{
    public string? Name { get; init; }
    public int? Cores { get; init; }
    public int? Sockets { get; init; }
    public long? MemoryMb { get; init; }
    public string? OsType { get; init; }
    public IReadOnlyList<BackupContentDisk> Disks { get; init; } = [];
    public IReadOnlyList<BackupContentNic> Nics { get; init; } = [];

    /// <summary>Unreadable configuration (token without the right, damaged archive): the reason; null if read.</summary>
    public string? Error { get; init; }
}

/// <summary>A disk of the backup: key (scsi0, rootfs, mp0…), original storage, size as written ("32G"), excluded from the backup.</summary>
public sealed record BackupContentDisk(string Key, string Storage, string? Size, bool Excluded);

/// <summary>A network card of the backup: key, model (virtio, e1000, eth0 for a container), bridge, VLAN.</summary>
public sealed record BackupContentNic(string Key, string Model, string Bridge, int? Tag);
