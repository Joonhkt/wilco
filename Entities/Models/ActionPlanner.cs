namespace Entities.Models;

/// <summary>Action of a schedule (action planner): an existing VM operation, reused as is.</summary>
public enum ActionStepKind
{
    Snapshot,
    PackagesUpdate,

    /// <summary>Deletes the snapshot taken earlier by the same sequence (a "Snapshot" action must precede it).</summary>
    DeleteSnapshot,
    Backup,
    Migrate,
    Reboot,
    Start,

    /// <summary>Clean shutdown (ACPI / agent).</summary>
    Shutdown,

    /// <summary>Cuts the power.</summary>
    ForceStop,

    /// <summary>Hardware reset, VMs only.</summary>
    Reset,

    /// <summary>Pauses, the RAM is kept.</summary>
    Suspend,

    /// <summary>Resumes from pause.</summary>
    Resume,

    /// <summary>Proxmox protection set.</summary>
    Protect,

    /// <summary>Proxmox protection removed.</summary>
    Unprotect,

    /// <summary>Rolls back to the last snapshot (the one from the sequence, otherwise the VM's most recent one); it stays.</summary>
    RollbackLast,

    /// <summary>Rolls back to the last snapshot, then deletes it.</summary>
    RollbackLastDelete,

    /// <summary>Moves the VM's disks to the chosen storage (<see cref="ActionStepDto.Storage" />).</summary>
    MoveDisks,

    /// <summary>Puts the VM under HA, in its current state.</summary>
    HaAdd,

    /// <summary>Takes the VM out of HA.</summary>
    HaRemove,

    /// <summary>Unplugs its network cards, the line is kept.</summary>
    NicUnplug,

    /// <summary>Plugs its network cards back in.</summary>
    NicPlug,

    /// <summary>Ejects the ISOs from all its drives.</summary>
    EjectCds,

    /// <summary>Node: Starts the powered-off node through its IPMI.</summary>
    NodeStart,

    /// <summary>Node: Shuts down the node, emptied first (maintenance, without waiting for it to be powered back on).</summary>
    NodeShutdown,

    /// <summary>Node: Reboots the node: emptied, rebooted, VMs brought back (maintenance).</summary>
    NodeReboot,

    /// <summary>Node: Full maintenance of the node (wizard).</summary>
    NodeMaintenance,

    /// <summary>Node: Evacuates the node's VMs to the others.</summary>
    NodeEvacuate,

    /// <summary>Node: Brings the evacuated VMs back to the node.</summary>
    NodeReturn,

    /// <summary>Node: Updates the node's packages, emptied first (maintenance).</summary>
    NodeUpdate,

    /// <summary>Node: Refreshes the package list (apt update only).</summary>
    NodeRefreshPackages,

    /// <summary>Node: Updates the SSH key script on the node.</summary>
    NodeSshScript,

    /// <summary>Node: Sets the CPU profile (<see cref="ActionStepDto.Governor" />).</summary>
    NodeGovernor,

    /// <summary>Node: Backs up the host's config to the PBS.</summary>
    NodeHostBackup,

    /// <summary>Cluster: Reboots all nodes, one by one: emptied, rebooted, VMs brought back.</summary>
    ClusterReboot,

    /// <summary>Cluster: Full shutdown: the VMs, then the nodes, in order (the run does not wait for the end).</summary>
    ClusterShutdown,

    /// <summary>Cluster: Restart: powered-off nodes started through their IPMI, then the VMs.</summary>
    ClusterStart,

    /// <summary>Cluster: Maintenance of all nodes, one after the other (update and reboot).</summary>
    ClusterMaintenance,

    /// <summary>Cluster: Updates all nodes, one after the other, reboot if needed.</summary>
    ClusterUpdate,

    /// <summary>Cluster: Rebalances the RAM: live migrations suggested by the tool.</summary>
    ClusterRebalance,

    /// <summary>Cluster: Updates the SSH key script on all nodes.</summary>
    ClusterSshScript,

    /// <summary>Cluster: Renews the certificates of all nodes.</summary>
    ClusterCertificates,

    /// <summary>Cluster: Ceph: archives the recent crashes.</summary>
    CephCleanAlerts,

    /// <summary>Cluster: Ceph: mutes past transient alerts.</summary>
    CephPastEvents,

    /// <summary>PBS: verifies each datastore of the server.</summary>
    PbsVerify,

    /// <summary>PBS: prunes each datastore (retention).</summary>
    PbsPrune,

    /// <summary>PBS: garbage collection of each datastore.</summary>
    PbsGarbageCollect,

    /// <summary>PBS: updates the server's SSH key script.</summary>
    PbsSshScript,

    /// <summary>Docker: starts each stack of the host.</summary>
    DockerStart,

    /// <summary>Docker: stops each stack of the host.</summary>
    DockerStop,

    /// <summary>Docker: restarts each stack of the host.</summary>
    DockerRestart,

    /// <summary>Docker: updates each stack (images pulled, restart).</summary>
    DockerUpdate,

