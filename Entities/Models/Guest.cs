namespace Entities.Models;

/// <summary>File system of a VM as seen by the guest agent ("/", "C:\"): actual space, not the size of the virtual disk.</summary>
public sealed record GuestFileSystemDto(string Mount, string? Type, long TotalBytes, long UsedBytes)
{
    /// <summary>Usage in % (0 to 100).</summary>
    public double Percent => TotalBytes <= 0 ? 0 : Math.Clamp(UsedBytes * 100.0 / TotalBytes, 0, 100);
}

/// <summary>Page of a VM/CT: inventory summary + configuration + current state.</summary>
public sealed record GuestDetailDto
{
    public required DatacenterRef Datacenter { get; init; }
    public required GuestSummary Summary { get; init; }

    /// <summary>QMP state (running, paused, prelaunch...) for a QEMU VM.</summary>
    public string? QmpStatus { get; init; }

    public bool HaManaged { get; init; }
    public string? HaState { get; init; }
    public bool Onboot { get; init; }

    /// <summary>Start order ("startup": order, pause at start, stop timeout), shown on the "Autostart" card.</summary>
    public GuestStartup Startup { get; init; } = GuestStartup.None;

    /// <summary>Proxmox protection set: Delete and Restore with overwrite are refused (by Proxmox, and by the API before it).</summary>
    public bool Protected { get; init; }

    public string? OsType { get; init; }
    public int Sockets { get; init; } = 1;
    public int Cores { get; init; }

    /// <summary>Active vCPUs of a VM ("vcpus", CPU hotplug), null without them: sockets × cores then run.</summary>
    public int? Vcpus { get; init; }

    /// <summary>Cores used at most ("cpulimit"), 0 without a limit.</summary>
    public double CpuLimit { get; init; }

    /// <summary>Weight of the CPU ("cpuunits"), null when not set.</summary>
    public int? CpuUnits { get; init; }

    public long MemoryMb { get; init; }

    /// <summary>Weight of the dynamic RAM ("shares"), null when not set.</summary>
    public int? MemoryShares { get; init; }

    public string? Bios { get; init; }
    public string? Machine { get; init; }
    public bool? Agent { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<GuestDisk> Disks { get; init; } = [];
    public IReadOnlyList<GuestNetwork> Networks { get; init; } = [];

    /// <summary>Options of a container (swap, DNS, IPv6, features, console, privileged); null for a VM.</summary>
    public GuestContainerOptions? Container { get; init; }

    /// <summary>Drive an added disk would take (DiskAddRules.NextKey) and SCSI controller: "Advanced" boxes accepted by the bus.</summary>
    public string? NewDiskKey { get; init; }

    public string? ScsiController { get; init; }

    /// <summary>Lifecycle actions possible in the current state.</summary>
    public IReadOnlyList<PowerAction> AllowedActions { get; init; } = [];

    /// <summary>Link to the noVNC / xterm.js console of the Proxmox interface.</summary>
    public string? ConsoleUrl { get; init; }

    /// <summary>"boot" value ("order=scsi0;ide2") of a VM, for the "boots from CD" badge; null without it.</summary>
    public string? BootOrder { get; init; }

    /// <summary>Configuration read (<see cref="Services.GuestLockRules.ConfigVersion" />), sent back by a window that rewrites a line of it.</summary>
    public string? ConfigVersion { get; init; }

    /// <summary>The VM has a serial port (serial0): its terminal can be opened (automatic console).</summary>
    public bool HasSerial { get; init; }

    /// <summary>The VM's screen is its serial port (vga: serial0): the terminal opens before VNC.</summary>
    public bool VgaIsSerial { get; init; }

    /// <summary>A change of sockets or cores applies live (container only; a VM takes it at the next restart).</summary>
    public bool CpuHotplug { get; init; }

    /// <summary>An added disk or drive is plugged in live ("disk" in hotplug, by default); otherwise at the next restart.</summary>
    public bool DiskHotplug { get; init; } = true;

    /// <summary>A RAM change applies live (otherwise at the next restart).</summary>
    public bool MemoryHotplug { get; init; }

    /// <summary>HA group of the VM, if there is one.</summary>
    public string? HaGroup { get; init; }

    /// <summary>Comment of the VM's HA resource, if there is one.</summary>
    public string? HaComment { get; init; }

    /// <summary>Restarts in place (max_restart) and relocations (max_relocate) of the HA resource; null: not set (Proxmox uses 1).</summary>
    public int? HaMaxRestart { get; init; }

    public int? HaMaxRelocate { get; init; }

    /// <summary>IP addresses seen by the QEMU agent or in the container (IPv4 first), empty if unknown.</summary>
    public IReadOnlyList<string> IpAddresses { get; init; } = [];

    /// <summary>The same addresses with their interface in the VM (eth0, ens18…), for the IP card (public, then the agent's one).</summary>
    public IReadOnlyList<GuestIpAddress> Addresses { get; init; } = [];

    /// <summary>Static addresses from the configuration (cloud-init ipconfigN, ip= of a container): shown as "configured" when nothing is read live (VM stopped, agent silent).</summary>
    public IReadOnlyList<GuestIpAddress> ConfiguredAddresses { get; init; } = [];

    /// <summary>VM firewall enabled (null: no card with "firewall" ticked, nothing was read).</summary>
    public bool? FirewallEnabled { get; init; }

    /// <summary>Number of firewall rules of the VM (null: firewall off or unreadable).</summary>
    public int? FirewallRules { get; init; }

    /// <summary>
    ///     Pending configuration changes (applied at the next restart); null for a stopped VM or a template: Proxmox applies everything at
    ///     start, nothing is pending.
    /// </summary>
    public PendingConfigDto? PendingConfig { get; init; }

    /// <summary>Creation date of the VM (meta ctime of its configuration); null if missing: an earlier task does not concern it (number reused).</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Functions of the caller on this VM (its datacenter, its pool, its VMID): buttons offered by the page.</summary>
    public IReadOnlyList<string> Functions { get; init; } = [];

    /// <summary>Does the caller have this function (<see cref="Constants.Capabilities" />) on this VM?</summary>
    public bool Allows(string function) => Functions.Contains(function, StringComparer.Ordinal);
}

/// <summary>Disk or volume declared in the configuration (scsi0, virtio1, rootfs, mp0...).</summary>
public sealed record GuestDisk
{
    public required string Key { get; init; }
    public string? Storage { get; init; }
    public string Volume { get; init; } = "";

