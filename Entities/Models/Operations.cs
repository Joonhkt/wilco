using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Lifecycle action on a VM/CT.</summary>
public sealed record PowerRequest
{
    public PowerAction Action { get; init; }

    /// <summary>Shut down only: time given to the OS, in seconds; null, the one from Settings.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Shut down only: Proxmox forces the machine off if the OS has not shut down within the delay.</summary>
    public bool ForceStop { get; init; }

    /// <summary>"Retry": number of the failed operation retried, recorded in the audit ("retried from operation 26A-42"); null otherwise.</summary>
    public string? RetryOf { get; init; }
}

/// <summary>
///     Choices for a "Shut down": time given to the OS (null: the one from Settings) and forced power-off at the deadline
///     (<c>timeout</c> and <c>forceStop</c> of <c>status/shutdown</c>).
/// </summary>
public sealed record ShutdownOptions(int? TimeoutSeconds = null, bool ForceStop = false)
{
    /// <summary>No choice: the delay from Settings, no forced power-off.</summary>
    public bool IsDefault => TimeoutSeconds is null && !ForceStop;
}

/// <summary>Target of a bulk action.</summary>
public sealed record GuestTarget
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }

    /// <summary>
    ///     Name of the VM shown in the window (null: nothing shown, MCP or old client): read again from Proxmox just before the action, another
    ///     VM that has taken over the number is left aside ("is no longer the one confirmed").
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    ///     Markers taken by wilco during a previous job (never received from a client): the VM renamed since is confirmed under its current name if
    ///     these markers are all equal and nothing has recreated this number ("Delete the snapshots kept" of a package job).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GuestIdentity? Known { get; init; }
}

/// <summary>Lifecycle action on several VMs/CTs (possibly on several datacenters).</summary>
public sealed record BulkPowerRequest
{
    public PowerAction Action { get; init; }
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];

    /// <summary>Shut down only: time given to the OS, in seconds, for each VM; null, the one from Settings.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Shut down only: each VM is forced off if the OS has not shut down within the delay.</summary>
    public bool ForceStop { get; init; }

    /// <summary>"All VMs of the node" (node menu): a start first waits for the node's startup delay (startall-onboot-delay).</summary>
    public bool WholeNode { get; init; }
}

/// <summary>Migration of several VMs/CTs to the same node (each one checked like a single migration).</summary>
public sealed record BulkMigrateRequest
{
    public string TargetNode { get; init; } = "";

    /// <summary>Live for running VMs (a running CT is restarted on the target).</summary>
    public bool Online { get; init; } = true;

    /// <summary>Destination storage of the local disks, chosen in the window (one for all the VMs); null: no VM has a local disk.</summary>
    public string? TargetStorage { get; init; }

    /// <summary>"Migrate anyway" ticked: the RAM reserve of the target is overridden for these VMs, never the actual RAM of the node.</summary>
    public bool OverrideReserve { get; init; }

    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
}

/// <summary>Immediate backup of several VMs/CTs to the same storage.</summary>
public sealed record BulkBackupRequest
{
    public BackupRequest Backup { get; init; } = new();
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
}

/// <summary>
///     Bulk HA: HA resource removed, left in place with the requested state "ignored" or "disabled", or created ("Put under HA",
///     state started).
/// </summary>
public enum BulkHaAction
{
    Remove,
    Ignored,
    Disabled,
    Add
}

/// <summary>
///     HA of several VMs/CTs: to leave HA, a VM not under HA comes back as failed; to put under HA, a VM already under HA is left
///     aside (counted separately).
/// </summary>
public sealed record BulkHaRequest
{
    public BulkHaAction Action { get; init; }
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
}

/// <summary>
///     Snapshot of several VMs/CTs of a datacenter (bulk bar of the inventory, MCP tool create_snapshots): the same name, the
///     same description; the RAM is only taken for a running QEMU VM.
/// </summary>
public sealed record BulkSnapshotRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public bool IncludeRam { get; init; }
}

