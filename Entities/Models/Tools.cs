namespace Entities.Models;

/// <summary>Tool identifiers.</summary>
public static class ToolIds
{
    public const string Onboot = "onboot";
    public const string Ha = "ha";
    public const string OsType = "ostype";
    public const string DiskMove = "disk-move";
    public const string Evacuate = "evacuate";
    public const string ReturnGuests = "return";
    public const string CloudInit = "cloudinit";
    public const string Rebalance = "rebalance";

    /// <summary>"Change the CPU" of several VMs (Tools › Bulk VMs): type, sockets, cores, limit and weight; one job, one step per VM.</summary>
    public const string CpuBulk = "cpu-bulk";

    /// <summary>Firewall profiles set or updated (Tools › Firewall profiles): one job per datacenter, one step per target.</summary>
    public const string FirewallProfiles = "firewall-profiles";

    /// <summary>"Free host RAM" (Tools › Bulk VMs): cache dropped inside the VM, balloon inflated then given back; one job, one step per VM.</summary>
    public const string RamReclaim = "ram-reclaim";

    /// <summary>"Node maintenance" wizard (job in subtasks: check, prepare, evacuate, update, reboot, verify, recover).</summary>
    public const string Maintenance = "maintenance";

    /// <summary>Optimization: CPU governor of each node, set through the maintenance SSH key and kept across reboots.</summary>
    public const string CpuGovernor = "cpu-governor";

    /// <summary>Optimization: "no subscription" banner of the nodes and PBS servers, removed through the maintenance SSH key.</summary>
    public const string SubscriptionNag = "subscription-nag";

    /// <summary>
    ///     Bulk migration (inventory): one job, one step per VM, so that a migration of several VMs counts as a single task (n/N);
    ///     outside the tool catalog.
    /// </summary>
    public const string Migration = "migration";

    /// <summary>Move: one or more VMs to another datacenter, one job (one step per VM); outside the tool catalog.</summary>
    public const string Relocation = "relocation";

    /// <summary>Start, stop, reboot… several checked VMs (inventory): one job, one step per VM; outside the tool catalog.</summary>
    public const string BulkPower = "bulk-power";

    /// <summary>Run of an action scheduler schedule: one job, one step per VM; outside the tool catalog.</summary>
    public const string ActionPlanner = "action-planner";

    /// <summary>HA for several checked VMs (inventory): one job, one step per VM; outside the tool catalog.</summary>
    public const string BulkHa = "bulk-ha";

    /// <summary>Snapshot of several checked VMs (inventory): one job, one step per VM; outside the tool catalog.</summary>
    public const string BulkSnapshot = "bulk-snapshot";

    /// <summary>Snapshots kept by a package update, deleted from the page of its job: one step per VM; outside the catalog.</summary>
    public const string PackagesSnapshotDelete = "packages-snapshot-delete";

    /// <summary>"Roll back to the latest snapshot and delete it" (VM page, bulk bar): one job, the rollback then the deletion; outside the tool catalog.</summary>
    public const string SnapshotRollbackDelete = "snapshot-rollback-delete";

    /// <summary>"Roll back each one to its latest snapshot" (bulk bar of the Inventory): one job, one subtask per VM; outside the tool catalog.</summary>
    public const string BulkSnapshotRollback = "bulk-snapshot-rollback";

    /// <summary>"Delete the latest snapshot of each one" (bulk bar of the Inventory): one job, one subtask per VM; outside the tool catalog.</summary>
    public const string BulkSnapshotDelete = "bulk-snapshot-delete";

    /// <summary>Proxmox protection of several checked VMs (inventory): one job, one step per VM; outside the tool catalog.</summary>
    public const string BulkProtection = "bulk-protection";

    /// <summary>"Enable the agent" on several VMs ("Guest agent" tool): one job, one step per VM; outside the tool catalog.</summary>
    public const string BulkAgent = "bulk-agent";

    /// <summary>
    ///     "Relaunch VMs by live migration" (Tools › Bulk VMs): VMs on an old QEMU, or all VMs on Ceph after a
    ///     key change; one job, one step per VM (live migration, or small Ceph disks moved then put back).
    /// </summary>
    public const string QemuRefresh = "qemu-refresh";

    /// <summary>"Delete…" (VM page, inventory): one subtask per VM, the VM then its PBS backups; outside the tool catalog.</summary>
    public const string GuestDelete = "guest-delete";

    /// <summary>"Restore" then "Start after the restore": the restore, then the start under its number; outside the tool catalog.</summary>
    public const string GuestRestore = "guest-restore";

    /// <summary>Conversion of a privileged container to unprivileged, or the reverse: one job, one step per stage of the chain.</summary>
    public const string ContainerConvert = "container-convert";

    /// <summary>"Test the restore" of a PBS group: temporary VM without network, started, checked, then deleted; outside the catalog.</summary>
    public const string PbsRestoreTest = "pbs-restore-test";

