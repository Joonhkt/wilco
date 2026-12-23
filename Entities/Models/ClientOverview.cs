namespace Entities.Models;

// Client page: one-page summary (VMs, access, monitoring, backups, history) and Operations tab (
// live tracking of a task).

/// <summary>Tone of an element of a client's page: colour of a gauge, a ring, a bar or a text.</summary>
public enum ClientTone
{
    Ok,
    Warning,
    Critical,

    /// <summary>Not applicable or unknown: grey.</summary>
    Muted
}

/// <summary>
///     Gauge of a VM's last backup (Backups block of the summary): age relative to the Health threshold (null: empty rail), tone, short
///     label and detail on hover.
/// </summary>
public sealed record ClientBackupGauge(double? Fraction, ClientTone Tone, string Label, string Title);

/// <summary>Tone of a line of a Semaphore task's Ansible log (live tracking).</summary>
public enum ClientLogTone
{
    Plain,

    /// <summary>"PLAY [...]", "TASK [...]", "PLAY RECAP".</summary>
    Task,

    Ok,
    Changed,
    Failed,
    Skipped
}