    /// <summary>
    ///     Full identifier of the volume ("storage:volume"): each storage has its own vm-&lt;id&gt;-disk-0, the name alone never identifies a
    ///     volume; the path as is without a storage (physical disk).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string VolumeId => Storage is null ? Volume : $"{Storage}:{Volume}";

    /// <summary>Size as written in the configuration (e.g. 32G).</summary>
    public string? Size { get; init; }

    public long? SizeBytes { get; init; }
    public bool IsCdrom { get; init; }
    public bool IsCloudInit { get; init; }

    /// <summary>efidisk / tpmstate: small technical volumes (see the cloud-init/TPM migration scripts).</summary>
    public bool IsEfiOrTpm { get; init; }

    public bool IsUnused { get; init; }

    /// <summary>Can be moved to another storage (not a cdrom, not cloud-init, not an unused volume).</summary>
    public bool Movable { get; init; }

    /// <summary>Cache mode (<c>cache=</c>: none, directsync, writethrough, writeback, unsafe); null: Proxmox's (none).</summary>
    public string? Cache { get; init; }

    /// <summary>I/O mode (<c>aio=</c>: io_uring, native, threads); null: Proxmox's own.</summary>
    public string? Aio { get; init; }

    /// <summary>Rejet des blocs libres (<c>discard=on</c>).</summary>
    public bool Discard { get; init; }

    /// <summary>Disk seen as an SSD (<c>ssd=1</c>).</summary>
    public bool Ssd { get; init; }

    /// <summary>Dedicated I/O thread (<c>iothread=1</c>).</summary>
    public bool IoThread { get; init; }

    /// <summary>Disk ignored by backups (<c>backup=0</c>).</summary>
    public bool BackupOff { get; init; }

    /// <summary>Mount point of a container (mpN): path in the container; null for any other disk.</summary>
    public string? MountPath { get; init; }

    /// <summary>Mount point: read-only (<c>ro=1</c>).</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Mount point: POSIX ACLs (<c>acl=1</c>).</summary>
    public bool Acl { get; init; }

    /// <summary>Mount point: user quotas (<c>quota=1</c>).</summary>
    public bool Quota { get; init; }

