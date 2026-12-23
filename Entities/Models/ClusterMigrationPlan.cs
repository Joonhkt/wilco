using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Verdict of the "The whole cluster" migration plan, for one step or for the whole plan.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClusterPlanVerdict>))]
public enum ClusterPlanVerdict
{
    /// <summary>Every VM that leaves finds a place below the Health threshold.</summary>
    Feasible,

    /// <summary>Feasible, but a target goes above the Health threshold (below the maintenance ceiling): "Launch" stays allowed.</summary>
    Reserve,

    /// <summary>A running VM has nowhere to go, or cannot leave: the maintenance of this server would be refused when its turn comes.</summary>
    Impossible
}

/// <summary>
///     Simulated migration plan of "The whole cluster": one step per server to process, in the chosen order, with the VMs that leave, their
///     target and the RAM of each node after the step; computed by the same core as the launch.
/// </summary>
public sealed record ClusterPlanDto
{
    public ClusterPlanVerdict Verdict { get; init; }

    /// <summary>First impossible step (1, 2…), null otherwise.</summary>
    public int? BlockedStep { get; init; }

    /// <summary>Verdict sentence: the reason for an impossible plan, the target above the threshold for a reserve being used; null: feasible.</summary>
    public string? Reason { get; init; }

    /// <summary>Highest RAM reached by a target during the plan (0 to 1), and that node.</summary>
    public double Peak { get; init; }

    public string? PeakNode { get; init; }

    /// <summary>Nodes of the cluster (rows of the diagram), RAM before the launch.</summary>
    public IReadOnlyList<ClusterPlanNodeDto> Nodes { get; init; } = [];

    public IReadOnlyList<ClusterPlanStepDto> Steps { get; init; } = [];

    /// <summary>Maintenance ceiling (95 % by default) and Health threshold (80 %), in %.</summary>
    public int CeilingPercent { get; init; }

    public int WarningPercent { get; init; }

    /// <summary>Variant: the VMs do not come back between two servers (the RAM of each step takes the previous ones into account).</summary>
    public bool KeepMoved { get; init; }

    /// <summary>"Zone by zone": the server groups this plan follows, each one "together" or its reason for the fallback; empty without the option.</summary>
    public IReadOnlyList<ClusterZoneDto> Zones { get; init; } = [];

    /// <summary>VMs of the cluster on local disk, largest first, with their choice (migrate or shut down): empty, nothing is shown.</summary>
    public IReadOnlyList<ClusterLocalDiskGuestDto> LocalDiskGuests { get; init; } = [];

    /// <summary>Target nodes that receive local disks without having their storage: destination storage to choose (empty at first).</summary>
    public IReadOnlyList<ArrivalChoiceDto> ArrivalChoices { get; init; } = [];

    /// <summary>
    ///     Stopped VMs and containers of the servers to evacuate (except those on local disk, which already have their choice), with "migrate"
    ///     or "leave on the node": empty, nothing is shown.
    /// </summary>
    public IReadOnlyList<ClusterStoppedGuestDto> StoppedGuests { get; init; } = [];
}

/// <summary>Stopped VM or container before launching "All nodes": it leaves with the others (default) or stays on its server.</summary>
public sealed record ClusterStoppedGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";

    /// <summary>Left on its server (the person's choice); otherwise it is migrated.</summary>
    public bool Stays { get; init; }
}

/// <summary>VM on local disk before launching "All nodes": its local disks and its choice.</summary>
public sealed record ClusterLocalDiskGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";

    /// <summary>Largest local disk and total, in bytes.</summary>
    public long Largest { get; init; }

    public long Total { get; init; }

    /// <summary>Choice applied: the person's, otherwise the default from the threshold.</summary>
    public MaintenanceLocalDisks Choice { get; init; }

    /// <summary>
    ///     Stopped VM without a storage of the same type on any node: the shared storages its disk can be moved to (Ceph first, free space,
    ///     greyed out without safe room). Empty: the "move the disk" choice does not exist for this VM.
    /// </summary>
    public IReadOnlyList<ClusterDiskTargetDto> DiskTargets { get; init; } = [];

    /// <summary>Storage selected for moving the disk (choice <see cref="MaintenanceLocalDisks.MoveDisk" />), otherwise null.</summary>
    public string? MoveStorage { get; init; }

    /// <summary>Storage chosen by the person that no longer has room: <see cref="MoveStorage" /> replaces it (null: VM left), and this is stated.</summary>
    public string? ReplacedStorage { get; init; }
}

