namespace Entities.Models;

/// <summary>Family of an event in the life of a VM ("Its life", filter by family).</summary>
public enum GuestLifeEntryKind
{
    Creation,
    Power,
    Migration,
    Backup,
    Snapshot,
    Restore,
    Clone,
    Configuration,
    Console,
    Deletion,
    Other
}

/// <summary>
///     An event in the life of a VM: a wilco operation (log), a Proxmox task, or both joined (same UPID or same operation number: the name
///     from wilco and the UPID from Proxmox); or its creation read from "meta: ctime".
/// </summary>
public sealed record GuestLifeEntryDto
{
    public DateTimeOffset At { get; init; }
    public GuestLifeEntryKind Kind { get; init; }

    /// <summary>Proxmox type (qmstart, vzdump…); null for an operation without a task.</summary>
    public string? TaskType { get; init; }

    /// <summary>Action from the wilco log (Start, Migrate…); null for a task started outside wilco.</summary>
    public string? Action { get; init; }

    /// <summary>Title taken from the detail of the entry (automatic deletion of a snapshot: planned, kept, cancelled); null: the action's one.</summary>
    public string? Title { get; init; }

    public string? EntityType { get; init; }

    /// <summary>Who: the wilco person, otherwise the Proxmox user of the task.</summary>
    public string? By { get; init; }

    public TaskState State { get; init; } = TaskState.Ok;
    public string? Upid { get; init; }

    /// <summary>UPID to show when the person does not see everything (node hidden, Proxmox account removed); <see cref="Upid" /> stays the key.</summary>
    public string? UpidText { get; init; }

    /// <summary>Node of the task.</summary>
    public string? Node { get; init; }

    /// <summary>Destination node of a migration (wilco log).</summary>
    public string? Target { get; init; }

    /// <summary>Number of the source VM of a creation by cloning ("Created by cloning 108"); null otherwise.</summary>
    public string? Source { get; init; }

    /// <summary>Name of the source VM of a clone (log at cloning time, otherwise inventory); null if not known.</summary>
    public string? SourceName { get; init; }

    /// <summary>Short number of the wilco operation ("26A-42").</summary>
    public string? Operation { get; init; }

    /// <summary>Seen in the wilco log.</summary>
    public bool Wilco { get; init; }

    /// <summary>Seen in the Proxmox tasks (or "meta: ctime" for a creation).</summary>
    public bool Proxmox { get; init; }

    /// <summary>Log entry of a line of its own (wilco action not joined to any Proxmox task); null for a task.</summary>
    public long? AuditId { get; init; }
}

/// <summary>The whole life of a VM, from its creation to its deletion, oldest first.</summary>
public sealed record GuestLifeStoryDto(IReadOnlyList<GuestLifeEntryDto> Entries, DateTimeOffset? CreatedAt, DateTimeOffset? DeletedAt);
