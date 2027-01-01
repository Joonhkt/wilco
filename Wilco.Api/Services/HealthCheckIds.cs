namespace Wilco.Api.Services;

/// <summary>
///     Stable identifiers of the Health checks (<c>HealthFindingDto.Check</c>): with the block and the object concerned, they form the
///     key of an alert (<c>HealthAlertRules.Key</c>) that the "Ignore" decisions keep. Never rename an existing identifier:
///     the decisions in force would no longer find it.
/// </summary>
internal static class HealthCheckIds
{
    /// <summary>
    ///     "Whole application" checks: a single set of items for the whole application, placed on the first block of the page
    ///     (<c>HealthResults.IsFirst</c>), never on another. Any new check of this kind is added here.
    /// </summary>
    public static readonly IReadOnlySet<string> AppWide = new HashSet<string>(
    [
        GatusDown, WebCertificateSelfSigned, WebCertificateExpiry, PortailDirectorySecret, ReverseProxyApiOpen, PublicUrlMissing, TestMailbox,
        ReportHistoryFailed, TasksStoppedByDeparture, .. HealthService.WilcoStateChecks
    ], StringComparer.Ordinal);

    /// <summary>Gatus unreachable: item common to the application, without a datacenter.</summary>
    public const string GatusDown = "gatus-down";

    /// <summary>HTTPS certificate of the interface (passed on by the interface): self-signed, expiry close or expired; without a datacenter.</summary>
    public const string WebCertificateSelfSigned = "web-certificate-selfsigned";

    /// <summary>Public address (PUBLIC_URL) not set while a notification system is: messages without a link; without a datacenter.</summary>
    public const string PublicUrlMissing = Entities.Services.HealthSolutionRules.PublicUrlMissing;

    /// <summary>Mail set to a test box (Mailpit, MailHog): the mails stay in the box, nothing leaves (information); without a datacenter.</summary>
    public const string TestMailbox = "test-mailbox";

    public const string WebCertificateExpiry = "web-certificate-expiry";

    /// <summary>Secret of the client portal application (client directory) close to its end or expired.</summary>
    public const string PortailDirectorySecret = "portail-annuaire-secret";

    /// <summary>Traefik API that answers the whole network without a password: one item per proxy, with the first block.</summary>
    public const string ReverseProxyApiOpen = "reverse-proxy-api-open";

    public const string DatacenterUnreachable = Entities.Services.HealthUnreachableRules.DatacenterCheck;
    public const string QuorumLost = "dc-quorum";
    public const string TwoNodes = "quorum-two-nodes";
    public const string QDeviceDown = "quorum-qdevice";
    /// <summary>Datacenter API token that expires in less than N days (HealthService.Token.cs).</summary>
    public const string TokenExpiry = "token-expiry";

    /// <summary>Log pattern alert triggered in the last 24 hours (HealthService.Journaux.cs).</summary>
    public const string LogAlert = Entities.Modules.JournauxModuleDeclaration.LogAlertCheck;

    /// <summary>Production datacenters served by the connector of the core's stack; without a datacenter.</summary>
    public const string ProdNoIsolation = "prod-no-isolation";

    /// <summary>Connector whose tunnel has been down for longer than the threshold: one item per connector; without a datacenter.</summary>
    public const string ConnectorSilent = "connector-silent";

    /// <summary>Certificate of a link (connector, portal) close to expiry or expired; without a datacenter.</summary>
    public const string LinkCertificate = "link-certificate";

    /// <summary>Schedules stopped by the departure of their author: one item per former author; without a datacenter.</summary>
    public const string TasksStoppedByDeparture = "tasks-stopped-departure";

    /// <summary>Report history not written to the database; without a datacenter.</summary>
    public const string ReportHistoryFailed = "report-history-failed";

    /// <summary>Audit chain broken; without a datacenter.</summary>
    public const string AuditChainBroken = "audit-chain-broken";

    /// <summary>Audit signing key changed: signed rows that no longer verify with the vault key; without a datacenter.</summary>
    public const string AuditKeyChanged = "audit-key-changed";

    /// <summary>A line of the audit log could not be written; without a datacenter.</summary>
    public const string AuditNotWritten = "audit-not-written";

    /// <summary>No recovery code for the vault: vault lost, its secrets and the audit key would be too.</summary>
    public const string VaultRescueMissing = "vault-rescue-missing";

    /// <summary>Datacenter or PBS server whose automatic tasks nobody has allowed yet: one item in its own block.</summary>
    public const string AutomaticTasksWaiting = "automatic-tasks-waiting";

    /// <summary>Portal view too big: clients trimmed or left out.</summary>
    public const string PortalPushTooBig = "portal-push-too-big";

    /// <summary>Portal without a successful exchange for longer than the threshold; without a datacenter.</summary>
    public const string PortalSilent = "portal-silent";

    public const string CorosyncSingleLink = "corosync-single-link";

    /// <summary>Corosync link declared but "disconnected" on an online node (corosync-cfgtool -s).</summary>
    public const string CorosyncLinkDown = "corosync-link-down";
    public const string EntryPoint = "entry-point";