/// <summary>What "Roll back to the last snapshot" does (▾ menu of the Snapshot button, VM page and bulk bar of the Inventory).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SnapshotLastAction>))]
public enum SnapshotLastAction
{
    /// <summary>Roll back to the last snapshot (it stays).</summary>
    Rollback,

    /// <summary>Roll back to the last snapshot, then delete it.</summary>
    RollbackDelete,

    /// <summary>Delete the last snapshot, without rolling back to it.</summary>
    Delete
}

/// <summary>
///     "Roll back to the last snapshot of each", "… and delete it", "Delete the last snapshot of each": one job, one
///     subtask per VM that has a snapshot. <see cref="Confirm" />: the text to retype (<see cref="Services.SnapshotLastRules.ConfirmText" />).
/// </summary>
public sealed record BulkSnapshotLastRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
    public SnapshotLastAction Action { get; init; }
    public string Confirm { get; init; } = "";

    /// <summary>
    ///     The plan shown in the window (VMs and the last snapshot of each): the API refuses the job if the last snapshot of a VM has changed
    ///     since (taken or removed in the meantime), never a snapshot the person has not seen.
    /// </summary>
    public IReadOnlyList<SnapshotLastItemDto> Seen { get; init; } = [];
}

/// <summary>A VM and its last snapshot.</summary>
public sealed record SnapshotLastItemDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
    public required string Snapshot { get; init; }
    public DateTimeOffset? Created { get; init; }
    public bool IncludesRam { get; init; }
    public bool Running { get; init; }
}

/// <summary>VM left aside, with the reason (no snapshot, template).</summary>
public sealed record SnapshotLastSkippedDto(string DatacenterId, int VmId, string Name, string Reason);

/// <summary>What the action would do on the ticked VMs: those that have a last snapshot, and those left aside.</summary>
public sealed record BulkSnapshotLastPlanDto
{
    public IReadOnlyList<SnapshotLastItemDto> Items { get; init; } = [];
    public IReadOnlyList<SnapshotLastSkippedDto> Skipped { get; init; } = [];
}

/// <summary>Proxmox protection (<c>protection</c> in the config) set or removed on several VMs/CTs of a datacenter (bulk bar).</summary>
public sealed record BulkProtectionRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
    public bool Protected { get; init; }
}

/// <summary>Result of a bulk action, target by target.</summary>
public sealed record BulkPowerResult
{
    public IReadOnlyList<BulkPowerItemResult> Items { get; init; } = [];
    public int Succeeded => Items.Count(i => i.Success && !i.Skipped);
    public int Failed => Items.Count(i => !i.Success);

    /// <summary>Targets left aside without an error (nothing to do: VM already under HA for "Put under HA").</summary>
    public int Skipped => Items.Count(i => i.Skipped);

    /// <summary>Number of the bulk action (a single one for all its VMs), shown in the summary toast.</summary>
    public string? OperationNumber { get; init; }
}

public sealed record BulkPowerItemResult
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string? Name { get; init; }
    public bool Success { get; init; }
    public string? Upid { get; init; }

    /// <summary>Task started, tracked in the banner.</summary>
    public TaskDto? Task { get; init; }

    public ErrorDetail? Error { get; init; }

    /// <summary>Nothing done, without an error: already in the desired state (Success stays true).</summary>
    public bool Skipped { get; init; }
}

/// <summary>Enable / disable automatic start when the node boots.</summary>
public sealed record OnbootRequest
{
    public bool Enabled { get; init; }
}

public sealed record SnapshotCreateRequest
{
    public string Name { get; init; } = "";
    public string? Description { get; init; }

    /// <summary>Include the RAM (running QEMU VM only).</summary>
    public bool IncludeRam { get; init; }

    /// <summary>Automatic deletion of the snapshot ("Delete after"): Manual (never, default), 1 h, 1 day, 7 days or custom delay.</summary>
    public SnapshotAutoDelete AutoDelete { get; init; } = SnapshotAutoDelete.Manual;

    /// <summary>Custom delay in hours (<see cref="SnapshotAutoDelete.Custom" />).</summary>
    public int? AutoDeleteHours { get; init; }
}