    /// <summary>Mount point: goes with the container in vzdump (<c>backup=1</c>; without it, Proxmox does not back it up).</summary>
    public bool MountBackup { get; init; }

    /// <summary>Mount point on a host folder (bind): absolute path instead of a volume.</summary>
    public bool IsBind { get; init; }
}

/// <summary>Interface reseau (net0...).</summary>
public sealed record GuestNetwork
{
    public required string Key { get; init; }
    public string? Model { get; init; }
    public string? Mac { get; init; }
    public string? Bridge { get; init; }
    public int? VlanTag { get; init; }
    public bool Firewall { get; init; }

    /// <summary>Rate capped in MB/s (<c>rate</c>, rounded), null: no limit.</summary>
    public int? RateMbps { get; init; }

    /// <summary>Forced MTU (<c>mtu</c>), null: the bridge's one.</summary>
    public int? Mtu { get; init; }

    /// <summary>Card unplugged (<c>link_down=1</c>): "Plug back in" restores it, without going through Proxmox.</summary>
    public bool LinkDown { get; init; }

    /// <summary>Adresse IP declaree (conteneurs LXC).</summary>
    public string? Ip { get; init; }
}

/// <summary>IP address of a VM and its interface in the VM (eth0, ens18…), null if unknown.</summary>
public sealed record GuestIpAddress(string Address, string? Interface);

/// <summary>Cumulative counters of a network interface of the VM (net0…), bytes received and sent since its start ("nics" field).</summary>
public sealed record NicCounters(string Key, long NetIn, long NetOut);

/// <summary>Cumulative counters of a disk of the VM (scsi0…) since its start ("blockstat" field): operations and bytes read, written.</summary>
public sealed record DiskCounters(string Key, long ReadOps, long WriteOps, long ReadBytes, long WriteBytes);

/// <summary>
///     Instant reading of GET .../status/current of a VM: counters per interface and per disk, at the time of the reading. Nothing is stored:
///     the page derives rates from it (difference between two readings, GuestLiveRates).
/// </summary>
public sealed record GuestLiveDto
{
    public DateTimeOffset ReadAt { get; init; }

    /// <summary>Per-disk counters read (false for a container: Proxmox does not give them).</summary>
    public bool DisksSupported { get; init; }

    public IReadOnlyList<NicCounters> Nics { get; init; } = [];
    public IReadOnlyList<DiskCounters> Disks { get; init; } = [];
}

/// <summary>Rate of an interface (bytes per second), null at the first reading, when it appears or after a restart.</summary>
public sealed record NicRate(string Key, double? InPerSecond, double? OutPerSecond);

/// <summary>IOPS and rates of a disk, null at the first reading, when it appears or after a restart.</summary>
public sealed record DiskRate(string Key, double? ReadIops, double? WriteIops, double? ReadPerSecond, double? WritePerSecond);

/// <summary>RRD metric point (CPU fraction 0..1, memory in bytes).</summary>
public sealed record RrdPoint
{
    public DateTimeOffset Time { get; init; }
    public double? Cpu { get; init; }
    public double? MemUsed { get; init; }
    public double? MemTotal { get; init; }
    public double? NetIn { get; init; }
    public double? NetOut { get; init; }

    /// <summary>Disk read, bytes per second (diskread from rrddata).</summary>
    public double? DiskRead { get; init; }

    /// <summary>Disk write, bytes per second (diskwrite from rrddata).</summary>
    public double? DiskWrite { get; init; }

    /// <summary>PSI CPU pressure "some" (Proxmox VE 9), fraction 0..1 of the time; null on VE 8.</summary>
    public double? PressureCpu { get; init; }
}

/// <summary>Snapshot of a VM/CT.</summary>
public sealed record SnapshotDto
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public DateTimeOffset? Created { get; init; }

    /// <summary>The RAM is included (vmstate): rolling back resumes the VM where it was.</summary>
    public bool IncludesRam { get; init; }

    public string? Parent { get; init; }

    /// <summary>The last one of the tree (the one "current" descends from): "Roll back to the last snapshot" targets it.</summary>
    public bool Latest { get; init; }

    /// <summary>Who took it in the application (audit); null: taken outside the application.</summary>
    public string? CreatedBy { get; init; }

    /// <summary>"Delete after": time of the deletion still planned; null: kept.</summary>
    public DateTimeOffset? DeleteAt { get; init; }
}