    /// <summary>Operation on a locked VM, waiting for its release then started on its own; outside the tool catalog.</summary>
    public const string LockWait = "lock-wait";

    /// <summary>Operation on checked PBS groups (delete, verify, owner, protection): one step per group; outside the catalog.</summary>
    public const string PbsGroups = "pbs-groups";

    /// <summary>Package update of a PBS server through the SSH key.</summary>
    public const string PbsUpgrade = "pbs-upgrade";

    /// <summary>New datastore of a PBS (existing folder, or free disk formatted then scheduled cleanup); outside the catalog.</summary>
    public const string PbsDatastore = "pbs-datastore";

    /// <summary>"New VM…" (inventory): clone of a template, network and IP, start; outside the tool catalog.</summary>
    public const string NewVm = "new-vm";

    /// <summary>"Clone" from the VM page as a job (new IP, start afterwards): clone, address, start; outside the tool catalog.</summary>
    public const string Clone = "clone";

    /// <summary>"New LXC" (creation window): template downloaded if missing, container created, start; outside the tool catalog.</summary>
    public const string NewLxc = "new-lxc";

    /// <summary>"New LXC" through a Helper-Scripts script: script run on the node, container checked; outside the tool catalog.</summary>
    public const string HelperScript = "helper-script";

    /// <summary>"Update packages" of a VM: snapshot, tracked update, reboot needed; outside the catalog.</summary>
    public const string GuestPackages = "guest-packages";

    /// <summary>"Update packages" of several VMs: one job, one step per VM, a few at a time; outside the tool catalog.</summary>
    public const string BulkGuestPackages = "bulk-guest-packages";

    /// <summary>"New Docker stack" (creation window): files written and validated, stack started; outside the tool catalog.</summary>
    public const string NewStack = "new-stack";

    /// <summary>"Prepare a template…" (ISO and images page): image downloaded, VM created, converted to a template; outside the tool catalog.</summary>
    public const string CloudTemplate = "cloud-template";

    /// <summary>
    ///     Cloud-init template (ISO and images › Templates): created or refreshed under the same number, in one click or
    ///     automatically; outside the tool catalog.
    /// </summary>
    public const string CloudModel = "cloud-model";

    /// <summary>"Prepare a ready-to-use template": cloud image, copied VM or Windows ISO, up to the tagged template; outside the tool catalog.</summary>
    public const string ReadyTemplate = "ready-template";

    /// <summary>"Eject everywhere" and "Eject all" (ISO page): one step per VM; outside the tool catalog.</summary>
    public const string IsoEject = "iso-eject";

    /// <summary>"Move to" (ISO page): ISOs moved or copied to another storage, one step per ISO; outside the tool catalog.</summary>
    public const string IsoMove = "iso-move";

    /// <summary>"Free" a full storage from Health: one job, one step per old backup deleted.</summary>
    public const string StorageReclaim = "storage-reclaim";

    /// <summary>Repositories put in their safe state from Health: one job, one step per node, one node at a time.</summary>
    public const string RepositoriesSafe = "repos-safe";

    /// <summary>"Add a QDevice" from Health: qnetd on the third-party host, corosync-qdevice on the nodes, pvecm qdevice setup.</summary>
    public const string QDeviceAdd = "qdevice-add";

    /// <summary>Corosync link modified: one node at a time, quorum checked after each, automatic rollback.</summary>
    public const string CorosyncLinkEdit = "corosync-link-edit";

    /// <summary>Corosync link removed: one write, quorum checked, automatic rollback.</summary>
    public const string CorosyncLinkRemove = "corosync-link-remove";

    /// <summary>"Configure Ceph": installation, initialization, monitors, managers and OSDs of a datacenter, in one job.</summary>
    public const string CephSetup = "ceph-setup";

    /// <summary>"Restart" and "Recreate" an OSD (Ceph page): one job, one step per command; outside the tool catalog.</summary>
    public const string CephOsd = "ceph-osd";

    /// <summary>"Ceph sites" (Ceph page): nodes arranged by site, pool copies spread; outside the tool catalog.</summary>
    public const string CephSites = "ceph-sites";

    /// <summary>"Check" (deep scrub) of a PG or a pool (Ceph page, no. 32·55): a one-step job, seen in Tasks; outside the tool catalog.</summary>
    public const string CephScrub = "ceph-scrub";

    /// <summary>"Align" the Ceph versions (Ceph page): Ceph packages of a node, then its services one by one; outside the tool catalog.</summary>
    public const string CephAlign = "ceph-align";

    /// <summary>"Ceph" tile of Tools: a single tile, the datacenter then the action; a link, never a job.</summary>
    public const string CephHub = "ceph";

    /// <summary>"Add a node" (Tools › Nodes): the datacenter, then the add window of the datacenter page; a link, never a job (the window starts the job).</summary>
    public const string NodeJoin = "node-join";

    /// <summary>"Restart Ceph on a node" (Tools › Ceph): daemons of the node one by one, each with Ceph's agreement (ok-to-stop).</summary>
    public const string CephRestart = "ceph-restart";