/// <summary>A shared storage where the local disk of a stopped VM can be moved: its free space, and whether it is safe.</summary>
public sealed record ClusterDiskTargetDto
{
    public string Storage { get; init; } = "";
    public string Type { get; init; } = "";
    public long Free { get; init; }

    /// <summary>The disks fit (margin of <c>DiskMovePlanner.Fits</c>, including VMs already planned on this storage).</summary>
    public bool Safe { get; init; }

    /// <summary>Why the storage is greyed out; null if it is safe.</summary>
    public string? Reason { get; init; }
}

/// <summary>A node of the cluster, before launching.</summary>
public sealed record ClusterPlanNodeDto
{
    public required string Node { get; init; }
    public long MemUsed { get; init; }

    /// <summary>RAM used by its running VMs; the rest of <see cref="MemUsed" /> is the system's (Ceph, ARC, services).</summary>
    public long MemGuests { get; init; }

    public long MemTotal { get; init; }
    public bool HaMaster { get; init; }
}

/// <summary>A step of the plan: a server empties, its VMs leave, then come back (except in the variant).</summary>
public sealed record ClusterPlanStepDto
{
    /// <summary>Step number (1, 2…).</summary>
    public int Number { get; init; }

    public required string Node { get; init; }
    public ClusterPlanVerdict Verdict { get; init; }

    /// <summary>Reason for an impossible step (VM without room, VM that cannot leave), otherwise target above the threshold.</summary>
    public string? Reason { get; init; }

    /// <summary>
    ///     Some VMs have no verifiable room because the RAM of other nodes is unreadable (Sys.Audit right of the token): "RAM unreadable",
    ///     never "no room". <see cref="UnreadableNodes" />: those nodes.
    /// </summary>
    public bool RamUnreadable { get; init; }

    public IReadOnlyList<string> UnreadableNodes { get; init; } = [];

    /// <summary>Each other node: its RAM before the step, the RAM added by the VMs that arrive.</summary>
    public IReadOnlyList<ClusterPlanLoadDto> Loads { get; init; } = [];

    /// <summary>VMs of the server at this step and their target (same shape as the preview of a node: the detail reuses "Where the VMs go").</summary>
    public IReadOnlyList<MaintenanceGuestDto> Guests { get; init; } = [];

    /// <summary>Receiving nodes, for the "Where the VMs go" flow of the step.</summary>
    public IReadOnlyList<MaintenanceTargetDto> Targets { get; init; } = [];

    /// <summary>Running VMs without room: "Shut it down during step N" adds them to the shut down VMs (<see cref="MaintenanceRequest.ShutdownVmIds" />).</summary>
    public IReadOnlyList<int> ShutdownSuggestion { get; init; } = [];

    /// <summary>VMs that leave, VMs shut down during the step.</summary>
    public int Leaving { get; init; }

    public int ShutDown { get; init; }

    /// <summary>Highest RAM of a target after the step (0 to 1).</summary>
    public double Peak { get; init; }
}

/// <summary>A node during a step: RAM before, RAM added, VMs that arrive (including through HA).</summary>
public sealed record ClusterPlanLoadDto
{
    public required string Node { get; init; }
    public long MemUsed { get; init; }

    /// <summary>
    ///     RAM used by the running VMs that stayed there since the previous step (green); the rest of <see cref="MemUsed" />, minus
    ///     <see cref="MemReturned" />, is the system's.
    /// </summary>
    public long MemGuests { get; init; }

    public long MemAdded { get; init; }

    /// <summary>
    ///     RAM used by the running VMs that came back to their node after the maintenance of the previous step (they were not there, hence
    ///     blue); included in <see cref="MemUsed" />, to add to <see cref="MemAdded" /> for the blue part.
    /// </summary>
    public long MemReturned { get; init; }

    /// <summary>VMs that came back (including shut down ones) and, among them, the shut down ones (no RAM).</summary>
    public int Returned { get; init; }

    public int ReturnedStopped { get; init; }
    public long MemTotal { get; init; }
    public int Arriving { get; init; }

    /// <summary>Shut down VMs among those that arrive: they take no RAM.</summary>
    public int ArrivingStopped { get; init; }

    /// <summary>Running VMs that arrive without a readable used RAM: their allocated RAM is counted.</summary>
    public int ArrivingUnread { get; init; }

    /// <summary>VMs that arrive through HA (target predicted by our rules, HA chooses on its own): dotted arrow.</summary>
    public int ArrivingByHa { get; init; }

    /// <summary>Receives nothing at this step: in maintenance, excluded, or unknown RAM.</summary>
    public string? Unavailable { get; init; }
}
