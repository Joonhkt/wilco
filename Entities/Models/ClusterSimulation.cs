namespace Entities.Models;

/// <summary>
///     Simulation of the maintenance of the whole cluster ("Simulate"): the launch checks replayed without writing anything, one line for
///     the datacenter then one per server in order, and the verdict.
/// </summary>
public sealed record ClusterSimulationDto
{
    /// <summary>Worst outcome of the lines: Ok, Warning (it passes, with warnings) or Blocking.</summary>
    public MaintenanceCheckStatus Status { get; init; }

    /// <summary>"It passes" or "Blocked: reason (server)".</summary>
    public string Summary { get; init; } = "";

    public IReadOnlyList<ClusterSimulationLineDto> Lines { get; init; } = [];

    /// <summary>No blocking line: the launch would pass.</summary>
    public bool Passes => Status != MaintenanceCheckStatus.Blocking;
}

/// <summary>One line of the simulation: the datacenter (Node null) or a server, its outcome and a short reason.</summary>
public sealed record ClusterSimulationLineDto
{
    public required string Label { get; init; }

    /// <summary>Server; null for the datacenter line (arming, quorum, Ceph, operation in progress).</summary>
    public string? Node { get; init; }

    public MaintenanceCheckStatus Status { get; init; }
    public string Reason { get; init; } = "";

    /// <summary>Server skipped (up to date, or already restarted): nothing would be done on it.</summary>
    public bool Passed { get; init; }

    /// <summary>The launch will ask a question for this server (VMs that cannot leave): the verdict says so.</summary>
    public bool Asks { get; init; }

    /// <summary>VMs named by the line (the one of the check it reuses), names only; empty otherwise.</summary>
    public IReadOnlyList<string> Guests { get; init; } = [];

    /// <summary>"Why?": one line per VM, its name first; empty otherwise.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
}
