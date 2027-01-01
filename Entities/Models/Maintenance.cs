using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Operations of the "Node maintenance" wizard, to tick (each becomes a subtask of the job, in this order).</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceOperations>))]
public enum MaintenanceOperations
{
    None = 0,

    /// <summary>Prepare: noout on Ceph (HA maintenance is the "Put in maintenance" operation).</summary>
    Prepare = 1,

    /// <summary>Evacuate: all the VMs / CTs that can be migrated to the other nodes, followed until the real end.</summary>
    Evacuate = 2,

    /// <summary>Update the node (Semaphore, Proxmox console or by hand).</summary>
    Update = 4,

    /// <summary>Reboot the node (if required or always) and wait for its return. Mutually exclusive with <see cref="Shutdown" />.</summary>
    Reboot = 8,

    /// <summary>Check: node online, Ceph healthy, noout removed.</summary>
    Control = 16,

    /// <summary>Recover: bring back the evacuated VMs and restart those shut down during the maintenance.</summary>
    Return = 32,

    /// <summary>
    ///     Put into maintenance: HA maintenance of the node ("ha-manager crm-command node-maintenance enable", no API endpoint: guided
    ///     manual action, validated by itself as soon as the node's HA agent is seen in maintenance).
    /// </summary>
    HaMaintenance = 64,

    /// <summary>
    ///     Shut down the node once empty (clean shutdown), wait until it is offline, then for it to be powered on again (by hand): validated by
    ///     itself as soon as it is seen online again, then checked, its VMs brought back. Mutually exclusive with <see cref="Reboot" />,
    ///     not in <see cref="All" />.
    /// </summary>
    Shutdown = 128,

    /// <summary>Leave maintenance: end of the node's HA maintenance (guided manual action, validated by itself once it is no longer seen in it).</summary>
    HaExit = 256,

    /// <summary>
    ///     Back up the host just before the update: copy of its configuration to the PBS through the host backup
    ///     path, only when it is useful (<see cref="Services.MaintenanceHostBackupRules" />); never without "Update".
    /// </summary>
    BackupHost = 512,

    /// <summary>All the operations offered by default (Reboot rather than Shut down).</summary>
    All = Prepare | HaMaintenance | Evacuate | BackupHost | Update | Reboot | Control | HaExit | Return,

    /// <summary>All known operations (Shut down included).</summary>
    Known = All | Shutdown
}

/// <summary>
///     Major step of the wizard's timeline: "Prepare" (noout, evacuation, HA maintenance) and "After the operation"
///     (check, leave maintenance, recovery) group their operations below them; the others are one operation each.
/// </summary>
public enum MaintenanceFriseStage
{
    Prepare,
    BackupHost,
    Update,
    Power,
    After
}

/// <summary>A major step of the timeline and its operations, in the order in which they follow one another.</summary>
public sealed record MaintenanceFriseGroup(MaintenanceFriseStage Stage, IReadOnlyList<MaintenanceOperations> Items)
{
    /// <summary>Lit as soon as one of its operations is; greyed out when none is.</summary>
    public bool IsOn(MaintenanceOperations effective) => Items.Any(o => effective.HasFlag(o));

    /// <summary>Its operations are listed under the large circle (Prepare, After the operation), instead of it being one itself.</summary>
    public bool HasDetails => Stage is MaintenanceFriseStage.Prepare or MaintenanceFriseStage.After;
}

/// <summary>Action of the whole-cluster maintenance: on each server, one after the other.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClusterMaintenanceAction>))]
public enum ClusterMaintenanceAction
{
    /// <summary>Empty, update, reboot if needed, bring back the VMs; an up-to-date server is skipped.</summary>
    Update,

    /// <summary>Empty, reboot, bring back the VMs, without an update.</summary>
    Reboot,

    /// <summary>Empty then bring back the VMs (balance test): neither update nor reboot.</summary>
    MoveOnly
}

/// <summary>Reboot of the node after the update.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceRebootMode>))]
public enum MaintenanceRebootMode
{
    /// <summary>Only if a kernel newer than the running one is installed.</summary>
    IfRequired,
    Always,

    /// <summary>Never (kept for the API: the wizard no longer offers it, unticking "Reboot" has the same effect).</summary>
    Never
}

/// <summary>Way of updating the node.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceUpdateMode>))]
public enum MaintenanceUpdateMode
{
    /// <summary>
    ///     SSH key of the application (Integrations › Proxmox nodes): apt-get update then dist-upgrade through the node's restricted script.
    ///     First in the list: preferred when available.
    /// </summary>
    Ssh,

    /// <summary>Semaphore (Ansible) "node update" template, configured in Settings.</summary>
    Semaphore,

    /// <summary>Proxmox console, like the "Upgrade" button of its interface (pveupgrade), driven by the application.</summary>
    Console,

    /// <summary>By hand: the job waits for "Done".</summary>
    Manual
}

/// <summary>Running VMs that cannot leave the node (local disk, PCI/USB device).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceNonMigratable>))]
public enum MaintenanceNonMigratable
{
    /// <summary>Refuse the maintenance as long as they are running (update, reboot).</summary>
    Cancel,

