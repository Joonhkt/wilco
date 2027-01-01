namespace Entities.Models;

/// <summary>A datacenter and its hosts (Datacenters page, node table of the datacenter page).</summary>
public sealed record DatacenterNodesDto
{
    /// <summary>Datacenter (protection, arming of the caller, active URL).</summary>
    public required DatacenterDto Datacenter { get; init; }

    /// <summary>Reachability, cluster and quorum (error if the datacenter does not answer: the rest is then empty).</summary>
    public required DatacenterHealth Health { get; init; }

    /// <summary>Proxmox VE version of the node that answers the API.</summary>
    public string? Version { get; init; }

    public ResourceTotals Totals { get; init; } = new();

    /// <summary>HA summary (local agent of each node, CRM master).</summary>
    public HaSummaryDto Ha { get; init; } = new();

    /// <summary>Presence and status of Ceph (null if its presence could not be read).</summary>
    public CephDatacenterDto? Ceph { get; init; }

    public IReadOnlyList<NodeOverviewDto> Nodes { get; init; } = [];

    /// <summary>Reading of the nodes' versions, kernels and updates (kept for a few minutes), null if it did not take place.</summary>
    public DateTimeOffset? FactsReadAt { get; init; }
}

/// <summary>A host as seen from the list: inventory, versions, reboot required, pending updates, local HA agent.</summary>
public sealed record NodeOverviewDto
{
    public required NodeSummary Summary { get; init; }

    /// <summary>Templates of the node (not in <see cref="NodeSummary.GuestCount" />).</summary>
    public int Templates { get; init; }

    /// <summary>pve-manager version ("9.0.10").</summary>
    public string? PveVersion { get; init; }

    /// <summary>No management card (IPMI, Redfish) saved for this node: it will not be possible to power it on remotely.</summary>
    public bool NoManagementCard { get; init; }

    /// <summary>Running kernel ("6.14.8-2-pve").</summary>
    public string? RunningKernel { get; init; }

    /// <summary>Most recent installed kernel (apt/versions), null if it could not be read.</summary>
    public string? InstalledKernel { get; init; }

    /// <summary>A kernel newer than the running one is installed: the node must reboot to use it.</summary>
    public bool RebootRequired { get; init; }

    /// <summary>Pending packages (apt/update), null if the list could not be read.</summary>
    public int? PendingUpdates { get; init; }

    /// <summary>A new kernel is among the pending packages.</summary>
    public bool KernelUpdatePending { get; init; }

    /// <summary>State of the local HA agent (LRM): active, idle, maintenance…; null if unknown.</summary>
    public string? LrmState { get; init; }

    /// <summary>The node is the master of the HA manager (CRM).</summary>
    public bool HaMaster { get; init; }

    /// <summary>What could not be read (version, updates, installed kernels) and why.</summary>
    public string? FactsError { get; init; }
}

/// <summary>Node page: header (hardware, load, versions, subscription), VMs, storages, updates, certificates, HA.</summary>
public sealed record NodeDetailDto
{
    /// <summary>Datacenter of the node (protection, the caller's arming, active URL for the Proxmox links).</summary>
    public required DatacenterDto Datacenter { get; init; }

    public required NodeOverviewDto Node { get; init; }

    /// <summary>Hardware console of the node (iDRAC, iLO…) entered on its page, null if none.</summary>
    public string? ConsoleUrl { get; init; }

    /// <summary>Detailed status (GET /nodes/{node}/status), null if the node is offline or unreadable.</summary>
    public NodeStatusDto? Status { get; init; }

    public string? StatusError { get; init; }

    /// <summary>Paquets en attente (apt/update).</summary>
    public IReadOnlyList<PackageUpdateDto> Updates { get; init; } = [];

    public string? UpdatesError { get; init; }
    public NodeSubscriptionDto? Subscription { get; init; }
    public string? SubscriptionError { get; init; }
    public IReadOnlyList<NodeCertificateDto> Certificates { get; init; } = [];
    public string? CertificatesError { get; init; }

    /// <summary>VMs and containers of the node (templates included).</summary>
    public IReadOnlyList<GuestSummary> Guests { get; init; } = [];

    /// <summary>Storages seen by the node (local and shared).</summary>
    public IReadOnlyList<StorageSummary> Storages { get; init; } = [];

    /// <summary>HA resources placed on this node.</summary>
    public int HaResources { get; init; }

    /// <summary>Nodes of the datacenter, in order: to go from one page to another.</summary>
    public IReadOnlyList<string> ClusterNodes { get; init; } = [];

    /// <summary>Nodes of the datacenter and their state, in order (cluster map of the page).</summary>
    public IReadOnlyList<ClusterMemberDto> Members { get; init; } = [];

