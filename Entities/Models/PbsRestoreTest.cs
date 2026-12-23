namespace Entities.Models;

/// <summary>Outcome of a restore test.</summary>
public enum PbsRestoreTestStatus
{
    /// <summary>Running (or interrupted by a restart of wilco: the temporary VM is still to be deleted).</summary>
    Running,

    /// <summary>Restored, started, agent responding (or no agent) within the time limit.</summary>
    Ok,

    Failed
}

/// <summary>Restore test of a PBS backup: temporary VM without network, started, checked, then deleted.</summary>
public sealed record PbsRestoreTestDto
{
    public required string Id { get; init; }
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }

    /// <summary>Time of the tested backup (the latest of the group).</summary>
    public DateTimeOffset BackupTime { get; init; }

    /// <summary>Number of the temporary VM.</summary>
    public int TempVmId { get; init; }

    public required string Node { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public PbsRestoreTestStatus Status { get; init; }

    /// <summary>Finding or cause of the failure, readable.</summary>
    public string Message { get; init; } = "";

    /// <summary>The temporary VM was deleted (otherwise the next test of the datacenter deletes it first).</summary>
    public bool Cleaned { get; init; }

    public required string By { get; init; }
}

/// <summary>Start a test on the latest backup of the group.</summary>
public sealed record PbsRestoreTestRequest
{
    public required string BackupType { get; init; }
    public required string BackupId { get; init; }
}
