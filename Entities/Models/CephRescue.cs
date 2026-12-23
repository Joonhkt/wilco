using Entities.Services;

namespace Entities.Models;

/// <summary>Stopped Ceph service (OSD "down", monitor out of quorum) and its cause, read with the SSH key ("ceph-diag", read-only).</summary>
public sealed record CephFailureDto
{
    /// <summary>Service name: "osd.4", "mon.pve-demo3".</summary>
    public required string Service { get; init; }

    /// <summary>"osd" or "mon".</summary>
    public required string Kind { get; init; }

    public required string Node { get; init; }

    /// <summary>Classified cause; only read when <see cref="Diagnosed" />.</summary>
    public CephFailureCause Cause { get; init; }

    /// <summary>The service also started before the monitor quorum.</summary>
    public bool BeforeQuorum { get; init; }

    /// <summary>The SSH key read the service state (otherwise <see cref="Note" /> says why not).</summary>
    public bool Diagnosed { get; init; }

    /// <summary>systemd state on one line ("failed (start-limit-hit)"), null when not read.</summary>
    public string? State { get; init; }

    /// <summary>Last 20 lines of the service log.</summary>
    public IReadOnlyList<string> Journal { get; init; } = [];

    /// <summary>A button can fix the failure: it was read, and it is neither a missing disk nor a refused key.</summary>
    public bool CanFix { get; init; }

    /// <summary>Why the cause is not read (missing SSH key, old script, unreachable node), null otherwise.</summary>
    public string? Note { get; init; }

    /// <summary>The node is in maintenance by the application: the stop is expected, nothing is broken (<see cref="Note" /> says so).</summary>
    public bool InMaintenance { get; init; }
}

/// <summary>Stopped Ceph services of a datacenter, with their cause; empty if everything runs.</summary>
public sealed record CephFailuresDto
{
    /// <summary>Datacenter read (the arming window needs it, including from the Health page).</summary>
    public DatacenterRef? Datacenter { get; init; }

    public IReadOnlyList<CephFailureDto> Items { get; init; } = [];

    /// <summary>Ceph operation in progress (an unblock cannot start at the same time).</summary>
    public string? RunningJobId { get; init; }

    public string? RunningJobTitle { get; init; }
}