    /// <summary>Shut them down cleanly during the maintenance, then restart them during recovery.</summary>
    Shutdown
}

/// <summary>VMs on a local disk, maintenance of all the nodes: migrated with their disks, or left and shut down.</summary>
public enum MaintenanceLocalDisks
{
    /// <summary>Live migration with the local disks to the target of the plan, then return like the other VMs.</summary>
    Migrate,

    /// <summary>Left on their server: clean shutdown before its reboot, started again on its return (only those that were running).</summary>
    Shutdown,

    /// <summary>
    ///     Stopped VM without a storage of the same type on any node: its disk is first moved to a shared storage (preferably Ceph),
    ///     then it migrates normally. The storage comes from <see cref="ClusterUpdateRequest.LocalDiskStorages" />.
    /// </summary>
    MoveDisk
}

/// <summary>Outcome of a check before maintenance.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaintenanceCheckStatus>))]
public enum MaintenanceCheckStatus
{
    Ok,
    Info,
    Warning,

    /// <summary>The maintenance cannot be started (the job would refuse it too).</summary>
    Blocking
}

/// <summary>Maintenance request for a node: ticked operations and choices from the preview.</summary>
public sealed record MaintenanceRequest
{
    /// <summary>
    ///     Evacuation: destination storage of the local disks per target node (node → storage), chosen in the launch window;
    ///     kept for resuming. A node without a choice: migration of its VMs with local disks is refused (audited), never a storage picked by default.
    /// </summary>
    public IReadOnlyDictionary<string, string> ArrivalStorages { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public MaintenanceOperations Operations { get; init; } = MaintenanceOperations.All;
    public MaintenanceRebootMode Reboot { get; init; } = MaintenanceRebootMode.IfRequired;

    /// <summary>Update mode; null: the first available one (Semaphore, console, by hand).</summary>
    public MaintenanceUpdateMode? UpdateMode { get; init; }

    public MaintenanceNonMigratable NonMigratable { get; init; } = MaintenanceNonMigratable.Cancel;

    /// <summary>VMs on a local disk left on their server and shut down (maintenance of all the nodes, per-VM choice resolved by the API).</summary>
    public IReadOnlyList<int> LocalDiskShutdownVmIds { get; init; } = [];

    /// <summary>"Update only": packages updated in place, without emptying or rebooting the node; the VMs stay.</summary>
    public bool UpdateInPlace { get; init; }

    /// <summary>"Update only", these packages alone (NodeSshRules.UpgradeOnlyArgument); empty: everything that is pending.</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>VMs whose local CD (ISO of a non-shared storage) is removed just before their migration ("Remove the CD then migrate").</summary>
    public IReadOnlyList<int> EjectCdVmIds { get; init; } = [];

    /// <summary>
    ///     Stopped VMs whose local disk is first moved to a shared storage (VM → storage), before the first server (maintenance of
    ///     all the nodes, per-VM choice resolved by the API).
    /// </summary>
    public IReadOnlyDictionary<int, string> LocalDiskMoves { get; init; } = new Dictionary<int, string>();

    /// <summary>
    ///     Markers (name, creation) of each VM in <see cref="LocalDiskMoves" />, taken when the wizard is confirmed and kept with the job:
    ///     checked again before each move, including on resuming after a stop (another VM under that number: disk left alone).
    /// </summary>
    public IReadOnlyList<GuestIdentity> LocalDiskMoveIdentities { get; init; } = [];

    /// <summary>Delete the snapshots that block the migration of a running VM (local disk), just before the migrations.</summary>
    public bool DeleteSnapshots { get; init; }

    /// <summary>VMs whose blocking snapshots are deleted so that they can leave, chosen one by one (<see cref="DeleteSnapshots" />: all of them).</summary>
    public IReadOnlyList<int> DeleteSnapshotVmIds { get; init; } = [];

    /// <summary>
    ///     Snapshots that the person saw before asking for their deletion (VM → names): one taken since is never deleted, its VM stays. Null: those
    ///     read when the maintenance is launched or scheduled.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>>? SnapshotsSeen { get; init; }

    /// <summary>
    ///     Scheduled maintenance: markers (name, creation) of the VMs named by the choices, taken when scheduling; another VM under one of these
    ///     numbers at the set time: nothing is launched.
    /// </summary>
    public IReadOnlyList<GuestIdentity> ChosenIdentities { get; init; } = [];

    /// <summary>Migrations run at the same time (0: the value offered by default in Settings).</summary>
    public int Parallelism { get; init; }

    /// <summary>
    ///     Migrations with local disks run at the same time from the node being emptied, at the start (0: the value from Settings); goes down one
    ///     notch on each failure caused by the load, down to 1.
    /// </summary>
    public int LocalDiskParallelism { get; init; }

    /// <summary>
    ///     VMs chosen to be shut down during the maintenance instead of leaving (not enough room elsewhere): restarted during
    ///     recovery.
    /// </summary>
    public IReadOnlyList<int> ShutdownVmIds { get; init; } = [];

    /// <summary>
    ///     Stopped VMs and containers that the person leaves on the node ("Leave on the node"), instead of migrating them with the others:
    ///     if absent from the list, they leave (default). A running VM is never read from it.
    /// </summary>
    public IReadOnlyList<int> StoppedStayVmIds { get; init; } = [];

    /// <summary>
    ///     Running VMs that the person leaves on, on the node ("Leave it running on the node", partial maintenance): they
    ///     neither leave nor are shut down. Before an update or a reboot of the node, the "node not empty" question picks them up.
    /// </summary>
    public IReadOnlyList<int> RunningStayVmIds { get; init; } = [];

    /// <summary>
    ///     Evacuated VMs that "Recover" does not bring back ("Leave it on the node where it is"): they do not move and no longer await
    ///     their return.
    /// </summary>
    public IReadOnlyList<int> ReturnStayVmIds { get; init; } = [];

    /// <summary>VMs that "Recover" brings back anyway, refused only by the reserve: reserve ignored, never beyond the physical RAM.</summary>
    public IReadOnlyList<int> ReturnAnywayVmIds { get; init; } = [];

    /// <summary>
    ///     Running VMs without room under the reserve, which the person chose to move anyway ("Continue and move it anyway"):
    ///     they go to the host with the most free room, RAM reserve ignored (the physical RAM of the host always holds them).
    /// </summary>
    public IReadOnlyList<int> MoveAnywayVmIds { get; init; } = [];

    /// <summary>
    ///     Nodes excluded from the evacuation plan (one click on a host in "Where the VMs go"): they receive nothing, the plan is
    ///     recomputed over the others; whatever no longer fits joins the VMs that cannot be migrated.
    /// </summary>
    public IReadOnlyList<string> ExcludedNodes { get; init; } = [];

    /// <summary>"by hand" operations: the job waits for a go-ahead ("Start the step") before each one; the others follow on by themselves.</summary>
    public MaintenanceOperations ManualOperations { get; init; }
}

/// <summary>"Only entry point" warning of the preview: the text, and the fallback URL proposed (another known node) for the setting.</summary>
public sealed record EntryDoorWarningDto(string Message, string? SuggestedUrl, bool Rerouted = false);

/// <summary>Check before maintenance (quorum, Ceph, backups, load, VMs that cannot be migrated…).</summary>
public sealed record MaintenanceCheckDto
{
    public required string Code { get; init; }
    public required string Label { get; init; }
    public MaintenanceCheckStatus Status { get; init; }
    public string Message { get; init; } = "";

