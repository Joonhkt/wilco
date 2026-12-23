namespace Entities.Models;

/// <summary>ISO image of a storage: node from which it is seen (the first one for a shared storage), file name, size, date added.</summary>
public sealed record IsoFileDto
{
    public string Storage { get; init; } = "";
    public string Node { get; init; } = "";
    public bool Shared { get; init; }
    public string VolId { get; init; } = "";
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public long CTime { get; init; }

    /// <summary>VMs that have this ISO in a CD drive (its deletion waits for them to eject it).</summary>
    public IReadOnlyList<IsoUseDto> UsedBy { get; init; } = [];

    /// <summary>Source address of an ISO downloaded by URL from {app}; null otherwise.</summary>
    public string? SourceUrl { get; init; }

    /// <summary>SHA-256 checksum given for this download; null if none.</summary>
    public string? SourceChecksum { get; init; }
}

/// <summary>VM that has an ISO in a CD drive.</summary>
public sealed record IsoUseDto(int VmId, string Name);

/// <summary>Where the ISO storage comes from: the setting, or the one that already holds the most.</summary>
public enum IsoStorageSource
{
    Configured,
    Auto
}

/// <summary>
///     "ISO" page of a datacenter: the storage they are uploaded to (and its nodes if it is local to each), all the ISOs of the
///     storages that accept them, the maximum size of an upload.
/// </summary>
public sealed record IsoLibraryDto
{
    public string DatacenterId { get; init; } = "";

    /// <summary>Upload storage, null if no storage of the datacenter accepts ISOs.</summary>
    public string? Storage { get; init; }

    public bool Shared { get; init; }
    public IsoStorageSource Source { get; init; }

    /// <summary>Size and used space of the upload storage (0: unknown).</summary>
    public long StorageTotal { get; init; }

    public long StorageUsed { get; init; }

    /// <summary>Online nodes that see the upload storage (an upload to a local storage chooses its own).</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    public IReadOnlyList<IsoFileDto> Files { get; init; } = [];

    /// <summary>Storages where the token can delete an ISO (Datastore.Allocate); null: rights unreadable, Delete stays available.</summary>
    public IReadOnlyList<string>? DeletableStorages { get; init; }

    /// <summary>Maximum size of an upload from the workstation (setting).</summary>
    public long MaxUploadBytes { get; init; }

    /// <summary>Timeout of an upload from the workstation, in minutes (setting).</summary>
    public int UploadMinutes { get; init; } = 60;

    /// <summary>Address of the VirtIO drivers offered by "From a URL" (setting).</summary>
    public string? DriversUrl { get; init; }

    public DateTimeOffset ReadAt { get; init; }

    /// <summary>Storages that accept ISOs, one per online node that sees them (targets of "Move to").</summary>
    public IReadOnlyList<IsoStorageDto> Storages { get; init; } = [];

    /// <summary>Share of the target storage left free after a move ("ISO: target storage margin" setting).</summary>
    public int MoveMarginPercent { get; init; } = 5;
}

/// <summary>ISO storage as seen from a node: size and used space (0: unknown).</summary>
public sealed record IsoStorageDto(string Storage, string Node, bool Shared, long Total, long Used);

/// <summary>Download of an ISO by Proxmox itself (download-url): address, file name, node (local storage).</summary>
public sealed record IsoDownloadRequest
{
    public string Url { get; init; } = "";
    public string FileName { get; init; } = "";
    public string? Node { get; init; }

    /// <summary>Expected SHA-256 checksum (64 hexadecimal characters), optional: Proxmox verifies the file and refuses it if it differs.</summary>
    public string? Checksum { get; init; }
}

/// <summary>CD drive of a VM: the ISO to insert, null to eject.</summary>
public sealed record GuestCdromRequest
{
    public string? Iso { get; init; }

    /// <summary>Insertion: replace the ISO of the first loaded drive ("Replace the CD") rather than add a drive.</summary>
    public bool Replace { get; init; }

    /// <summary>Insertion: put this drive first in the boot order ("Boot from it at next start"); ejecting puts it back last.</summary>
    public bool Boot { get; init; }

    /// <summary>Ejection (without <see cref="Iso" />) of this volume only ("local:iso/debian.iso"); null: all the CDs of the VM.</summary>
    public string? Only { get; init; }
}

/// <summary>Eject an ISO from all the VMs that have it in a drive; without a volume, all the ISOs of all the VMs of the datacenter.</summary>
public sealed record IsoEjectRequest
{
    public string? VolId { get; init; }
}

/// <summary>
///     Rename an ISO: volume ("nas-iso:iso/debian.iso"), new file name with its extension, node of a single copy
///     (local storage: "Retry on pve3"); without a node, all the copies.
/// </summary>
public sealed record IsoRenameRequest
{
    public string VolId { get; init; } = "";
    public string NewName { get; init; } = "";
    public string? Node { get; init; }
}

/// <summary>A copy of an ISO that was renamed, or the reason why it was not.</summary>
public sealed record IsoRenameNodeDto(string Node, bool Renamed, string? Error);

/// <summary>Outcome of "Rename": one row per copy (a single one for a shared storage).</summary>
public sealed record IsoRenameResultDto
{
    public string VolId { get; init; } = "";
    public string NewName { get; init; } = "";
    public IReadOnlyList<IsoRenameNodeDto> Nodes { get; init; } = [];
}

/// <summary>A copy of an ISO to move: volume and node that holds it (the node it is read from for a shared storage).</summary>
public sealed record IsoMoveItem(string VolId, string Node);

/// <summary>
///     "Move to": chosen ISOs, target storage (and its node if it is local), Copy (the original stays) or Move, name
///     of the target typed again when all the ISOs of the datacenter are chosen.
/// </summary>
public sealed record IsoMoveRequest
{
    public IReadOnlyList<IsoMoveItem> Items { get; init; } = [];
    public string TargetStorage { get; init; } = "";
    public string? TargetNode { get; init; }
    public bool Copy { get; init; }
    public string? Confirm { get; init; }
}