    /// <summary>"Repair / consistency" (Tools › Ceph): opens the PGs and consistency of the Ceph page; a link, never a job.</summary>
    public const string CephRepairTool = "ceph-coherence";

    /// <summary>"Pause" (Tools › Ceph): opens the noout and norebalance flags window of the Ceph page; a link, never a job.</summary>
    public const string CephPauseTool = "ceph-pause";

    /// <summary>"OSD" (Tools › Ceph): opens the OSD tab of the Ceph page (one OSD from its row, several disks at once); a link, never a job.</summary>
    public const string CephOsdsTool = "ceph-osds";

    /// <summary>"Make room" (Tools › Ceph): opens the cleanup window of the Ceph page; a link, the job is <see cref="CephCleanup" />.</summary>
    public const string CephCleanupTool = "ceph-cleanup-tile";

    /// <summary>"Pools and quotas" (Tools › Ceph): opens the Pools tab of the Ceph page; a link, never a job.</summary>
    public const string CephPoolsTool = "ceph-pools";

    /// <summary>"New pool" (Ceph page, no. 32·57): a one-step job; outside the tool catalog.</summary>
    /// <summary>"Edit the pool" (Ceph page).</summary>
    public const string CephPoolEdit = "ceph-pool-edit";

    /// <summary>"Destroy the pool" (Ceph page).</summary>
    public const string CephPoolDestroy = "ceph-pool-destroy";

    /// <summary>"Destroy the CephFS" (Ceph page).</summary>
    public const string CephFsDestroy = "ceph-fs-destroy";

    /// <summary>"New CRUSH rule" (CRUSH rules tab, no. 32·76).</summary>
    public const string CephCrushRuleCreate = "ceph-crush-rule-create";

    /// <summary>"Edit" a CRUSH rule (no. 32·77): redone, pools switched over one by one, renamed.</summary>
    public const string CephCrushRuleEdit = "ceph-crush-rule-edit";

    /// <summary>"Delete" a CRUSH rule (no. 32·78).</summary>
    public const string CephCrushRuleDelete = "ceph-crush-rule-delete";

    /// <summary>"Make room" (Ceph, no. 32·93): one job, one step per checked action.</summary>
    public const string CephCleanup = "ceph-cleanup";

    public const string CephPoolCreate = "ceph-pool-create";

    /// <summary>"New CephFS" (Ceph page, no. 32·59): missing metadata servers, wait, then the CephFS; outside the tool catalog.</summary>
    public const string CephFsCreate = "ceph-fs-create";

    /// <summary>Action on a Docker stack or container (Docker page): a one-step job; outside the tool catalog.</summary>
    public const string Docker = "docker";

    /// <summary>"Save and apply" of a Docker stack: images pulled, changed services restarted; outside the tool catalog.</summary>
    public const string ComposeApply = "docker-apply";

    /// <summary>"Copy to another host" of a Docker stack: folder, files, empty volumes, images, start; outside the tool catalog.</summary>
    public const string StackCopy = "docker-copy";

    /// <summary>"Clean up" a Docker host: untagged images and build cache deleted; outside the tool catalog.</summary>
    public const string DockerClean = "docker-clean";

    /// <summary>"Roll back to the previous version" of a Docker stack: images from before the update pinned, services restarted; outside the tool catalog.</summary>
    public const string DockerRevert = "docker-revert";

    /// <summary>"Remove from the cluster…" (node page): pvecm delnode through the maintenance SSH key, a one-step job; outside the catalog.</summary>
    public const string NodeRemove = "node-remove";

    /// <summary>"Apply" and "New VNet" (SDN page): check, write, apply, each node verified; outside the tool catalog.</summary>
    public const string Sdn = "sdn";

    /// <summary>"Align names" (Health): one node at a time, bridge renamed, VM cards reconnected, applied and read again; outside the catalog.</summary>
    public const string NetworkAlign = "network-align";

    /// <summary>"Add a node" (Cluster tab of the datacenter page): pvecm add through the SSH key on the new node; outside the catalog.</summary>
    public const string NodeAdd = "node-add";

    /// <summary>HA test of the new host ("Add a node", Cluster step): a VM migrated to it, then back; outside the catalog.</summary>
    public const string NodeHaTest = "node-ha-test";

    /// <summary>Full ordered shutdown of the cluster, then restart (datacenter page): one job each; outside the tool catalog.</summary>
    public const string ClusterPower = "cluster-power";

    /// <summary>"Renew the certificates" (datacenter page): one node after another; outside the catalog.</summary>
    public const string ClusterCertificates = "cluster-certificates";

    /// <summary>"SSH script and banner" on all nodes (datacenter page); outside the catalog.</summary>
    public const string ClusterNodeScripts = "cluster-node-scripts";

    /// <summary>"Add a storage…" (datacenter page): NFS or PBS created for the whole cluster, then checked on each node; outside the catalog.</summary>
    /// <summary>Prune of a storage according to its retention rule.</summary>
    public const string StoragePurge = "storage-purge";