    /// <summary>
    ///     Warning announcing that a VM will stay on the node: a forecast, lifted as soon as the evacuation has emptied the node
    ///     (<see cref="Services.JobRules.NodeNotEmptyKind" />).
    /// </summary>
    public bool LiftsWhenEmpty { get; init; }

    /// <summary>VMs named by the row, names only (the readable list, never mixed with the reasons); empty otherwise.</summary>
    public IReadOnlyList<string> Guests { get; init; } = [];

    /// <summary>"Why?": one line per VM, its name first, collapsed under the list; empty otherwise.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>
    ///     VMs that the message already names in full (without a badge, unlike <see cref="Guests" />): the test of a node does not
    ///     repeat the row when each one has its own (under "Evacuate").
    /// </summary>
    public IReadOnlyList<string> Mentions { get; init; } = [];
}

/// <summary>Leftover lock on a VM of the node (set without a task holding it): to be removed before the maintenance.</summary>
public sealed record MaintenanceLockDto(int VmId, string Name, string Lock);

/// <summary>VM of the node: where it will go, or why it cannot leave.</summary>
public sealed record MaintenanceGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string Status { get; init; } = "";

    /// <summary>Proposed target node (same placement as the evacuation tool), null if it stays.</summary>
    public string? Target { get; init; }

    public bool Migratable { get; init; }

    /// <summary>Reason if it cannot leave, otherwise a remark (container restarted, VM under HA…).</summary>
    public string? Reason { get; init; }

    /// <summary>Managed by HA.</summary>
    public bool Ha { get; init; }

    /// <summary>
    ///     The plan leaves it, but the HA maintenance moves it (excluded hosts included): shown separately, "moved by HA"; see
    ///     <see cref="Services.MaintenancePlanner.HaMoves" />.
    /// </summary>
    public bool HaMoved { get; init; }

    /// <summary>Snapshots that block its migration (local disk): deleted if the request says so.</summary>
    public IReadOnlyList<string> Snapshots { get; init; } = [];

    /// <summary>It leaves because its blocking snapshots are deleted first (<see cref="Snapshots" />), as asked.</summary>
    public bool DeleteSnapshots { get; init; }

    /// <summary>Chosen to be shut down during the maintenance (<see cref="MaintenanceRequest.ShutdownVmIds" />): it does not leave.</summary>
    public bool ShutdownChosen { get; init; }

    /// <summary>Left running on the node by choice (<see cref="MaintenanceRequest.RunningStayVmIds" />): it does not leave and is not shut down.</summary>
    public bool StayChosen { get; init; }

    /// <summary>Configured RAM (bytes): what its departure requires elsewhere.</summary>
    public long MemTotal { get; init; }

