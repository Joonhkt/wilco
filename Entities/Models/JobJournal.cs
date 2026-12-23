namespace Entities.Models;

/// <summary>Kind of a line in a step's log: the icon and the color derive from it.</summary>
public enum JobJournalKind
{
    /// <summary>Start of the step.</summary>
    Start,

    /// <summary>Progress message of the step.</summary>
    Message,

    /// <summary>Proxmox task started (clickable UPID).</summary>
    Task,

    /// <summary>Monitored wait: measurement, trend.</summary>
    Watch,

    /// <summary>Decision or answer from a person (manual action, retry, "continue anyway").</summary>
    Decision,

    /// <summary>Technical output (SSH, apt…), summarized.</summary>
    Output,

    /// <summary>End of the step.</summary>
    End
}

/// <summary>Event of a step kept in the database (job_step_events table): what its other fields no longer tell (messages, measurements, retries).</summary>
public sealed record JobJournalEvent(int Step, DateTimeOffset At, JobJournalKind Kind, string Text, string? Upid = null);

/// <summary>A line of the wilco log of a job, a subtask or a step.</summary>
public sealed record JobJournalLineDto
{
    /// <summary>Timestamp; null for a line of technical output (it is not dated).</summary>
    public DateTimeOffset? At { get; init; }

    public int Step { get; init; }

    /// <summary>Label of the step (filled in when the log covers several steps).</summary>
    public string StepLabel { get; init; } = "";

    public JobJournalKind Kind { get; init; }
    public required string Text { get; init; }

    /// <summary>UPID of the Proxmox task started: clickable, opens its Proxmox log.</summary>
    public string? Upid { get; init; }
}

/// <summary>wilco log of a job (all its steps), a subtask or a step.</summary>
public sealed record JobJournalDto
{
    public IReadOnlyList<JobJournalLineDto> Lines { get; init; } = [];

    /// <summary>The job is still running: the log grows, the window reads it again.</summary>
    public bool Running { get; init; }
}