    /// <summary>Install an application in a VM from a template (Checks, Source, Installation, Cleanup); outside the catalog.</summary>
    public const string AppInstall = "app-install";

    public const string StorageAdd = "storage-add";

    /// <summary>Firmware update of a host through its IPMI (Hardware step, node page); outside the catalog.</summary>
    public const string FirmwareUpdate = "firmware-update";

    /// <summary>
    ///     New read of a report (Network, DR, updates, Ceph, backups, services, vulnerabilities, PBS pages): in the background by "System", or through
    ///     "Read now"; without a datacenter of its own (<see cref="Services.JobRules.AllDatacentersId" />), read-only; outside the catalog.
    /// </summary>
    public const string ReportRead = "report-read";

    /// <summary>
    ///     "Scan all VMs and LXCs" (Reports › Vulnerabilities): new read started by the person, seen in Tasks by default like their other
    ///     jobs (not among the hidden "Report reads"); read-only, without a datacenter of its own; outside the catalog.
    /// </summary>
    public const string VulnerabilityScan = "vulnerability-scan";

    /// <summary>"Run the detection" (Reports › Services › Reading): the read of all VMs started by hand, seen in Tasks by default; read-only, outside the catalog.</summary>
    public const string ServicesDetect = "services-detect";

    /// <summary>
    ///     Semaphore task started for a customer (operation, retry, deployment, destruction): a one-step job that waits for its end,
    ///     seen in My tasks and the banner like the others; outside the tool catalog.
    /// </summary>
    public const string ClientRun = "client-run";

    /// <summary>Customer network deployed by OpenTofu: plan reviewed (any destruction refused), then applied; outside the tool catalog.</summary>
    public const string ClientNetwork = "client-network";
}

/// <summary>Preview row of a tool: what will be done on a VM, or why nothing will be.</summary>
public sealed record ToolItemDto
{
    public int VmId { get; init; }
    public GuestType Type { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public string Status { get; init; } = "";

    /// <summary>Readable current state (e.g. "onboot=0", "ostype=other", "scsi0 on nfs-old").</summary>
    public string Current { get; init; } = "";

    /// <summary>Proposed change (e.g. "onboot=1", "→ pve-node-02").</summary>
    public string Proposed { get; init; } = "";

    /// <summary>Feasible: otherwise <see cref="Reason" /> says why, and the item is not checked.</summary>
    public bool Applicable { get; init; } = true;

    /// <summary>
    ///     Checked by default. False for an item that is feasible but not recommended (lab VM to put under HA): to be checked by hand,
    ///     the warning is in <see cref="Reason" />.
    /// </summary>
    public bool Preselected { get => field && Applicable; init; } = true;

    public string? Reason { get; init; }

    /// <summary>
    ///     Disk move: target storage → why this disk cannot go there (a container to a storage without "rootdir",
    ///     a VM to a storage without "images"); absent: it can. The interface unchecks and greys out the row as soon as the target is chosen.
    /// </summary>
    public IReadOnlyDictionary<string, string> RefusedTargets { get; init; } = new Dictionary<string, string>();

    /// <summary>Why this disk does not go to <paramref name="target" />; null if it does, or without a chosen target.</summary>
    public string? RefusedFor(string? target) => string.IsNullOrEmpty(target) ? null : RefusedTargets.GetValueOrDefault(target);

    /// <summary>Parametre propre a l'outil (disque, noeud cible...), repasse tel quel a l'execution.</summary>
    public string? Argument { get; init; }

    /// <summary>
    ///     Evacuation: snapshots of a running VM that involve a local disk and block its migration; the maintenance can
    ///     delete them (<see cref="MaintenanceRequest.DeleteSnapshots" />), the VM then goes to <see cref="Argument" />.
    /// </summary>
    public IReadOnlyList<string> Snapshots { get; init; } = [];

    /// <summary>Storages of its local disks (evacuation): empty if none.</summary>
    public IReadOnlyList<string> LocalStorages { get; init; } = [];

    /// <summary>Evacuation: host devices and resources that hold it back ("hostpci0", "usb0"); empty if none.</summary>
    public IReadOnlyList<string> LocalResources { get; init; } = [];

    /// <summary>Evacuation: ISOs mounted from a non-shared storage ("local:iso/debian.iso"); Proxmox then refuses the migration.</summary>
    public IReadOnlyList<string> LocalCds { get; init; } = [];

    /// <summary>Evacuation: total of its local disks (bytes).</summary>
    public long LocalDiskBytes { get; init; }

    /// <summary>Lock set by Proxmox (backup in progress…) read at evacuation time.</summary>
    public bool Locked { get; init; }

    /// <summary>
    ///     Evacuation: running VM without room within the reserve, and the host it would go to if the person chooses "move it anyway"
    ///     (the one with the most free RAM, reserve ignored); null if it leaves, or cannot leave for another reason (local disk, hosts refused).
    /// </summary>
    public string? ForceTarget { get; init; }

    /// <summary>Evacuation: running VM held back for lack of room (the other nodes full up to the threshold once the planned migrations are placed).</summary>
    public bool NoRoom { get; init; }

    /// <summary>Return refused by the reserve: RAM of the destination node in % if the person brings it back anyway; null otherwise.</summary>
    public int? ForcePercent { get; init; }
}

/// <summary>Preview of a tool.</summary>
/// <summary>
///     Evacuation: a target node that receives VMs with local disks whose storage it lacks. The person chooses the
///     destination storage in the launch window; never an automatic choice.
/// </summary>
public sealed record ArrivalChoiceDto
{
    public string Node { get; init; } = "";

