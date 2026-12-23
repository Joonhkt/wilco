namespace Entities.Models;

/// <summary>
///     Backups of a datacenter's VMs (Backup column of the VM tab of its page): last backup and last vzdump failure of each VM in the
///     caller's scope.
/// </summary>
public sealed record DatacenterBackupsDto
{
    public IReadOnlyList<GuestBackupStatusDto> Guests { get; init; } = [];

    /// <summary>Reason if the backup storages could not be read (the column then stays empty).</summary>
    public string? Error { get; init; }

    /// <summary>Names of the declared PBS servers: the VM that has one of these names is the PBS itself, never listed as without backup.</summary>
    public IReadOnlyList<string> PbsNames { get; init; } = [];

    /// <summary>Prefixes excluded from the coverage (Settings): a VM whose name starts with one of them is a test VM, never reported.</summary>
    public IReadOnlyList<string> SkippedPrefixes { get; init; } = [];
}

/// <summary>Last backup of a VM (across all backup storages, like Health) and last vzdump failure linked to it.</summary>
public sealed record GuestBackupStatusDto
{
    public int VmId { get; init; }

    /// <summary>Date of the last backup, null if none was found.</summary>
    public DateTimeOffset? LastBackup { get; init; }

    /// <summary>Storage that keeps it.</summary>
    public string? Storage { get; init; }

    public long? SizeBytes { get; init; }

    /// <summary>End of the last failed vzdump for this VM (period of the "Age of linked vzdump failures" setting), null otherwise.</summary>
    public DateTimeOffset? LastFailure { get; init; }

    /// <summary>Reason for this failure, as written by vzdump.</summary>
    public string? FailureMessage { get; init; }
}
