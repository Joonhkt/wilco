namespace Entities.Models;

/// <summary>VMs to delete (one, or several of a single datacenter): what will be deleted, and what prevents it.</summary>
public sealed record GuestDeletePlanDto
{
    public IReadOnlyList<GuestDeleteItemDto> Guests { get; init; } = [];

    /// <summary>PBS storages of the datacenters unreadable: some backups may be missing from the list.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A VM to delete: its state, its PBS backups (deleted if the box is ticked).</summary>
public sealed record GuestDeleteItemDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
    public GuestType Type { get; init; }
    public bool Template { get; init; }

    /// <summary>Running: deleted only with "Stop then delete" (<see cref="GuestDeleteRequest.StopFirst" />).</summary>
    public bool Running { get; init; }

    /// <summary>Paused (counted in <see cref="Running" />): the window says "paused", never "running" or "stopped".</summary>
    public bool Paused { get; init; }

    /// <summary>Waits for the rest of its copy (counted in <see cref="Running" />): no system to shut down, stopped at once.</summary>
    public bool HalfCopy { get; init; }

    /// <summary>Reason not to delete it (busy with a task), null otherwise.</summary>
    public string? Refusal { get; init; }

    /// <summary>PBS backup groups of the VM, one per PBS storage of its datacenter that contains some.</summary>
    public IReadOnlyList<GuestDeleteGroupDto> Backups { get; init; } = [];

    /// <summary>Backups not to delete automatically (mixed with those of another VM or datacenter, unreadable), null otherwise.</summary>
    public string? BackupsProblem { get; init; }

    /// <summary>vzdump backups of the VM outside PBS (NAS, folder), not protected: deleted with it if the box is ticked.</summary>
    public IReadOnlyList<BackupDto> FileBackups { get; init; } = [];

    /// <summary>Node of the VM at plan time: its backups outside PBS are deleted through it, once the VM is gone.</summary>
    public string Node { get; init; } = "";

    /// <summary>Old volumes (unusedN, left by a disk move): destroyed with the VM, stated in the window.</summary>
    public int UnusedVolumes { get; init; }
}

/// <summary>Deletion of a VM read from the log (page of a deleted VM): its name, when, by whom.</summary>
public sealed record GuestDeletionDto
{
    public required string Name { get; init; }
    public DateTimeOffset At { get; init; }
    public required string By { get; init; }

    /// <summary>Short form of the operation number ("26A-118"); null for a deletion older than operation numbers.</summary>
    public string? Operation { get; init; }

    /// <summary>Pool that held the VM, according to the log; null: none, or older deletion.</summary>
    public string? Pool { get; init; }
}

/// <summary>Backup group of a VM on a PBS.</summary>
public sealed record GuestDeleteGroupDto
{
    public required string ServerId { get; init; }
    public required string ServerName { get; init; }

    /// <summary>"pbs" storage of the datacenter that writes this group.</summary>
    public string Storage { get; init; } = "";

    /// <summary>Protection of the PBS: armed before deleting if it is a production one.</summary>
    public DatacenterProtection ServerProtection { get; init; }
    public required string Datastore { get; init; }
    public string Namespace { get; init; } = "";

    /// <summary>"vm/101".</summary>
    public required string Group { get; init; }

    public int Count { get; init; }
    public DateTimeOffset? LastBackup { get; init; }

    /// <summary>Backups deleted with the VM, one by one (those proven to be its own); the group is never deleted as a whole.</summary>
    public IReadOnlyList<DateTimeOffset> Snapshots { get; init; } = [];
}

/// <summary>
///     Delete VMs: the VMs (a single datacenter), the confirmation (the VM name, or the number of VMs if there are several) and, optionally,
///     their PBS backups.
/// </summary>
public sealed record GuestDeleteRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
    public string? Confirm { get; init; }
    public bool Backups { get; init; }

    /// <summary>
    ///     With <see cref="Backups" />: the backups shown in the window (<see cref="Services.GuestDeleteRules.BackupKeys" />); a backup made
    ///     since then causes the deletion to be refused (never a backup the person has not seen).
    /// </summary>
    public IReadOnlyList<string> SeenBackups { get; init; } = [];

    /// <summary>"Stop then delete": a running VM is shut down first, with a forced stop if the clean shutdown fails.</summary>
    public bool StopFirst { get; init; }

    /// <summary>
    ///     "Force stop right away" (with <see cref="StopFirst" />): an immediate <c>stop</c> instead of the clean shutdown that waits for the OS;
    ///     data not written yet is lost. Unticked by default.
    /// </summary>
    public bool ForceStop { get; init; }
}