/// <summary>Rollback to a snapshot: irreversible, requires typing the name of the VM.</summary>
/// <summary>Restore of a backup onto the VM itself (it is overwritten: VM stopped, name typed again).</summary>
public sealed record RestoreRequest
{
    /// <summary>Backup (Proxmox volid, "pbs:backup/vm/101/…" or "local:backup/vzdump-qemu-101-….vma.zst").</summary>
    public string VolId { get; init; } = "";

    /// <summary>Storage on which to recreate all the disks; null: the original ones from the backup.</summary>
    public string? Storage { get; init; }

    public string ConfirmName { get; init; } = "";

    /// <summary>Start the VM once restored.</summary>
    public bool StartAfter { get; init; }

    /// <summary>
    ///     Running VM: stop it first (clean shutdown, then forced if its system does not shut down in time). Without this consent, a running
    ///     VM is refused.
    /// </summary>
    public bool StopFirst { get; init; }

    /// <summary>
    ///     Start the VM right away, while the disks are being copied (<c>live-restore</c>): PBS backup and VM only;
    ///     "start afterwards" is then no longer relevant.
    /// </summary>
    public bool LiveRestore { get; init; }

    /// <summary>Bandwidth limit of the restore in MB/s (<c>bwlimit</c>); null: none.</summary>
    public int? BwlimitMbps { get; init; }
}

/// <summary>Conversion of a stopped VM into a template (VM page, ⋯ menu): irreversible, requires typing the name of the VM (or its number).</summary>
public sealed record TemplateConvertRequest
{
    public string ConfirmName { get; init; } = "";
}

public sealed record SnapshotRollbackRequest
{
    public string ConfirmName { get; init; } = "";

    /// <summary>Start the VM after the rollback (if the snapshot does not include the RAM).</summary>
    public bool StartAfter { get; init; }

    /// <summary>First take a snapshot of the current state ("avant-retour-JJMM-HHMM"), then roll back; the rollback does not happen if this snapshot fails.</summary>
    public bool KeepCurrent { get; init; }

    /// <summary>When the snapshot shown was taken: refused if another one has its name since; null: not compared.</summary>
    public DateTimeOffset? Created { get; init; }
}

/// <summary>
///     vzdump backup. Storage empty, mode or compression absent: the datacenter defaults (otherwise the node's only PBS storage,
///     otherwise the first one; snapshot mode; zstd compression).
/// </summary>
public sealed record BackupRequest
{
    public string Storage { get; init; } = "";
    public BackupMode? Mode { get; init; }
    public BackupCompression? Compression { get; init; }
    public string? Notes { get; init; }
    public bool Protected { get; init; }

    /// <summary>"Back up and prune": Proxmox then applies the retention of the storage to the backups of this VM. Asks for the arming.</summary>
    public bool Prune { get; init; }
}

/// <summary>RAM kept free on the node that receives a migrated VM (the migration refuses whatever would exceed it).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MigrateReserve>))]
public enum MigrateReserve
{
    /// <summary>The reserve for lasting placements (migration, return, rebalancing).</summary>
    Placement,

    /// <summary>
    ///     The one for maintenance (evacuation of a node): lower, for the duration of the work; the same as in the evacuation plan, so that the
    ///     migration does not refuse what the plan announced.
    /// </summary>
    Maintenance,

    /// <summary>None: "Migrate anyway" requested by a person (VM page); only the physical RAM of the node is a limit.</summary>
    None,

    /// <summary>
    ///     "Anyway" of a maintenance: the plan's reserve is overridden, never the safeguard
    ///     ("maintenance.ram.garde-fou", 99%): beyond it, the migration is refused before it starts.
    /// </summary>
    GuardRail
}

public sealed record MigrateRequest
{
    /// <summary>
    ///     RAM reserve of the target. Set by the steps of a maintenance only: the public API resets it to
    ///     <see cref="MigrateReserve.Placement" />.
    /// </summary>
    public MigrateReserve Reserve { get; init; }

