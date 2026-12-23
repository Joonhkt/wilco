namespace Entities.Models;

/// <summary>
///     "What is left of it" (page of a deleted VM), read when the page opens: its backups (PBS and storages), the scheduled backups that still
///     mention it, its leftover HA resource and the client entry of its pool.
/// </summary>
public sealed record GuestRemainsDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }

    /// <summary>VM or container, according to its backups or its HA resource; null: unknown.</summary>
    public GuestType? Type { get; init; }

    /// <summary>Backups of the VM, one group per backup storage, most recent first.</summary>
    public IReadOnlyList<GuestRemainsBackupsDto> Backups { get; init; } = [];

    /// <summary>Scheduled backups whose VM list still mentions it.</summary>
    public IReadOnlyList<GuestRemainsJobDto> Jobs { get; init; } = [];

    /// <summary>HA resource left without a VM ("vm:104"); null: none.</summary>
    public string? HaSid { get; init; }

    /// <summary>Client whose pool held it (read from the log of its deletion); null: none.</summary>
    public GuestRemainsClientDto? Client { get; init; }

    /// <summary>What could not be read (storage, scheduled backups, HA): the list may be incomplete.</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = [];
}

/// <summary>Backups of a deleted VM on a storage: how many, from when to when, the last one (size, volume), and the PBS that keeps them.</summary>
public sealed record GuestRemainsBackupsDto
{
    public required string Storage { get; init; }
    public int Count { get; init; }
    public DateTimeOffset First { get; init; }
    public DateTimeOffset Last { get; init; }
    public long? LastSize { get; init; }
    public required string LastVolId { get; init; }

    /// <summary>PBS storage: the declared server behind it (restore to a new VM); null: file storage, or PBS not declared.</summary>
    public string? ServerId { get; init; }

    public string? ServerName { get; init; }
    public string? Datastore { get; init; }
    public string Namespace { get; init; } = "";

    /// <summary>PBS storage of the datacenter that writes to this datastore (PBS restore window).</summary>
    public PbsWriterDto? Writer { get; init; }
}

/// <summary>Scheduled backup that still mentions the VM; <c>OnlyGuest</c>: it is its only VM (removing it would leave the backup empty).</summary>
public sealed record GuestRemainsJobDto(string JobId, string Name, bool OnlyGuest);

/// <summary>Client entry linked to the deleted VM.</summary>
public sealed record GuestRemainsClientDto(string Code, string Name);

/// <summary>Step in the life of a VM ("Its life" timeline).</summary>
public enum GuestLifeKind
{
    Created,
    Migrated,
    LastBackup,
    Deleted
}

/// <summary>A step of the timeline: when, and the destination node of a migration.</summary>
public sealed record GuestLifeEventDto(GuestLifeKind Kind, DateTimeOffset At, string? Node = null);

/// <summary>
///     Deleted VM of which a backup remains (inventory, greyed out line): its last known name, its deletion if the log knows it, its last
///     backup and the last one that can be restored from here (declared PBS).
/// </summary>
public sealed record DeletedGuestDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public GuestType? Type { get; init; }

    /// <summary>Name read from the log of its deletion, otherwise from the notes of its backup, otherwise "VM 104".</summary>
    public required string Name { get; init; }

    public DateTimeOffset? DeletedAt { get; init; }
    public string? DeletedBy { get; init; }

    /// <summary>Remaining backups, across all storages.</summary>
    public int Count { get; init; }

    public DateTimeOffset LastBackup { get; init; }
    public required string LastStorage { get; init; }

    /// <summary>Last backup that can be restored from here (declared PBS, to a new VM); null: backups outside PBS.</summary>
    public GuestRemainsBackupsDto? Restore { get; init; }
}

/// <summary>
///     Another datacenter used to judge whether a backup is really orphaned: its living VMs, its backups read, and whether it writes to the
///     same PBS (server, datastore, namespace) as a storage of the judged datacenter.
/// </summary>
public sealed record OtherDatacenterGuests(IReadOnlyCollection<int> VmIds, IReadOnlyList<BackupCopyDto> Copies, bool SameBackupStorage);