    /// <summary>
    ///     Running, without room under the reserve (RAM): the host where "move it anyway" would send it; null if it leaves, or cannot
    ///     leave for another reason (local disk, device, refused hosts).
    /// </summary>
    public string? ForceTarget { get; init; }

    /// <summary>
    ///     Nothing chosen, and the run will try to move it to <see cref="ForceTarget" /> (reserve ignored), with the question asked if the reserve
    ///     refuses it: the rule behind the "will be tried" row of the checks.
    /// </summary>
    public bool Tried { get; init; }

    /// <summary>
    ///     Nothing chosen, the node shuts down or reboots, and a host can hold it without the reserve: the choice is asked before the launch (move
    ///     anyway, shut down, or leave and block), the rule of <see cref="Entities.Services.MaintenanceStuckRules.Asked" />.
    /// </summary>
    public bool ChoiceAsked { get; init; }

    /// <summary>Chosen to leave anyway (<see cref="MaintenanceRequest.MoveAnywayVmIds" />): its target exceeds the reserve.</summary>
    public bool MoveAnyway { get; init; }

    /// <summary>
    ///     Outside HA, without room in the plan, with "VMs that cannot be migrated: shut them down": tried when the time comes on the RAM read again
    ///     (beyond the cap, the question is asked), shut down only if there is no room. The same rule as the "new attempt" step of the job.
    /// </summary>
    public bool RetriedAtTurn { get; init; }

    /// <summary>
    ///     Running, and the plan does not place it for lack of RAM below its cap: under HA, tried in its turn, it may exceed the cap of
    ///     the question on its target.
    /// </summary>
    public bool NoRoom { get; init; }

    /// <summary>What holds it on the node (<see cref="Services.MaintenanceBlockerRules.Classify" />); None if it leaves.</summary>
    public MaintenanceBlocker Blocker { get; init; }

    /// <summary>The detail of <see cref="Blocker" />: devices ("PCI hostpci0"), ISO, snapshots, lock or reason from the placement.</summary>
    public string? BlockerDetail { get; init; }

    /// <summary>Total of its local disks (bytes): the estimated duration of copying them.</summary>
    public long LocalDiskBytes { get; init; }

    /// <summary>Storages of its local disks (empty if none).</summary>
    public IReadOnlyList<string> LocalStorages { get; init; } = [];

    /// <summary>ISOs mounted from a non-shared storage: Proxmox refuses the migration as long as they are there.</summary>
    public IReadOnlyList<string> LocalCds { get; init; } = [];

    /// <summary>"Remove the CD then migrate" chosen (<see cref="MaintenanceRequest.EjectCdVmIds" />).</summary>
    public bool EjectCd { get; init; }
}

/// <summary>VM evacuated from this node that is awaiting its return.</summary>
public sealed record MaintenanceReturnDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Node where it is today.</summary>
    public string Node { get; init; } = "";

    public DateTimeOffset EvacuatedAt { get; init; }
    public string EvacuatedBy { get; init; } = "";

    /// <summary>Left where it is by choice (<see cref="MaintenanceRequest.ReturnStayVmIds" />): "Recover" does not bring it back.</summary>
    public bool Stays { get; init; }

    /// <summary>Running: its RAM counts in "RAM before → after" of the node that comes back.</summary>
    public bool Running { get; init; }

    /// <summary>Local disks that went to another storage during the evacuation: sent back to their original storage, or left (reason).</summary>
    public IReadOnlyList<EvacuatedDiskPlan> Disks { get; init; } = [];

    /// <summary>Return refused (room, node offline…): the reason; null if it comes back.</summary>
    public string? Refusal { get; init; }

    /// <summary>Refused only by the reserve: RAM of the node in % if it comes back anyway ("Bring back anyway (89%)"); null otherwise.</summary>
    public int? ForcePercent { get; init; }

    /// <summary>Brought back anyway (<see cref="MaintenanceRequest.ReturnAnywayVmIds" />).</summary>
    public bool Anyway { get; init; }
}

/// <summary>Local disk of an evacuated VM, copied to another storage: its original storage ("scsi1", "local-lvm").</summary>
public sealed record EvacuatedDisk(string Disk, string Storage);

/// <summary>VM with local disks that does not fit on the storage of its return node: storage, free bytes (after the previous VMs), bytes to copy.</summary>
public sealed record ReturnRoomShortfall(string Storage, long Free, long Needed);

/// <summary>Return of an evacuated disk to the node that comes back.</summary>
public enum EvacuatedDiskVerdict
{
    /// <summary>Already on its original storage.</summary>
    Back,

    /// <summary>Sent back to its original storage (disk move).</summary>
    Move,

    /// <summary>Left where it is: original storage missing from the node or without enough room.</summary>
    Leave
}

/// <summary>What "Recover" does with an evacuated disk: from <see cref="From" /> to <see cref="To" />, or the reason for leaving it.</summary>
public sealed record EvacuatedDiskPlan(string Disk, string From, string To, EvacuatedDiskVerdict Verdict, string? Reason = null);

/// <summary>Update mode offered, and why it is not.</summary>
public sealed record MaintenanceUpdateModeDto
{
    public MaintenanceUpdateMode Mode { get; init; }
    public bool Available { get; init; }