    /// <summary>VMs concerned (those going to this node with local disks).</summary>
    public IReadOnlyList<int> VmIds { get; init; } = [];

    /// <summary>Possible storages of the node that have room for all these disks (a stopped VM: storage of the same type only).</summary>
    public IReadOnlyList<StorageSummary> Storages { get; init; } = [];
}

public sealed record ToolPreviewDto
{
    public required string Tool { get; init; }

    /// <summary>Evacuation: target nodes where the destination storage of the local disks is to be chosen.</summary>
    public IReadOnlyList<ArrivalChoiceDto> ArrivalChoices { get; init; } = [];
    public required DatacenterRef Datacenter { get; init; }
    public IReadOnlyList<ToolItemDto> Items { get; init; } = [];

    /// <summary>Choices offered by the tool (target storages, nodes...).</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>Remarques generales (hypotheses, limites).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Projected load per node if everything is applied (rebalancing).</summary>
    public IReadOnlyList<NodeProjectionDto> Projection { get; init; } = [];

    /// <summary>Health thresholds for the RAM of a node on this datacenter (its own, otherwise those of the Parameters): color of the projection.</summary>
    public int RamWarningPercent { get; init; } = 80;

    public int RamCriticalPercent { get; init; } = 95;

    /// <summary>Proposed migrations (rebalancing), one per VM, in the order of the plan: the plan draws them one per line.</summary>
    public IReadOnlyList<ToolMoveDto> Moves { get; init; } = [];

    /// <summary>Tool refused on this datacenter (HA on a 2-node cluster without a QDevice): nothing can be started, and why.</summary>
    public string? Blocked { get; init; }

    /// <summary>Job because of which the tool is refused (one bulk action at a time per cluster): "View the operation" link under the refusal.</summary>
    public string? BlockedJobId { get; init; }

    /// <summary>
    ///     Hint of each choice offered (<see cref="Choices" />), shown under its name in the wizard step: "9 VMs running
    ///     out of 12 · RAM 63%", "3 VMs to recover", "8 disks on 5 VMs". A choice without a hint is not in it.
    /// </summary>
    public IReadOnlyDictionary<string, string> ChoiceHints { get; init; } = new Dictionary<string, string>();

    /// <summary>
    ///     Evacuation: online node → why no VM of the evacuated node can go there (in maintenance, storage absent, HA group…);
    ///     absent: it can receive.
    /// </summary>
    public IReadOnlyDictionary<string, string> TargetRefusals { get; init; } = new Dictionary<string, string>();

    /// <summary>Chosen node (evacuate, reintegrate) in HA maintenance: local HA agent in "maintenance mode".</summary>
    public bool NodeHaMaintenance { get; init; }

    /// <summary>Chosen node running VMs managed by HA (HA maintenance only affects them).</summary>
    public bool NodeHaManaged { get; init; }
}

/// <summary>Options to check for a tool, as the tool catalog declares them and as the API receives them.</summary>
public static class ToolOptionIds
{
    /// <summary>Option specific to the tool (<see cref="ToolApplyRequest.Option" />): include stopped VMs, delete the source…</summary>
    public const string Main = "option";

    /// <summary>
    ///     HA maintenance of the node (<see cref="ToolApplyRequest.HaMaintenance" />): put it in before evacuating, take it out before
    ///     reintegrating.
    /// </summary>
    public const string HaMaintenance = "ha-maintenance";
}

/// <summary>
///     RAM rate of a node before / after the proposed migrations; <paramref name="MemTotal" /> (bytes, 0 if unknown) makes it possible to
///     recompute the after value from the checked migrations only (<c>RebalanceProjection</c>).
/// </summary>
/// <param name="Node">Node.</param>
/// <param name="RamBefore">RAM used before (fraction).</param>
/// <param name="RamAfter">RAM after the proposed migrations (fraction).</param>
/// <param name="MemTotal">Capacity in bytes, 0 if unknown.</param>
/// <param name="Excluded">Node excluded from the rebalancing by the person: no VM leaves it or arrives on it.</param>
public sealed record NodeProjectionDto(string Node, double RamBefore, double RamAfter, long MemTotal = 0, bool Excluded = false);

/// <summary>A migration of a rebalancing: the VM leaves <paramref name="From" /> for <paramref name="To" /> with <paramref name="Mem" /> bytes of used RAM, and
///     frees <paramref name="Freed" /> bytes on the node it leaves (null: as many).</summary>
public sealed record ToolMoveDto(int VmId, string Name, string From, string To, long Mem, long? Freed = null);

/// <summary>Launch of a tool on the selected items of the preview.</summary>
public sealed record ToolApplyRequest
{
    public IReadOnlyList<ToolTarget> Items { get; init; } = [];