    /// <summary>Node: renews the certificate of this node only.</summary>
    NodeCertificate,

    /// <summary>Node: firmware already offered by the IPMI, node emptied first.</summary>
    NodeFirmware,

    /// <summary>Cluster: Ceph: aligns the versions, each outdated node one after the other.</summary>
    CephAlign,

    /// <summary>Datacenter: backs up only the VMs that no job covers.</summary>
    BackupUncovered,

    /// <summary>Datacenter: removes deleted VMs from the backup jobs.</summary>
    BackupJobsCleanup,

    /// <summary>Datacenter: enables or turns off a backup job.</summary>
    BackupJobSwitch,

    /// <summary>Datacenter: sends the report by mail right away.</summary>
    ReportSend,

    /// <summary>Datacenter: reads the vulnerabilities of its VMs again, then the databases.</summary>
    VulnerabilityScan,

    /// <summary>Datacenter: runs the detection of the VMs' services.</summary>
    ServicesDetect,

    /// <summary>Datacenter: tests the connection with the saved token.</summary>
    ConnectionTest,

    /// <summary>Datacenter: checks the token's rights, read-only.</summary>
    TokenRights,

    /// <summary>Docker: forces the restart of each stack (without a stop timeout).</summary>
    DockerForceRestart,

    /// <summary>Docker: forces each stack to stop (kill).</summary>
    DockerKill,

    /// <summary>PBS: reboots the server.</summary>
    PbsReboot,

    /// <summary>PBS: shuts down the server.</summary>
    PbsShutdown,

    /// <summary>PBS: updates the server's packages with the SSH key.</summary>
    PbsUpdate,

    /// <summary>PBS: tests the connection with the token.</summary>
    PbsTestConnection,

    /// <summary>PBS: verifies the chosen backup groups of a datastore.</summary>
    PbsVerifyGroups
}

/// <summary>
///     Target type of a schedule: only one per schedule. Ticked VMs and nodes = fixed list; cluster and datacenter = the object,
///     read again at run time (its nodes and VMs at that moment); PBS and Docker = the chosen object.
/// </summary>
public enum PlanTargetKind
{
    Vm,
    Node,
    Cluster,
    Datacenter,
    Pbs,
    Docker
}

/// <summary>When a schedule runs: once, or each day, week (chosen days) or month (day of the month), at a given time; no cron.</summary>
public enum ActionRepeat
{
    Once,
    Daily,
    Weekly,
    Monthly
}

/// <summary>Where a planner row comes from: an action schedule, or a scheduled maintenance / evacuation carried over.</summary>
public enum ActionScheduleSource
{
    Planner,
    Maintenance
}

/// <summary>Displayed state of a schedule (<see cref="Services.ActionScheduleRules.State" />).</summary>
public enum ActionScheduleState
{
    Active,
    Scheduled,
    Paused,

    /// <summary>"Once" that ran successfully: nothing more to come.</summary>
    Done,
    Refused
}

/// <summary>Outcome of the last run.</summary>
public enum ActionRunOutcome
{
    /// <summary>Job started (its outcome is in Tasks).</summary>
    Started,

    /// <summary>Nothing started: not armed, rights removed, time exceeded by too much…</summary>
    Refused
}

/// <summary>An action of the sequence, with only its relevant parameters.</summary>
public sealed record ActionStepDto
{
    public ActionStepKind Kind { get; init; }

    /// <summary>Snapshot: desired name; empty: "planif_AAAAMMJJ_HHMM" (planned time).</summary>
    public string? SnapshotName { get; init; }

    /// <summary>Snapshot: with the RAM.</summary>
    public bool IncludeRam { get; init; }

    /// <summary>Migrate: target node.</summary>
    public string? TargetNode { get; init; }

    /// <summary>Migrate: live (VM powered on).</summary>
    public bool Online { get; init; } = true;

    /// <summary>Back up: storage; Move disks: target storage; Migrate: destination storage of the local disks (empty: none).</summary>
    public string? Storage { get; init; }

    /// <summary>Back up: mode (snapshot by default on the Proxmox side).</summary>
    public BackupMode? BackupMode { get; init; }

    /// <summary>Package update: reboot at the end if needed.</summary>
    public bool Reboot { get; init; }

    /// <summary>Set a node's CPU profile: desired governor (performance, ondemand, powersave).</summary>
    public string? Governor { get; init; }

    /// <summary>Backup job to enable or turn off.</summary>
    public string? BackupJob { get; init; }

    /// <summary>True: enable the job; false: turn it off.</summary>
    public bool JobEnabled { get; init; } = true;

    /// <summary>Verify groups of a PBS: the chosen groups of the <see cref="Storage" /> datastore.</summary>
    public IReadOnlyList<PbsGroupRef>? Groups { get; init; }
}

/// <summary>When: "once" (date and time) or repetition + time, in the server's time zone (like scheduled maintenances).</summary>
public sealed record ActionScheduleWhen
{
    public ActionRepeat Repeat { get; init; }

