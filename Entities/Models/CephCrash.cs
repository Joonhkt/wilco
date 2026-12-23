namespace Entities.Models;

/// <summary>
///     A recent crash of a Ceph daemon that Ceph has not archived yet (ceph crash ls-new): what keeps the alert "N daemons have recently
///     crashed".
/// </summary>
public sealed record CephCrashDto
{
    /// <summary>Ceph identifier of the crash ("2026-10-24T10:15:02.123456Z_uuid"), the one that is archived.</summary>
    public required string Id { get; init; }

    /// <summary>Crashed daemon ("osd.3", "mgr.pve1").</summary>
    public required string Daemon { get; init; }

    /// <summary>Node where it was running (empty if Ceph does not say).</summary>
    public string Node { get; init; } = "";

    /// <summary>When it crashed (null: unreadable date).</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>
///     "Clean up the alerts" on the Ceph page, read again on opening: the recent crashes that will be archived, and the alerts that remain
///     afterwards (never hidden, with their reason). <see cref="CanClean" /> false: <see cref="Blocked" /> says why.
/// </summary>
public sealed record CephAlertsDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>Ceph health from the last reading (HEALTH_OK, HEALTH_WARN, HEALTH_ERR).</summary>
    public string Health { get; init; } = "";

    /// <summary>Recent crashes not archived yet, from most recent to oldest.</summary>
    public IReadOnlyList<CephCrashDto> Crashes { get; init; } = [];

    /// <summary>
    ///     Past BlueStore slow operations (BLUESTORE_SLOW_OP_ALERT) that will be muted: only if no slow operation is
    ///     in progress (<see cref="Services.CephPastAlertRules" />). Empty otherwise.
    /// </summary>
    public IReadOnlyList<CephCheckDto> SlowOps { get; init; } = [];

    /// <summary>Mute duration for past slow operations, in seconds: the lifetime of the alert in Ceph (24 h by default).</summary>
    public int MuteSeconds { get; init; }

    /// <summary>Alerts that the cleanup does not touch: they remain, cleaning up never hides them.</summary>
    public IReadOnlyList<CephCheckDto> Remaining { get; init; } = [];

    /// <summary>Node through which the maintenance SSH key reads and archives.</summary>
    public string? Node { get; init; }

    /// <summary>At least one crash to archive or one past slow operation to hide, and nothing preventing it.</summary>
    public bool CanClean { get; init; }

    /// <summary>Why cleaning up is not possible (nothing to clean up, SSH key not ready, Ceph operation in progress, failed reading).</summary>
    public string? Blocked { get; init; }
}

/// <summary>Cleanup request: the crashes that the window was showing. Only those are archived, and only if they are still there.</summary>
public sealed record CephAlertsCleanRequest
{
    public IReadOnlyList<string> Ids { get; init; } = [];

    /// <summary>Codes of the past slow operations that the window was showing (BLUESTORE_SLOW_OP_ALERT): hidden only if they are still past when read again.</summary>
    public IReadOnlyList<string> Codes { get; init; } = [];
}

/// <summary>Result of the cleanup: crashes archived, slow operations hidden, and the alerts that remain (read again).</summary>
public sealed record CephAlertsCleanDto
{
    public IReadOnlyList<CephCrashDto> Archived { get; init; } = [];

    /// <summary>Alerts muted (codes) and for how many seconds.</summary>
    public IReadOnlyList<string> Muted { get; init; } = [];

    public int MuteSeconds { get; init; }
    public IReadOnlyList<CephCheckDto> Remaining { get; init; } = [];
    public string Health { get; init; } = "";
}