    /// <summary>
    ///     Cluster nodes online and in total, including those the person does not see (member node: <see cref="Members" /> only has their
    ///     own): the quorum says "3/3" like the maintenance preview; 0: not read, <see cref="Members" /> is used for the count.
    /// </summary>
    public int QuorumOnline { get; init; }

    /// <inheritdoc cref="QuorumOnline" />
    public int QuorumTotal { get; init; }

    /// <summary>Name of the cluster (corosync), null for a standalone node.</summary>
    public string? ClusterName { get; init; }

    /// <summary>Quorum of the cluster, null if it could not be read.</summary>
    public bool? Quorate { get; init; }

    /// <summary>Master of the HA manager (CRM), null without HA.</summary>
    public string? HaMasterNode { get; init; }

    /// <summary>Presence and health of Ceph on the datacenter (kept 30 s by the Ceph service), null if they could not be read.</summary>
    public CephDatacenterDto? Ceph { get; init; }

    /// <summary>Reference marks of the load charts and storage thresholds (Settings), for the colors of the page.</summary>
    public NodeMarksDto Marks { get; init; } = new();
}

/// <summary>A cluster node as seen from the page of another one: name and state.</summary>
public sealed record ClusterMemberDto
{
    public required string Name { get; init; }
    public bool Online { get; init; }
}

/// <summary>
///     Reference marks of the node page, in %: threshold line of the charts (CPU, I/O wait, RAM, system disk) and storage colors.
///     0: no mark.
/// </summary>
public sealed record NodeMarksDto
{
    /// <summary>CPU of a node (Health).</summary>
    public int CpuPercent { get; init; }

    /// <summary>I/O wait flagged on the page (Interface).</summary>
    public int IoWaitPercent { get; init; }

    /// <summary>RAM of a node (Health).</summary>
    public int RamPercent { get; init; }

    /// <summary>Full storage: warning (Health), also the reference mark of the system disk.</summary>
    public int StorageWarningPercent { get; init; }

    /// <summary>Full storage: critical (Health).</summary>
    public int StorageCriticalPercent { get; init; }
}

/// <summary>Detailed status of a node (GET /nodes/{node}/status).</summary>
public sealed record NodeStatusDto
{
    public string? CpuModel { get; init; }
    public int Sockets { get; init; }

    /// <summary>Physical cores of the node, all sockets together (Proxmox cpuinfo.cores is already the sum).</summary>
    public int Cores { get; init; }

    /// <summary>Processeurs logiques (threads).</summary>
    public int Threads { get; init; }

    public double? Mhz { get; init; }

    /// <summary>Load average over 1, 5 and 15 minutes.</summary>
    public IReadOnlyList<double> LoadAverage { get; init; } = [];

    /// <summary>CPU, fraction 0..1.</summary>
    public double? CpuUsage { get; init; }

    /// <summary>I/O wait (iowait), fraction 0..1.</summary>
    public double? IoWait { get; init; }

    public long MemTotal { get; init; }
    public long MemUsed { get; init; }
    public long SwapTotal { get; init; }
    public long SwapUsed { get; init; }

    /// <summary>Memory shared by KSM (identical pages merged).</summary>
    public long KsmShared { get; init; }

    /// <summary>System disk (/).</summary>
    public long RootTotal { get; init; }

    public long RootUsed { get; init; }
    public long RootAvailable { get; init; }

    /// <summary>pve-manager version ("9.0.10").</summary>
    public string? PveVersion { get; init; }

    /// <summary>Running kernel ("6.14.8-2-pve").</summary>
    public string? KernelRelease { get; init; }

    /// <summary>The node does not virtualize (<c>cpuinfo.hvm</c> at 0: neither VT-x nor AMD-V, or disabled in the BIOS): no VM starts on it (<c>NodeKvmRules</c>).</summary>
    public bool NoKvm { get; init; }

    /// <summary>Full kernel line ("Linux 6.14.8-2-pve #1 SMP PREEMPT_DYNAMIC …").</summary>
    public string? KernelVersion { get; init; }

    /// <summary>Boot: "EFI (Secure Boot)", "EFI", "BIOS"; null if Proxmox does not say.</summary>
    public string? BootMode { get; init; }

    public long UptimeSeconds { get; init; }
}

/// <summary>Proxmox subscription of the node (GET /nodes/{node}/subscription), without the key.</summary>
public sealed record NodeSubscriptionDto
{
    /// <summary>active, notfound, new, invalid, expired, suspended.</summary>
    public string Status { get; init; } = "unknown";

    public bool Active => Status == "active";

    /// <summary>Niveau : Community, Basic, Standard, Premium.</summary>
    public string? Level { get; init; }

    public string? ProductName { get; init; }
    public DateOnly? NextDueDate { get; init; }