    /// <summary>
    ///     "Migrate anyway" ticked in the window: the RAM reserve of the target is overridden for this one migration,
    ///     never the actual RAM of the node. The only flag that the public API translates into <see cref="MigrateReserve.None" />.
    /// </summary>
    public bool OverrideReserve { get; init; }

    public string TargetNode { get; init; } = "";

    /// <summary>Live migration (running VM); a running CT is restarted on the target.</summary>
    public bool Online { get; init; } = true;

    /// <summary>Recopier les disques locaux (--with-local-disks).</summary>
    public bool WithLocalDisks { get; init; }

    /// <summary>
    ///     Snapshots that block the migration (local disk, running VM), named and dated in the window then accepted: deleted first,
    ///     the migration follows in the same job. Empty: nothing is deleted, the blocked migration is refused.
    /// </summary>
    public IReadOnlyList<string> DeleteSnapshots { get; init; } = [];

    /// <summary>Target storage of the local disks missing from the target (--targetstorage).</summary>
    public string? TargetStorage { get; init; }

    /// <summary>
    ///     Evacuation of a node: the local disks go to a shared storage of the target (the one with the most free space), if there is one, rather
    ///     than to its local storage; <see cref="TargetStorage" /> and <see cref="StorageMap" /> take precedence.
    /// </summary>
    public bool SharedStorage { get; init; }

    /// <summary>
    ///     "Migrate the disks as well": target storage of each source storage of the local disks (--targetstorage source:target,…);
    ///     takes precedence over <see cref="TargetStorage" />. A source storage missing from the map keeps the default choice.
    /// </summary>
    public IReadOnlyDictionary<string, string>? StorageMap { get; init; }

    /// <summary>
    ///     "Also migrate the disks" on shared disks (Ceph…): Proxmox does not copy them during the migration, they are
    ///     moved on the target right after, in the same job (API endpoint migrate-and-move-disks).
    /// </summary>
    public IReadOnlyList<DiskMoveItem> MovesAfter { get; init; } = [];
}

/// <summary>VM page, "Clone": name and number of the clone, node and storage (null: those of the source), linked clone (template only).</summary>
public sealed record CloneRequest
{
    public string Name { get; init; } = "";
    public int VmId { get; init; }
    public string? TargetNode { get; init; }
    public string? Storage { get; init; }
    public bool Linked { get; init; }

    /// <summary>Destination pool of the clone; null: that of the source. Account with object groups: a pool within its perimeter, required.</summary>
    public string? Pool { get; init; }

    /// <summary>
    ///     Last number of the clone's new static IP (cloud-init VM with a static IP, VNet of the source): set before any start;
    ///     null: address of the source kept.
    /// </summary>
    public int? Octet { get; init; }

    /// <summary>
    ///     The clone gets its address through DHCP instead of taking over the static IP of the source (cloud-init VM with a static IP only):
    ///     <c>ipconfig0=ip=dhcp</c> set before any start; no IP to enter (<see cref="Octet" /> ignored).
    /// </summary>
    public bool Dhcp { get; init; }

    /// <summary>"Start once cloned": the clone starts once ready (after its new IP); refused if it keeps the static IP of the source.</summary>
    public bool Start { get; init; }

    /// <summary>
    ///     My SSH keys (public lines, My account) added to those of the source in the clone's cloud-init, before any start;
    ///     empty: nothing added.
    /// </summary>
    public IReadOnlyList<string> AddKeys { get; init; } = [];
}

/// <summary>Note of a VM (Proxmox description), written from its page; empty: removed.</summary>
public sealed record GuestNotesRequest
{
    public string Notes { get; init; } = "";
}

/// <summary>Tags of a VM (Proxmox configuration), replaced all at once from its page; empty: all removed.</summary>
public sealed record GuestTagsRequest
{
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>Pool of a VM changed from its page; empty: removed from its pool.</summary>
public sealed record GuestPoolRequest
{
    public string Pool { get; init; } = "";
}

/// <summary>Proxmox protection of a VM (no deletion, no restore over it) set or removed from its page.</summary>
public sealed record GuestProtectionRequest
{
    public bool Protected { get; init; }
}

/// <summary>Choices of the "Clone" window: free number proposed, online nodes and their disk storages.</summary>
public sealed record CloneOptionsDto
{
    public int NextVmId { get; init; }