/// <summary>Storage that accepts backups (content=backup).</summary>
public sealed record BackupStorageDto
{
    public required string Storage { get; init; }
    public string Type { get; init; } = "";
    public bool Shared { get; init; }
    public long Available { get; init; }
    public long Total { get; init; }

    /// <summary>False: Proxmox reports it inactive on the node, it is never offered or read.</summary>
    public bool Active { get; init; } = true;

    /// <summary>Probable refusal by PBS: same datastore as the VM's scheduled job, different user (null: nothing to report).</summary>
    public string? OwnerWarning { get; init; }

    /// <summary>Its maximum of backups of this VM, reached: Proxmox refuses one more without a prune (null: not reached, or not known).</summary>
    public int? Full { get; init; }

    /// <summary>Most backups of a VM that its retention accepts without a prune; null: no limit, or not known.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? Limit { get; init; }
}

/// <summary>vzdump backup archive.</summary>
public sealed record BackupDto
{
    public required string VolId { get; init; }
    public required string Storage { get; init; }
    public DateTimeOffset Created { get; init; }
    public long Size { get; init; }
    public string Format { get; init; } = "";
    public string? Notes { get; init; }
    public bool Protected { get; init; }

    /// <summary>Result of the last verification (PBS): ok, failed, or null.</summary>
    public string? Verification { get; init; }

    /// <summary>Made before the current VM was created: it belongs to a previous VM that had this number (never counted in the badge).</summary>
    public bool OfEarlierGuest { get; init; }

    /// <summary>Encrypted PBS backup: key fingerprint, or "1"; null: in clear text.</summary>
    public string? Encrypted { get; init; }
}

/// <summary>Backups of a VM and storages where one can be started.</summary>
public sealed record GuestBackupsDto
{
    public IReadOnlyList<BackupStorageDto> Storages { get; init; } = [];

    /// <summary>Backup storages of the node that are inactive (server unreachable, share not mounted): greyed out in the window, never chosen.</summary>
    public IReadOnlyList<BackupStorageDto> InactiveStorages { get; init; } = [];

    public IReadOnlyList<BackupDto> Backups { get; init; } = [];

    /// <summary>Creation date of the current VM (<c>GuestCreationReader</c>); null or unknown: no backup outside PBS is deleted with it.</summary>
    public GuestCreation? GuestCreated { get; init; }

    /// <summary>Storages whose list could not be read (inactive storage, rights).</summary>
    public IReadOnlyList<string> UnreadableStorages { get; init; } = [];

    /// <summary>Storage preselected for a new backup on the VM's node (null: none).</summary>
    public string? DefaultStorage { get; init; }

    /// <summary>Where <see cref="DefaultStorage" /> comes from (scheduled job, datacenter default, only PBS, first one).</summary>
    public BackupDefaultSource DefaultSource { get; init; } = BackupDefaultSource.None;

    /// <summary>Default storage set on the datacenter, even if it is not available on this node.</summary>
    public string? ConfiguredStorage { get; init; }

    public BackupMode DefaultMode { get; init; } = BackupMode.Snapshot;
    public BackupCompression DefaultCompression { get; init; } = BackupCompression.Zstd;
}

/// <summary>Migration plan: possible targets, RAM checked as in the rolling update scripts.</summary>
public sealed record MigrationPlanDto
{
    public required string SourceNode { get; init; }
    public bool Running { get; init; }
    public bool HaManaged { get; init; }

    /// <summary>Running VM with CPU type "host": its live migration to another processor model is risky.</summary>
    public bool CpuHost { get; init; }

    /// <summary>RAM actually used by the VM (what the target must absorb live).</summary>
    public long GuestMemUsed { get; init; }

    /// <summary>Configured RAM (the maximum the VM can take).</summary>
    public long GuestMemMax { get; init; }

    public int ReservePercent { get; init; }
    public IReadOnlyList<MigrationCandidate> Candidates { get; init; } = [];

    /// <summary>Disks on a local storage: to copy (--with-local-disks).</summary>
    public IReadOnlyList<string> LocalDisks { get; init; } = [];

    /// <summary>Ressources locales bloquantes (passthrough PCI/USB...).</summary>
    public IReadOnlyList<string> LocalResources { get; init; } = [];

    /// <summary>Storages (of the source) of the local disks to copy: the ones sent to a storage of the target ("Also migrate the disks").</summary>
    public IReadOnlyList<string> LocalStorages { get; init; } = [];