    /// <summary>Message from Proxmox ("There is no subscription key"…).</summary>
    public string? Message { get; init; }
}

/// <summary>Certificate of a node (GET /nodes/{node}/certificates/info), without the PEM.</summary>
public sealed record NodeCertificateDto
{
    public required string Filename { get; init; }
    public string? Subject { get; init; }
    public string? Issuer { get; init; }
    public DateTimeOffset? NotBefore { get; init; }
    public DateTimeOffset? NotAfter { get; init; }
    public string? Fingerprint { get; init; }
    public IReadOnlyList<string> SubjectAltNames { get; init; } = [];

    /// <summary>Certificate presented by the node's interface (pveproxy-ssl.pem if it exists, otherwise pve-ssl.pem).</summary>
    public bool Served { get; init; }

    /// <summary>Days before expiry (negative: expired).</summary>
    public int? DaysLeft { get; init; }

    /// <summary>Expired or close to expiry (thresholds from Settings), null otherwise.</summary>
    public HealthSeverity? Severity { get; init; }
}

/// <summary>Point of a node's history (GET /nodes/{node}/rrddata, AVERAGE consolidation).</summary>
public sealed record NodeRrdPointDto
{
    public DateTimeOffset Time { get; init; }

    /// <summary>CPU, fraction 0..1.</summary>
    public double? Cpu { get; init; }

    /// <summary>I/O wait, fraction 0..1.</summary>
    public double? IoWait { get; init; }

    public double? LoadAverage { get; init; }
    public double? MemUsed { get; init; }
    public double? MemTotal { get; init; }
    public double? SwapUsed { get; init; }
    public double? SwapTotal { get; init; }
    public double? RootUsed { get; init; }
    public double? RootTotal { get; init; }

    /// <summary>Incoming / outgoing network, bytes per second.</summary>
    public double? NetIn { get; init; }

    public double? NetOut { get; init; }

    /// <summary>PSI "some" pressures (Proxmox VE 9), fraction 0..1 of the time; null on VE 8 (the stats page removes their card).</summary>
    public double? PressureCpu { get; init; }

    public double? PressureMemory { get; init; }
    public double? PressureIo { get; init; }
}

/// <summary>Network interface of a node (GET /nodes/{node}/network): bridge, bond, VLAN, card.</summary>
public sealed record NodeInterfaceDto
{
    public required string Name { get; init; }

    /// <summary>bridge, bond, eth, vlan, alias, OVSBridge, OVSBond, OVSPort, OVSIntPort, unknown.</summary>
    public string Type { get; init; } = "unknown";

    /// <summary>Interface up.</summary>
    public bool Active { get; init; }

    /// <summary>Brought up at boot (auto).</summary>
    public bool Autostart { get; init; }

    /// <summary>Physical card present (null for virtual interfaces).</summary>
    public bool? Exists { get; init; }

    /// <summary>static, manual, dhcp (IPv4).</summary>
    public string? Method { get; init; }

    public string? Cidr { get; init; }
    public string? Gateway { get; init; }
    public string? Cidr6 { get; init; }
    public string? Gateway6 { get; init; }

    /// <summary>Ports of a bridge.</summary>
    public IReadOnlyList<string> BridgePorts { get; init; } = [];

    public bool VlanAware { get; init; }

    /// <summary>VLANs allowed on a "VLAN aware" bridge (bridge-vids: "2-4094").</summary>
    public string? BridgeVids { get; init; }

    /// <summary>Mode of a bond (802.3ad, active-backup…) and its members.</summary>
    public string? BondMode { get; init; }

    /// <summary>Preferred member of an "active-backup" bond (bond-primary).</summary>
    public string? BondPrimary { get; init; }

    public IReadOnlyList<string> Slaves { get; init; } = [];
    public string? HashPolicy { get; init; }

    /// <summary>VLAN: number and carrier interface.</summary>
    public int? VlanId { get; init; }

    public string? VlanRawDevice { get; init; }
    public int? Mtu { get; init; }
    public string? Comments { get; init; }

    /// <summary>Negotiated speed of a physical card in Mb/s (SSH script); null if not read.</summary>
    public int? LinkSpeedMbps { get; init; }
}

/// <summary>Disks and local storage of a node: physical disks, ZFS pools, LVM-thin, Ceph on this node. Each part says if it could not be read.</summary>
public sealed record NodeDisksDto
{
    public IReadOnlyList<NodeDiskDto> Disks { get; init; } = [];
    public string? DisksError { get; init; }
    public IReadOnlyList<NodeZfsPoolDto> ZfsPools { get; init; } = [];
    public string? ZfsError { get; init; }
    public IReadOnlyList<NodeThinPoolDto> ThinPools { get; init; } = [];
    public string? ThinError { get; init; }