    /// <summary>What it does, or what is missing to use it.</summary>
    public string Description { get; init; } = "";
}

/// <summary>Node that receives VMs during the evacuation ("Where the VMs go" diagram of the wizard).</summary>
public sealed record MaintenanceTargetDto
{
    public required string Node { get; init; }

    /// <summary>VMs and containers already on the node (excluding templates): running, stopped.</summary>
    public int Running { get; init; }

    public int Stopped { get; init; }

    /// <summary>VMs and containers arriving on it.</summary>
    public int Arriving { get; init; }

    /// <summary>RAM used today, configured RAM of the running VMs arriving, RAM of the node (bytes).</summary>
    public long MemUsed { get; init; }

    public long MemAdded { get; init; }
    public long MemTotal { get; init; }

    /// <summary>Excluded from the plan by a click (<see cref="MaintenanceRequest.ExcludedNodes" />): it receives nothing, a click puts it back.</summary>
    public bool Excluded { get; init; }

    /// <summary>Receives nothing although VMs stay for lack of room (full host): shown greyed out with its RAM.</summary>
    public bool Idle { get; init; }

    /// <summary>Host that receives nothing: why (in maintenance, storage missing, not enough room, more loaded than the others).</summary>
    public string? IdleReason { get; init; }
}

/// <summary>Planned subtask, in order: what will be done.</summary>
public sealed record MaintenancePlanStepDto
{
    public required string Label { get; init; }
    public IReadOnlyList<string> Actions { get; init; } = [];

    /// <summary>Operation of the subtask (None: the checks).</summary>
    public MaintenanceOperations Operation { get; init; }
}

/// <summary>
///     Verdict of the "Back up the host" step of a maintenance: the copy is made, or it is not needed and why, in a
///     short line ("copied last night at 03:10", "host backup not set up", "nothing to update").
/// </summary>
public sealed record MaintenanceHostBackupDto
{
    /// <summary>The copy will be made before the update.</summary>
    public bool Needed { get; init; }

    /// <summary>
    ///     Configured (PBS found) but impossible on this node (key missing, node not joined, script too old): the step is skipped, the reason
    ///     is in <see cref="Reason" />.
    /// </summary>
    public bool Impossible { get; init; }

    /// <summary>What the step does ("copy to pbs-01") or why it is not needed (or impossible).</summary>
    public string Reason { get; init; } = "";
}

/// <summary>Preview of a node's maintenance (nothing is modified).</summary>
public sealed record MaintenancePreviewDto
{
    /// <summary>"Back up the host before the update" enabled in Settings: otherwise the step is not shown.</summary>
    public bool HostBackupEnabled { get; init; }

    /// <summary>Verdict of the "Back up the host" step, null when it is not in the plan.</summary>
    public MaintenanceHostBackupDto? HostBackup { get; init; }

    /// <summary>Evacuation: target nodes where the destination storage of the local disks must be chosen before the launch.</summary>
    public IReadOnlyList<ArrivalChoiceDto> ArrivalChoices { get; init; } = [];

    public required DatacenterRef Datacenter { get; init; }
    public required string Node { get; init; }
    public bool NodeOnline { get; init; }

    /// <summary>KVM unavailable on the node: its VMs do not come back to it, they stay where they are.</summary>
    public bool NodeNoKvm { get; init; }

    /// <summary>
    ///     The node is wilco's only entry point to this datacenter (no fallback URL on another node): its reboot will cut
    ///     the access. Null otherwise.
    /// </summary>
    public EntryDoorWarningDto? EntryDoor { get; init; }

    /// <summary>Operations retained, enforced dependencies included.</summary>
    public MaintenanceOperations Operations { get; init; }

    /// <summary>Enforced dependencies and removed operations, explained.</summary>
    public IReadOnlyList<string> Adjustments { get; init; } = [];

    public IReadOnlyList<MaintenanceCheckDto> Checks { get; init; } = [];

    /// <summary>Leftover locks on the VMs of the node ("Locks" check): "Remove the lock" in the wizard.</summary>
    public IReadOnlyList<MaintenanceLockDto> StaleLocks { get; init; } = [];

    /// <summary>First blocking reason: nothing can be started as long as it holds.</summary>
    public string? Blocked { get; init; }

    /// <summary>Temporary refusal (backup in progress, another maintenance): the wizard rereads by itself after this delay; null otherwise.</summary>
    public int? RecheckSeconds { get; init; }

    /// <summary>Active backups that affect the VMs of the node: the time chosen in "Later" is cross-checked with their runs.</summary>
    public IReadOnlyList<BackupJobDto> BackupJobs { get; init; } = [];

    public IReadOnlyList<MaintenanceGuestDto> Guests { get; init; } = [];
    /// <summary>VMs of the node that the person does not see (member node): counted, absent from <see cref="Guests" />; 0 otherwise.</summary>
    public int HiddenGuests { get; init; }
    /// <summary>Among <see cref="HiddenGuests" />, those that leave ("Evacuate" timeline).</summary>
    public int HiddenMoving { get; init; }
    /// <summary>Among <see cref="HiddenGuests" />, the running ones that cannot leave ("cannot be migrated" badge, "To decide").</summary>
    public int HiddenStuck { get; init; }
    public IReadOnlyList<MaintenanceReturnDto> PendingReturn { get; init; } = [];
    /// <summary>VMs to bring back that the person does not see: counted, absent from <see cref="PendingReturn" />; 0 otherwise.</summary>
    public int HiddenReturns { get; init; }