    /// <summary>A cluster of several nodes without a fallback URL: a single entry door.</summary>
    public const string EntryPointSingle = "entry-point-single";
    public const string NodeOffline = "node-offline";

    /// <summary>IPMI certificate changed: connection refused before the password; action "Accept the new certificate".</summary>
    public const string IpmiCertificate = "ipmi-certificate";
    public const string NodeRam = "node-ram";

    /// <summary>Registered management card (iDRAC, iLO, IPMI) whose power reading fails.</summary>
    public const string ManagementCard = "ipmi-unreachable";
    public const string BalloonUnused = Entities.Services.BalloonRules.HealthCheck;

    /// <summary>Balloon inflated by "Free the RAM" and not given back; never rename (key of the decisions).</summary>
    public const string RamReclaimInflated = "ram-reclaim-inflated";

    /// <summary>Wall screen link of a creator with a token (Entra ID, configuration) inactive for the configured delay; never rename.</summary>
    public const string WallLinkCreatorIdle = "wall-link-creator-idle";
    /// <summary>Application package withdrawn: its SHA-256 sum has changed since the first verification; never rename.</summary>
    public const string AppPackageWithdrawn = "app-package-withdrawn";
    /// <summary>VM moved to another pool, which removes access from people or keys (object groups); never rename.</summary>
    public const string PoolChangeLoss = "pool-change-loss";
    /// <summary>Portal client without a ready Proxmox account, or Proxmox identities not active on its datacenter; never rename.</summary>
    public const string PortalAccounts = "portal-accounts";
    public const string NodeRamAssigned = Entities.Services.RamAssignedRules.HealthCheck;
    public const string NodeCpu = "node-cpu";
    public const string NodeIoWait = "node-iowait";
    public const string NodeSwap = "node-swap";
    public const string NodeStats = Entities.Services.HealthSolutionRules.NodeStats;
    public const string NodeReboot = "node-reboot";

    /// <summary>Service of a node failed or stopped (HealthService.Services.cs).</summary>
    /// <summary>Pending packages on a node: many, or a Proxmox / kernel package (HealthService.Resilience.cs).</summary>
    public const string NodeUpdates = "node-updates";

    /// <summary>SDN changes saved but not applied for longer than the configured delay (HealthService.Sdn.cs).</summary>
    public const string SdnPending = "sdn-pending";

    public const string ServiceFailed = "service-failed";
    public const string NodePeakCpu = "node-peak-cpu";
    public const string NodePeakRam = "node-peak-ram";
    public const string NodePeakDisk = "node-peak-disk";

    /// <summary>No more room for a new kernel on /boot or a tracked EFI partition; never rename.</summary>
    public const string NodeBootSpace = "node-boot-space";

    /// <summary>Too many kernels installed on a node; never rename.</summary>
    public const string NodeKernels = "node-kernels";

    /// <summary>ZFS cache (ARC) of a node above the threshold of its RAM, maximum allowed too; never rename.</summary>
    public const string NodeZfsArc = "node-zfs-arc";

    public const string StorageFull = "storage-full";
    public const string HaError = "ha-error";

    /// <summary>VM taken out of HA by wilco, not put back (<c>ha_put_backs</c> registry); action "Put back under HA".</summary>
    public const string HaPutBack = "ha-put-back";

    /// <summary>VM stopped by the application during a job and still off after it (<c>guest_stops</c>); action "Start"; never rename.</summary>
    public const string GuestLeftOff = "guest-left-off";

    /// <summary>Temporary storage without key ("wilco-tmp-N") that a cut restore left; action "Remove"; never rename.</summary>
    public const string TempStorageLeft = "temp-storage-left";

    /// <summary>Cluster with VMs under HA with "basic" placement; never rename.</summary>
    public const string HaCrsBasic = "ha-crs-basic";
    public const string VmLocked = "vm-locked";

    /// <summary>VM that drags along a snapshot older than N days (HealthService.Snapshots.cs).</summary>
    public const string SnapshotOld = "snapshot-old";

    /// <summary>VM with a disk that is not part of its backups (backup=0, mount point without backup=1).</summary>
    public const string DiskNotBackedUp = "disk-not-backed-up";

    public const string VmDuplicateName = "vm-duplicate-name";

    /// <summary>VMs running on a QEMU older than the one installed on their node ("Relaunch by migration").</summary>
    public const string VmQemuOutdated = "vm-qemu-outdated";
    public const string CapacityNodeLoss = "capacity-n1";
    public const string CapacityNodeLossConfigured = "capacity-n1-configured";
    public const string CapacityRamImbalance = "capacity-ram-imbalance";
    public const string CapacityNotRelocatable = "capacity-not-relocatable";
    public const string TasksFailed = "tasks-failed";
    public const string BackupsMissing = Entities.Services.HealthSolutionRules.BackupsMissing;
    public const string BackupsLate = "backups-late";

    /// <summary>VMs backed up only on a shared storage without a proven owner (Reports › Backups "to check"): never backed up.</summary>
    public const string BackupsToCheck = "backups-to-check";
    public const string BackupJobDisabled = "backup-job-disabled";