    /// <summary>Clone on the storage of the source (linked, or storage left empty) allowed: false for someone who does not have all the storages.</summary>
    public bool SourceStorageAllowed { get; init; } = true;

    public bool IsTemplate { get; init; }
    public string SourceNode { get; init; } = "";
    public IReadOnlyList<CloneNodeDto> Nodes { get; init; } = [];

    /// <summary>
    ///     Node to choose: false for an account with groups without a member node in this datacenter: "Automatic", no node named on
    ///     screen (that of the source if it can, otherwise the first one that can).
    /// </summary>
    public bool NodesPickable { get; init; } = true;

    /// <summary>Numbers already taken in the cluster (VMs, containers, templates): the form refuses a taken number before sending.</summary>
    public IReadOnlyList<int> UsedVmIds { get; init; } = [];

    /// <summary>Names already taken in the cluster: the name proposed is the next free one after the source (web-01 → web-02).</summary>
    public IReadOnlyList<string> UsedNames { get; init; } = [];

    /// <summary>
    ///     VNet of the source's net0 card, known network: the proposed number is derived from its first free IP, as in "New VM";
    ///     outside a VNet (vmbr0…) with a static cloud-init IP: the /24 of the source; null: unknown network, next free number of the cluster.
    /// </summary>
    public NewVmVnetDto? Vnet { get; init; }

    /// <summary>Static address that cloud-init gives to the source ("198.51.100.40/24"): the clone receives another one; null otherwise.</summary>
    public string? CloudInitIp { get; init; }

    /// <summary>SSH keys already in the source's cloud-init ("already on the source: 1 key"); null: no cloud-init (nothing to add).</summary>
    public int? CloudInitKeys { get; init; }

    /// <summary>Destination pools allowed for an account with object groups; null: whole datacenter, the clone stays in the pool of the source.</summary>
    public IReadOnlyList<string>? Pools { get; init; }
}

/// <summary>Target node of a clone: its disk storages, or why it does not receive VMs (maintenance).</summary>
public sealed record CloneNodeDto
{
    public string Name { get; init; } = "";
    public string? Unavailable { get; init; }
    public IReadOnlyList<StorageSummary> Storages { get; init; } = [];
}

/// <summary>VM page, "Add a disk": node storage and size of the new disk.</summary>
public sealed record AddDiskRequest
{
    public string Storage { get; init; } = "";
    public int SizeGb { get; init; }

    /// <summary>"Advanced" boxes (null: ticked by default).</summary>
    public DiskOptions? Options { get; init; }
}

/// <summary>VM page, "Add a network device": bridge or VNet, optional VLAN, model (VM) and firewall of the new card.</summary>
public sealed record AddNetworkRequest
{
    public string Bridge { get; init; } = "";

    /// <summary>VLAN (1 to 4094), or null for none; refused on a VNet, which carries its own.</summary>
    public int? VlanTag { get; init; }

    /// <summary>VM only: virtio (default), e1000, vmxnet3 or rtl8139.</summary>
    public string Model { get; init; } = "virtio";

    public bool Firewall { get; init; }
}

/// <summary>
///     VM page, "Modify the card": what changes on an existing card (netN). The options that the window does not offer
///     (<c>link_down</c>, <c>queues</c>, <c>ip</c>…) are kept as is.
/// </summary>
public sealed record UpdateNetworkRequest
{
    public string Bridge { get; init; } = "";

    /// <summary>MAC address of the card shown under this key, refused if another card is there; null: nothing shown.</summary>
    public string? ShownMac { get; init; }

    /// <summary>VLAN (1 to 4094), or null for none; refused on a VNet, which carries its own.</summary>
    public int? VlanTag { get; init; }

    /// <summary>VM only: virtio, e1000, e1000e, vmxnet3 or rtl8139; empty: the current model is kept.</summary>
    public string Model { get; init; } = "";