    public int PackagesPending { get; init; }

    /// <summary>Reading the node's updates failed (its reason): "unreadable", never "up to date" nor "0 packages"; null: read.</summary>
    public string? UpdatesError { get; init; }

    /// <summary>Pending packages, the kernel first (PackageListRules.Ordered): the "one click" list of the wizard.</summary>
    public IReadOnlyList<PackageUpdateDto> Packages { get; init; } = [];

    public bool KernelUpdatePending { get; init; }
    public bool RebootRequired { get; init; }
    public string? RunningKernel { get; init; }
    public string? InstalledKernel { get; init; }

    public IReadOnlyList<MaintenanceUpdateModeDto> UpdateModes { get; init; } = [];

    /// <summary>Why <see cref="MaintenanceRequest.Packages" /> is refused on this node (no SSH key, script too old); null: possible.</summary>
    public string? PackagesBlocked { get; init; }

    /// <summary>Mode retained (the requested one if it is available, otherwise the first available one).</summary>
    public MaintenanceUpdateMode UpdateMode { get; init; } = MaintenanceUpdateMode.Manual;

    public bool CephPresent { get; init; }

    /// <summary>noout already set before the maintenance: it will stay set at the end.</summary>
    public bool CephNooutAlready { get; init; }

    public bool HaManaged { get; init; }

    /// <summary>The node is already in HA maintenance (state of its local HA agent, LRM): "Put in maintenance" has nothing to do.</summary>
    public bool NodeHaMaintenance { get; init; }

    /// <summary>The application's SSH key exists: the HA maintenance goes through it (manual action only if it fails).</summary>
    public bool SshReady { get; init; }

    /// <summary>
    ///     HA shutdown policy of the datacenter ("conditional", "migrate"…), null if unreadable: the wizard proposes "migrate" when the
    ///     node reboots or shuts down with VMs under HA.
    /// </summary>
    public string? HaShutdownPolicy { get; init; }

    /// <summary>Parallel migrations offered, and the configured maximum.</summary>
    public int Parallelism { get; init; } = 1;

    public int MaxParallelism { get; init; } = 1;

    /// <summary>Estimated throughput of a local disk copy (MB/s, Settings): the duration shown for a migration with local disks.</summary>
    public int LocalDiskMBps { get; init; }

    /// <summary>"Update only" retained: nothing is emptied or rebooted.</summary>
    public bool UpdateInPlace { get; init; }

    /// <summary>Parallel migrations with local disks offered at the start, and the configured maximum.</summary>
    public int LocalDiskParallelism { get; init; } = 1;

    public int LocalDiskMaxParallelism { get; init; } = 1;

    /// <summary>What will be done, in order.</summary>
    public IReadOnlyList<MaintenancePlanStepDto> Plan { get; init; } = [];

    /// <summary>Nodes that will receive VMs during the evacuation: VMs already there, VMs arriving, RAM before and after.</summary>
    public IReadOnlyList<MaintenanceTargetDto> Targets { get; init; } = [];

    /// <summary>
    ///     Recover: the node that comes back, with its RAM before and after the return of the running VMs (those left where they are not
    ///     counted); null without a return to do or if the node's RAM is unreadable.
    /// </summary>
    public MaintenanceTargetDto? ReturnTarget { get; init; }

    /// <summary>Maximum RAM of a target node, in %: the maintenance cap (Settings), never below the Health threshold.</summary>
    public int RamThresholdPercent { get; init; }

    /// <summary>Health threshold (warning), that of the datacenter if it has one: a target that exceeds it during the work is flagged.</summary>
    public int RamWarningPercent { get; init; }

    /// <summary>
    ///     Not enough room: running VMs proposed for shutdown during the maintenance (largest first) so that the
    ///     others fit below the threshold; empty if everything fits.
    /// </summary>
    public IReadOnlyList<int> ShutdownSuggestion { get; init; } = [];

    /// <summary>Maintenance already in progress on this node (only one at a time).</summary>
    public string? ActiveJobId { get; init; }
}

/// <summary>VM evacuated from a node, awaiting its return: its name, its number and the node where it is today.</summary>
public sealed record PendingReturnGuestDto(int VmId, string Name, string Node);

/// <summary>VM noted by a maintenance (<see cref="JobId" />) right before its shutdown, not started again since.</summary>
public sealed record ShutDownGuestDto(int VmId, string Name, string JobId);

/// <summary>State of a node for the maintenance buttons (node card in Reports, node page).</summary>
public sealed record NodeMaintenanceStatusDto
{
    public required string Node { get; init; }
    public bool Online { get; init; }

    /// <summary>VMs evacuated from this node that await their return.</summary>
    public int PendingReturn { get; init; }