    /// <summary>Scheduled backup whose fleecing storage is missing on one of its hosts, one alert per backup.</summary>
    public const string BackupFleecing = "backup-fleecing";
    public const string Certificate = Entities.Services.HealthSolutionRules.Certificate;

    /// <summary>Node or PBS that serves its default certificate: information item, one alert per node or PBS.</summary>
    public const string NodeCertificateDefault = Entities.Services.HealthSolutionRules.NodeCertificateDefault;
    public const string ReplicationFailed = "replication-failed";
    public const string ReplicationLate = "replication-late";
    public const string ZfsPool = "disk-zfs";
    public const string Smart = "disk-smart";
    public const string Wearout = "disk-wearout";
    public const string LvmThinMetadata = "disk-lvmthin-metadata";
    public const string CephOsd = "ceph-osd";
    public const string CephNoout = "ceph-noout";

    /// <summary>noout set for longer than the <c>sante.seuils.ceph-noout-heures</c> setting: warning, "Remove" button.</summary>
    public const string CephNooutOld = "ceph-noout-old";

    /// <summary>OSD whose latency (apply or commit) reaches the threshold of the Ceph page, without Ceph having raised its slow operations alert.</summary>
    public const string CephSlowOsd = "ceph-slow-osd";
    public const string CephFlags = "ceph-flags";
    public const string CephStatus = "ceph-status";
    public const string CephCapacity = "ceph-capacity";
    public const string CephPoolSites = "ceph-pool-sites";

    /// <summary>Size quota of a Ceph pool filled to the threshold of the ceph.quota.avertissement setting (one item per pool).</summary>
    public const string CephPoolQuota = "ceph-pool-quota";

    /// <summary>"Destruction allowed" (mon_allow_pool_delete) left set in Ceph (one item per datacenter); action "Forbid again"; never rename.</summary>
    public const string CephDeleteAllowed = "ceph-delete-allowed";

    public const string Governor = "governor";

    /// <summary>vhost max_mem_regions below the advised value (one information item per datacenter, command given, nothing applied).</summary>
    public const string HostVhostRegions = "host-vhost-regions";

    /// <summary>Ceph OSDs encrypted neither by Ceph (dm-crypt) nor by their disk (SED) (one item per datacenter).</summary>
    public const string DiskEncryption = "disk-encryption";

    /// <summary>Ceph on two sites or more, replication between daemons not encrypted (msgr2 "crc") (one item per datacenter).</summary>
    public const string CephNetworkEncryption = "ceph-network-encryption";

    /// <summary>Old SSH key script on nodes of the datacenter (one item per datacenter).</summary>
    public const string SshScript = Entities.Services.NodeSshScriptRules.HealthCheck;

    /// <summary>Datacenter token without SDN.Audit: SDN zones and VNets invisible.</summary>
    public const string SdnAudit = Entities.Services.HealthSolutionRules.SdnAudit;
    // Host consistency (HealthService.Hotes.cs): one item per host, or per datacenter when it compares the hosts with one another.
    public const string HostVersions = "host-versions";
    public const string HostRepositoryNone = "host-repo-none";
    public const string HostRepositoryTest = "host-repo-test";
    public const string HostRepositoryEnterprise = "host-repo-enterprise";
    public const string HostRepositoriesDiffer = "host-repos-differ";
    public const string HostSubscription = "host-subscription";
    public const string HostClock = "host-clock";
    public const string HostTimezones = "host-timezones";
    public const string HostDns = "host-dns";
    public const string HostDnsDiffer = "host-dns-differ";
    public const string BridgeMtu = "network-bridge-mtu";
    public const string PortMtu = "network-port-mtu";
    public const string InterfaceNames = "network-names";
    public const string CorosyncMissingLink = "corosync-missing-link";
    public const string PbsStorageInactive = "pbs-storage-inactive";
    public const string SharedStorageInactive = "shared-storage-inactive";
    public const string TwoFactor = "account-2fa";
    public const string PbsUnreachable = Entities.Services.HealthUnreachableRules.PbsCheck;
    public const string PbsDatastoreFull = "pbs-datastore-full";
    public const string PbsGc = "pbs-gc";
    public const string PbsFullSoon = "pbs-full-soon";
    public const string PbsJob = "pbs-job";
    public const string PbsAccess = "pbs-access";
    public const string PbsOwner = "pbs-owner";
    public const string PbsSizeDrop = "pbs-size-drop";

    /// <summary>Peak of the period above the threshold, one check per measure (can be ignored measure by measure).</summary>
    public static string NodePeak(Entities.Services.NodePeakMetric metric) => metric switch
    {
        Entities.Services.NodePeakMetric.Cpu => NodePeakCpu,
        Entities.Services.NodePeakMetric.Memory => NodePeakRam,
        _ => NodePeakDisk
    };

    /// <summary>Alert raised by Ceph itself (ceph health detail): one check type per code ("ceph.pg_degraded").</summary>
    public static string CephCheck(string code) => "ceph." + code.ToLowerInvariant();
}