    /// <summary>Ceph installed by Proxmox on the datacenter.</summary>
    public bool CephInstalled { get; init; }

    public string? CephError { get; init; }

    /// <summary>OSDs of this node.</summary>
    public IReadOnlyList<CephOsdDto> Osds { get; init; } = [];

    /// <summary>Ceph monitor of this node, if it has one.</summary>
    public CephMonDto? Monitor { get; init; }

    /// <summary>Role of this node's Ceph manager: "actif", "en attente", or null.</summary>
    public string? ManagerRole { get; init; }
}

/// <summary>Disque physique (GET /nodes/{node}/disks/list).</summary>
public sealed record NodeDiskDto
{
    public required string DevPath { get; init; }
    public string? Model { get; init; }
    public string? Serial { get; init; }
    public string? Vendor { get; init; }

    /// <summary>hdd, ssd, nvme, usb, unknown.</summary>
    public string? Type { get; init; }

    public long Size { get; init; }

    /// <summary>SMART result: PASSED, OK, UNKNOWN, or a failure.</summary>
    public string? Health { get; init; }

    /// <summary>Remaining life in % (100 = new), null if unknown.</summary>
    public int? Wearout { get; init; }

    /// <summary>Usage as seen by Proxmox: ZFS, LVM, partitions, ext4, BIOS boot…</summary>
    public string? Used { get; init; }

    /// <summary>Ceph OSD carried by the disk.</summary>
    public int? OsdId { get; init; }

    /// <summary>OSD of the disk encrypted by Ceph (dm-crypt); null without an OSD or if Proxmox does not say.</summary>
    public bool? OsdEncrypted { get; init; }

    public int? Rpm { get; init; }

    /// <summary>SMART failed (critical), null otherwise.</summary>
    public HealthSeverity? SmartSeverity { get; init; }

    /// <summary>Advanced wear (same thresholds as the Health page), null otherwise.</summary>
    public HealthSeverity? WearoutSeverity { get; init; }

    /// <summary>The more severe of the two, null if there is nothing to report.</summary>
    public HealthSeverity? Severity { get; init; }
}

/// <summary>Pool ZFS (GET /nodes/{node}/disks/zfs).</summary>
public sealed record NodeZfsPoolDto
{
    public required string Name { get; init; }
    public long Size { get; init; }
    public long Allocated { get; init; }
    public long Free { get; init; }

    /// <summary>Fragmentation en %.</summary>
    public int? Fragmentation { get; init; }

    public double? Dedup { get; init; }

    /// <summary>ONLINE, DEGRADED, FAULTED…</summary>
    public string? Health { get; init; }

    public HealthSeverity? Severity { get; init; }
}

/// <summary>Pool LVM-thin (GET /nodes/{node}/disks/lvmthin).</summary>
public sealed record NodeThinPoolDto
{
    /// <summary>"pve/data".</summary>
    public required string Name { get; init; }

    public long Size { get; init; }
    public long Used { get; init; }
    public long MetadataSize { get; init; }
    public long MetadataUsed { get; init; }

    /// <summary>Metadata fill level, fraction 0..1 (null if unknown).</summary>
    public double? MetadataRatio { get; init; }

    public HealthSeverity? Severity { get; init; }
}

/// <summary>Services of the node (GET /nodes/{node}/services) and local HA agent.</summary>
public sealed record NodeServicesDto
{
    public IReadOnlyList<NodeServiceDto> Services { get; init; } = [];

    /// <summary>State of the local HA agent (LRM): active, idle, maintenance…; null if HA is unreadable.</summary>
    public string? LrmState { get; init; }

    /// <summary>The node is the master of the HA manager (CRM).</summary>
    public bool HaMaster { get; init; }

    /// <summary>The datacenter is a cluster (corosync expected); false for a standalone node.</summary>
    public bool Clustered { get; init; }
}

/// <summary>systemd service tracked by Proxmox.</summary>
public sealed record NodeServiceDto
{
    public required string Name { get; init; }
    public string? Description { get; init; }

    /// <summary>running, stopped, unknown.</summary>
    public string State { get; init; } = "unknown";

    /// <summary>active, inactive, failed…</summary>
    public string? ActiveState { get; init; }

    /// <summary>enabled, disabled, masked, static, not-found…</summary>
    public string? UnitState { get; init; }

    /// <summary>Service specific to Proxmox (pveproxy, corosync, pve-ha-lrm…): displayed first.</summary>
    public bool Essential { get; init; }

    /// <summary>Failed (critical) or stopped although it is enabled (warning), null otherwise.</summary>
    public HealthSeverity? Severity { get; init; }
}

/// <summary>Hardware console of a node (iDRAC, iLO…): its address, empty to remove it.</summary>
public sealed record NodeConsoleRequest
{
    public string? Url { get; init; }
}