    /// <summary>These VMs (name, number, node where they are today), to name those of the return banner.</summary>
    public IReadOnlyList<PendingReturnGuestDto> PendingReturnGuests { get; init; } = [];

    /// <summary>Last evacuation: date and author.</summary>
    public DateTimeOffset? EvacuatedAt { get; init; }

    public string? EvacuatedBy { get; init; }

    /// <summary>Maintenance in progress on this node.</summary>
    public string? ActiveJobId { get; init; }

    public string? ActiveJobTitle { get; init; }
    public string? ActivePhase { get; init; }
    public JobState? ActiveState { get; init; }

    /// <summary>VMs and containers running on the node (excluding templates), for the choice of the server in the wizard.</summary>
    public int Running { get; init; }

    /// <summary>Used RAM and RAM of the node (bytes; 0: unknown).</summary>
    public long MemUsed { get; init; }

    public long MemTotal { get; init; }

    /// <summary>The node is in HA maintenance.</summary>
    public bool HaMaintenance { get; init; }

    /// <summary>VMs recorded as shut down by a maintenance of this node (not started again yet) and still stopped: "Restart the VMs shut down".</summary>
    public IReadOnlyList<int> ShutDownStopped { get; init; } = [];

    /// <summary>The same VMs, with the maintenance that shut them down: it also knows the one whose shutdown was cut.</summary>
    public IReadOnlyList<ShutDownGuestDto> ShutDownGuests { get; init; } = [];
}

/// <summary>Update of the whole cluster: a server, what it is waiting for.</summary>
public sealed record ClusterUpdateNodeDto
{
    public required string Node { get; init; }
    public bool Online { get; init; }
    public int Packages { get; init; }

    /// <summary>Pending packages, the kernel first (one-click list).</summary>
    public IReadOnlyList<PackageUpdateDto> PackageList { get; init; } = [];

    public bool RebootRequired { get; init; }
    public bool KernelUpdatePending { get; init; }

    /// <summary>Updates unreadable (the server goes through the maintenance anyway).</summary>
    public string? Error { get; init; }

    /// <summary>HA master of the cluster (CRM): proposed last, so that the master is moved only once.</summary>
    public bool HaMaster { get; init; }

    /// <summary>Nothing to install and no reboot needed: the server is skipped.</summary>
    public bool UpToDate => Online && Error is null && Packages == 0 && !RebootRequired;

    /// <summary>Rolling reboot started again after a failure: already rebooted since the start of the first attempt, it is skipped.</summary>
    public bool Rebooted { get; init; }
}

/// <summary>Preview of the whole-cluster update: the servers in order, the update mode, what prevents it.</summary>
public sealed record ClusterUpdatePreviewDto
{
    public required DatacenterRef Datacenter { get; init; }
    public IReadOnlyList<ClusterUpdateNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<MaintenanceUpdateModeDto> UpdateModes { get; init; } = [];
    public MaintenanceUpdateMode UpdateMode { get; init; }

    /// <summary>Reason that prevents the launch; null: possible.</summary>
    public string? Blocked { get; init; }

    /// <summary>Checks before starting: quorum without one server, Ceph health (blocking if they refuse).</summary>
    public IReadOnlyList<MaintenanceCheckDto> Checks { get; init; } = [];

    /// <summary>HA master of the cluster, null if HA is unreadable.</summary>
    public string? HaMaster { get; init; }

    /// <summary>Cluster update already in progress (link to its job).</summary>
    public string? ActiveJobId { get; init; }

    /// <summary>Action carried out on each server: update, reboot, or move only.</summary>
    public ClusterMaintenanceAction Action { get; init; }

    /// <summary>Preview of the rolling reboot ("Reboot only"): each server reboots, none is skipped. Kept: read through <see cref="Action" />.</summary>
    public bool RebootOnly
    {
        get => Action == ClusterMaintenanceAction.Reboot;
        init
        {
            if (value)
                Action = ClusterMaintenanceAction.Reboot;
        }
    }

    /// <summary>Migration plan simulated in the proposed order; null: unreadable. Order or choices changed: POST …/cluster/plan.</summary>
    public ClusterPlanDto? Plan { get; init; }

    /// <summary>
    ///     "Zone by zone": the groups of servers by CRUSH location, in processing order; empty without Ceph or without a site.
    ///     When requested (<see cref="ClusterUpdateRequest.ByZone" />): each group says "together" or the reason for falling back to node by node.
    /// </summary>
    public IReadOnlyList<ClusterZoneDto> Zones { get; init; } = [];

    /// <summary>"Zone by zone" requested and retained for this preview.</summary>
    public bool ByZone { get; init; }
}

/// <summary>A "Zone by zone" group: the servers of the same CRUSH location (site, zone).</summary>
public sealed record ClusterZoneDto
{
    /// <summary>Location ("site/zone", or the site); the name of the server if it is alone.</summary>
    public required string Name { get; init; }

    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>Its servers reboot together; false: one after the other, as without the option.</summary>
    public bool Together { get; init; }

    /// <summary>Reason for falling back to node by node (quorum, Ceph, RAM, application entry points); null: together, single server, or option not requested.</summary>
    public string? Reason { get; init; }