    /// <summary>Snapshots that involve a local disk: Proxmox then refuses the live migration (to delete first).</summary>
    public IReadOnlyList<string> Snapshots { get; init; } = [];

    /// <summary>
    ///     These snapshots also block a stopped VM: their local disk is on a storage whose snapshots Proxmox does not move (LVM, directory in
    ///     raw…), only ZFS, btrfs and qcow2 work.
    /// </summary>
    public bool SnapshotsStuck { get; init; }

    /// <summary>
    ///     Shared storages offered as the target of local disks (--targetstorage), valid for any node; those of each node (including local ones)
    ///     and the default choice are on each candidate (<see cref="MigrationCandidate.TargetStorages" />).
    /// </summary>
    public IReadOnlyList<string> TargetStorages { get; init; } = [];

    /// <summary>Raw Proxmox response (GET .../migrate), to understand a refusal: what Proxmox said, as is.</summary>
    public string? ProxmoxPrecondition { get; init; }

    /// <summary>Limited account without a member node: no node to choose, the window sends "(auto)" and the API takes the freest one.</summary>
    public bool AutoTarget { get; init; }
}

/// <summary>
///     Node offered as the target of a bulk migration: name, state and RAM, without the plan of each VM (each one is checked again at launch,
///     like a single migration).
/// </summary>
public sealed record MigrationTargetNodeDto
{
    public required string Name { get; init; }
    public bool Online { get; init; }
    public long MemUsed { get; init; }
    public long MemTotal { get; init; }
}

/// <summary>Candidate target node for a migration.</summary>
public sealed record MigrationCandidate
{
    public required string Node { get; init; }
    public bool Online { get; init; }

    /// <summary>Processor of a different model from the current node's, for a running VM of type "host": migrate offline.</summary>
    public bool CpuDiffers { get; init; }

    /// <summary>Proxmox accepts this node (storages present, no local resource).</summary>
    public bool Allowed { get; init; }

    /// <summary>The RAM fits, reserve included.</summary>
    public bool Fits { get; init; }

    /// <summary>Recommended target: allowed, fits in RAM, and the freest.</summary>
    public bool Recommended { get; init; }

    public long MemUsed { get; init; }
    public long MemTotal { get; init; }

    /// <summary>RAM usage of the node after migration, fraction 0..1.</summary>
    public double MemUsageAfter { get; init; }

    /// <summary>Online node whose RAM is unknown (unreadable statistics, Sys.Audit right): never a target that "fits".</summary>
    public bool MemUnknown { get; init; }

    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>What is said before leaving for this node (copies, room): codes and values, their sentences are written by <c>MoveTexts</c>.</summary>
    public MoveCheck Move { get; init; } = new();

    /// <summary>The snapshots of the local disks are already copied to this node: none has to be deleted to go there.</summary>
    public bool KeepsSnapshots { get; init; }

    /// <summary>Bulk migration: VMs that would leave for this node (those already there stay); 0 for a single VM.</summary>
    public int Moving { get; init; }

    /// <summary>
    ///     Local disks to copy: storages possible on this node (shared and local, active, disk content), freest first (--targetstorage). Empty
    ///     without a local disk.
    /// </summary>
    public IReadOnlyList<string> TargetStorages { get; init; } = [];

    /// <summary>
    ///     Storage taken by default for the local disks if nothing is chosen: the freest of <see cref="TargetStorages" />, when the source
    ///     storage is missing on this node; null when it is there (Proxmox keeps the same one).
    /// </summary>
    public string? DefaultTargetStorage { get; init; }

    /// <summary>Fits in the actual RAM of the node (reserve overridden): "Migrate anyway" is possible when only the reserve refuses.</summary>
    public bool FitsWithoutReserve { get; init; }

    /// <summary>The storages of <see cref="TargetStorages" />, with their space and whether they are shared ("Shared" and "Local to …" squares).</summary>
    public IReadOnlyList<StorageSummary> StorageChoices { get; init; } = [];
}

/// <summary>
///     Plan of a bulk migration (same window as for a single VM): source nodes, RAM the target must absorb, targets with their RAM after the
///     arrival of all the VMs that leave, Proxmox verdict VM by VM (the refusal names the VM) and recommended target.
/// </summary>
public sealed record BulkMigrationPlanDto
{
    public IReadOnlyList<string> SourceNodes { get; init; } = [];
    public int GuestCount { get; init; }
    public int RunningCount { get; init; }