    /// <summary>VM only: MAC address (aa:bb:cc:dd:ee:ff, unicast); empty: the current one is kept.</summary>
    public string? Mac { get; init; }

    /// <summary>Throughput cap in MB/s (<c>rate</c>); null: no limit.</summary>
    public int? RateMbps { get; init; }

    /// <summary>MTU of the card (<c>mtu</c>, virtio only; 1: that of the bridge); null: that of the bridge, nothing is written.</summary>
    public int? Mtu { get; init; }

    public bool Firewall { get; init; }
}

/// <summary>
///     VM page, QEMU agent card › "Password": account of the VM and its new password, set by the QEMU agent
///     (<c>agent/set-user-password</c>). The password never gets out: neither log, nor audit, nor <see cref="ToString" />.
/// </summary>
public sealed record GuestPasswordRequest
{
    /// <summary>Account of the VM (root, Administrateur…).</summary>
    public string Username { get; init; } = "";

    public string Password { get; init; } = "";

    public override string ToString() => $"{nameof(GuestPasswordRequest)} {{ Username = {Username}, Password = *** }}";
}

public sealed record MoveDiskRequest
{
    public string Disk { get; init; } = "";
    public string TargetStorage { get; init; } = "";

    /// <summary>Delete the source after copying (otherwise it stays as unusedN).</summary>
    public bool DeleteSource { get; init; } = true;
}

/// <summary>Remove a disk from the VM: detached then deleted in one action; the name of the disk is retyped to confirm.</summary>
public sealed record RemoveDiskRequest
{
    public string Disk { get; init; } = "";

    /// <summary>The name of the disk (scsi1…) retyped: refused if it does not match.</summary>
    public string ConfirmName { get; init; } = "";

    /// <summary>Volume shown under this key ("storage:volume", <see cref="GuestDisk.VolumeId" />), refused if another one is there; null: nothing shown.</summary>
    public string? ShownVolume { get; init; }

    /// <summary>Configuration the window was showing (<see cref="GuestDetailDto.ConfigVersion" />): refused if it changed since; null: not compared.</summary>
    public string? ShownConfig { get; init; }
}

/// <summary>
///     VM page, "Modify the disk": settings of an existing data disk. The options that the window does not offer
///     (size, throughput, format…) are kept as is; the size is changed in "Enlarge", the storage in "Move".
/// </summary>
public sealed record UpdateDiskRequest
{
    public string Disk { get; init; } = "";

    /// <summary>Volume shown under this key ("storage:volume", <see cref="GuestDisk.VolumeId" />), refused if another one is there; null: nothing shown.</summary>
    public string? ShownVolume { get; init; }

    /// <summary>Configuration the window was showing (<see cref="GuestDetailDto.ConfigVersion" />): refused if it changed since; null: not compared.</summary>
    public string? ShownConfig { get; init; }

    /// <summary>none, directsync, writethrough, writeback or unsafe; empty: no setting (the Proxmox default).</summary>
    public string? Cache { get; init; }

    /// <summary>io_uring, native or threads; empty: the Proxmox default.</summary>
    public string? Aio { get; init; }

    public bool Discard { get; init; }
    public bool Ssd { get; init; }
    public bool IoThread { get; init; }

    /// <summary>The disk is backed up; false: <c>backup=0</c>, ignored by vzdump (a restore will come back without its data).</summary>
    public bool Backup { get; init; } = true;
}

/// <summary>VM page, "Detach the disk": the volume stays on its storage as "unused".</summary>
public sealed record DetachDiskRequest
{
    public string Disk { get; init; } = "";

    /// <summary>Volume shown under this key ("storage:volume", <see cref="GuestDisk.VolumeId" />), refused if another one is there; null: nothing shown.</summary>
    public string? ShownVolume { get; init; }

    /// <summary>Configuration the window was showing (<see cref="GuestDetailDto.ConfigVersion" />): refused if it changed since; null: not compared.</summary>
    public string? ShownConfig { get; init; }
}

/// <summary>VM page, "Reattach" an unused volume: bus and slot of the volume; without a slot, the first free one.</summary>
public sealed record AttachDiskRequest
{
    /// <summary>Key of the unused volume (unused0…).</summary>
    public string Unused { get; init; } = "";