    /// <summary>Raw Ceph response when it refuses the shutdown of the zone (on hover over the reason); null otherwise.</summary>
    public string? Detail { get; init; }
}

/// <summary>Update of the whole cluster: update mode (null: the first available one).</summary>
public sealed record ClusterUpdateRequest
{
    public MaintenanceUpdateMode? UpdateMode { get; init; }

    /// <summary>Delete the snapshots that block a migration (<see cref="MaintenanceRequest.DeleteSnapshots" />), on each server.</summary>
    public bool DeleteSnapshots { get; init; }

    /// <summary>VMs whose blocking snapshots are deleted, chosen one by one (<see cref="MaintenanceRequest.DeleteSnapshotVmIds" />).</summary>
    public IReadOnlyList<int> DeleteSnapshotVmIds { get; init; } = [];

    /// <summary>Snapshots shown by the plan (<see cref="MaintenanceRequest.SnapshotsSeen" />); null: those of the plan computed at launch.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>>? SnapshotsSeen { get; init; }

    /// <summary>
    ///     VMs on a local disk as the plan showed them: a VM that the launch would shut down, or whose disk it would move, without this fate having
    ///     been shown refuses it. Null: not compared.
    /// </summary>
    public IReadOnlyList<ClusterLocalDiskGuestDto>? LocalDisksSeen { get; init; }

    /// <summary>Chosen processing order (each server once); null or empty: the order proposed by the preview (HA master last).</summary>
    public IReadOnlyList<string>? Order { get; init; }

    /// <summary>Reboot of each server: only if necessary (default), or always.</summary>
    public MaintenanceRebootMode Reboot { get; init; } = MaintenanceRebootMode.IfRequired;

    /// <summary>
    ///     Action carried out on each server: update (default), reboot (the same maintenance without the update), or
    ///     move only (empty then bring back the VMs, neither update nor reboot); no server is skipped except when updating.
    /// </summary>
    public ClusterMaintenanceAction Action { get; init; }

    /// <summary>Former form of <see cref="Action" /> ("Reboot only"), kept for compatibility: true is equivalent to Reboot.</summary>
    public bool RebootOnly
    {
        get => Action == ClusterMaintenanceAction.Reboot;
        init
        {
            if (value)
                Action = ClusterMaintenanceAction.Reboot;
        }
    }

    /// <summary>VMs that cannot be migrated (local disk, PCI): refuse (default), or shut them down during the step of their server.</summary>
    public MaintenanceNonMigratable NonMigratable { get; init; } = MaintenanceNonMigratable.Cancel;

    /// <summary>
    ///     VMs on a local disk, choice per VM: migrate, or leave and shut down; an absent VM takes the default choice (migrated
    ///     up to the "maintenance.disques-locaux.migrer-jusqu-a" threshold, shut down beyond it).
    /// </summary>
    public IReadOnlyDictionary<int, MaintenanceLocalDisks> LocalDisks { get; init; } = new Dictionary<int, MaintenanceLocalDisks>();

    /// <summary>
    ///     Stopped VM whose choice is <see cref="MaintenanceLocalDisks.MoveDisk" />: the shared storage chosen for its disk; if absent, the
    ///     default (Ceph if the room is certain, otherwise the VM is left).
    /// </summary>
    public IReadOnlyDictionary<int, string> LocalDiskStorages { get; init; } = new Dictionary<int, string>();

    /// <summary>
    ///     Destination storage of the local disks of the live-migrated VMs per target node (node → storage), passed on to each server
    ///     (<see cref="MaintenanceRequest.ArrivalStorages" />); a node without a choice: the migration of these VMs is refused (audited), never
    ///     a storage picked by default.
    /// </summary>
    public IReadOnlyDictionary<string, string> ArrivalStorages { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    ///     Stopped VMs and containers left on their server instead of being migrated (<see cref="MaintenanceRequest.StoppedStayVmIds" />); if
    ///     absent, they leave (default).
    /// </summary>
    public IReadOnlyList<int> StoppedStayVmIds { get; init; } = [];

    /// <summary>VMs without room to shut down during the step of their server ("Shut it down during step N"), restarted on its return.</summary>
    public IReadOnlyList<int> ShutdownVmIds { get; init; } = [];

    /// <summary>Variant: do not bring back the VMs between two servers (the RAM plan takes the previous steps into account).</summary>
    public bool KeepMoved { get; init; }

    /// <summary>
    ///     "Zone by zone": the servers of the same CRUSH location reboot together when the quorum, Ceph, the RAM and the
    ///     application entry points allow it (otherwise node by node, stated before the launch); false by default: one server at a time.
    /// </summary>
    public bool ByZone { get; init; }

    /// <summary>
    ///     "Zone by zone": the groups as the person saw them (plan displayed, preview, plan read by a tool). At launch the verdict
    ///     is worked out again: if other servers would reboot together (a group seen as "node by node" that would become "together", or
    ///     the reverse), nothing is started and the refusal states the current verdict. Null: nothing was seen (direct call), the verdict at launch applies.
    /// </summary>
    public IReadOnlyList<ClusterZoneDto>? ZonesSeen { get; init; }
}
