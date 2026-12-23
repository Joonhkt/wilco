namespace Entities.Models;

// ------------------------------------------------------------------ Replications (Replication tab of the datacenter)

/// <summary>Replication jobs of the datacenter (cluster configuration and state read on the online nodes).</summary>
public sealed record ReplicationJobsDto
{
    public IReadOnlyList<ReplicationJobDto> Jobs { get; init; } = [];

    /// <summary>Reading partly impossible (a node): stated, the list is still shown.</summary>
    public string? Error { get; init; }
}

/// <summary>State of a replication job, from the most serious to the calmest.</summary>
public enum ReplicationStatus
{
    Failed,
    Late,
    Pending,
    Ok,
    Disabled
}

/// <summary>A pvesr replication job ("101-0"): VM, target, schedule, rate, last run, state.</summary>
public sealed record ReplicationJobDto
{
    public required string Id { get; init; }
    public int VmId { get; init; }
    public string? Source { get; init; }
    public string? Target { get; init; }
    public string? Schedule { get; init; }

    /// <summary>Maximum rate in MB/s; null: no limit.</summary>
    public double? Rate { get; init; }

    public string? Comment { get; init; }
    public bool Disabled { get; init; }
    public DateTimeOffset? LastSync { get; init; }
    public DateTimeOffset? NextSync { get; init; }

    /// <summary>Duration of the last run, in seconds.</summary>
    public double? Duration { get; init; }

    public int FailCount { get; init; }
    public string? Error { get; init; }

    /// <summary>Deletion requested: the job disappears at the next run ("remove_job").</summary>
    public bool Removing { get; init; }

    public ReplicationStatus Status { get; init; }
}

/// <summary>Change of a job: schedule, rate, comment (the target does not change: delete then create again).</summary>
public sealed record ReplicationJobRequest
{
    public string Schedule { get; init; } = "*/15";

    /// <summary>MB/s; null: no limit.</summary>
    public double? Rate { get; init; }

    public string? Comment { get; init; }
}

/// <summary>Log of the last run of a job (GET /nodes/{node}/replication/{id}/log), read-only.</summary>
public sealed record ReplicationLogDto
{
    public IReadOnlyList<string> Lines { get; init; } = [];
}