    /// <summary>scsi, virtio, sata or ide.</summary>
    public string Bus { get; init; } = "scsi";

    /// <summary>Desired slot (scsi2); empty: the first free one of the bus.</summary>
    public string? Slot { get; init; }

    /// <summary>Volume shown under this key ("storage:volume", <see cref="GuestDisk.VolumeId" />), refused if another one is there; null: nothing shown.</summary>
    public string? ShownVolume { get; init; }

    /// <summary>Configuration the window was showing (<see cref="GuestDetailDto.ConfigVersion" />): refused if it changed since; null: not compared.</summary>
    public string? ShownConfig { get; init; }
}

/// <summary>VM page, "Boot order": the devices tried, in order (disks, drives, cards); the others are taken out of it.</summary>
public sealed record BootOrderRequest
{
    public IReadOnlyList<string> Order { get; init; } = [];

    /// <summary>Configuration the window was showing (<see cref="GuestDetailDto.ConfigVersion" />): refused if it changed since; null: not compared.</summary>
    public string? ShownConfig { get; init; }
}

/// <summary>VM page, "Add a cloud-init drive": storage of the drive (4 MiB, created empty) and bus; without a bus, ide at the first free number.</summary>
public sealed record AddCloudInitDriveRequest
{
    public string Storage { get; init; } = "";
    public string? Bus { get; init; }
}

/// <summary>
///     Move of several disks of the VM: one job, one move per disk, one after the other ("1 / n").
///     A running container cannot move its volumes: with <see cref="StopAndRestart" />, it is stopped first then restarted at the end,
///     even if a move fails.
/// </summary>
public sealed record MoveDisksRequest
{
    public IReadOnlyList<DiskMoveItem> Moves { get; init; } = [];

    /// <summary>Delete the old volumes after the copy (otherwise they stay as unusedN).</summary>
    public bool DeleteSource { get; init; } = true;

    /// <summary>Running container: stop it, move, then restart it.</summary>
    public bool StopAndRestart { get; init; }

    /// <summary>
    ///     VM with snapshots: delete them first (same job, one step each), which makes it possible to delete the source. Otherwise the snapshots
    ///     stay, the disk is copied and the source stays (Proxmox refuses to delete it).
    /// </summary>
    public bool DeleteSnapshots { get; init; }

    /// <summary>The name of the VM (or its number) retyped when its snapshots are deleted first: refused if it does not match (as in Delete a snapshot).</summary>
    public string ConfirmName { get; init; } = "";

    /// <summary>Snapshots shown in the window when they are deleted first: refused if the VM has others (or fewer) at launch.</summary>
    public IReadOnlyList<string> Snapshots { get; init; } = [];
}

/// <summary>A disk and its target storage.</summary>
public sealed record DiskMoveItem
{
    public string Disk { get; init; } = "";
    public string TargetStorage { get; init; } = "";
}

public sealed record HaRequest
{
    public HaRequestedState State { get; init; } = HaRequestedState.Started;
    public string? Comment { get; init; }

    /// <summary>HA group: null leaves it as is, empty removes the VM from its group.</summary>
    public string? Group { get; init; }

    /// <summary>Restarts in place before a relocation (max_restart, 0 to 10); null: unchanged.</summary>
    public int? MaxRestart { get; init; }

    /// <summary>Relocations to another node (max_relocate, 0 to 10); null: unchanged.</summary>
    public int? MaxRelocate { get; init; }
}

/// <summary>Result of an operation: the Proxmox task started, if there is one.</summary>
public sealed record OperationResult
{
    public string? Upid { get; init; }
    public TaskDto? Task { get; init; }

    /// <summary>Operation number, given at launch ("11131.26A-42"); the toast shows its short form.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Locked VM: the operation waits for its release in this job (in yellow), then starts by itself.</summary>
    public JobDto? Job { get; init; }