    /// <summary>Once: date and time.</summary>
    public DateTimeOffset? RunAt { get; init; }

    /// <summary>Repetition: server local time.</summary>
    public TimeOnly? Time { get; init; }

    /// <summary>Each week: chosen days.</summary>
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];

    /// <summary>Each month: day of the month (1 to 31; shorter month: its last day).</summary>
    public int? DayOfMonth { get; init; }
}

/// <summary>Create or edit a schedule.</summary>
public sealed record ActionScheduleRequest
{
    public string DatacenterId { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Target type (only one per schedule).</summary>
    public PlanTargetKind TargetKind { get; init; }

    /// <summary>Ticked nodes (Node type): fixed list.</summary>
    public IReadOnlyList<string> NodeNames { get; init; } = [];

    /// <summary>Cluster, datacenter, PBS or Docker: id of the targeted object; null for VMs and nodes.</summary>
    public string? TargetId { get; init; }

    public IReadOnlyList<int> VmIds { get; init; } = [];
    public IReadOnlyList<ActionStepDto> Steps { get; init; } = [];
    public ActionScheduleWhen When { get; init; } = new();
    public bool Active { get; init; } = true;

    /// <summary>Passkey signature of the schedule (production under "Production arming by passkey"); null otherwise.</summary>
    public PasskeyResponseRequest? Passkey { get; init; }
}

/// <summary>A planner row: action schedule, or scheduled maintenance / evacuation carried over (link to its page).</summary>
public sealed record ActionScheduleDto
{
    public int Id { get; init; }
    public ActionScheduleSource Source { get; init; }
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Target type (only one per schedule).</summary>
    public PlanTargetKind TargetKind { get; init; }

    /// <summary>Ticked nodes (Node type): fixed list.</summary>
    public IReadOnlyList<string> NodeNames { get; init; } = [];

    /// <summary>Cluster, datacenter, PBS or Docker: id of the targeted object; null for VMs and nodes.</summary>
    public string? TargetId { get; init; }

    public IReadOnlyList<int> VmIds { get; init; } = [];
    public IReadOnlyList<ActionStepDto> Steps { get; init; } = [];
    public ActionScheduleWhen When { get; init; } = new();
    public bool Active { get; init; }
    public string Author { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? NextRunAt { get; init; }
    public DateTimeOffset? LastRunAt { get; init; }
    public ActionRunOutcome? LastOutcome { get; init; }

    /// <summary>Reason for a refusal, or nothing.</summary>
    public string? LastMessage { get; init; }

    /// <summary>Job of the last run (Tasks).</summary>
    public string? LastJobId { get; init; }

    /// <summary>List only: current state of that job, null without one (never run, or its job purged or not found). "Started" alone does not say how it ended.</summary>
    public JobState? LastJobState { get; init; }

    /// <summary>List only: that job ended without a failure, but a person skipped everything it had to do: "Skipped", never "Done".</summary>
    public bool LastJobOnlyPassed { get; init; }

    /// <summary>
    ///     One schedule read (never the list): not approved as it is on production, or its servers are no longer protected as when it was approved. Any
    ///     save asks for the arming, a new name included.
    /// </summary>
    public bool IsToSave { get; init; }

    /// <summary>
    ///     Paused by wilco (it waits for an approval, was refused its only time, or lost its author or its target), not by a person: saved with
    ///     <see cref="ActionScheduleRequest.Active" />, it goes on at its next time. The window sends it so.
    /// </summary>
    public bool StoppedByWilco { get; init; }

    /// <summary>Row carried over: page where it is managed; null for an action schedule.</summary>
    public string? Link { get; init; }

    /// <summary>Warnings when saving (never a refusal): another schedule targets the same VM at the same minute.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A planned run in the calendar (action schedule or scheduled maintenance).</summary>
public sealed record ActionAgendaItemDto
{
    public ActionScheduleSource Source { get; init; }
    public int ScheduleId { get; init; }
    public string Title { get; init; } = "";
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";
    public DateTimeOffset At { get; init; }
    public int VmCount { get; init; }
    public PlanTargetKind TargetKind { get; init; }
    public IReadOnlyList<ActionStepKind> Steps { get; init; } = [];
    public string? Link { get; init; }

    /// <summary>Actual (past) run: started or refused; empty for an upcoming run.</summary>
    public ActionRunOutcome? Outcome { get; init; }

    /// <summary>Reason for the refusal, if the run was refused.</summary>
    public string? Message { get; init; }

    /// <summary>Current state of the job started by this run (succeeded, failed, running); empty if it started nothing.</summary>
    public JobState? JobState { get; init; }

    /// <summary>
    ///     Duration in minutes: past run, that of its job; upcoming, the average of the last runs; maintenance, its planned duration;
    ///     empty if unknown.
    /// </summary>
    public int? EstimatedMinutes { get; init; }

    /// <summary>Upcoming: the longest of the last runs (minutes); empty if unknown.</summary>
    public int? LongestMinutes { get; init; }
}
