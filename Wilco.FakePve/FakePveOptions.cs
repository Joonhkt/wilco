namespace Wilco.FakePve;

/// <summary>Settings of the fake cluster (FAKEPVE_* environment variables).</summary>
public sealed record FakePveOptions
{
    /// <summary>Name of the simulated cluster.</summary>
    public string ClusterName { get; init; } = "pve-demo";

    /// <summary>Node prefix (pve-node-01, pve-node-02...).</summary>
    public string NodePrefix { get; init; } = "pve-node";

    public int NodeCount { get; init; } = 3;

    /// <summary>
    ///     Nodes that no longer virtualize: GET /nodes/{node}/status returns <c>cpuinfo.hvm</c> "0" there (neither vmx nor svm in /proc/cpuinfo, like
    ///     a reset BIOS); no VM would start there ("KVM virtualisation configured, but not available").
    /// </summary>
    public IReadOnlyCollection<string> NoKvmNodes { get; init; } = [];

    /// <summary>Expected token: identifier and secret ("PVEAPIToken=id=secret" header).</summary>
    public string TokenId { get; init; } = "wilco@pve!wilco";

    public string TokenSecret { get; init; } = "00000000-0000-0000-0000-000000000000";

    /// <summary>Duration of a simulated task.</summary>
    public TimeSpan TaskDuration { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    ///     Duration of a data copy (migration, disk move), FAKEPVE_COPY_SECONDS: the demo lengthens it so that the progress can be
    ///     seen; null: <see cref="TaskDuration" />.
    /// </summary>
    public TimeSpan? CopyDuration { get; init; }

    /// <summary>
    ///     Other reachable fake clusters (FAKEPVE_PEERS, comma-separated URLs): remote_migrate looks there for the node targeted by
    ///     target-endpoint (cluster/status), a restore from a shared PBS reads the backed-up configuration there (Relocate).
    /// </summary>
    public IReadOnlyList<string> Peers { get; init; } = [];

    /// <summary>"pve" (default) or "pbs": simulates a Proxmox Backup Server (port 8007, PBSAPIToken token).</summary>
    public string Mode { get; init; } = "pve";

    public bool IsPbs => string.Equals(Mode, "pbs", StringComparison.OrdinalIgnoreCase);

    /// <summary>Seed of the VM set (two instances with different seeds = two separate datacenters).</summary>
    public int Seed { get; init; } = 1;

    /// <summary>QNetd server of the simulated QDevice ("10.0.0.5"), null: no QDevice (FAKEPVE_QDEVICE).</summary>
    public string? QDeviceHost { get; init; }

    /// <summary>Corosync links declared by each node (ring0_addr, ring1_addr…); 1: Health warns (FAKEPVE_COROSYNC_LINKS).</summary>
    public int CorosyncLinks { get; init; } = 2;

    /// <summary>Running VMs on a QEMU older than the installed one (FAKEPVE_QEMU_OLD, 0; demo: 3).</summary>
    public int OutdatedQemuGuests { get; init; }

    /// <summary>No subscription, even on the first fake cluster (enterprise repository without a subscription) (FAKEPVE_NO_SUBSCRIPTION=1).</summary>
    public bool NoSubscription { get; init; }

    /// <summary>Privileges removed from the simulated token (FAKEPVE_DENY, comma-separated): the calls that require them are refused (403).</summary>
    public IReadOnlyList<string> DeniedPrivileges { get; init; } = [];

    /// <summary>Privileges that the simulated token holds on <c>/vms</c> and below only (role set there, not on <c>/</c>); empty: everywhere.</summary>
    public IReadOnlyList<string> VmsOnlyPrivileges { get; init; } = [];

    /// <summary>
    ///     Nodes where an ACL replaces the rights of / (FAKEPVE_MASKED_NODES, comma-separated; none in the demo): on
    ///     /nodes/{nœud}, the token only has Sys.Modify and Sys.PowerMgmt left ("Check rights").
    /// </summary>
    public IReadOnlyList<string> MaskedNodes { get; init; } = [];

    /// <summary>PVE: address of the PBS in the definition of the "pbs" storage (FAKEPVE_PBS_SERVER, host of the demo's fake PBS).</summary>
    public string PbsServer { get; init; } = "fake-pbs";

    /// <summary>
    ///     PVE: address of the fake PBS API (FAKEPVE_PBS_URL, "http://pbs-paris.example.com:8007"), null: no link. The "pbs" storage
    ///     reads and writes its backups there, like the real one; fake PBS unreachable or no link: its own list (tests).
    /// </summary>
    public string? PbsUrl { get; init; }

    /// <summary>PVE: PBS namespace of the "pbs" storage (FAKEPVE_PBS_NAMESPACE), null = cluster name.</summary>
    public string? PbsNamespace { get; init; }

    /// <summary>
    ///     PVE (tests): fingerprint of the key set on the "pbs" storage (<c>encryption-key</c>), its backups staying unencrypted:
    ///     like Proxmox, the restore and the configuration read through it fail ("manifest has no signature"), the half-created
    ///     VM stays locked "create". Null: no key.
    /// </summary>
    public string? PbsEncryptionKey { get; init; }

    /// <summary>
    ///     PBS: namespaces of the clusters in the "backups" datastore (FAKEPVE_PBS_NAMESPACES, comma-separated), one per fake
    ///     cluster; the first one has VM 106 with an inconsistent owner.
    /// </summary>
    public IReadOnlyList<string> PbsNamespaces { get; init; } = ["pve-paris", "pve-lyon"];

    /// <summary>
    ///     PBS: group ("vm/100", first namespace) whose latest backup has a read open (a running "reader" task, like
    ///     "Browse files"): deleting it is refused (400) as long as it lasts; null: none.
    /// </summary>
    public string? PbsOpenReader { get; init; }

    /// <summary>
    ///     PBS: hosts whose configuration is backed up every night at 01:10 UTC (FAKEPVE_PBS_HOSTS, comma-separated
    ///     "namespace/datacenter-node"), host/&lt;datacenter&gt;-&lt;nœud&gt; groups of the "backups" datastore; a node in "02" missed the night of 4 days ago.
    ///     None by default: the demo sets them (docker-compose.yml (profil demo)).
    /// </summary>
    public IReadOnlyList<string> PbsHostBackups { get; init; } = [];

    /// <summary>Ceph flags set at the start (FAKEPVE_CEPH_FLAGS, comma-separated; "-": none): noout for the demo scenario.</summary>
    public IReadOnlyList<string> CephFlags { get; init; } = ["noout"];

    /// <summary>
    ///     Duration of the Ceph recovery of the scenario (a few degraded PGs at the start), null: endless (FAKEPVE_CEPH_RECOVERY_MINUTES, 10 min
    ///     by default for the demo). The return of a rebooted node starts a short recovery again.
    /// </summary>
    public TimeSpan? CephRecovery { get; init; }

    /// <summary>The upgrade through the console asks a configuration file question (FAKEPVE_UPGRADE_PROMPT=1): manual action.</summary>
    public bool UpgradeConffilePrompt { get; init; }

    /// <summary>
    ///     Installing Ceph through the console (termproxy cmd=ceph_install) opens /bin/login like a real Proxmox with a token
    ///     (FAKEPVE_CEPH_INSTALL_LOGIN=1): manual action. Otherwise the fake plays it for any token (demo of "Configure Ceph").
    /// </summary>
    public bool CephInstallLogin { get; init; }

    /// <summary>
    ///     A node's shell (termproxy without a command) opens on the login prompt even for a root@pam token, like a real Proxmox
    ///     (FAKEPVE_SHELL_LOGIN=1). Outside the pam realm, this is always the case.
    /// </summary>
    public bool ShellLogin { get; init; }

    /// <summary>
    ///     An OSD restart (POST /ceph/restart) finishes "OK" but leaves the OSD stopped, as on a real Proxmox when the old
    ///     process keeps the disk (FAKEPVE_CEPH_OSD_RESTART_STUCK=1).
    /// </summary>
    public bool CephOsdRestartStuck { get; init; }

    /// <summary>
    ///     Nodes whose local HA agent (LRM) is in maintenance ("ha-manager crm-command node-maintenance enable": status "maintenance mode"
    ///     in cluster/ha/status/current), for the tests and the demo (FAKEPVE_HA_MAINTENANCE, comma-separated names): they must
    ///     not receive VMs.
    /// </summary>
    public IReadOnlyList<string> HaMaintenanceNodes { get; init; } = [];

    /// <summary>
    ///     PVE 9 HA (FAKEPVE_HA_RULES=1): groups are "migrated" to affinity rules (GET /cluster/ha/groups fails, resources
    ///     no longer have a group); placements are done through /cluster/ha/rules.
    /// </summary>
    public bool HaRules { get; init; }

    /// <summary>
    ///     PVE 9 (FAKEPVE_HA_FAILBACK=1): after an HA migration, the manager sends the VM back to the preferred node of an active node
    ///     affinity rule that lists it (strict rule that does not allow the node, or lower-priority node with automatic failback).
    /// </summary>
    public bool HaFailback { get; init; }

    /// <summary>HA resources (FAKEPVE_HA_BOUNCE=vm:101,…) that the manager moves only once to another node (the first by name) after their first HA migration.</summary>
    public IReadOnlyList<string> HaBounceSids { get; init; } = [];

    /// <summary>
    ///     HA services put in "error" at the start (FAKEPVE_HA_ERROR=vm:105): like Proxmox, HA no longer touches them and refuses to
    ///     migrate them; removing the resource and adding it back gets them out of it.
    /// </summary>
    public IReadOnlyList<string> HaErrorSids { get; init; } = [];

    /// <summary>
    ///     Shutdown of a VM under HA like Proxmox (FAKEPVE_HA_STOP_SECONDS): POST …/status/shutdown|stop only passes the request on to the
    ///     HA manager (short "hastop" task), the VM stops after this delay (local agent task); null (default): direct stop.
    /// </summary>
    public TimeSpan? HaStopAfter { get; init; }

    /// <summary>
    ///     Clean shutdown (POST …/status/shutdown) of a VM that does not respond to ACPI (FAKEPVE_SHUTDOWN_SECONDS): the task lasts this long, the
    ///     VM runs until then; a forced stop with "overrule-shutdown" interrupts it. Null (default): ordinary task duration.
    /// </summary>
    public TimeSpan? ShutdownTakes { get; init; }

    /// <summary>
    ///     With <see cref="HaStopAfter" />: time before the local agent picks up the stop request (HA manager cycle, about ten
    ///     seconds in Proxmox); no task holds the VM in the meantime. Null (default): picked up right away.
    /// </summary>
    public TimeSpan? HaPickupDelay { get; init; }

    /// <summary>
    ///     A powered-off node (POST /nodes/{node}/status command=shutdown) is powered back on after this delay, like a person turning it on again
    ///     (FAKEPVE_POWERON_SECONDS); null (default): it stays offline, like a real node (the tests power it on with
    ///     <see cref="FakePveState.PowerOn" />).
    /// </summary>
    public TimeSpan? PowerOnAfterShutdown { get; init; }

    /// <summary>
    ///     Scripted Ceph incident (FAKEPVE_CEPH_INCIDENT) triggered by setting noout (preparation of a maintenance): "recover" (an
    ///     OSD of another node goes down then comes back, Ceph recovers) or "worsen" (it gets worse: one, two, then four OSDs out of service,
    ///     unfound objects). Null: none. The tests drive the incident directly (<see cref="FakePveState.SetCephIncident" />).
    /// </summary>
    public string? CephIncident { get; init; }

    /// <summary>OSDs permanently out of the cluster (FAKEPVE_CEPH_OSDS_OUT, 0 by default): the first ones, still "up" (demo Ceph report).</summary>
    public int CephOsdsOut { get; init; }

    /// <summary>Cluster without SDN: neither zone nor VNet, only the bridges of the nodes (FAKEPVE_NO_SDN=1).</summary>
    public bool NoSdn { get; init; }

    /// <summary>SDN VNets in addition to vnet20 (FAKEPVE_SDN_VLANS, 0 by default): many empty VLANs (summarized VLAN block of the Network report).</summary>
    public int SdnExtraVlans { get; init; }

    /// <summary>
    ///     VLANs of the clients' zones following the default addressing plan (FAKEPVE_CLIENT_VLANS, Metz seed): the first 3 clients as no. 10, 11,
    ///     12 (VNet aliases = client code), the range of no. 10's 3rd zone changed (172.19.110.0/24, mismatch with the fake Terrakube), no. 12
    ///     without a 3rd zone VLAN.
    /// </summary>
    public bool ClientVlans { get; init; }

    /// <summary>Duration of each step of the scripted incident (FAKEPVE_CEPH_INCIDENT_SECONDS, 60 s by default).</summary>
    public TimeSpan CephIncidentStep { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The ping (GET /version) answers after this delay (FAKEPVE_PING_LATENCY_MS): "slow" pill of the demo.</summary>
    public TimeSpan PingLatency { get; init; }

    /// <summary>
    ///     Every API request (read or write) answers after this delay (FAKEPVE_LATENCY_MS): slow datacenter, reported as "slow, not read" by
    ///     the reads across several datacenters beyond the "Wait for a datacenter before calling it slow" setting.
    /// </summary>
    public TimeSpan Latency { get; init; }

    /// <summary>
    ///     First read of a PBS backup through file-restore (FAKEPVE_FILE_RESTORE_MS): Proxmox starts a read VM there (about 30 s
    ///     on the real one); the demo makes it wait this long, later reads answer right away.
    /// </summary>
    public TimeSpan FileRestoreBoot { get; init; }

    /// <summary>Share of pings whose connection is cut without a response (FAKEPVE_PING_LOSS_PERCENT, 0 to 100): "losses" pill.</summary>
    public int PingLossPercent { get; init; }

    /// <summary>Lead (positive) or lag of the clock announced in the Date header of responses (FAKEPVE_CLOCK_SKEW_SECONDS): "clock skew" pill.</summary>
    public TimeSpan ClockSkew { get; init; }

    /// <summary>
    ///     Adds a gateway VM (pfSense, VM 199) whose address is the nodes' gateway, SiteNet(graine, 0).1 (FAKEPVE_GATEWAY_VM=1):
    ///     Network report, "VM gateway".
    /// </summary>
    public bool GatewayVm { get; init; }

    /// <summary>Extra VMs, no. 1000 and up (FAKEPVE_EXTRA_VMS): to test the display of a large inventory (several hundred VMs).</summary>
    public int ExtraVms { get; init; }

    /// <summary>
    ///     Presentable demo (FAKEPVE_SHOWCASE=1, docker-compose.yml (profil demo) only): 48 h task history, backups aligned with
    ///     those of the fake PBS (same times), snapshots, metrics specific to each node and each VM, server specifications, healthy
    ///     Ceph on the clients' cluster, local and NFS storages in Lyon. Disabled by default: the tests keep the base set.
    /// </summary>
    public bool Showcase { get; init; }

    /// <summary>
    ///     Demo Lab (FAKEPVE_LABO_DEMO=1): two shared VMs in the "labo" pool (common AD and SQL) and one more template, not
    ///     yet opened to the Lab.
    /// </summary>
    public bool LaboDemo { get; init; }

    /// <summary>RAM of each node, in GiB (FAKEPVE_NODE_MEMORY_GB): 64 by default, more for the cluster that hosts the demo Lab.</summary>
    public int NodeMemoryGb { get; init; } = 64;

    /// <summary>
    ///     Version of the wilco maintenance script (wilco-maint) installed on each simulated node or PBS
    ///     (FAKEPVE_SSH_SCRIPT_VERSION): by default the one embedded in the application (as a rank of
    ///     <see cref="FakeScriptVersion" />); 2 for an old script (without "route",
    ///     updated through the key), 1 for an even older script, which cannot update itself.
    /// </summary>
    public int SshScriptVersion { get; init; } = DefaultSshScriptVersion;

    /// <summary>Script version embedded in the application (NodeSshRules.ScriptVersion, kept equal by a test): default of the fake and of the demo.</summary>
    public static int DefaultSshScriptVersion => FakeScriptVersion.Script;

    /// <summary>The simulated token has Mapping.Modify (FAKEPVE_MAPPING_MODIFY=1): creation of PCI/USB mappings; false by default, like a common token.</summary>
    public bool MappingModify { get; init; }

    /// <summary>PVE 9.1: "fencing" element of cluster/ha/status/current and disarm-ha / arm-ha (false: older Proxmox, neither of them).</summary>
    public bool HaFencing { get; init; } = true;

    /// <summary>root@pam password for POST /access/ticket ("wilco creates the token"; FAKEPVE_ROOT_PASSWORD, "proxmox" by default).</summary>
    public string RootPassword { get; init; } = "proxmox";

    /// <summary>TOTP code expected as the second factor of root@pam (FAKEPVE_ROOT_TOTP); null: root has no second factor.</summary>
    public string? RootTotp { get; init; }

    /// <summary>Days before the expiry of the API token read by GET /access/users/{userid}/token/{tokenid}; null: the token never expires.</summary>
    public int? TokenExpiresInDays { get; init; }

    /// <summary>Days before the expiry of the Let's Encrypt certificate of the ACME node (tests: less than 30 for it to be due for renewal).</summary>
    public int AcmeCertificateDays { get; init; } = 45;

    /// <summary>
    ///     An orphan OSD disk on the last node of a cluster without Ceph at the start (FAKEPVE_CEPH_ORPHAN=1): /dev/sdd marked osd.7, its
    ///     LVM group ceph-… still there, as after an OSD is deleted without wiping (demo: "Wipe", Configure Ceph).
    /// </summary>
    public bool CephOrphanDisk { get; init; }

    /// <summary>Nodes still on Proxmox VE 8.4 (FAKEPVE_PVE8=pve1,pve2, demo of "Upgrade to 9"); empty: all on 9.</summary>
    public IReadOnlyList<string> Pve8Nodes { get; init; } = [];

    /// <summary>
    ///     Nodes whose /boot and one EFI partition are short of space (FAKEPVE_BOOT_SHORT=pve1,pve2): six kernels, ESP almost
    ///     full and a second ESP not tracked; healthy after "kernel-purge".
    /// </summary>
    public IReadOnlyList<string> BootShortNodes { get; init; } = [];

    /// <summary>
    ///     Nodes with an oversized ZFS cache (FAKEPVE_ZFS_ARC=pve1): 64 GB of RAM, a 30 GB ARC out of an allowed maximum of 32 GB (minimum 2 GB, 1/32 of the RAM like ZFS), root on ZFS,
    ///     a 4 TB pool; "zfs-arc-max" limits it. The other nodes have no zfs module ("zfs=0").
    /// </summary>
    public IReadOnlyList<string> ZfsArcNodes { get; init; } = [];

    /// <summary>Daemons that Ceph refuses to stop (FAKEPVE_CEPH_BUSY=osd.3,mon.pve2): "ceph-ok-to-stop" answers ok-to-stop=0.</summary>
    public IReadOnlyList<string> CephNotOkToStop { get; init; } = [];

    /// <summary>Rules that Ceph refuses to create (FAKEPVE_CEPH_RULE_REFUSED=regle-new): "crush-rule-new" answers EINVAL.</summary>
    public IReadOnlyList<string> CephRuleRefused { get; init; } = [];

    /// <summary>Recent Ceph daemon crashes not yet archived at the start (FAKEPVE_CEPH_CRASH): RECENT_CRASH, "Clean up the alerts".</summary>
    public int CephCrashes { get; init; }

    /// <summary>OSDs that had BlueStore slow operations (FAKEPVE_CEPH_SLOWOPS=n): BLUESTORE_SLOW_OP_ALERT, past slowness, "Clean up the alerts".</summary>
    public int CephSlowOps { get; init; }

    /// <summary>Almost full disk of a monitor (FAKEPVE_CEPH_MON_DISK_LOW=nœud): MON_DISK_LOW until the "sys-clean" of that node.</summary>
    public string? CephMonDiskLow { get; init; }

    /// <summary>
    ///     Initial Ceph sites and zones (FAKEPVE_CEPH_ZONES) and "rep-zone" rule (chooseleaf type room) on all pools:
    ///     "spread", one site (datacenter) per node with one zone (room) each, the rule spreads the copies; "shared", the first site has two
    ///     zones (2 nodes), the rule may keep all the copies in that site. Null: none.
    /// </summary>
    public string? CephZones { get; init; }

    /// <summary>
    ///     Ceph delay after a pool's rule is changed (FAKEPVE_CEPH_REMAP_LAG=n seconds): PGs still clean for
    ///     n s, then moved (remapped+backfilling) for n s. 0: no simulated data movement.
    /// </summary>
    public int CephRemapLag { get; init; }

    /// <summary>Ceph delay after "sys-clean" (FAKEPVE_CEPH_MON_DISK_LAG=n): MON_DISK_LOW still returned for n status reads.</summary>
    public int CephMonDiskLag { get; init; }

    /// <summary>A slowness is in progress (FAKEPVE_CEPH_SLOW_ACTIVE=1): SLOW_OPS in addition, the BlueStore slow operations are then no longer "past".</summary>
    public bool CephSlowActive { get; init; }

    /// <summary>
    ///     Free disks /dev/sdc and /dev/sdd on each node of the Ceph scenario (FAKEPVE_CEPH_SPARE=1): something for "Add disks"
    ///     (Ceph page).
    /// </summary>
    public bool CephSpareDisks { get; init; }

    /// <summary>
    ///     Lively demo (FAKEPVE_DEMO=1): nodes almost all up to date and compliant, tags derived from names, healthy PBS (a single failed job).
    ///     Disabled by default: the tests keep the minimal set.
    /// </summary>
    public bool LiveDemo { get; init; }

    /// <summary>
    ///     Links with firewall and reverse proxy (FAKEPVE_LINKS_DEMO=1): seven VMs (traefik-01, forgejo-01, nextcloud-01,
    ///     terrakube-01, uptime-01, db-01, redis-01, no. 320 to 326) at the addresses of the fake Traefik's sites, their links, their firewall
    ///     rules and the "proxy", "admin" and "apps" lists of the datacenter.
    /// </summary>
    public bool LinksDemo { get; init; }

    public static FakePveOptions FromEnvironment() => From(Environment.GetEnvironmentVariable);

    /// <summary>Options read from FAKEPVE_* variables (container environment, or those of a docker-compose.yml service (profil demo)).</summary>
    internal static FakePveOptions From(Func<string, string?> variable)
    {
        return new FakePveOptions
        {
            Showcase = Env("FAKEPVE_SHOWCASE") is "1" or "true",
            GatewayVm = Env("FAKEPVE_GATEWAY_VM") is "1" or "true",
            ExtraVms = int.TryParse(Env("FAKEPVE_EXTRA_VMS"), out var extra) ? Math.Clamp(extra, 0, 5000) : 0,
            LiveDemo = Env("FAKEPVE_DEMO") is "1" or "true",
            RootPassword = Env("FAKEPVE_ROOT_PASSWORD") is { Length: > 0 } rootPassword ? rootPassword : "proxmox",
            RootTotp = Env("FAKEPVE_ROOT_TOTP") is { Length: > 0 } rootTotp ? rootTotp : null,
            LinksDemo = Env("FAKEPVE_LINKS_DEMO") is "1" or "true",
            LaboDemo = Env("FAKEPVE_LABO_DEMO") is "1" or "true",
            NodeMemoryGb = int.TryParse(Env("FAKEPVE_NODE_MEMORY_GB"), out var memory) ? Math.Clamp(memory, 8, 4096) : 64,
            SshScriptVersion = int.TryParse(Env("FAKEPVE_SSH_SCRIPT_VERSION"), out var script) ? Math.Max(1, script) : DefaultSshScriptVersion,
            CephOrphanDisk = Env("FAKEPVE_CEPH_ORPHAN") is "1" or "true",
            Pve8Nodes = (Env("FAKEPVE_PVE8") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            BootShortNodes = (Env("FAKEPVE_BOOT_SHORT") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            ZfsArcNodes = (Env("FAKEPVE_ZFS_ARC") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            CephNotOkToStop = (Env("FAKEPVE_CEPH_BUSY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            CephRuleRefused = (Env("FAKEPVE_CEPH_RULE_REFUSED") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            CephCrashes = int.TryParse(Env("FAKEPVE_CEPH_CRASH"), out var crashes) ? Math.Clamp(crashes, 0, 20) : 0,
            CephSlowOps = int.TryParse(Env("FAKEPVE_CEPH_SLOWOPS"), out var slowOps) ? Math.Clamp(slowOps, 0, 20) : 0,
            CephSlowActive = Env("FAKEPVE_CEPH_SLOW_ACTIVE") is "1" or "true",
            CephMonDiskLow = Env("FAKEPVE_CEPH_MON_DISK_LOW") is { Length: > 0 } monDiskLow ? monDiskLow.Trim() : null,
            CephZones = Env("FAKEPVE_CEPH_ZONES") is "spread" or "shared" ? Env("FAKEPVE_CEPH_ZONES") : null,
            CephRemapLag = int.TryParse(Env("FAKEPVE_CEPH_REMAP_LAG"), out var remapLag) ? Math.Clamp(remapLag, 0, 600) : 0,
            CephMonDiskLag = int.TryParse(Env("FAKEPVE_CEPH_MON_DISK_LAG"), out var monDiskLag) ? Math.Clamp(monDiskLag, 0, 20) : 0,
            CephSpareDisks = Env("FAKEPVE_CEPH_SPARE") is "1" or "true",
            PingLatency = TimeSpan.FromMilliseconds(int.TryParse(Env("FAKEPVE_PING_LATENCY_MS"), out var latency) ? Math.Max(0, latency) : 0),
            PingLossPercent = int.TryParse(Env("FAKEPVE_PING_LOSS_PERCENT"), out var loss) ? Math.Clamp(loss, 0, 100) : 0,
            Latency = TimeSpan.FromMilliseconds(int.TryParse(Env("FAKEPVE_LATENCY_MS"), out var slow) ? Math.Max(0, slow) : 0),
            FileRestoreBoot = TimeSpan.FromMilliseconds(int.TryParse(Env("FAKEPVE_FILE_RESTORE_MS"), out var boot) ? Math.Clamp(boot, 0, 60_000) : 0),
            ClockSkew = TimeSpan.FromSeconds(int.TryParse(Env("FAKEPVE_CLOCK_SKEW_SECONDS"), out var skew) ? skew : 0),
            CephIncident = Env("FAKEPVE_CEPH_INCIDENT"),
            CephOsdsOut = int.TryParse(Env("FAKEPVE_CEPH_OSDS_OUT"), out var osdsOut) ? Math.Max(0, osdsOut) : 0,
            SdnExtraVlans = int.TryParse(Env("FAKEPVE_SDN_VLANS"), out var vlans) ? Math.Clamp(vlans, 0, 4000) : 0,
            ClientVlans = Env("FAKEPVE_CLIENT_VLANS") == "1",
            CephIncidentStep = TimeSpan.FromSeconds(double.TryParse(Env("FAKEPVE_CEPH_INCIDENT_SECONDS"), System.Globalization.CultureInfo.InvariantCulture,
                out var step) ? Math.Max(1, step) : 60),
            CephFlags = Env("FAKEPVE_CEPH_FLAGS") is { } flags
                ? flags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(f => f != "-").ToList()
                : ["noout"],
            CephRecovery = TimeSpan.FromMinutes(double.TryParse(Env("FAKEPVE_CEPH_RECOVERY_MINUTES"), System.Globalization.CultureInfo.InvariantCulture,
                out var recovery) ? recovery : 10),
            UpgradeConffilePrompt = Env("FAKEPVE_UPGRADE_PROMPT") is "1" or "true",
            CephInstallLogin = Env("FAKEPVE_CEPH_INSTALL_LOGIN") is "1" or "true",
            ShellLogin = Env("FAKEPVE_SHELL_LOGIN") is "1" or "true",
            CephOsdRestartStuck = Env("FAKEPVE_CEPH_OSD_RESTART_STUCK") is "1" or "true",
            HaRules = Env("FAKEPVE_HA_RULES") is "1" or "true",
            HaFailback = Env("FAKEPVE_HA_FAILBACK") is "1" or "true",
            HaBounceSids = (Env("FAKEPVE_HA_BOUNCE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            HaErrorSids = (Env("FAKEPVE_HA_ERROR") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            HaStopAfter = double.TryParse(Env("FAKEPVE_HA_STOP_SECONDS"), System.Globalization.CultureInfo.InvariantCulture, out var haStop) && haStop > 0
                ? TimeSpan.FromSeconds(haStop)
                : null,
            ShutdownTakes = double.TryParse(Env("FAKEPVE_SHUTDOWN_SECONDS"), System.Globalization.CultureInfo.InvariantCulture, out var shutdownTakes) && shutdownTakes > 0
                ? TimeSpan.FromSeconds(shutdownTakes)
                : null,
            HaMaintenanceNodes = (Env("FAKEPVE_HA_MAINTENANCE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            PowerOnAfterShutdown = double.TryParse(Env("FAKEPVE_POWERON_SECONDS"), System.Globalization.CultureInfo.InvariantCulture, out var powerOn) && powerOn > 0
                ? TimeSpan.FromSeconds(powerOn)
                : null,
            ClusterName = Env("FAKEPVE_CLUSTER") ?? "pve-demo",
            NodePrefix = Env("FAKEPVE_NODE_PREFIX") ?? "pve-node",
            NodeCount = int.TryParse(Env("FAKEPVE_NODES"), out var nodes) ? Math.Clamp(nodes, 1, 16) : 3,
            TokenId = Env("FAKEPVE_TOKEN_ID") ?? "wilco@pve!wilco",
            TokenSecret = Env("FAKEPVE_TOKEN_SECRET") ?? "00000000-0000-0000-0000-000000000000",
            TaskDuration = TimeSpan.FromSeconds(double.TryParse(Env("FAKEPVE_TASK_SECONDS"), System.Globalization.CultureInfo.InvariantCulture,
                out var seconds) ? seconds : 3),
            CopyDuration = double.TryParse(Env("FAKEPVE_COPY_SECONDS"), System.Globalization.CultureInfo.InvariantCulture, out var copy) && copy > 0
                ? TimeSpan.FromSeconds(copy)
                : null,
            Seed = int.TryParse(Env("FAKEPVE_SEED"), out var seed) ? seed : 1,
            Peers = (Env("FAKEPVE_PEERS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            QDeviceHost = Env("FAKEPVE_QDEVICE"),
            CorosyncLinks = int.TryParse(Env("FAKEPVE_COROSYNC_LINKS"), out var links) ? Math.Clamp(links, 1, 8) : 2,
            OutdatedQemuGuests = int.TryParse(Env("FAKEPVE_QEMU_OLD"), out var oldQemu) ? Math.Clamp(oldQemu, 0, 100)
                : Env("FAKEPVE_DEMO") is "1" or "true" ? 3 : 0,
            NoSubscription = Env("FAKEPVE_NO_SUBSCRIPTION") == "1",
            NoSdn = Env("FAKEPVE_NO_SDN") == "1",
            MappingModify = Env("FAKEPVE_MAPPING_MODIFY") == "1",
            DeniedPrivileges = (Env("FAKEPVE_DENY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            MaskedNodes = (Env("FAKEPVE_MASKED_NODES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Mode = Env("FAKEPVE_MODE") ?? "pve",
            PbsServer = Env("FAKEPVE_PBS_SERVER") ?? "fake-pbs",
            PbsUrl = Env("FAKEPVE_PBS_URL"),
            PbsNamespace = Env("FAKEPVE_PBS_NAMESPACE"),
            PbsNamespaces = Env("FAKEPVE_PBS_NAMESPACES") is { } namespaces
                ? namespaces.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : ["pve-paris", "pve-lyon"],
            PbsHostBackups = Env("FAKEPVE_PBS_HOSTS") is { } hosts
                ? hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : []
        };

        string? Env(string name) => variable(name) is { Length: > 0 } value ? value : null;
    }
}
