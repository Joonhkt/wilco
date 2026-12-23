using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>
///     Default backup of a datacenter (datacenter form): preselected in the backup windows, and applied
///     by the API when a backup request does not specify a storage, mode or compression. All null: no default.
/// </summary>
public sealed record BackupDefaultsDto
{
    /// <summary>Default backup storage ("backup" content), preferably PBS.</summary>
    public string? Storage { get; init; }

    public BackupMode? Mode { get; init; }

    /// <summary>Compression (ignored for a PBS, which compresses and deduplicates by itself).</summary>
    public BackupCompression? Compression { get; init; }

    public bool IsEmpty => Storage is null && Mode is null && Compression is null;
}

/// <summary>Storage of a datacenter that accepts backups (list of the datacenter form, PBS first).</summary>
public sealed record DatacenterBackupStorageDto
{
    public required string Storage { get; init; }
    public string Type { get; init; } = "";
    public bool Shared { get; init; }

    /// <summary>Nodes where the storage is active.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>Nodes of the datacenter (online) where it is missing.</summary>
    public IReadOnlyList<string> MissingOn { get; init; } = [];

    /// <summary>Datastore and namespace of a PBS storage (storage definition on the PVE side).</summary>
    public string? Datastore { get; init; }

    public string? Namespace { get; init; }

    public bool IsPbs => Type == "pbs";
}

/// <summary>Where the preselected storage of a backup comes from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BackupDefaultSource>))]
public enum BackupDefaultSource
{
    /// <summary>The datacenter's default storage, available on the node.</summary>
    Datacenter,

    /// <summary>No usable default: the only PBS storage available.</summary>
    OnlyPbs,

    /// <summary>Neither a default nor a single PBS: the first storage available.</summary>
    First,

    /// <summary>No backup storage available.</summary>
    None,

    /// <summary>The storage of the scheduled task that covers the VM, available on the node.</summary>
    ScheduledJob
}