    /// <summary>Choix global (stockage cible, etat HA...).</summary>
    public string? Choice { get; init; }

    /// <summary>Global option (delete the source, reboot the running VMs...).</summary>
    public bool Option { get; init; }

    /// <summary>
    ///     Evacuate: first put the node in HA maintenance; reintegrate: first take it out. A step at the head of the job (manual action,
    ///     like the "Prepare" operation of the maintenance wizard: Proxmox does not expose this command in its API).
    /// </summary>
    public bool HaMaintenance { get; init; }

    /// <summary>Steps run in parallel (1 = one at a time).</summary>
    public int Parallelism { get; init; } = 1;
}

public sealed record ToolTarget
{
    public int VmId { get; init; }
    public string? Argument { get; init; }

    /// <summary>Name shown in the preview (null: old client): the identity gate confirms against it, not against the inventory at click time.</summary>
    public string? Name { get; init; }
}

/// <summary>
///     Capacity of a cluster: the load of each node and what would become of its VMs if it went down (N+1 rule), with the thresholds
///     from the Parameters used in the calculation, so that the screen can color without reading them again.
/// </summary>
public sealed record CapacityReportDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>One block per node of the cluster.</summary>
    public IReadOnlyList<NodeCapacityDto> Nodes { get; init; } = [];

    /// <summary>RAM kept free on each node that receives the VMs of a lost node, in % (setting).</summary>
    public int ReservePercent { get; init; }

    /// <summary>RAM counted to restart the VMs elsewhere: the RAM they use or the RAM they are given (setting).</summary>
    public CapacityBasis Basis { get; init; } = CapacityBasis.Configured;

    /// <summary>RAM gap between nodes, in points, from which a rebalancing is recommended (Health setting).</summary>
    public int RamSpreadThresholdPoints { get; init; } = 10;

    /// <summary>CPU and RAM overcommit thresholds (Health settings): color of the bars and remarks.</summary>
    public OvercommitThresholds Overcommit { get; init; } = OvercommitThresholds.Default;

    /// <summary>True if any node can go down: the quorum holds and all running VMs find room elsewhere, with the reserve kept.</summary>
    public bool SurvivesNodeLoss { get; init; }

    /// <summary>Most severe outcome among the possible losses of an online node (detail: <see cref="NodeCapacityDto.LossVerdict" />).</summary>
    public NodeLossVerdict Verdict { get; init; }

    public QuorumDto Quorum { get; init; } = new();

    /// <summary>Number of running VMs and CTs, templates excluded.</summary>
    public int GuestsRunning { get; init; }

    /// <summary>How many of these VMs HA would restart by itself on another node.</summary>
    public int HaGuestsRunning { get; init; }

    /// <summary>Remarks ready to display.</summary>
    public IReadOnlyList<string> Findings { get; init; } = [];

    /// <summary>Time of the read served (kept in cache or just done), shown at the top of Capacity; null: unknown.</summary>
    public DateTimeOffset? ReadAt { get; init; }
}

public sealed record NodeCapacityDto
{
    public required string Node { get; init; }
    public bool Online { get; init; }
    public int Cores { get; init; }
    public long MemTotal { get; init; }
    public long MemUsed { get; init; }

    /// <summary>Highest RAM over the period of the maxima (fraction 0..1), null if the history is not read (yet).</summary>
    public double? MemPeak { get; init; }

    public int GuestsRunning { get; init; }
    public int GuestsTotal { get; init; }
    public int VcpuRunning { get; init; }
    public int VcpuAll { get; init; }
    public long VramRunning { get; init; }
    public long VramAll { get; init; }

    /// <summary>vCPUs of the running VMs / physical cores.</summary>
    public double CpuOvercommit => Cores == 0 ? 0 : (double)VcpuRunning / Cores;

    /// <summary>Configured RAM of the running VMs / physical RAM.</summary>
    public double RamOvercommit => MemTotal == 0 ? 0 : (double)VramRunning / MemTotal;

    /// <summary>If this node goes down: do all its running VMs restart elsewhere (<see cref="LossVerdict" /> = Absorbed)?</summary>
    public bool LossAbsorbable { get; init; }

    /// <summary>Configured RAM of its relocatable running VMs (what they may take back when restarting).</summary>
    public long LossToAbsorb { get; init; }

    /// <summary>RAM used by its relocatable running VMs (configured RAM for those whose used RAM is not known).</summary>
    public long LossUsedMem { get; init; }

