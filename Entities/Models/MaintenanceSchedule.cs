namespace Entities.Models;

/// <summary>
///     Schedule a maintenance (or an evacuation, a return): the wizard's request and the launch time.
/// </summary>
public sealed record MaintenanceScheduleRequest
{
    public MaintenanceRequest Maintenance { get; init; } = new();

    /// <summary>Launch time (in the future, within the limit of the "Maintenance: latest scheduling" setting).</summary>
    public DateTimeOffset RunAt { get; init; }

    /// <summary>Schedule replaced (modified from Tasks), null for a new one.</summary>
    public int? Replaces { get; init; }

    /// <summary>Passkey signature of the schedule (production under "Production arming by passkey"); null otherwise.</summary>
    public PasskeyResponseRequest? Passkey { get; init; }
}

public enum ScheduledMaintenanceState
{
    /// <summary>Waiting for its time.</summary>
    Pending,

    /// <summary>Started at the scheduled time but refused (blocking check, right removed): nothing was done, the reason is kept.</summary>
    Failed,

    /// <summary>Reserved by the scheduler, launch in progress: can be neither cancelled nor modified, never started again.</summary>
    Running,

    /// <summary>Started at the scheduled time, the job has taken over; the row stays "Done" in the Scheduler (can be cleared, purged after a while).</summary>
    Done
}

/// <summary>Scheduled operation, at the top of Tasks › wilco jobs: at the scheduled time, it becomes a job like the others.</summary>
public sealed record ScheduledMaintenanceDto
{
    public int Id { get; init; }
    public required string DatacenterId { get; init; }
    public string DatacenterName { get; init; } = "";
    public required string Node { get; init; }

    /// <summary>"Maintenance of pve-demo3", "Evacuate pve-demo1"… (MaintenancePlanner.Title).</summary>
    public string Title { get; init; } = "";

    public DateTimeOffset RunAt { get; init; }

    /// <summary>Date of the scheduling (scheduler list, MCP list_planner).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    public string RequestedBy { get; init; } = "";
    public ScheduledMaintenanceState State { get; init; }

    /// <summary>Reason for a refusal at the scheduled time (<see cref="ScheduledMaintenanceState.Failed" />).</summary>
    public string? Message { get; init; }

    /// <summary>List only, once started: current state of its job; null when it is not known (purged, or not found). "Done" alone only says that it left.</summary>
    public JobState? LastJobState { get; init; }

    /// <inheritdoc cref="ActionScheduleDto.LastJobOnlyPassed" />
    public bool LastJobOnlyPassed { get; init; }
    /// <summary>The request as scheduled: reopens the wizard to modify it.</summary>
    public MaintenanceRequest Maintenance { get; init; } = new();
}
