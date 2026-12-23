namespace Entities.Models;

/// <summary>
///     Backup planner (Tools): the scheduled backups of each visible datacenter, their duration
///     estimated from the last runs, and the history of these runs.
/// </summary>
public sealed record BackupPlannerDto
{
    public IReadOnlyList<BackupPlannerDatacenterDto> Datacenters { get; init; } = [];
    public IReadOnlyList<BackupPlannerJobDto> Jobs { get; init; } = [];

    /// <summary>Runs of the scheduled backups (most recent first), recognized by their start time.</summary>
    public IReadOnlyList<BackupRunDto> Runs { get; init; } = [];

    /// <summary>Time at which a calendar row starts (a "night": 12 = from noon to noon), Settings page.</summary>
    public int DayStartHour { get; init; } = 12;

    /// <summary>Latest end time for night backups, Settings page.</summary>
    public int DeadlineHour { get; init; } = 7;

    /// <summary>Last runs that must all have ended after the latest end time for an orange "Average end", Settings page.</summary>
    public int LateRuns { get; init; } = 3;

    /// <summary>Width of a block with no known run (first time), in minutes.</summary>
    public int UnknownMinutes { get; init; } = 30;

    /// <summary>Step when dragging a block, in minutes.</summary>
    public int SnapMinutes { get; init; } = 15;

    /// <summary>Maximum number of planned runs kept per backup (frequent schedules), Settings page.</summary>
    public int MaxOccurrences { get; init; } = 500;
}

/// <summary>Datacenter of the planner: its color, and why its backups could not be read.</summary>
public sealed record BackupPlannerDatacenterDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Color { get; init; } = "";
    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;

    /// <summary>Storages that accept backups (change storage).</summary>
    public IReadOnlyList<string> Storages { get; init; } = [];

    public string? Error { get; init; }

    /// <summary>An online node did not return its tasks: some runs may be incomplete (the mail waits).</summary>
    public bool TasksUnread { get; init; }
}

/// <summary>Scheduled backup as seen by the planner.</summary>
public sealed record BackupPlannerJobDto
{
    public required string DatacenterId { get; init; }
    public required BackupJobDto Job { get; init; }

    /// <summary>Displayed destination ("pbs-demo1": the PBS server of the storage, otherwise the storage).</summary>
    public string? TargetLabel { get; init; }

    /// <summary>Key of the destination (PBS server and datastore, or datacenter and storage): two backups going to it at the same time overlap.</summary>
    public string? TargetKey { get; init; }

    /// <summary>Estimated duration in minutes (average of the last successful runs); null: first time, unknown.</summary>
    public int? EstimatedMinutes { get; init; }

    /// <summary>The longest of the last successful runs, in minutes; null: unknown.</summary>
    public int? LongestMinutes { get; init; }
}

/// <summary>A run of a scheduled backup: its vzdump tasks (one per node) grouped together.</summary>
public sealed record BackupRunDto
{
    public required string DatacenterId { get; init; }

    /// <summary>Scheduled backup; empty for a manual backup.</summary>
    public required string JobId { get; init; }

    /// <summary>Backup started off schedule (no scheduled backup does the same thing).</summary>
    public bool Manual { get; init; }

    /// <summary>Planned run that did not take place ("not started").</summary>
    public bool Missed { get; init; }

    /// <summary>VM of a manual backup of a single VM.</summary>
    public int? VmId { get; init; }

    /// <summary>Name of this VM from the inventory; null: gone ("VM n" is then displayed).</summary>
    public string? VmName { get; init; }

    /// <summary>Planned time of the run.</summary>
    public DateTimeOffset ScheduledAt { get; init; }

    public DateTimeOffset Start { get; init; }

    /// <summary>End of the last task; null: running.</summary>
    public DateTimeOffset? End { get; init; }

    /// <summary>False if a task failed or ended with a warning.</summary>
    public bool Ok { get; init; } = true;

    /// <summary>True if the run ended with warnings only ("WARNINGS: 1"): successful, with a reservation; not a failure.</summary>
    public bool Warning { get; init; }

    /// <summary>Proxmox status of the first failed task ("job errors", "WARNINGS: 1").</summary>
    public string? Status { get; init; }

    /// <summary>Reason for the failure read in the log (first VM in error).</summary>
    public string? Error { get; init; }

    /// <summary>Volume written, read in the logs (bytes); null: not read.</summary>
    public long? Bytes { get; init; }

    /// <summary>Tasks of the run, one per node.</summary>
    public IReadOnlyList<BackupRunTaskDto> Tasks { get; init; } = [];

    /// <summary>UPID of the first task (log opened with one click).</summary>
    public string? Upid { get; init; }

    public string? Node { get; init; }
}

/// <summary>vzdump task of a run: its node, its UPID and its start (log).</summary>
public sealed record BackupRunTaskDto(string Node, string Upid, DateTimeOffset Start);

/// <summary>What a bulk action of the planner does on backups of the same datacenter.</summary>
public enum BackupJobsChange
{
    Enable,
    Disable,
    Storage,
    Schedule
}

/// <summary>Planner action on one or more backups of a datacenter (switch, bulk bar, drag).</summary>
public sealed record BackupJobsChangeRequest
{
    public BackupJobsChange Change { get; init; }
    public IReadOnlyList<string> JobIds { get; init; } = [];

    /// <summary>Storage (Storage) or Proxmox schedule (Schedule).</summary>
    public string? Value { get; init; }
}

/// <summary>Color of a datacenter, chosen with a click on its dot ("#7C5CFA", one from the palette).</summary>
public sealed record DatacenterColorRequest
{
    public string Color { get; init; } = "";
}

/// <summary>Outcome of a VM in a backup run.</summary>
public enum BackupGuestState
{
    Ok,
    Warning,
    Failed
}

/// <summary>A VM of a run (run page): its name, its outcome, its reason, its duration and what it wrote.</summary>
public sealed record BackupRunGuestDto(int VmId, string Name, BackupGuestState State, string? Message, int? Seconds, long? Bytes);

/// <summary>Page of a run (link in the mail): the backup, its destination, the run and each VM read in the logs.</summary>
public sealed record BackupRunReportDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public string Color { get; init; } = "";

    /// <summary>Name of the backup (comment, otherwise "pool X → storage"); null: off schedule.</summary>
    public string? JobName { get; init; }

    public string? Target { get; init; }
    public required BackupRunDto Run { get; init; }
    public IReadOnlyList<BackupRunGuestDto> Guests { get; init; } = [];

    /// <summary>Warning and error lines of the logs ("Explain").</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Logs read: false if one task's log could not be read (incomplete VMs).</summary>
    public bool Complete { get; init; } = true;
}