    /// <summary>Relocatable VMs whose used RAM is not reported by Proxmox: counted at their configured RAM.</summary>
    public int UnknownUsedGuests { get; init; }

    /// <summary>Outcome of the loss of this node.</summary>
    public NodeLossVerdict LossVerdict { get; init; }

    /// <summary>Its relocatable VMs fit on the other nodes, reserve included, according to the N+1 calculation basis.</summary>
    public bool RamFits { get; init; } = true;

    /// <summary>VM-by-VM placement on used RAM: everything fits.</summary>
    public bool RamFitsUsed { get; init; } = true;

    /// <summary>VM-by-VM placement on configured RAM: everything fits (the worst case, each VM takes back all its memory).</summary>
    public bool RamFitsConfigured { get; init; } = true;

    /// <summary>Other online nodes and their free RAM up to the threshold (100% minus the reserve), based on their actual used RAM.</summary>
    public IReadOnlyList<CapacityReceiverDto> Receivers { get; init; } = [];

    /// <summary>VMs that would find no room on any other node (according to the calculation basis).</summary>
    public IReadOnlyList<CapacityGuestDto> Unplaced { get; init; } = [];

    /// <summary>Its relocatable VMs, VM by VM: destination node of the placement (N+1 calculation basis), RAM counted, HA or by hand.</summary>
    public IReadOnlyList<CapacityPlacementDto> Placements { get; init; } = [];

    /// <summary>Explanation of the loss in figures ("pve3: 332 GB used by its VMs; free up to 90% on the others: 190 + 190 GB → absorbed").</summary>
    public string LossSummary { get; init; } = "";

    /// <summary>Information on the other calculation basis when it concludes differently ("With configured RAM… would not fit"), otherwise null.</summary>
    public string? BasisNote { get; init; }

    /// <summary>VMs that HA would restart elsewhere by itself, and their RAM in the N+1 calculation basis (used or configured).</summary>
    public int HaRestart { get; init; }

    public long HaRestartMem { get; init; }

    /// <summary>Relocatable VMs outside HA: to be restarted by hand, and their RAM in the N+1 calculation basis.</summary>
    public int ManualRestart { get; init; }

    public long ManualRestartMem { get; init; }

    /// <summary>Running VMs that would stay stopped (local disk, host device).</summary>
    public IReadOnlyList<CapacityGuestDto> NotRelocatable { get; init; } = [];
}

/// <summary>Available apt updates per node (analysis phase of the maintenance).</summary>
public sealed record NodeUpdatesDto
{
    public required string Node { get; init; }
    public bool Online { get; init; }
    public string? Error { get; init; }

    /// <summary><see cref="Error" /> in each language ("fr", "en"): Health, written in the background, renders it in the reader's.</summary>
    public IReadOnlyDictionary<string, string>? ErrorTexts { get; init; }
    public string? RunningKernel { get; init; }
    public string? PveVersion { get; init; }
    public IReadOnlyList<PackageUpdateDto> Packages { get; init; } = [];

    /// <summary>A kernel more recent than the running one is installed: the node must reboot (and therefore be empty) to use it.</summary>
    public bool RebootRequired { get; init; }

    /// <summary>A new kernel is among the pending packages: reboot to plan after the update.</summary>
    public bool KernelUpdatePending { get; init; }

    /// <summary>Most recent installed kernel (apt/versions), null if it could not be read.</summary>
    public string? InstalledKernel { get; init; }

    /// <summary>Installed kernels unreadable (permission, Proxmox version): required reboot not checked.</summary>
    public string? KernelError { get; init; }

    /// <summary><see cref="KernelError" /> in each language.</summary>
    public IReadOnlyDictionary<string, string>? KernelErrorTexts { get; init; }

    public bool CephUpdate { get; init; }
}

public sealed record PackageUpdateDto
{
    public required string Package { get; init; }
    public string? OldVersion { get; init; }
    public string? Version { get; init; }
    public string? Title { get; init; }

    /// <summary>Security fix: package from a "*-security" repository (origin in the Proxmox apt list).</summary>
    public bool Security { get; init; }
}

/// <summary>Ceph pools and recommended PGs.</summary>
public sealed record CephReportDto
{
    public required DatacenterRef Datacenter { get; init; }
    public bool Available { get; init; }
    public string? Error { get; init; }
    public string? Health { get; init; }
    public IReadOnlyList<string> HealthChecks { get; init; } = [];

    /// <summary>Release name of the monitors (reef, squid…) and version of the hosts (the most recent), for the cluster header.</summary>
    public string? Release { get; init; }

    public string? Version { get; init; }

    /// <summary>Raw capacity of the cluster (null: not read).</summary>
    public CephCapacityDto? Capacity { get; init; }

    /// <summary>OSDs that are stopped (down) or taken out (out): only these are drawn.</summary>
    public IReadOnlyList<CephOsdDto> OsdsInFault { get; init; } = [];