    /// <summary>Why it is waiting and until when ("VM locked: backup in progress, free around 14:35…").</summary>
    public string? Waiting { get; init; }

    /// <summary>Migration with local disks: destination storage(s) ("disks on S" in the step row); null otherwise.</summary>
    public string? Arrival { get; init; }

    /// <summary>Done, but with a reservation to show as a warning rather than a success (certificate installed, fingerprint kept).</summary>
    public string? Warning { get; init; }

    /// <summary>Success message returned by the API ("Monitor pve2: 1.5 GB freed.") instead of the form's message; null otherwise.</summary>
    public string? Done { get; init; }

    /// <summary>Console: output of the SSH key script run by the action (Health), bounded; null without a script.</summary>
    public string? Output { get; init; }
}

/// <summary>
///     Lock of a VM read at the source (banner of the page): what holds it and the estimated time of its release, or, for a lock left without
///     a task (crashed backup), the finished task that left it and its error lines.
/// </summary>
public sealed record GuestLockDto
{
    /// <summary>"backup running"; leftover lock: "'backup' lock left without a task".</summary>
    public required string What { get; init; }

    public DateTimeOffset? Eta { get; init; }

    /// <summary>Proxmox lock of the configuration (backup, migrate…), null for a disk move (no lock).</summary>
    public string? Lock { get; init; }

    /// <summary>No task holds the VM: leftover lock, to be unlocked. Never during its move to another datacenter, which works between two tasks.</summary>
    public bool Stale { get; init; }

    /// <summary>Running task that holds the VM ("Stop the backup").</summary>
    public TaskDto? Holding { get; init; }

    /// <summary>Finished task that caused the leftover lock, null if it is no longer in the recent tasks.</summary>
    public TaskDto? Origin { get; init; }

    /// <summary>Error lines of this task (reason from Proxmox), 3 at most.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>
///     CT page › "Container options": the desired state of the options. Only what differs from the configuration is written; an empty
///     text (DNS, domain) removes the key (that of the host applies). "Privileged" and "mount" are never written here.
/// </summary>
public sealed record UpdateContainerOptionsRequest
{
    /// <summary>Swap in MiB (0: none); null: unchanged.</summary>
    public int? SwapMb { get; init; }

    public string? Nameserver { get; init; }
    public string? Searchdomain { get; init; }

    /// <summary>IPv6 of net0: none, dhcp, auto or static; empty: not touched.</summary>
    public string? Ip6Mode { get; init; }

    public string? Ip6Address { get; init; }
    public string? Ip6Gateway { get; init; }

    /// <summary>Desired features among nesting, keyctl, fuse and nfs (those not listed are removed).</summary>
    public IReadOnlyList<string> Features { get; init; } = [];

    /// <summary>Console type (tty, console, shell); empty: unchanged.</summary>
    public string? Console { get; init; }
}

/// <summary>CT page › "Add a mount point": a new volume from a node storage mounted in the container. Never a folder of the host (bind).</summary>
public sealed record AddMountPointRequest
{
    public string Storage { get; init; } = "";

    /// <summary>Size of the volume in GiB.</summary>
    public int SizeGb { get; init; }

    /// <summary>Path in the container ("/srv/data").</summary>
    public string Path { get; init; } = "";

    /// <summary>The mount goes along with the container in vzdump (<c>backup=1</c>).</summary>
    public bool Backup { get; init; } = true;

    public bool ReadOnly { get; init; }
    public bool Acl { get; init; }
    public bool Quota { get; init; }
}

/// <summary>
///     CT page › "Convert": make a privileged container unprivileged, or the reverse. Backup, restore under a new
///     number, verification, then swap of the names: the original stays, stopped, until the person deletes it.
/// </summary>
public sealed record ConvertContainerRequest
{
    /// <summary>The name of the container retyped: refused if it does not match.</summary>
    public string ConfirmName { get; init; } = "";

    /// <summary>Backup storage (accepts "backup" and mounted on the node).</summary>
    public string BackupStorage { get; init; } = "";

    /// <summary>Consent to stop the container first if it is running.</summary>
    public bool StopFirst { get; init; }
}
