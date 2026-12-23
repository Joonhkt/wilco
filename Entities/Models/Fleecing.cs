namespace Entities.Models;

// ------------------------------------------------------------------ Fleecing of a scheduled backup

/// <summary>Disk under a folder of a host, read with the nodes' SSH key: local (NVMe, SSD, HDD, unknown) or network.</summary>
public enum HostDisk
{
    /// <summary>Local disk, type not read (ZFS without zpool, hidden LVM).</summary>
    Local,
    Nvme,
    Ssd,
    Hdd,

    /// <summary>Network mount (NFS, CIFS, CephFS, GlusterFS): not recommended for fleecing.</summary>
    Network
}

/// <summary>Subfolder of a folder of a host.</summary>
public sealed record HostFolderDto(string Name, HostDisk Disk, long? FreeBytes);

/// <summary>
///     A folder of a host, read in read-only mode with the nodes' SSH key ("dirs"): exists or not (free space and disk are then those of the
///     closest existing parent folder, where it will be created), and its subfolders.
/// </summary>
public sealed record HostFoldersDto
{
    public string Node { get; init; } = "";
    public string Path { get; init; } = "/";
    public bool Exists { get; init; }
    public long? FreeBytes { get; init; }
    public HostDisk Disk { get; init; }

    /// <summary>Less free space than the "fleecing: recommended free space" threshold of the Settings.</summary>
    public bool LowSpace { get; init; }

    public IReadOnlyList<HostFolderDto> Folders { get; init; } = [];

    /// <summary>Reading impossible (key missing, node not joined, script too old, host unreachable): why.</summary>
    public string? Error { get; init; }
}

/// <summary>VM disk storage ("images" content) offered for fleecing, and the nodes where it is present.</summary>
public sealed record FleecingStorageDto
{
    public required string Storage { get; init; }
    public string Type { get; init; } = "";

    /// <summary>Shared (Ceph, NFS…): it slows fleecing down, offered but not recommended.</summary>
    public bool Shared { get; init; }

    public IReadOnlyList<string> Nodes { get; init; } = [];
}

/// <summary>
///     Host of a scheduled backup where its fleecing storage is missing: absent from the storage (limited to other nodes), or present but
///     inactive (folder, mount).
/// </summary>
public sealed record FleecingGapDto(string Host, bool Inactive);

/// <summary>
///     "Create a folder on the N hosts": storage of type dir (images content) limited to these nodes, created when the scheduled backup is
///     saved, just before it.
/// </summary>
public sealed record FleecingFolderRequest
{
    public string Storage { get; init; } = "fleecing";
    public string Path { get; init; } = "";
    public IReadOnlyList<string> Nodes { get; init; } = [];
}