    /// <summary>RAM actually used by the running VMs that leave (what the target absorbs live).</summary>
    public long MemToAbsorb { get; init; }

    public int ReservePercent { get; init; }
    public IReadOnlyList<MigrationCandidate> Candidates { get; init; } = [];

    /// <summary>VMs that cannot migrate (local resources attached: PCI, USB), "name (resources)": they do not leave.</summary>
    public IReadOnlyList<string> Blocked { get; init; } = [];

    /// <summary>VMs with disks on a local storage, "name (disks)": copied to the target.</summary>
    public IReadOnlyList<string> LocalDisks { get; init; } = [];

    /// <summary>Limited account without a member node: no named target, the window sends "(auto)" and the API takes the freest one.</summary>
    public bool AutoTarget { get; init; }

    /// <summary>VMs under HA: their migration goes through ha-manager.</summary>
    public int HaManaged { get; init; }
}

/// <summary>Plan of a bulk migration: the ticked VMs of a single datacenter.</summary>
public sealed record BulkMigrationPlanRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
}

/// <summary>Network offered to a card of the VM: SDN VNet of the datacenter, or bridge of the VM's node.</summary>
public enum NetworkChoiceKind
{
    Vnet,
    Bridge
}

/// <summary>
///     Network that a card of the VM can join (Resources window): an SDN VNet (alias, VLAN it carries, subnets) or a bridge of the node (VLAN
///     aware, comment); only a bridge asks for a VLAN number.
/// </summary>
public sealed record NetworkChoiceDto
{
    public required string Name { get; init; }
    public NetworkChoiceKind Kind { get; init; }
    public string? Alias { get; init; }
    public int? Tag { get; init; }
    public IReadOnlyList<string> Subnets { get; init; } = [];
    public bool VlanAware { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Networks offered to the cards of a VM: SDN VNets then bridges of its node.</summary>
public sealed record GuestNetworkChoicesDto
{
    public required string Node { get; init; }
    public IReadOnlyList<NetworkChoiceDto> Choices { get; init; } = [];
}

/// <summary>HA group of the datacenter (PVE 8): name and nodes where its VMs can restart.</summary>
public sealed record HaGroupDto(string Name, IReadOnlyList<string> Nodes);

/// <summary>
///     Options of a container read from its configuration (CT page › Options): swap, DNS, search domain, IPv6 of net0, features, console.
///     <see cref="Unprivileged" /> is only displayed: Proxmox sets it at creation (converting requires a backup and a restore).
/// </summary>
public sealed record GuestContainerOptions
{
    public bool Unprivileged { get; init; }

    /// <summary>Swap in MiB (512 without the key: the Proxmox default).</summary>
    public int SwapMb { get; init; } = 512;

    /// <summary>DNS servers ("10.0.0.2 1.1.1.1"), null: the host's ones.</summary>
    public string? Nameserver { get; init; }

    public string? Searchdomain { get; init; }

    /// <summary>The container has a net0 card (IPv6 is written on it).</summary>
    public bool HasNet0 { get; init; }

    /// <summary>IPv6 of net0: "none", "dhcp", "auto" (SLAAC) or "static".</summary>
    public string Ip6Mode { get; init; } = "none";

    public string? Ip6Address { get; init; }
    public string? Ip6Gateway { get; init; }

    /// <summary>Features ticked among nesting, keyctl, fuse and nfs ("nfs": the nfs type of "mount=").</summary>
    public IReadOnlyList<string> Features { get; init; } = [];

    /// <summary>Raw value of "mount" ("nfs;cifs"): "nfs" is its NFS box, the other types are kept as is.</summary>
    public string? MountFeatures { get; init; }

    /// <summary>
    ///     The maintenance SSH key can write the features that Proxmox reserves for root on this container's node: key created, node joined,
    ///     script up to date or able to be updated. Read from the database, without an SSH call.
    /// </summary>
    public bool KeyReady { get; init; }

    /// <summary>
    ///     The caller also has "Node maintenance" on this datacenter: without it, these features (written as root with the key) are refused to
    ///     them, only nesting on an unprivileged container goes through the token with "VM configuration".
    /// </summary>
    public bool RootAllowed { get; init; }

    /// <summary>Console type (<c>cmode</c>: tty, console, shell).</summary>
    public string Console { get; init; } = "tty";
}
