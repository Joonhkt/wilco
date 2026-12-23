namespace Entities.Models;

/// <summary>A VM or container that has a disk, or an ISO in a drive, on a storage (refusal to disable, remove…).</summary>
public sealed record StorageUseDto
{
    public required int VmId { get; init; }
    public required string Name { get; init; }
    public required string Node { get; init; }

    /// <summary>Container (its volumes require the "rootdir" content); otherwise VM ("images").</summary>
    public bool IsContainer { get; init; }

    public bool Running { get; init; }

    /// <summary>Disks on this storage ("scsi0", "rootfs", "mp0"…).</summary>
    public IReadOnlyList<string> Disks { get; init; } = [];

    /// <summary>CD drives holding an ISO from this storage ("ide2").</summary>
    public IReadOnlyList<string> Drives { get; init; } = [];
}

/// <summary>"Edit a storage": what is read and what can be changed (content, nodes, enabled, retention), plus what is on it.</summary>
public sealed record StorageEditFormDto
{
    public required string Id { get; init; }

    /// <summary>Proxmox type ("nfs", "cifs", "dir"…).</summary>
    public required string Type { get; init; }

    public bool Shared { get; init; }

    /// <summary>Server and share, folder, pool… in plain words (read-only).</summary>
    public string? Target { get; init; }

    public IReadOnlyList<string> Content { get; init; } = [];

    /// <summary>Contents this type accepts; only one (PBS, iSCSI): content cannot be changed.</summary>
    public IReadOnlyList<string> AllowedContent { get; init; } = [];

    /// <summary>Nodes where it exists; empty: all.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>Nodes of the cluster (choices).</summary>
    public IReadOnlyList<string> ClusterNodes { get; init; } = [];

    public bool Enabled { get; init; } = true;

    /// <summary>Retention (<see cref="StorageRetention" />), <see cref="StorageRetention.Custom" /> for a setting made elsewhere.</summary>
    public string Retention { get; init; } = StorageRetention.KeepAll;

    /// <summary>VMs and containers that have a disk or an ISO on it.</summary>
    public IReadOnlyList<StorageUseDto> Uses { get; init; } = [];

    /// <summary>Scheduled backups of the datacenter that write here (number): they will fail if the storage is disabled or loses "backup".</summary>
    public IReadOnlyList<string> BackupJobs { get; init; } = [];
}

/// <summary>"Edit a storage": content, nodes (empty: all), enabled, backup retention.</summary>
public sealed record StorageEditRequest
{
    public IReadOnlyList<string> Content { get; init; } = [];
    public IReadOnlyList<string> Nodes { get; init; } = [];
    public bool Enabled { get; init; } = true;
    public string Retention { get; init; } = StorageRetention.KeepAll;
}

/// <summary>"Remove from Proxmox": what will no longer be visible, and what prevents the removal.</summary>
public sealed record StorageRemovalDto
{
    public required string Id { get; init; }
    public required string Type { get; init; }

    /// <summary>Server and share, folder, pool… where the data stays.</summary>
    public string? Target { get; init; }

    /// <summary>Nodes that see it.</summary>
    public int NodeCount { get; init; }

    public int IsoCount { get; init; }
    public long IsoBytes { get; init; }
    public int BackupCount { get; init; }
    public long BackupBytes { get; init; }

    /// <summary>The "ISO: storage" setting designates it: it goes back to automatic.</summary>
    public bool IsoSetting { get; init; }

    /// <summary>VMs and containers that have a disk or an ISO on it: removal refused as long as there are any.</summary>
    public IReadOnlyList<StorageUseDto> Uses { get; init; } = [];

    /// <summary>Scheduled backups of the datacenter that write here (number): removal allowed, they will fail afterwards (warning).</summary>
    public IReadOnlyList<string> BackupJobs { get; init; } = [];
}