    public int OsdsTotal { get; init; }
    public int OsdsUp { get; init; }
    public int OsdsIn { get; init; }
    public int TargetPgPerOsd { get; init; }

    /// <summary>OSDs counted per CRUSH rule (device class); false: rules or tree unreadable, all OSDs counted.</summary>
    public bool OsdsByRule { get; init; }

    /// <summary>Remarks on the calculation (parts of Ceph not read...).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public IReadOnlyList<CephPoolDto> Pools { get; init; } = [];
}

public sealed record CephPoolDto
{
    public required string Name { get; init; }

    /// <summary>replicated or erasure.</summary>
    public string? Type { get; init; }

    /// <summary>Internal Ceph pool (.mgr, device_health_metrics): excluded from the PG calculation.</summary>
    public bool System { get; init; }

    /// <summary>Applications of the pool: rbd, cephfs, rgw, mgr.</summary>
    public IReadOnlyList<string> Applications { get; init; } = [];

    /// <summary>CRUSH rule of the pool and its device class (null: all classes).</summary>
    public string? CrushRule { get; init; }

    /// <summary>
    ///     The CRUSH rule spreads the copies across sites (its failure domain guarantees distinct sites:
    ///     <see cref="Services.CephSiteRules.Spread" />); null: map, tree or rule not read.
    /// </summary>
    public bool? SpreadsSites { get; init; }

    /// <summary>Why the rule does not spread across sites (rule, level, site, buckets); null: it does, or not read.</summary>
    public string? SitesWhy { get; init; }

    public string? DeviceClass { get; init; }

    /// <summary>OSDs counted for the calculation: those of the CRUSH rule (preferably "in").</summary>
    public int Osds { get; init; }

    /// <summary>PGs targeted by the Ceph autoscaler (pg_num_final), if its module is active.</summary>
    public int? PgNumFinal { get; init; }

    /// <summary>Taille cible declaree (target_size_bytes), donnees avant replication.</summary>
    public long? TargetSize { get; init; }

    /// <summary>Pool data before replication and before compression (stored in ceph df, like the Proxmox storage); null if unknown.</summary>
    public long? StoredBytes { get; init; }

    /// <summary>Space still usable (MAX AVAIL in ceph df, data before replication), deduced from the usage; null if unknown.</summary>
    public long? MaxAvailable { get; init; }

    /// <summary>Replication factor of the raw usage (3 for 3 copies, 1.5 for a 4+2 erasure); 0: unknown.</summary>
    public double RawUsedRate { get; init; }

    public CephPgAdvice Advice { get; init; }

    /// <summary>Large increase: pg_num values to apply one after another (doubling), up to the recommendation.</summary>
    public IReadOnlyList<int> PgSteps { get; init; } = [];

    /// <summary>Order of magnitude of the data copied between OSDs if pg_num goes to the recommendation (raw bytes).</summary>
    public long BackfillBytes { get; init; }

    public int Size { get; init; }
    public int MinSize { get; init; }
    public int PgNum { get; init; }
    public string? Autoscale { get; init; }

    /// <summary>Size quota of the pool (bytes, data before replication); null: none, or unreadable (see <see cref="QuotaUnknown" />).</summary>
    public long? QuotaBytes { get; init; }

    /// <summary>The quota could not be read (missing SSH key, script to update, silent node): the page says "unknown", not "none".</summary>
    public bool QuotaUnknown { get; init; }

    public long BytesUsed { get; init; }
    public double PercentUsed { get; init; }
    public double? TargetRatio { get; init; }

    /// <summary>
    ///     Share of the data used for the calculation, among the pools of the same CRUSH rule: share of the usage; if a pool has a
    ///     target ratio, the others keep their actual usage and the pools with a ratio share the rest.
    /// </summary>
    public double DataShare { get; init; }

    public int RecommendedPg { get; init; }
}

/// <summary>
///     VM moved off its node by a maintenance (Tools › Evacuate or wizard) and not brought back yet: the VM page and the
///     "Evacuated" tile of the Inventory read the same note.
/// </summary>
public sealed record EvacuatedGuestDto
{
    public int VmId { get; init; }

    /// <summary>Node it left (where "Bring back" sends it).</summary>
    public required string SourceNode { get; init; }

    /// <summary>Node where it is today.</summary>
    public required string CurrentNode { get; init; }

    /// <summary>When the evacuation was noted.</summary>
    public DateTimeOffset At { get; init; }

    public string By { get; init; } = "";
}

/// <summary>Excerpt from the changelog of a pending package (Proxmox API apt/changelog, read-only).</summary>
public sealed record PackageChangelogDto
{
    public required string Package { get; init; }
    public string? Version { get; init; }

    /// <summary>Last changelog entry, at most the configured number of lines; empty if Proxmox gives none.</summary>
    public string Excerpt { get; init; } = "";

    /// <summary>Fixed vulnerabilities mentioned in the excerpt ("CVE-2025-1234").</summary>
    public IReadOnlyList<string> Cves { get; init; } = [];
}
