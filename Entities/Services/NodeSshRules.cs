using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Commands the application's SSH key can run on a node or a PBS: the only ones the installed script accepts. Adding a command:
///     a case in <see cref="NodeSshRules.NodeScript(string)" /> (with the check of its argument), its word in
///     <see cref="NodeSshRules.Wire(NodeSshCommand)" />, its minimum version in <see cref="NodeSshRules.MinVersion" /> (the script
///     version that ships it, <see cref="NodeScriptVersion.Of" />): the nodes already reached receive the new script through
///     <see cref="SelfUpdate" />.
/// </summary>
public enum NodeSshCommand
{
    /// <summary>The script answers "wilco-maint &lt;version&gt; &lt;node&gt;": checks the installation, its version and the node reached.</summary>
    Check,

    /// <summary>
    ///     apt-get update then dist-upgrade, without prompting (modified configuration files kept), in a detached systemd unit
    ///     (systemd-run): a lost connection does not stop it.
    /// </summary>
    Upgrade,

    /// <summary>ha-manager crm-command node-maintenance enable &lt;node&gt;.</summary>
    HaEnable,

    /// <summary>ha-manager crm-command node-maintenance disable &lt;node&gt;.</summary>
    HaDisable,

    /// <summary>Read only: script version, product (pve, pbs), CPU governor in place and offered, subscription banner.</summary>
    Facts,

    /// <summary>Replaces the script with the one received on standard input (checked: header, version, syntax), then answers "check".</summary>
    SelfUpdate,

    /// <summary>Sets the CPU governor given as argument on all cores and keeps it at reboot (systemd service installed by the script).</summary>
    Governor,

    /// <summary>Removes the "no subscription" banner of proxmox-widget-toolkit (original file backed up), doing nothing if already removed.</summary>
    NagRemove,

    /// <summary>
    ///     Read only: default route, then for each target (IPv4 passed as argument, bounded) the first hop according to the routing table
    ///     and a traceroute (traceroute, mtr or tracepath, depending on what is installed): hops of the Network report.
    /// </summary>
    Route,

    /// <summary>
    ///     Read only: listening TCP ports of the node's VMs and containers passed as argument (bounded numbers); container through pct
    ///     exec, VM through the QEMU agent (qm guest exec: ss or netstat on Linux, netstat and tasklist on Windows). VM services. On
    ///     Linux, also the established connections, the title of web pages, the databases and the Docker containers (named services and
    ///     links).
    /// </summary>
    Listen,

    /// <summary>
    ///     pveceph osd create /dev/&lt;disk&gt; (whole disk sdX, vdX or nvmeXnY, checked by the script). The Proxmox API reserves OSD
    ///     creation to root@pam: an API token gets 403. "disk:class:encrypted" (class hdd, ssd, nvme or "_" for the one Ceph detects;
    ///     encrypted 0 or 1) adds --crush-device-class and --encrypted.
    /// </summary>
    OsdCreate,

    /// <summary>pveceph osd destroy &lt;n&gt; --cleanup 1 (number checked by the script); reserved to root@pam in the API, like creation.</summary>
    OsdDestroy,

    /// <summary>
    ///     Puts the node in a Ceph site (CRUSH datacenter bucket under default, created if missing), or outside any site with "_"; sites
    ///     left empty are removed from the map. "site/zone", the node in a zone (room bucket under the site); zones left empty are
    ///     removed too. Site and zone at the level already used under the root (room, rack, zone…), not only datacenter and room. The
    ///     Proxmox API has no endpoint for the CRUSH map.
    /// </summary>
    CrushSite,

    /// <summary>
    ///     Creates the cross-site distribution rule wilco_sites_1 (one copy per site) or wilco_sites_2 (at most 2 per site), doing
    ///     nothing if it exists. wilco_sites_2z (at most 2 per site, in 2 different zones), "_class" for a disk class,
    ///     wilco_hosts_class (per node, one class); rule inserted before the choose_args. Distribution at the level of the sites and
    ///     zones of the map (room, rack…), not only datacenter and room.
    /// </summary>
    CrushRule,

    /// <summary>
    ///     pvecm delnode &lt;node&gt;, run from another online node, then /etc/pve/nodes/&lt;node&gt; removed. The script refuses the node
    ///     itself, a node that is online or absent from the cluster (/etc/pve/.members) and a node that still carries a VM or container.
    /// </summary>
    Delnode,

    /// <summary>
    ///     Read only: configuration (main section) of each VM and container of another node, offline: the Proxmox API goes through the
    ///     node itself to read it.
    /// </summary>
    GuestConfs,

    /// <summary>
    ///     "node:vmid:target", the configuration of a VM of an offline node moved (mv) to an online node; refused if a disk is not on a
    ///     shared storage (storage.cfg read again).
    /// </summary>
    ConfMove,

    /// <summary>"node:vmid", the configuration of a lost VM (local disk of an offline node) deleted.</summary>
    ConfDrop,

    /// <summary>Ceph osd purge &lt;n&gt;, from any node; refused as long as the OSD is "up".</summary>
    OsdPurge,

    /// <summary>
    ///     Leftovers of a node that left the cluster (absent from /etc/pve/.members): /etc/pve/nodes/&lt;node&gt;, its keys in
    ///     /etc/pve/priv/known_hosts, and for Ceph its monitor (monmap and ceph.conf), its mgr and mds keys, its empty CRUSH bucket.
    /// </summary>
    NodeForget,

    /// <summary>
    ///     Read only: "client-ip=&lt;address&gt;", the address the key connects from (first part of $SSH_CLIENT), that is the wilco host as
    ///     seen from the node network: shown as "wilco" in the links.
    /// </summary>
    ClientIp,

    /// <summary>
    ///     Read only, on a node that is going to join the cluster: "join-facts &lt;ip of a member&gt;" returns "pve=" (Proxmox VE
    ///     version), "guests=" (VMs and containers of the node), "cluster=" (1: already in a cluster) and "reach=" (1: the member
    ///     answers ping).
    /// </summary>
    JoinFacts,

    /// <summary>
    ///     "join member,fingerprint,link0[,link1]" runs pvecm add on the new node, cluster root password read on standard input (never
    ///     as an argument); refused if the node is already in a cluster or carries a VM.
    /// </summary>
    Join,

    /// <summary>
    ///     pvecm updatecerts --force (self-signed certificate of the node regenerated, signed by the cluster authority), then pveproxy
    ///     reloaded; answers "certs=renewed". Certificate renewal for all nodes without ACME.
    /// </summary>
    UpdateCerts,

    /// <summary>
    ///     Application rules (wilco_sites_…, wilco_hosts_…) that no pool uses removed from the CRUSH map (ceph osd crush rule rm);
    ///     answers "removed=rule" for each one, then "prune=done".
    /// </summary>
    CrushRulePrune,

    /// <summary>
    ///     "unlock &lt;vmid&gt;", lock left on a VM or container of this node (crashed backup or migration) removed by qm or pct unlock;
    ///     the Proxmox API reserves skiplock to root@pam. Answers "unlocked=vmid".
    /// </summary>
    Unlock,

    /// <summary>
    ///     "dirs &lt;path&gt;", read only of a folder of the node (fleecing of a backup): exists or not, free space and disk (closest
    ///     existing parent), then its subfolders; see <see cref="FleecingRules.Parse" />.
    /// </summary>
    Dirs,

    /// <summary>
    ///     "helper-lxc script:n:name:vcpu:ram:disk:storage:template-storage:bridge:ip/length:gateway:minutes" runs the LXC script
    ///     ct/&lt;script&gt;.sh of community-scripts (downloaded that day, address fixed in the node script) without prompting (mode=generated,
    ///     values in var_* variables), in a detached systemd unit; first answers "script-sha=" (its version), last "helper=" once the
    ///     container exists.
    /// </summary>
    HelperScript,

    /// <summary>
    ///     "host-backup copies,id,namespace,repository", host configuration (/var/lib/pve-cluster, /etc, /root without the restored
    ///     copies, /var/spool/cron) sent to the PBS by proxmox-backup-client (type host, id "datacenter-node" ending with the node
    ///     name), then the copies beyond "copies" pruned; token secret and PBS fingerprint read on standard input. Writes to the PBS
    ///     (prune): goes through the veto, exempt from arming through the allowlist (like a VM backup), audited.
    /// </summary>
    HostBackup,

    /// <summary>
    ///     "host-restore time,parts,folder,id,namespace,repository", a copy placed alongside in /root/restauration-jj-mm-hhmm (refused
    ///     if the folder exists, removed if the restore fails), never over anything; see <see cref="HostBackupRules.RestoreArgument" />.
    /// </summary>
    HostRestore,

    /// <summary>
    ///     Read only (new host): "host-facts ip,ip…[/ip,ip…]" returns the time ("clock="), what the host's API says about it (pvesh,
    ///     JSON: versions, repositories, time, DNS, network), the subscription, NTP, the Prometheus exporter, the response time of the
    ///     first addresses ("ping=ip:ms") and the reachable PBS servers ("tcp=ip:1", port 8007); see
    ///     <see cref="NodeSshRules.ParseHostFacts" />.
    /// </summary>
    HostFacts,

    /// <summary>"ntp timezone,server[,server…]", time zone (_: unchanged) and chrony NTP servers as on the other hosts.</summary>
    Ntp,

    /// <summary>"repos repository[,repository…]", standard Proxmox repositories as on the other hosts (the others disabled, never deleted).</summary>
    Repos,

    /// <summary>"dns domain,server[,server[,server]]", search domain and DNS servers as on the other hosts.</summary>
    Dns,

    /// <summary>
    ///     "nic-names old:new[,…]", cards renamed as on the other hosts (.link file by MAC address, /etc/network/interfaces updated
    ///     accordingly), then the host reboots in 5 s.
    /// </summary>
    NicNames,

    /// <summary>
    ///     "net-apply seconds", network plan read on standard input (<see cref="NodeSshRules.NetPlanInput" />) written by pvesh then
    ///     applied; the old configuration comes back by itself after the given seconds, unless <see cref="NetKeep" />.
    /// </summary>
    NetApply,

    /// <summary>The network applied by "net-apply" is kept (automatic rollback stopped).</summary>
    NetKeep,

    /// <summary>The old network configuration comes back right away.</summary>
    NetRevert,

    /// <summary>iperf3 installed if missing, server started for a single test (port 5201, stopped after 60 s).</summary>
    IperfServer,

    /// <summary>"iperf &lt;ip&gt;", throughput to the server started on the other host (5 s); answers "gbits=".</summary>
    Iperf,

    /// <summary>"accounts name[,name…]", Linux accounts of the cluster's @pam users created if missing; answers "created=".</summary>
    Accounts,

    /// <summary>"accounts-remove name[,name…]", removes the accounts created by <see cref="Accounts" />, and only those.</summary>
    AccountsRemove,

    /// <summary>Prometheus exporter (prometheus-node-exporter) installed if missing; answers "exporter=installed" or "present".</summary>
    Exporter,

    /// <summary>Removes the exporter installed by <see cref="Exporter" />, and only that one.</summary>
    ExporterRemove,

    /// <summary>
    ///     "tfa-root code", TOTP of root@pam added by pvesh, otpauth:// address on standard input (never as an argument nor kept),
    ///     confirmed by the 6-digit code; answers "tfa=&lt;id&gt;".
    /// </summary>
    TfaRoot,

    /// <summary>"tfa-root-remove &lt;id&gt;", removes the TOTP set by <see cref="TfaRoot" />, and only that one.</summary>
    TfaRootRemove,

    /// <summary>
    ///     "pkg-update n:mode:id[:package,…]", update of the packages of a VM (QEMU agent, qm guest exec) or a container (pct exec),
    ///     detached in the VM: returns at once, its output is read again with <see cref="PkgStatus" />.
    /// </summary>
    PkgUpdate,

    /// <summary>Read only: "pkg-status n:id:line", output of the update from this line, then its end (code, reboot).</summary>
    PkgStatus,

    /// <summary>Read only: "pkg-pending n,n…", pending updates of each VM (apt list --upgradable, dnf check-update) and reboot needed.</summary>
    PkgPending,

    /// <summary>
    ///     "snippet-agent &lt;storage&gt;", installs the fixed cloud-init snippet that installs and starts the QEMU agent
    ///     (<see cref="NodeSshRules.AgentSnippet" />) on this storage, if it accepts the "snippets" content; see
    ///     <see cref="NodeSshRules.AgentSnippetSince" />.
    /// </summary>
    SnippetAgent,

    /// <summary>
    ///     "ceph-upgrade", updates only the Ceph packages already installed (apt install --only-upgrade), without restarting any
    ///     service; see <see cref="NodeSshRules.CephUpgradeSince" />. Align Ceph versions (Ceph page).
    /// </summary>
    CephUpgrade,

    /// <summary>
    ///     Read only: "disk-io &lt;seconds&gt;", I/O wait of the node's ZFS pools (zpool iostat) and disks (iostat -x) over these seconds,
    ///     for the live graphs of storage other than Ceph; see <see cref="NodeSshRules.StorageIoSince" />.
    /// </summary>
    DiskIo,

    /// <summary>
    ///     Read only: "ceph-diag &lt;service&gt;", systemd state of a Ceph service (osd.N, mon.node…) and the last 20 lines of its
    ///     journal; see <see cref="NodeSshRules.CephRescueSince" /> and <see cref="CephRescueRules" />.
    /// </summary>
    CephDiag,

    /// <summary>"ceph-reset &lt;service&gt;", systemctl reset-failed of the Ceph service ("start-limit-hit" block lifted), nothing else.</summary>
    CephReset,

    /// <summary>"ceph-unblock &lt;service&gt;", reset-failed then restart of the Ceph service; see <see cref="NodeSshRules.CephRescueSince" />.</summary>
    CephUnblock,

    /// <summary>
    ///     Read only: "ceph-layout", folders of /var/lib/ceph (mon, mgr, osd) of the node and running services, for the Ceph
    ///     consistency check (<see cref="CephConsistencyRules" />).
    /// </summary>
    CephLayout,

    /// <summary>"ceph-dir-clean &lt;mon|mgr&gt;.&lt;name&gt;", folder of a monitor or manager that is not running, set aside (never deleted).</summary>
    CephDirClean,

    /// <summary>"ceph-conf-write", ceph.conf replaced by the text received on standard input, the old one kept on the node.</summary>
    CephConfWrite,

    /// <summary>
    ///     Read only: "ceph-crash-list", recent Ceph daemon crashes not yet archived (ceph crash ls-new, JSON): what keeps the alert
    ///     "N daemons have recently crashed"; see <see cref="NodeSshRules.CephCrashSince" /> and <see cref="CephCrashRules" />.
    /// </summary>
    CephCrashList,

    /// <summary>
    ///     "ceph-crash-archive id[,id…]", archives the named crashes (ceph crash archive): the alert clears by itself, nothing is
    ///     deleted. Ceph page, "Clean up the alerts".
    /// </summary>
    CephCrashArchive,

    /// <summary>
    ///     Read only: "ceph-config-get &lt;key&gt;", value of a Ceph key (<c>ceph config get osd</c>); a single key accepted,
    ///     <c>bluestore_slow_ops_warn_lifetime</c> (how long BlueStore's slow operations alert stays shown). See
    ///     <see cref="CephPastAlertRules" />.
    /// </summary>
    CephConfigGet,

    /// <summary>
    ///     "ceph-mute CODE:seconds", mutes the alert for the given duration (<c>ceph health mute</c>, never <c>--sticky</c>: Ceph shows
    ///     it again by itself if it gets worse). A single code accepted, BLUESTORE_SLOW_OP_ALERT. Ceph page, "Clean up the alerts".
    /// </summary>
    CephMute,

    /// <summary>
    ///     "run-readonly where,word,word…", a read command suggested by the AI ("Run"): on the node ("host"), in a container ("ct101",
    ///     pct exec) or a VM ("vm101", qm guest exec). The script validates the allowlist of <see cref="AiCommandRules" /> again before
    ///     anything; armed and audited like a write (the command comes from an AI).
    /// </summary>
    RunReadonly,

    /// <summary>
    ///     "ceph-events-clear hours:CODE[,CODE]", mutes, non-sticky, the named transient alerts (slow disk, slow network;
    ///     <c>ceph health mute</c>, never <c>--sticky</c>). Closed allowlist: <see cref="CephEventRules" />. Ceph page, "Clear past
    ///     events".
    /// </summary>
    CephEventsClear,

    /// <summary>
    ///     Read only, installed packages of the node (dpkg-query, like "listen" in a VM) and its system: vulnerabilities of the hosts,
    ///     same matching as for VMs.
    /// </summary>
    HostPackages,

    /// <summary>Read only: "defender-status n", state of Windows Defender of a Windows VM (QEMU agent).</summary>
    DefenderStatus,

    /// <summary>
    ///     "defender-set n:on|off", turns real-time protection of Windows Defender of a Windows VM back on or off, then reads the state
    ///     again.
    /// </summary>
    DefenderSet,

    /// <summary>
    ///     "guest-run ct|vm&lt;n&gt;:&lt;s&gt;:&lt;bytes&gt;:&lt;base64&gt;", free-form command in a VM or a container (MCP tool
    ///     run_guest_command).
    /// </summary>
    GuestRun,

    /// <summary>
    ///     "nic-pin card:name", name of a physical card pinned by pve-network-interface-pinning (PVE 9), effective at reboot; see
    ///     <see cref="NodeSshRules.NicPinArgument" />.
    /// </summary>
    NicPin,

    /// <summary>Read only: "nic-pin-check", pinning tool present and names already pinned.</summary>
    NicPinCheck,

    /// <summary>Read only: "nic-pin-verify card:name", state compared with the "nic-pin" backup (check before reboot).</summary>
    NicPinVerify,

    /// <summary>"nic-pin-undo card:name", "nic-pin" backup restored and created .link removed (before any reboot).</summary>
    NicPinUndo,

    /// <summary>Read only: "corosync-ping ip", the address tested from this node ("reach=1").</summary>
    CorosyncPing,

    /// <summary>Read only: "corosync-conf-read", /etc/pve/corosync.conf returned as is.</summary>
    CorosyncConfRead,

    /// <summary>"corosync-link-write", corosync.conf replaced by the text received on standard input (link added, config_version +1), the old one kept, rollback without reload.</summary>
    CorosyncLinkWrite,

    /// <summary>"corosync-restart", corosync restarted on this node (isolated node, quorum lost).</summary>
    CorosyncRestart,

    /// <summary>"qdevice-restart", corosync-qdevice restarted on this node.</summary>
    QDeviceRestart,

    /// <summary>"qdevice-install", corosync-qdevice package installed if missing.</summary>
    QDeviceInstall,

    /// <summary>"qdevice-setup ip", pvecm qdevice setup toward the qnetd of the third host.</summary>
    QDeviceSetup,

    /// <summary>"zpool-offline pool,disk", disk of a ZFS pool taken offline.</summary>
    ZpoolOffline,

    /// <summary>"zpool-replace pool,old,/dev/disk/by-id/…", disk of a ZFS pool replaced (resilver).</summary>
    ZpoolReplace,

    /// <summary>"zpool-clear pool", errors of a ZFS pool cleared.</summary>
    ZpoolClear,

    /// <summary>"zpool-scrub pool", verification (scrub) of a ZFS pool started.</summary>
    ZpoolScrub,

    /// <summary>"lvthin-meta vg/pool,MB", metadata of an LVM-thin pool grown.</summary>
    LvThinMeta,

    /// <summary>"smart-test disk", long SMART test started.</summary>
    SmartTest,

    /// <summary>Read only: "pbs-probe server", ping, port 8007 and fingerprint of the PBS read from this node.</summary>
    PbsProbe,

    /// <summary>"replicate-snap-del volume@__replicate_…", leftover replication snapshot deleted (nothing else).</summary>
    ReplicateSnapDel,

    /// <summary>"sys-clean MB", journal shrunk, apt cache emptied, unneeded packages removed, boot refreshed.</summary>
    SysClean,

    /// <summary>Read only: "sys-usage", size of the journal, of the apt cache and free space of the system disk.</summary>
    SysUsage,

    /// <summary>
    ///     "tfa-recovery", recovery codes of root@pam created by pvesh and returned only once ("recovery=…"): never kept on the node,
    ///     nor in a log or the audit.
    /// </summary>
    TfaRecovery,

    /// <summary>Read only: "corosync-links", state of this node's corosync links (corosync-cfgtool -s).</summary>
    CorosyncLinks,

    /// <summary>"ceph-pg-repair pg", repair of a damaged placement group (<c>ceph pg repair</c>).</summary>
    CephPgRepair,

    /// <summary>"ceph-deep-scrub pg:ID|pool:NAME", deep scrub of a PG or a pool (refused if noscrub or nodeep-scrub is set).</summary>
    CephDeepScrub,

    /// <summary>"ceph-pool-quota pool:bytes", size quota of a pool (0: removed; <c>ceph osd pool set-quota max_bytes</c>).</summary>
    CephPoolQuota,

    /// <summary>Read only: "ceph-pool-quotas", size quota of each pool that has one.</summary>
    CephPoolQuotas,

    /// <summary>Read only: "chrony-tracking", offset of this node's clock from its time source (<c>chronyc tracking</c>).</summary>
    ChronyTracking,

    /// <summary>Read only: "root-pubkey", root public key of the node (for the QDevice host).</summary>
    RootPubkey,

    /// <summary>"qdevice-uninstall", corosync-qdevice removed (rollback of "Add a QDevice").</summary>
    QDeviceUninstall,

    /// <summary>"qnetd-install type:base64,…", corosync-qnetd installed on the third host and node keys authorized for root.</summary>
    QnetdInstall,

    /// <summary>"qnetd-remove keys|purge", node keys removed from the third host, and the package with "purge".</summary>
    QnetdRemove,

    /// <summary>Read only: "nic-speeds", negotiated speed of each physical card (<c>ethtool</c>, otherwise sysfs).</summary>
    NicSpeeds,

    /// <summary>
    ///     "snippet-user storage:n", free-form user-data of a VM of the node read in base64 on standard input, checked (size,
    ///     "#cloud-config") then written to "snippets/wilco-&lt;n&gt;-user.yaml" of a storage that already takes this content.
    /// </summary>
    SnippetUser,

    /// <summary>"snippet-user-remove storage:n", removes that file only, "snippets/wilco-&lt;n&gt;-user.yaml".</summary>
    SnippetUserRemove,

    /// <summary>
    ///     "shell", root shell (bash -l) in the pseudo-terminal given by sshd, for the shell of a node without a login screen; refused
    ///     without a pseudo-terminal ("restrict,pty" in authorized_keys). Always armed, opened only by the connector.
    /// </summary>
    Shell,

    /// <summary>
    ///     "iso-rename storage:old:new", an ISO of the storage renamed on this node (<c>mv -n</c>, iso folder of the storage only,
    ///     refused if the new name exists).
    /// </summary>
    IsoRename,

    /// <summary>"pbs-service-restart", <c>proxmox-backup</c> and <c>proxmox-backup-proxy</c> services restarted on the PBS (Health, silent PBS).</summary>
    PbsServiceRestart,

    /// <summary>
    ///     "dir-create /path", folder of a "Directory" storage created on this node (<c>mkdir -p</c>, root, 0755); path under an allowed
    ///     root only (<see cref="Validation.ProxmoxValidator.IsCreatableDir" />), already present: kept as is; never deleted.
    /// </summary>
    DirCreate,

    /// <summary>
    ///     "iso-move source:name:target", an ISO copied from one storage to another as seen from this node: copy to
    ///     <c>.name.part</c> in the target's iso folder, size and sha256 sum compared, then <c>mv -n</c> to the final name; the source
    ///     is never deleted by the script (wilco removes it through the API, after verification, for a move).
    /// </summary>
    IsoMove,

    /// <summary>
    ///     "ceph-pool-delete 1" sets Ceph's "destruction allowed" (<c>ceph config set mon mon_allow_pool_delete true</c>) for the time
    ///     of destroying a pool or a CephFS through the API; "ceph-pool-delete 0" removes it (<c>ceph config rm</c>), even after a
    ///     failure. Nothing else is accepted.
    /// </summary>
    CephPoolDelete,

    /// <summary>
    ///     "corosync-link-edit" replaces corosync.conf with the text received on standard input (address of a link 1 to 7 of a node,
    ///     link 1 to 7 removed, knet priority); link 0 never touched, quorum and votes checked again, automatic rollback.
    /// </summary>
    CorosyncLinkEdit,

    /// <summary>
    ///     "net-guard seconds", before applying the pending network changes through the API, the old configuration is kept and comes
    ///     back by itself after the given seconds (wilco-net-revert timer), unless <see cref="NetKeep" />;
    ///     <see cref="NetRevert" /> puts it back right away.
    /// </summary>
    NetGuard,

    /// <summary>
    ///     "fw-guard seconds", before a firewall change (datacenter, node, group, profiles): cluster.fw and the node's host.fw kept,
    ///     wilco-fw-revert timer that puts them back after the given seconds, unless <see cref="FwKeep" />.
    /// </summary>
    FwGuard,

    /// <summary>The firewall change is kept (timer stopped, copies deleted).</summary>
    FwKeep,

    /// <summary>The firewall kept by "fw-guard" comes back right away (files restored only if they changed).</summary>
    FwRevert,

    /// <summary>
    ///     Read only: "disk-sed-scan", hardware encryption (SED, TCG Opal) of each disk and locking state; see
    ///     <see cref="NodeSshRules.SedScanSince" /> and <see cref="DiskSedRules" />.
    /// </summary>
    DiskSedScan,

    /// <summary>Read only: "dist-check n", system, space, held packages, pending ones, failed units and repositories of a VM.</summary>
    DistCheck,

    /// <summary>
    ///     "dist-upgrade n:from:to:id[:file,…]", major version upgrade of a Debian VM, detached in the VM like "pkg-update" (output read
    ///     again with <see cref="PkgStatus" />).
    /// </summary>
    DistUpgrade,

    /// <summary>Read only: "pve8to9", Proxmox's checks before the 8 → 9 upgrade (pve8to9 --full, colors removed).</summary>
    Pve8to9,

    /// <summary>
    ///     "pve-upgrade from:to", Debian and Proxmox repositories of the node rewritten (third parties disabled), apt-get update
    ///     (failure: repositories put back), then dist-upgrade in the detached systemd unit wilco-major.
    /// </summary>
    PveUpgrade,

    /// <summary>
    ///     "repo-back from:to[:file,…]", third-party repositories disabled by "pve-upgrade" restored for the target version (the accepted ones).
    /// </summary>
    RepoBack,

    /// <summary>
    ///     Read only: "boot-facts", running kernel, installed kernels, space of /boot and of each EFI partition (mounted: df; not
    ///     mounted: read in the FSInfo sector of the FAT32, without mounting it), partitions tracked by proxmox-boot-tool, efibootmgr
    ///     entries.
    /// </summary>
    BootFacts,

    /// <summary>
    ///     "kernel-purge", old kernels purged: never the running kernel, the newest nor the one pinned by proxmox-boot-tool (pinned one
    ///     unreadable: nothing purged); only the kernel packages apt says can be removed; then proxmox-boot-tool refresh. Detached
    ///     (systemd-run) like "upgrade".
    /// </summary>
    KernelPurge,

    /// <summary>
    ///     Read only: "dmi-memory", memory modules read by dmidecode -t memory (slot, size, type, speed); serial numbers never returned.
    /// </summary>
    DmiMemory,

    /// <summary>Read only: "vhost-facts", value of vhost max_mem_regions and whether a persistent setting is present.</summary>
    VhostFacts,

    /// <summary>
    ///     Read only: "ceph-ok-to-stop osd:1,2,3" (or mon:, mds:), Ceph says whether these daemons can be stopped TOGETHER without
    ///     making data inaccessible or losing quorum (ceph osd|mon|mds ok-to-stop). From any node of the cluster.
    /// </summary>
    CephOkToStop,

    /// <summary>
    ///     "ceph-mds-fail name", the active MDS hands over to a standby MDS (ceph mds fail); refused by the script if there is no
    ///     standby (ceph mds ok-to-stop).
    /// </summary>
    CephMdsFail,

    /// <summary>
    ///     "ct-features n:features", features of a container written by root (pct set --features): Proxmox refuses any feature except
    ///     nesting to an API token, and all of them on a privileged container. "_": no feature. Allowlist: nesting, keyctl, fuse, mknod,
    ///     force_rw_sys, mount=nfs|cifs.
    /// </summary>
    CtFeatures,

    /// <summary>
    ///     "ceph-mon-compact name", monitor database compacted (ceph tell mon.name compact, MON_DISK_LOW alert); size of store.db
    ///     returned before and after.
    /// </summary>
    CephMonCompact,

    /// <summary>
    ///     "crush-rule-new name:root:level:class" (class "_": all disks), a simple replicated CRUSH rule (ceph osd crush rule
    ///     create-replicated); refused if the name already exists. Answers "rule=name".
    /// </summary>
    CrushRuleCreate,

    /// <summary>"crush-rule-rm name", rule removed (ceph osd crush rule rm); Ceph refuses a rule that a pool uses.</summary>
    CrushRuleRm,

    /// <summary>"crush-rule-rename old:new" (ceph osd crush rule rename), refused if the new name exists.</summary>
    CrushRuleRename,

    /// <summary>
    ///     "ceph-space" (read only), Ceph's space as seen from the node: RBD trash per pool (<c>trash=pool:n</c>), database of each
    ///     monitor of the node (<c>mon-store=name:KB</c>), disk of the monitors (<c>mon-disk=%</c>), journal (<c>journal=KB</c>),
    ///     balancer (<c>balancer=mode:0|1</c>).
    /// </summary>
    CephSpace,

    /// <summary>"ceph-trash-purge pool", RBD trash of the pool emptied (rbd trash purge); images before and after.</summary>
    CephTrashPurge,

    /// <summary>"ceph-balancer-upmap", balancer set to upmap mode then enabled (refused if the minimum clients are older than luminous).</summary>
    CephBalancerUpmap,

    /// <summary>
    ///     "zfs-arc-max bytes", maximum of the ZFS ARC set on the module right away, kept in /etc/modprobe.d/zfs.conf (zfs_arc_max of
    ///     another file commented out), initramfs rebuilt if the root is on ZFS. Refused at or below the minimum of the ARC, or not
    ///     below the RAM.
    /// </summary>
    ZfsArcMax,

    /// <summary>
    ///     Read only: "packages-busy", packages being installed or removed on the node, whoever started them (dpkg lock held): the node
    ///     must not stop meanwhile. Answers "packages-busy=0" or "packages-busy=1".
    /// </summary>
    PackagesBusy,

    /// <summary>
    ///     "upgrade-only pkg[,pkg…]": the update of the node for these packages alone, in the same unit as "upgrade". Simulated first: nothing is
    ///     installed if a package would be removed.
    /// </summary>
    UpgradeOnly
}

/// <summary>State of the script of a reached node, compared with the application's.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<NodeSshScriptState>))]
public enum NodeSshScriptState
{
    /// <summary>Version not read yet (node reached before the maintenance key, or never tried).</summary>
    Unknown,

    /// <summary>Same version as the application.</summary>
    Current,

    /// <summary>Older, but able to update itself: the application replaces it through the key.</summary>
    SelfUpdate,

    /// <summary>Too old to update itself: the installation command must be pasted one last time on the node.</summary>
    Reinstall,

    /// <summary>Newer than the application (application rolled back to an earlier version): left as is.</summary>
    Newer
}

/// <summary>Response of the script to "check": its version, the node (its host name) and the fingerprint of its content (null: script that does not give it).</summary>
public sealed record NodeSshCheck(int Version, string Node, string? Content = null);

/// <summary>
///     Maintenance SSH key of the nodes: OpenSSH format of the public key (ECDSA P-256), SHA256 fingerprint like ssh-keygen,
///     installation script to paste once per node and the restricted script it installs. On the node, the key can only run this
///     script ("restrict,command=" in authorized_keys); the script only accepts the <see cref="NodeSshCommand" /> values, applied to
///     the node itself (its host name; the commands of a node removal target another node), with at most one argument that the
///     script checks (governor name, IPv4 targets of "route"). Since version 2, it updates itself ("self-update"): new commands
///     arrive without pasting the installation command again.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>Path of the restricted script on the node.</summary>
    public const string ScriptPath = "/usr/local/sbin/wilco-maint";

    /// <summary>Comment of the public key (marker in authorized_keys).</summary>
    public const string KeyComment = "wilco-maintenance";

    /// <summary>Account used on the node: apt and ha-manager require root.</summary>
    public const string User = "root";

    /// <summary>Response of the script to <see cref="NodeSshCommand.Check" />: prefix, then the version and the node name.</summary>
    public const string CheckAnswer = "wilco-maint ";

    /// <summary>
    ///     Version of the script embedded by the application (installed by the installation command, or by "self-update"), as a
    ///     <see cref="NodeScriptVersion" /> rank: its own number, which rises only when the script changes. An old script carries an
    ///     integer, always older.
    /// </summary>
    public static int ScriptVersion => NodeScriptVersion.Script;

    /// <summary>Version of the embedded script, as text ("1.0.0"), written in the script header.</summary>
    public static string ScriptVersionText => NodeScriptVersion.ScriptText;

    /// <summary>"fw-guard", "fw-keep", "fw-revert" (automatic rollback of the firewall).</summary>
    public const int FwGuardSince = 67;

    /// <summary>"net-guard" (automatic rollback of the network applied from a node's Network tab).</summary>
    public const int NetGuardSince = 66;

    /// <summary>"ceph-pool-delete", pool destruction allowed for the duration of the action.</summary>
    public const int CephPoolDeleteSince = 64;

    /// <summary>"osd-create disk:class:encrypted:db:wal", DB and WAL on a separate disk.</summary>
    public const int OsdDbWalSince = 64;

    /// <summary>"dir-create", folder of a "Directory" storage.</summary>
    public const int DirCreateSince = 63;

    /// <summary>"shell", and signed "self-update".</summary>
    public const int ShellSince = 59;

    /// <summary>"iso-rename", an ISO renamed on the node.</summary>
    public const int IsoRenameSince = 60;

    /// <summary>"pbs-service-restart".</summary>
    public const int PbsServiceRestartSince = 61;

    /// <summary>"iso-move", an ISO copied to another storage of the node.</summary>
    public const int IsoMoveSince = 63;

    /// <summary>"tfa-recovery", recovery codes of root@pam (Health, "Set up root 2FA").</summary>
    public const int TfaRecoverySince = 50;

    /// <summary>"host-packages", installed packages of the node (vulnerabilities of the hosts).</summary>
    public const int HostPackagesSince = 36;

    /// <summary>First script shared with the Rust version: "packages-busy", and "cidr6" in the plan of "net-apply".</summary>
    public static int SharedScriptSince { get; } = NodeScriptVersion.Parse("1.0.0-beta.4") ?? NodeScriptVersion.Script;

    /// <summary>"helper-lxc" that asks nothing of the script that it runs, and only says "helper=" of a container that exists.</summary>
    public static int HelperScriptSince { get; } = NodeScriptVersion.Parse("1.0.0-beta.5") ?? NodeScriptVersion.Script;

    /// <summary>"upgrade-only", a few packages of the node instead of all of them.</summary>
    public static int UpgradeOnlySince { get; } = NodeScriptVersion.Parse("1.0.0-beta.6") ?? NodeScriptVersion.Script;

    /// <summary>Answer of "packages-busy": packages are being installed or removed; false for any other answer.</summary>
    public static bool IsPackagesBusy(string? output) => OutputNumber(output, "packages-busy") == 1;

    /// <summary>Error output (stderr) of a command that is kept: at most its last lines.</summary>
    public const int StderrLines = 20;

    /// <summary>Error output kept: maximum characters (step detail, API log).</summary>
    public const int StderrMax = 1000;

    /// <summary>
    ///     End of the error output of a command, on one line ("Agent error: … · …"): empty lines discarded, the last
    ///     <see cref="StderrLines" />, bounded to <see cref="StderrMax" /> characters (the end kept, where the message is); empty if
    ///     there is nothing.
    /// </summary>
    public static string Stderr(IEnumerable<string>? lines)
    {
        var kept = (lines ?? []).Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(StderrLines).ToList();
        // Cleaned while its lines are still apart: a configuration is seen line by line.
        var text = ErrorText.Clean(string.Join('\n', kept)).Replace("\n", " · ", StringComparison.Ordinal);
        return text.Length <= StderrMax ? text : "…" + text[^(StderrMax - 1)..];
    }

    /// <summary>First version that can replace itself: an earlier version requires pasting the installation command again.</summary>
    public const int SelfUpdateSince = 2;

    /// <summary>"Node" of a PBS for the SSH key and the optimizations: that of its API (nodes/localhost).</summary>
    public const string PbsNode = "localhost";

    /// <summary>Version marker in the script (checked by "self-update" before replacing the script in place).</summary>
    public const string VersionMarker = "# wilco-maint version=";

    /// <summary>"route": maximum hops (bound of the script, the parameter cannot go beyond).</summary>
    public const int RouteMaxHops = 30;

    /// <summary>"route": wait for a response at each hop, in seconds (bound of the script).</summary>
    public const int RouteMaxWait = 5;

    /// <summary>"route": targets per call (bound of the script).</summary>
    public const int RouteMaxTargets = 16;

    /// <summary>"listen": VMs per call (bound of the script).</summary>
    public const int ListenMaxGuests = 64;

    /// <summary>"dirs": maximum subfolders returned (bound of the script).</summary>
    public const int DirsMaxEntries = 100;

    /// <summary>"dirs": maximum length of a path (bound of the script).</summary>
    public const int DirsMaxPath = 200;

    /// <summary>"listen": maximum redirects followed to read the title of a web page (bound of the script).</summary>
    public const int ListenMaxRedirects = 3;

    private const string KeyType = "ecdsa-sha2-nistp256";

    /// <summary>Word sent to the script for a command.</summary>
    public static string Wire(NodeSshCommand command) => command switch
    {
        NodeSshCommand.Check => "check",
        NodeSshCommand.Upgrade => "upgrade",
        NodeSshCommand.HaEnable => "ha-enable",
        NodeSshCommand.HaDisable => "ha-disable",
        NodeSshCommand.Facts => "facts",
        NodeSshCommand.SelfUpdate => "self-update",
        NodeSshCommand.Governor => "governor",
        NodeSshCommand.Route => "route",
        NodeSshCommand.Listen => "listen",
        NodeSshCommand.OsdCreate => "osd-create",
        NodeSshCommand.OsdDestroy => "osd-destroy",
        NodeSshCommand.CrushSite => "crush-site",
        NodeSshCommand.CrushRule => "crush-rule",
        NodeSshCommand.CrushRulePrune => "crush-rule-prune",
        NodeSshCommand.Delnode => "delnode",
        NodeSshCommand.GuestConfs => "guest-confs",
        NodeSshCommand.ConfMove => "conf-move",
        NodeSshCommand.ConfDrop => "conf-drop",
        NodeSshCommand.OsdPurge => "osd-purge",
        NodeSshCommand.NodeForget => "node-forget",
        NodeSshCommand.ClientIp => "client-ip",
        NodeSshCommand.JoinFacts => "join-facts",
        NodeSshCommand.Join => "join",
        NodeSshCommand.UpdateCerts => "updatecerts",
        NodeSshCommand.Unlock => "unlock",
        NodeSshCommand.Dirs => "dirs",
        NodeSshCommand.HelperScript => "helper-lxc",
        NodeSshCommand.HostBackup => "host-backup",
        NodeSshCommand.HostRestore => "host-restore",
        NodeSshCommand.HostFacts => "host-facts",
        NodeSshCommand.Ntp => "ntp",
        NodeSshCommand.Repos => "repos",
        NodeSshCommand.Dns => "dns",
        NodeSshCommand.NicNames => "nic-names",
        NodeSshCommand.NetApply => "net-apply",
        NodeSshCommand.NetKeep => "net-keep",
        NodeSshCommand.NetRevert => "net-revert",
        NodeSshCommand.IperfServer => "iperf-server",
        NodeSshCommand.Iperf => "iperf",
        NodeSshCommand.Accounts => "accounts",
        NodeSshCommand.AccountsRemove => "accounts-remove",
        NodeSshCommand.Exporter => "exporter",
        NodeSshCommand.ExporterRemove => "exporter-remove",
        NodeSshCommand.TfaRoot => "tfa-root",
        NodeSshCommand.TfaRootRemove => "tfa-root-remove",
        NodeSshCommand.PkgUpdate => "pkg-update",
        NodeSshCommand.PkgStatus => "pkg-status",
        NodeSshCommand.PkgPending => "pkg-pending",
        NodeSshCommand.DistCheck => "dist-check",
        NodeSshCommand.DistUpgrade => "dist-upgrade",
        NodeSshCommand.Pve8to9 => "pve8to9",
        NodeSshCommand.PveUpgrade => "pve-upgrade",
        NodeSshCommand.RepoBack => "repo-back",
        NodeSshCommand.SnippetAgent => "snippet-agent",
        NodeSshCommand.CephUpgrade => "ceph-upgrade",
        NodeSshCommand.DiskIo => "disk-io",
        NodeSshCommand.CephDiag => "ceph-diag",
        NodeSshCommand.CephReset => "ceph-reset",
        NodeSshCommand.CephUnblock => "ceph-unblock",
        NodeSshCommand.CephLayout => "ceph-layout",
        NodeSshCommand.CephDirClean => "ceph-dir-clean",
        NodeSshCommand.CephConfWrite => "ceph-conf-write",
        NodeSshCommand.CephCrashList => "ceph-crash-list",
        NodeSshCommand.CephCrashArchive => "ceph-crash-archive",
        NodeSshCommand.CephConfigGet => "ceph-config-get",
        NodeSshCommand.CephMute => "ceph-mute",
        NodeSshCommand.CephEventsClear => "ceph-events-clear",
        NodeSshCommand.RunReadonly => "run-readonly",
        NodeSshCommand.HostPackages => "host-packages",
        NodeSshCommand.PackagesBusy => "packages-busy",
        NodeSshCommand.UpgradeOnly => "upgrade-only",
        NodeSshCommand.DefenderStatus => "defender-status",
        NodeSshCommand.DefenderSet => "defender-set",
        NodeSshCommand.GuestRun => "guest-run",
        NodeSshCommand.NicPin => "nic-pin",
        NodeSshCommand.NicPinCheck => "nic-pin-check",
        NodeSshCommand.NicPinVerify => "nic-pin-verify",
        NodeSshCommand.NicPinUndo => "nic-pin-undo",
        NodeSshCommand.CorosyncPing => "corosync-ping",
        NodeSshCommand.CorosyncConfRead => "corosync-conf-read",
        NodeSshCommand.CorosyncLinkWrite => "corosync-link-write",
        NodeSshCommand.CorosyncRestart => "corosync-restart",
        NodeSshCommand.QDeviceRestart => "qdevice-restart",
        NodeSshCommand.QDeviceInstall => "qdevice-install",
        NodeSshCommand.QDeviceSetup => "qdevice-setup",
        NodeSshCommand.ZpoolOffline => "zpool-offline",
        NodeSshCommand.ZpoolReplace => "zpool-replace",
        NodeSshCommand.ZpoolClear => "zpool-clear",
        NodeSshCommand.ZpoolScrub => "zpool-scrub",
        NodeSshCommand.LvThinMeta => "lvthin-meta",
        NodeSshCommand.SmartTest => "smart-test",
        NodeSshCommand.PbsProbe => "pbs-probe",
        NodeSshCommand.ReplicateSnapDel => "replicate-snap-del",
        NodeSshCommand.SysClean => "sys-clean",
        NodeSshCommand.SysUsage => "sys-usage",
        NodeSshCommand.TfaRecovery => "tfa-recovery",
        NodeSshCommand.CorosyncLinks => "corosync-links",
        NodeSshCommand.CephPgRepair => "ceph-pg-repair",
        NodeSshCommand.CephDeepScrub => "ceph-deep-scrub",
        NodeSshCommand.CephPoolQuota => "ceph-pool-quota",
        NodeSshCommand.CephPoolQuotas => "ceph-pool-quotas",
        NodeSshCommand.ChronyTracking => "chrony-tracking",
        NodeSshCommand.NicSpeeds => "nic-speeds",
        NodeSshCommand.RootPubkey => "root-pubkey",
        NodeSshCommand.QDeviceUninstall => "qdevice-uninstall",
        NodeSshCommand.QnetdInstall => "qnetd-install",
        NodeSshCommand.QnetdRemove => "qnetd-remove",
        NodeSshCommand.SnippetUser => "snippet-user",
        NodeSshCommand.SnippetUserRemove => "snippet-user-remove",
        NodeSshCommand.Shell => "shell",
        NodeSshCommand.IsoRename => "iso-rename",
        NodeSshCommand.PbsServiceRestart => "pbs-service-restart",
        NodeSshCommand.DirCreate => "dir-create",
        NodeSshCommand.IsoMove => "iso-move",
        NodeSshCommand.CephPoolDelete => "ceph-pool-delete",
        NodeSshCommand.CorosyncLinkEdit => "corosync-link-edit",
        NodeSshCommand.NetGuard => "net-guard",
        NodeSshCommand.FwGuard => "fw-guard",
        NodeSshCommand.FwKeep => "fw-keep",
        NodeSshCommand.FwRevert => "fw-revert",
        NodeSshCommand.DiskSedScan => "disk-sed-scan",
        NodeSshCommand.BootFacts => "boot-facts",
        NodeSshCommand.KernelPurge => "kernel-purge",
        NodeSshCommand.DmiMemory => "dmi-memory",
        NodeSshCommand.VhostFacts => "vhost-facts",
        NodeSshCommand.CephOkToStop => "ceph-ok-to-stop",
        NodeSshCommand.CephMdsFail => "ceph-mds-fail",
        NodeSshCommand.CtFeatures => "ct-features",
        NodeSshCommand.CephMonCompact => "ceph-mon-compact",
        NodeSshCommand.CrushRuleCreate => "crush-rule-new",
        NodeSshCommand.CrushRuleRm => "crush-rule-rm",
        NodeSshCommand.CrushRuleRename => "crush-rule-rename",
        NodeSshCommand.CephSpace => "ceph-space",
        NodeSshCommand.CephTrashPurge => "ceph-trash-purge",
        NodeSshCommand.CephBalancerUpmap => "ceph-balancer-upmap",
        NodeSshCommand.ZfsArcMax => "zfs-arc-max",
        _ => "nag-remove"
    };

    /// <summary>Command line sent: the word, then the argument if there is one (checked by the caller, then by the script).</summary>
    public static string Wire(NodeSshCommand command, string? argument) =>
        string.IsNullOrEmpty(argument) ? Wire(command) : $"{Wire(command)} {argument}";

    /// <summary>First version of the script that knows the command.</summary>
    public static int MinVersion(NodeSshCommand command) => command switch
    {
        NodeSshCommand.Check or NodeSshCommand.Upgrade or NodeSshCommand.HaEnable or NodeSshCommand.HaDisable => 1,
        NodeSshCommand.Route => 3,
        NodeSshCommand.Listen => 4,
        NodeSshCommand.OsdCreate or NodeSshCommand.OsdDestroy => 6,
        NodeSshCommand.CrushSite or NodeSshCommand.CrushRule => 8,
        NodeSshCommand.Delnode => 9,
        NodeSshCommand.GuestConfs or NodeSshCommand.ConfMove or NodeSshCommand.ConfDrop or NodeSshCommand.OsdPurge or NodeSshCommand.NodeForget => 10,
        NodeSshCommand.ClientIp => 11,
        NodeSshCommand.JoinFacts or NodeSshCommand.Join or NodeSshCommand.UpdateCerts => 12,
        NodeSshCommand.CrushRulePrune => 13,
        NodeSshCommand.Unlock => 14,
        NodeSshCommand.Dirs => 16,
        NodeSshCommand.HelperScript => HelperScriptSince,
        NodeSshCommand.HostBackup or NodeSshCommand.HostRestore => 19,
        NodeSshCommand.SnippetAgent => AgentSnippetQgaSince,
        NodeSshCommand.CephUpgrade => CephUpgradeSince,
        NodeSshCommand.DiskIo => StorageIoSince,
        NodeSshCommand.CephDiag or NodeSshCommand.CephReset or NodeSshCommand.CephUnblock or NodeSshCommand.CephLayout or NodeSshCommand.CephDirClean
            or NodeSshCommand.CephConfWrite => CephRescueSince,
        NodeSshCommand.CephCrashList or NodeSshCommand.CephCrashArchive => CephCrashSince,
        NodeSshCommand.CephConfigGet or NodeSshCommand.CephMute => CephMuteSince,
        NodeSshCommand.CephEventsClear => CephEventsSince,
        NodeSshCommand.RunReadonly => AiReadOnlySince,
        NodeSshCommand.HostPackages => HostPackagesSince,
        NodeSshCommand.PackagesBusy or NodeSshCommand.NetApply => SharedScriptSince,
        NodeSshCommand.UpgradeOnly => UpgradeOnlySince,
        NodeSshCommand.DefenderStatus or NodeSshCommand.DefenderSet => DefenderSince,
        NodeSshCommand.GuestRun => GuestCommandRules.Since,
        NodeSshCommand.NicPin or NodeSshCommand.NicPinCheck or NodeSshCommand.NicPinVerify or NodeSshCommand.NicPinUndo => NicPinSince,
        NodeSshCommand.CorosyncPing or NodeSshCommand.CorosyncConfRead or NodeSshCommand.CorosyncLinkWrite => CorosyncSince,
        NodeSshCommand.TfaRecovery => TfaRecoverySince,
        NodeSshCommand.CorosyncLinks => CorosyncLinksSince,
        NodeSshCommand.ChronyTracking => ChronySince,
        NodeSshCommand.NicSpeeds => NicSpeedsSince,
        NodeSshCommand.SnippetUser or NodeSshCommand.SnippetUserRemove => UserDataSince,
        NodeSshCommand.Shell => ShellSince,
        NodeSshCommand.IsoRename => IsoRenameSince,
        NodeSshCommand.DistCheck or NodeSshCommand.DistUpgrade or NodeSshCommand.Pve8to9 or NodeSshCommand.PveUpgrade or NodeSshCommand.RepoBack => DistUpgradeSince,
        NodeSshCommand.PbsServiceRestart => PbsServiceRestartSince,
        NodeSshCommand.DirCreate => DirCreateSince,
        NodeSshCommand.IsoMove => IsoMoveSince,
        NodeSshCommand.CephPoolDelete => CephPoolDeleteSince,
        NodeSshCommand.CorosyncLinkEdit => CorosyncEditSince,
        NodeSshCommand.NetGuard => NetGuardSince,
        NodeSshCommand.FwGuard or NodeSshCommand.FwKeep or NodeSshCommand.FwRevert => FwGuardSince,
        NodeSshCommand.DiskSedScan => SedScanSince,
        NodeSshCommand.KernelPurge => KernelPurgeSeriesSince,
        NodeSshCommand.ZfsArcMax => ZfsArcSince,
        NodeSshCommand.BootFacts or NodeSshCommand.DmiMemory or NodeSshCommand.VhostFacts or NodeSshCommand.CephOkToStop
            or NodeSshCommand.CephMdsFail or NodeSshCommand.CtFeatures or NodeSshCommand.CephMonCompact => BootCephSince,
        NodeSshCommand.CrushRuleCreate or NodeSshCommand.CrushRuleRm or NodeSshCommand.CrushRuleRename => CrushRulesSince,
        NodeSshCommand.CephSpace or NodeSshCommand.CephTrashPurge or NodeSshCommand.CephBalancerUpmap => CephCleanupSince,
        NodeSshCommand.CephPgRepair or NodeSshCommand.CephDeepScrub or NodeSshCommand.CephPoolQuota or NodeSshCommand.CephPoolQuotas => CephPoolSince,
        NodeSshCommand.RootPubkey or NodeSshCommand.QDeviceUninstall or NodeSshCommand.QnetdInstall or NodeSshCommand.QnetdRemove => QDeviceHostSince,
        >= NodeSshCommand.CorosyncRestart => HealthGesturesSince,
        NodeSshCommand.PkgUpdate => PackagesAppliancesSince,
        >= NodeSshCommand.PkgUpdate => PackagesAsciiSince,
        >= NodeSshCommand.HostFacts => 20,
        _ => 2
    };

    /// <summary>
    ///     Command that must never be the first contact with a node (unlock a VM): the host key must already have been stored by "Try",
    ///     otherwise it would be accepted unchecked while performing a write.
    /// </summary>
    public static bool NeedsTriedKey(NodeSshCommand command) => command == NodeSshCommand.Unlock;

    /// <summary>
    ///     The command writes (on the node, or in the PBS for "host-backup"): arming veto (which reads the exemption allowlist), audit
    ///     (success and failure).
    /// </summary>
    public static bool Modifies(NodeSshCommand command) =>
        command is not (NodeSshCommand.Check or NodeSshCommand.Facts or NodeSshCommand.Route or NodeSshCommand.Listen or NodeSshCommand.GuestConfs
            or NodeSshCommand.ClientIp or NodeSshCommand.JoinFacts or NodeSshCommand.Dirs or NodeSshCommand.HostFacts or NodeSshCommand.PkgStatus
            or NodeSshCommand.PkgPending or NodeSshCommand.DiskIo or NodeSshCommand.CephDiag or NodeSshCommand.CephLayout or NodeSshCommand.CephCrashList
            or NodeSshCommand.CephConfigGet or NodeSshCommand.HostPackages or NodeSshCommand.DefenderStatus
            or NodeSshCommand.NicPinCheck or NodeSshCommand.NicPinVerify or NodeSshCommand.CorosyncPing or NodeSshCommand.CorosyncConfRead
            or NodeSshCommand.PbsProbe or NodeSshCommand.SysUsage or NodeSshCommand.CorosyncLinks or NodeSshCommand.CephPoolQuotas
            or NodeSshCommand.ChronyTracking or NodeSshCommand.RootPubkey or NodeSshCommand.NicSpeeds or NodeSshCommand.DiskSedScan or NodeSshCommand.DistCheck or NodeSshCommand.Pve8to9
            or NodeSshCommand.BootFacts or NodeSshCommand.DmiMemory or NodeSshCommand.VhostFacts or NodeSshCommand.CephOkToStop or NodeSshCommand.CephSpace
            or NodeSshCommand.PackagesBusy);

    /// <summary>The command installs or removes packages of the node: the node must not stop while it runs.</summary>
    public static bool InstallsPackages(NodeSshCommand command) =>
        command is NodeSshCommand.Upgrade or NodeSshCommand.UpgradeOnly or NodeSshCommand.PveUpgrade or NodeSshCommand.CephUpgrade or NodeSshCommand.KernelPurge
            or NodeSshCommand.QDeviceInstall or NodeSshCommand.QDeviceUninstall or NodeSshCommand.QnetdInstall;

    /// <summary>
    ///     Node targeted by a command run from another node (node removal: "delnode", "conf-move"…), according to its argument; null for
    ///     a command applied to the node itself.
    /// </summary>
    public static string? RemoteNode(NodeSshCommand command, string? argument) =>
        command is NodeSshCommand.Delnode or NodeSshCommand.GuestConfs or NodeSshCommand.ConfMove or NodeSshCommand.ConfDrop or NodeSshCommand.NodeForget
        && !string.IsNullOrEmpty(argument)
            ? argument.Split(':')[0]
            : null;

    /// <summary>"route" target: an IPv4 written as four numbers from 0 to 255, without a leading zero (traceroute would read 010 as octal).</summary>
    public static bool IsRouteTarget(string? ip) => ip is not null && RouteTargetRegex().IsMatch(ip);

    /// <summary>
    ///     "route" argument: "hops:wait:ip,ip…"; null if a value is outside the bounds of the script or if a target is not an IPv4
    ///     (nothing is then sent). The script does the same checks again.
    /// </summary>
    public static string? RouteArgument(int hops, int waitSeconds, IReadOnlyCollection<string> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (hops is < 1 or > RouteMaxHops || waitSeconds is < 1 or > RouteMaxWait || targets.Count is 0 or > RouteMaxTargets || !targets.All(IsRouteTarget))
            return null;
        return string.Create(CultureInfo.InvariantCulture, $"{hops}:{waitSeconds}:{string.Join(',', targets)}");
    }

    /// <summary>"listen" argument: "101,102…"; null if the list is empty, too long or holds an invalid number (nothing is sent).</summary>
    public static string? ListenArgument(IReadOnlyCollection<int> vmIds)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        return vmIds.Count is 0 or > ListenMaxGuests || vmIds.Any(id => id is < 100 or > 999_999_999)
            ? null
            : string.Join(',', vmIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>"osd-create" argument: the name of the whole disk ("sdd" for /dev/sdd); null if it is not a disk sdX, vdX or nvmeXnY.</summary>
    public static string? OsdDiskArgument(string? devPath) =>
        devPath is not null && OsdDiskRegex().Match(devPath) is { Success: true } match ? match.Groups[1].Value : null;

    /// <summary>Disk classes "osd-create" accepts; none: the one Ceph detects.</summary>
    public static IReadOnlyList<string> OsdDeviceClasses { get; } = ["hdd", "ssd", "nvme"];

    /// <summary>
    ///     "osd-create" argument with its options: "sdd" without options, otherwise "sdd:class:encrypted" ("_": class detected by Ceph);
    ///     "sdd:class:encrypted:db:wal", separate DB disk and WAL disk ("_": none). Null if a disk is not a whole disk, if the class is
    ///     unknown, or if the DB or WAL is the OSD disk.
    /// </summary>
    public static string? OsdCreateArgument(string? devPath, string? deviceClass, bool encrypted, string? dbDev = null, string? walDev = null)
    {
        var disk = OsdDiskArgument(devPath);
        var cls = TextRules.NullIfBlank(deviceClass);
        if (disk is null || (cls is not null && !OsdDeviceClasses.Contains(cls, StringComparer.Ordinal)))
            return null;
        var (db, wal) = (string.IsNullOrWhiteSpace(dbDev) ? null : OsdDiskArgument(dbDev.Trim()), string.IsNullOrWhiteSpace(walDev) ? null : OsdDiskArgument(walDev.Trim()));
        if ((!string.IsNullOrWhiteSpace(dbDev) && db is null) || (!string.IsNullOrWhiteSpace(walDev) && wal is null) || db == disk || wal == disk)
            return null;
        if (db is not null || wal is not null)
            return $"{disk}:{cls ?? "_"}:{(encrypted ? 1 : 0)}:{db ?? "_"}:{wal ?? "_"}";
        return cls is null && !encrypted ? disk : $"{disk}:{cls ?? "_"}:{(encrypted ? 1 : 0)}";
    }

    /// <summary>"osd-destroy" argument: the OSD number; null if it is negative or too large.</summary>
    public static string? OsdIdArgument(int osdId) => osdId is >= 0 and <= 99_999 ? osdId.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>
    ///     "crush-site" argument: "site" or "site/zone" (names: <see cref="CephSiteRules.IsSiteName" />, zone distinct from the site),
    ///     "_" to leave the site; null if refused (including a zone without a site).
    /// </summary>
    public static string? CrushSiteArgument(string? site, string? zone = null)
    {
        var (name, room) = (CephSiteRules.Normalize(site), CephSiteRules.Normalize(zone));
        if (name is null)
            return room is null ? CephSiteRules.NoSite : null;
        if (!CephSiteRules.IsSiteName(name))
            return null;
        if (room is null)
            return name;
        return CephSiteRules.IsSiteName(room) && room != name ? $"{name}/{room}" : null;
    }

    /// <summary>
    ///     "crush-rule" argument that creates <paramref name="rule" /> (<see cref="CephSiteRules.RuleArgument" />): 1, 2 or 2z (maximum
    ///     copies per site, 2z: in 2 zones), optionally followed by "_class", or "h_class" (per node, one class); null otherwise.
    /// </summary>
    public static string? CrushRuleArgument(string rule) =>
        CephSiteRules.RuleArgument(rule) is { } argument && CrushRuleRegex().IsMatch(argument) ? argument : null;

    /// <summary>
    ///     pveceph command that the script runs for an OSD command, to type as root on the node when the SSH key is not there (manual
    ///     step). Null: other command, or argument the script would refuse.
    /// </summary>
    public static string? OsdShellCommand(NodeSshCommand command, string? argument) => command switch
    {
        NodeSshCommand.OsdCreate when argument is not null && OsdCreateRegex().Match(argument) is { Success: true } create => OsdCreateShell(create),
        NodeSshCommand.OsdDestroy when argument is not null && OsdIdRegex().IsMatch(argument) => $"pveceph osd destroy {argument} --cleanup 1",
        _ => null
    };

    /// <summary>
    ///     pveceph osd create of a disk, run through the SSH key or to copy by hand: class and encryption included, even for a disk
    ///     "osd-create" does not take (manual command).
    /// </summary>
    public static string OsdCreateCommand(string device, string? deviceClass, bool encrypted, string? dbDev = null, string? walDev = null)
    {
        if (OsdShellCommand(NodeSshCommand.OsdCreate, OsdCreateArgument(device, deviceClass, encrypted, dbDev, walDev)) is { } shell)
            return shell;
        var cls = TextRules.NullIfBlank(deviceClass);
        return $"pveceph osd create {device}" + (cls is null ? "" : $" --crush-device-class {cls}") + (encrypted ? " --encrypted 1" : "")
               + (string.IsNullOrWhiteSpace(dbDev) ? "" : $" --db_dev {dbDev.Trim()}") + (string.IsNullOrWhiteSpace(walDev) ? "" : $" --wal_dev {walDev.Trim()}");
    }

    /// <summary>pveceph osd create from an already checked argument "sdd[:class:encrypted]".</summary>
    private static string OsdCreateShell(Match create)
    {
        var shell = $"pveceph osd create /dev/{create.Groups[1].Value}";
        if (create.Groups[3].Success && create.Groups[3].Value != "_")
            shell += $" --crush-device-class {create.Groups[3].Value}";
        if (create.Groups[4].Value == "1")
            shell += " --encrypted 1";
        if (create.Groups[6].Success && create.Groups[6].Value != "_")
            shell += $" --db_dev /dev/{create.Groups[6].Value}";
        if (create.Groups[7].Success && create.Groups[7].Value != "_")
            shell += $" --wal_dev /dev/{create.Groups[7].Value}";
        return shell;
    }

    /// <summary>
    ///     "delnode" argument: the name of the node to remove; null if it is not a valid node name or if it is the one that would run
    ///     the command (the script does both checks again).
    /// </summary>
    public static string? DelnodeArgument(string? node, string runner) =>
        node is not null && DelnodeRegex().IsMatch(node) && !string.Equals(node, runner, StringComparison.OrdinalIgnoreCase) ? node : null;

    /// <summary>
    ///     "conf-move" argument: "node:vmid:target"; null if a name is invalid, if the node is the one running the command, if the
    ///     target is the node itself, or if the number is out of bounds (the script does these checks again, and that of shared disks).
    /// </summary>
    public static string? ConfMoveArgument(string node, int vmId, string target, string runner) =>
        DelnodeArgument(node, runner) is { } source && target is not null && DelnodeRegex().IsMatch(target)
        && !string.Equals(target, source, StringComparison.OrdinalIgnoreCase) && vmId is >= 100 and <= 999_999_999
            ? string.Create(CultureInfo.InvariantCulture, $"{source}:{vmId}:{target}")
            : null;

    /// <summary>"conf-drop" argument: "node:vmid"; null if the name is invalid, that of the node running the command, or the number out of bounds.</summary>
    public static string? ConfDropArgument(string node, int vmId, string runner) =>
        DelnodeArgument(node, runner) is { } source && vmId is >= 100 and <= 999_999_999
            ? string.Create(CultureInfo.InvariantCulture, $"{source}:{vmId}")
            : null;

    /// <summary>"unlock" argument: the VM number; null if out of bounds (the script does the check again).</summary>
    public static string? UnlockArgument(int vmId) => vmId is >= 100 and <= 999_999_999 ? vmId.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>
    ///     "dirs" argument: absolute path (letters, digits, ".", "_", "-"; neither "." nor ".." as a folder), without a trailing "/",
    ///     at most <see cref="DirsMaxPath" /> characters; null if refused (the script does the check again).
    /// </summary>
    public static string? DirsArgument(string? path)
    {
        var value = path?.Trim() ?? "";
        if (value.Length > 1)
            value = value.TrimEnd('/');
        return value.Length <= DirsMaxPath && DirsPathRegex().IsMatch(value) && !value.Split('/').Any(part => part is "." or "..") ? value : null;
    }

    /// <summary>State of a node's script according to the version read (null: never read).</summary>
    public static NodeSshScriptState ScriptState(int? version) => ScriptState(version, ScriptVersion, SelfUpdateSince);

    /// <summary>State of the script according to the version read, the application's and the first one that can update itself (testable without constants).</summary>
    public static NodeSshScriptState ScriptState(int? version, int current, int selfUpdateSince)
    {
        if (version is not { } seen)
            return NodeSshScriptState.Unknown;
        if (seen == current)
            return NodeSshScriptState.Current;
        if (seen > current)
            return NodeSshScriptState.Newer;
        return seen >= selfUpdateSince ? NodeSshScriptState.SelfUpdate : NodeSshScriptState.Reinstall;
    }

    /// <summary>
    ///     Short line of a "Check" attempt: ready (key accepted and script up to date) or the reason in a few words. A script older
    ///     than the application's is not ready, even if the key is accepted.
    /// </summary>
    public static (bool Ready, string Text) VerifyLine(NodeSshTestDto test)
    {
        if (!test.Success)
            return (false, test.Reason switch
            {
                NodeSshVerifyReason.KeyMissing => Messages.NodeSsh_Verify_KeyMissing,
                NodeSshVerifyReason.Unreachable => Messages.NodeSsh_Verify_Unreachable,
                NodeSshVerifyReason.ScriptMissing => Messages.NodeSsh_Verify_ScriptMissing,
                _ => Messages.NodeSsh_Verify_Other
            });
        return ScriptState(test.ScriptVersion) is NodeSshScriptState.SelfUpdate or NodeSshScriptState.Reinstall
            ? (false, Messages.NodeSsh_Verify_ScriptOld)
            : (true, F(Messages.NodeSsh_Verify_Ok, NodeScriptVersion.Text(test.ScriptVersion)));
    }

    /// <summary>Equivalent command, to type by hand on the node (manual fallback action).</summary>
    public static string ManualEquivalent(NodeSshCommand command, string node) => command switch
    {
        NodeSshCommand.Upgrade => "apt update && apt full-upgrade",
        NodeSshCommand.UpgradeOnly => "apt update && apt install --only-upgrade <paquets>",
        NodeSshCommand.HaEnable => $"ha-manager crm-command node-maintenance enable {node}",
        NodeSshCommand.HaDisable => $"ha-manager crm-command node-maintenance disable {node}",
        NodeSshCommand.Delnode => $"pvecm delnode {node}",
        NodeSshCommand.NodeForget => $"rm -rf /etc/pve/nodes/{node} && ssh-keygen -R {node} -f /etc/pve/priv/known_hosts",
        NodeSshCommand.CephUpgrade => "apt-get update && apt-get install --only-upgrade <paquets ceph installés>",
        NodeSshCommand.CephReset => "systemctl reset-failed ceph-<osd|mon|mgr|mds>@<id>",
        NodeSshCommand.CephCrashList => "ceph crash ls-new",
        NodeSshCommand.CephCrashArchive => "ceph crash archive <id du plantage>",
        NodeSshCommand.CephConfigGet => $"ceph config get osd {CephPastAlertRules.SlowOpLifetimeKey}",
        NodeSshCommand.CephMute => $"ceph health mute {CephPastAlertRules.SlowOpAlert} <secondes>s",
        NodeSshCommand.CephEventsClear => "ceph health mute <alerte passagère> <heures>h",
        NodeSshCommand.CephUnblock => "systemctl reset-failed ceph-<osd|mon|mgr|mds>@<id> && systemctl restart ceph-<osd|mon|mgr|mds>@<id>",
        NodeSshCommand.CephDirClean => "mkdir -p /var/lib/ceph/wilco-aside && mv /var/lib/ceph/<mon|mgr>/ceph-<nom> /var/lib/ceph/wilco-aside/",
        NodeSshCommand.CorosyncPing => "ping -c 2 <adresse du lien>",
        NodeSshCommand.CorosyncConfRead => "cat /etc/pve/corosync.conf",
        NodeSshCommand.CorosyncLinkWrite => "cp /etc/pve/corosync.conf /root/wilco-corosync.conf.<date> && editer /etc/pve/corosync.conf.new (ringN_addr, interface, config_version +1) && mv /etc/pve/corosync.conf.new /etc/pve/corosync.conf",
        NodeSshCommand.CephConfWrite => "cp -p /etc/pve/ceph.conf /var/lib/ceph/wilco-ceph.conf.<date> && editer /etc/pve/ceph.conf",
        NodeSshCommand.CorosyncRestart => "systemctl restart corosync",
        NodeSshCommand.PbsServiceRestart => "systemctl restart proxmox-backup proxmox-backup-proxy",
        NodeSshCommand.DirCreate => "mkdir -p <dossier> && chown root:root <dossier> && chmod 0755 <dossier>",
        NodeSshCommand.CephPoolDelete => "ceph config set mon mon_allow_pool_delete true ; (destruction) ; ceph config rm mon mon_allow_pool_delete",
        NodeSshCommand.NetGuard => "cp -p /etc/network/interfaces /etc/network/interfaces.wilco && systemd-run --on-active=<secondes> --unit=wilco-net-revert sh -c 'cp -p /etc/network/interfaces.wilco /etc/network/interfaces && ifreload -a'",
        NodeSshCommand.FwGuard => "cp /etc/pve/firewall/cluster.fw /etc/pve/nodes/<nœud>/host.fw /var/lib/wilco-maint/fw-saved/ && systemd-run --on-active=<secondes> --unit=wilco-fw-revert (fichiers remis s'ils ont changé)",
        NodeSshCommand.FwRevert => "cp /var/lib/wilco-maint/fw-saved/cluster.fw /etc/pve/firewall/cluster.fw && cp /var/lib/wilco-maint/fw-saved/host.fw /etc/pve/nodes/<nœud>/host.fw",
        NodeSshCommand.CorosyncLinkEdit => "cp /etc/pve/corosync.conf /root/wilco-corosync.conf.<date> && editer /etc/pve/corosync.conf.new (ringN_addr d'un nœud, lien N retiré, priorité ; N de 1 à 7, config_version +1) && mv /etc/pve/corosync.conf.new /etc/pve/corosync.conf",
        NodeSshCommand.QDeviceRestart => "systemctl restart corosync-qdevice",
        NodeSshCommand.ZpoolClear => "zpool clear <pool>",
        NodeSshCommand.ZpoolScrub => "zpool scrub <pool>",
        NodeSshCommand.LvThinMeta => "lvextend --poolmetadatasize +<Mo>m <vg>/<pool>",
        NodeSshCommand.SysUsage => "du -sk /var/log/journal /var/cache/apt/archives && df -Pk /",
        NodeSshCommand.TfaRecovery => "pvesh create /access/tfa/root@pam --type recovery",
        NodeSshCommand.CorosyncLinks => "corosync-cfgtool -s",
        NodeSshCommand.CephPgRepair => "ceph pg repair <id du PG>",
        NodeSshCommand.CephDeepScrub => "ceph pg deep-scrub <id du PG>  ou  ceph osd pool deep-scrub <pool>",
        NodeSshCommand.CephPoolQuota => "ceph osd pool set-quota <pool> max_bytes <octets>",
        NodeSshCommand.CephPoolQuotas => "ceph osd pool ls detail",
        NodeSshCommand.ChronyTracking => "chronyc tracking",
        NodeSshCommand.NicSpeeds => "ethtool <carte>  (sinon /sys/class/net/<carte>/speed)",
        NodeSshCommand.RootPubkey => "cat /root/.ssh/id_rsa.pub",
        NodeSshCommand.QDeviceUninstall => "apt-get remove -y corosync-qdevice",
        NodeSshCommand.QnetdInstall => "apt-get install -y corosync-qnetd && cat <clés des nœuds> >> /root/.ssh/authorized_keys",
        NodeSshCommand.QnetdRemove => "sed -i '/ wilco-qdevice$/d' /root/.ssh/authorized_keys  (purge : apt-get purge -y corosync-qnetd)",
        NodeSshCommand.SysClean => "journalctl --vacuum-size=<Mo>M && apt-get clean && apt-get -y autoremove --purge && proxmox-boot-tool refresh",
        NodeSshCommand.Join => "pvecm add <adresse d'un nœud du cluster> --link0 <adresse de ce nœud>",
        NodeSshCommand.KernelPurge => "apt-get -s purge <anciens noyaux et paquets de leurs séries> (refus si apt retire autre chose) ; apt-mark manual <noyaux en cours, récent et épinglé> ; apt-get -y purge <la même liste> ; proxmox-boot-tool refresh",
        NodeSshCommand.CephMdsFail => "ceph mds fail <nom>",
        NodeSshCommand.CtFeatures => "pct set <n°> --features <fonctions>",
        NodeSshCommand.CephMonCompact => "ceph tell mon.<nom> compact",
        NodeSshCommand.CrushRuleCreate => "ceph osd crush rule create-replicated <nom> <racine> <niveau> [<classe>]",
        NodeSshCommand.CrushRuleRm => "ceph osd crush rule rm <nom>",
        NodeSshCommand.CrushRuleRename => "ceph osd crush rule rename <ancien> <nouveau>",
        NodeSshCommand.CephSpace => "rbd trash ls <pool> ; du -sk /var/lib/ceph/mon/*/store.db /var/log/journal ; ceph balancer status",
        NodeSshCommand.CephTrashPurge => "rbd trash purge --pool <pool>",
        NodeSshCommand.CephBalancerUpmap => "ceph balancer mode upmap && ceph balancer on",
        NodeSshCommand.BootFacts => "df -Pk /boot /boot/efi ; proxmox-boot-tool status ; efibootmgr ; cat /proc/spl/kstat/zfs/arcstats",
        NodeSshCommand.DmiMemory => "dmidecode -t memory",
        NodeSshCommand.PackagesBusy => "fuser /var/lib/dpkg/lock-frontend /var/lib/dpkg/lock",
        NodeSshCommand.VhostFacts => "cat /sys/module/vhost/parameters/max_mem_regions",
        NodeSshCommand.CephOkToStop => "ceph osd ok-to-stop <n° des OSD>  (mon, mds : idem)",
        NodeSshCommand.ZfsArcMax => "echo <octets> > /sys/module/zfs/parameters/zfs_arc_max ; options zfs zfs_arc_max=<octets> dans /etc/modprobe.d/zfs.conf ; update-initramfs -u -k all (racine sur ZFS)",
        _ =>$"SSH_ORIGINAL_COMMAND={Wire(command)} {ScriptPath}"
    };

    /// <summary>Version and node announced by the script's response to "check", or null if the response is not the script's.</summary>
    public static NodeSshCheck? ParseCheck(string output) => ParseCheck(output, ScriptVersion, ScriptHash);

    /// <summary>
    ///     Response to "check" according to the version and fingerprint of the application's script (testable without constants): a
    ///     script of the same version whose fingerprint differs is <see cref="NodeScriptVersion.Stale" /> (to update), never "up to
    ///     date".
    /// </summary>
    public static NodeSshCheck? ParseCheck(string output, int current, string currentHash)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var line = lines.FirstOrDefault(l => l.StartsWith(CheckAnswer, StringComparison.Ordinal));
        if (line?[CheckAnswer.Length..].Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is not [var version, var node])
            return null;
        var content = lines.FirstOrDefault(l => l.StartsWith(ContentAnswer, StringComparison.Ordinal))?[ContentAnswer.Length..] is { Length: > 0 } seen ? seen : null;
        // Old integer or wilco version; unreadable: older than everything (NodeScriptVersion.Garbage), never "newer".
        if (NodeScriptVersion.Parse(version) is not { } number || node.Length == 0)
            return null;
        var stale = number == current && content is not null && !string.Equals(content, currentHash, StringComparison.Ordinal);
        return new NodeSshCheck(stale ? NodeScriptVersion.Stale : number, node, content);
    }

    /// <summary>Start of the "check" line that gives the fingerprint of the script content.</summary>
    public const string ContentAnswer = "script=";

    /// <summary>
    ///     Fingerprint of the content of the application's script (first 16 hexadecimal characters of the SHA-256 of the script, before
    ///     the fingerprint and signing key are inserted): a script modified without changing version does not have the same one.
    /// </summary>
    public static string ScriptHash => _ScriptHash.Value;

    private static readonly Lazy<string> _ScriptHash = new(() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(NodeScriptBody())))[..16]);

    /// <summary>OpenSSH blob of an ECDSA P-256 public key (type, curve, uncompressed point).</summary>
    public static byte[] PublicKeyBlob(ECParameters key)
    {
        if (key.Q.X is not { Length: 32 } x || key.Q.Y is not { Length: 32 } y)
            throw new ArgumentException("Clé ECDSA P-256 attendue.", nameof(key));
        var point = new byte[65];
        point[0] = 0x04;
        x.CopyTo(point, 1);
        y.CopyTo(point, 33);
        using var blob = new MemoryStream();
        WriteString(blob, Encoding.ASCII.GetBytes(KeyType));
        WriteString(blob, "nistp256"u8.ToArray());
        WriteString(blob, point);
        return blob.ToArray();
    }

    /// <summary>OpenSSH line of the public key: "ecdsa-sha2-nistp256 AAAA… comment".</summary>
    public static string PublicKeyLine(byte[] blob) => $"{KeyType} {Convert.ToBase64String(blob)} {KeyComment}";

    /// <summary>Fingerprint like ssh-keygen -l: "SHA256:" then the SHA-256 of the blob in base64 without "=".</summary>
    public static string Fingerprint(byte[] blob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');

    /// <summary>
    ///     Restricted script installed on the node (PVE or PBS): only the known commands, applied to the node itself; at most one
    ///     argument, checked by the command that expects it (*_arg functions: governor name, "route" targets). One more command = one
    ///     more case and argument check, and version + 1.
    /// </summary>
    public static string NodeScript() => NodeScript(null);

    /// <summary>
    ///     Script with wilco's public signing key (base64 of the SubjectPublicKeyInfo, <see cref="NodeScriptSigning" />): "self-update"
    ///     only accepts a script signed by it. Without a key (content tests): any replacement is refused.
    /// </summary>
    public static string NodeScript(string? signingKey) => (signingKey is null || NodeScriptSigning.IsKey(signingKey)
        ? NodeScriptBody()
        : throw new ArgumentException("clé de signature invalide", nameof(signingKey))).Replace("@SCRIPTHASH@", ScriptHash, StringComparison.Ordinal)
        .Replace("@SIGNKEY@", signingKey ?? "", StringComparison.Ordinal);

    private static string NodeScriptBody() => _MaintenanceBody.Value.Replace("@VERSION@", ScriptVersionText, StringComparison.Ordinal);

    /// <summary>
    ///     Body of the maintenance script: embedded file <c>Scripts/wilco-maintenance.sh</c>, read once. This file is shared with the
    ///     other wilco application, byte for byte: only its marks @VERSION@, @SCRIPTHASH@ and @SIGNKEY@ are filled here. The limits it
    ///     carries are written in it. Any change of its text raises the version in <c>Scripts/node_script.txt</c>.
    /// </summary>
    private static readonly Lazy<string> _MaintenanceBody = new(ReadMaintenanceBody);

    private static string ReadMaintenanceBody()
    {
        using var stream = typeof(NodeSshRules).Assembly.GetManifestResourceStream("Entities.Services.Scripts.wilco-maintenance.sh")
            ?? throw new InvalidOperationException("Ressource wilco-maintenance.sh introuvable.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
    }

    /// <summary>
    ///     Command to paste as root on each node or PBS: installs the restricted script, then the key line in
    ///     /root/.ssh/authorized_keys (on Proxmox VE, a file shared by the cluster: the line is there only once, the script must be on
    ///     each node). The line is "restrict,pty,command=" (the shell of a node without a login screen requires a pseudo-terminal):
    ///     pasted again, the command replaces only the line of this key (old options), keeps the others byte for byte and leaves a copy
    ///     "authorized_keys.wilco-&lt;date&gt;"; absent, it adds it; already correct, nothing changes. wilco never rewrites
    ///     authorized_keys itself.
    /// </summary>
    public static string InstallCommand(string publicKeyLine) => InstallCommand(publicKeyLine, null);

    /// <inheritdoc cref="InstallCommand(string)" />
    public static string InstallCommand(string publicKeyLine, string? signingKey)
    {
        ArgumentNullException.ThrowIfNull(publicKeyLine);
        return $"cat > {ScriptPath} <<'WILCO'\n{NodeScript(signingKey)}\nWILCO\n"
               + $"chmod 755 {ScriptPath}\n"
               + "mkdir -p /root/.ssh && chmod 700 /root/.ssh\n"
               + AuthorizedKeyCommand(publicKeyLine)
               + $"WILCO_MAINT_DEPS=1 SSH_ORIGINAL_COMMAND=check {ScriptPath}";
    }

    /// <summary>Key line in authorized_keys: limited to the script, pseudo-terminal allowed.</summary>
    public static string AuthorizedKeyLine(string publicKeyLine) => $"restrict,pty,command=\"{ScriptPath}\" {publicKeyLine}";

    /// <summary>
    ///     Installation of the key line (core of <see cref="InstallCommand(string, string)" />, tested by running it): file followed if
    ///     it is a link (/etc/pve/priv/authorized_keys of the cluster), lines of this key (identified by its blob) replaced by the
    ///     correct line in their place, dated copy kept, temporary file alongside then "mv"; a line already correct or a missing key
    ///     (added) leaves none.
    /// </summary>
    public static string AuthorizedKeyCommand(string publicKeyLine, string path = "/root/.ssh/authorized_keys")
    {
        ArgumentNullException.ThrowIfNull(publicKeyLine);
        var key = publicKeyLine.Split(' ')[1];
        var line = AuthorizedKeyLine(publicKeyLine);
        // pmxcfs (/etc/pve) knows neither chmod nor chown: copy and replacement without them; elsewhere, the new file is created in 0600.
        return $"ak={path}; [ -L \"$ak\" ] && ak=$(readlink -f \"$ak\"); touch \"$ak\"\n"
               + $"if grep -qxF '{line}' \"$ak\"; then :\n"
               + $"elif grep -qF ' {key}' \"$ak\"; then\n"
               + "  cp \"$ak\" \"$ak.wilco-$(date +%Y%m%d-%H%M%S)\" \\\n"
               + $"    && (umask 077; awk -v k=' {key} ' -v l='{line}' '{{ if (index($0 \" \", k)) {{ if (!d) print l; d=1 }} else print }}' \"$ak\" > \"$ak.wilco-new\") \\\n"
               + "    && mv \"$ak.wilco-new\" \"$ak\"\n"
               + $"else echo '{line}' >> \"$ak\"\n"
               + "fi\n";
    }

    [GeneratedRegex(@"^/dev/(sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex OsdDiskRegex();

    /// <summary>"dirs" path, as the script checks it.</summary>
    [GeneratedRegex(@"^/([A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DirsPathRegex();

    /// <summary>
    ///     "osd-create" argument accepted by the script: whole disk, then optional ":class:encrypted", then ":db:wal" after that (whole
    ///     disks or "_").
    /// </summary>
    [GeneratedRegex(@"^(sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+)(:(_|hdd|ssd|nvme):(0|1)(:(_|sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+):(_|sd[a-z]+|vd[a-z]+|nvme[0-9]+n[0-9]+))?)?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex OsdCreateRegex();

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,4})\z",RegexOptions.CultureInvariant)]
    private static partial Regex OsdIdRegex();

    [GeneratedRegex(@"^(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])(\.(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])){3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RouteTargetRegex();

    /// <summary>Node name accepted by "delnode" (same check as the script).</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DelnodeRegex();

    /// <summary>"crush-rule" argument accepted by the script.</summary>
    [GeneratedRegex("^((1|2|2z)(_[a-z0-9_]{1,16})?|h_[a-z0-9_]{1,16})\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrushRuleRegex();

    private static void WriteString(Stream stream, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
        stream.Write(length);
        stream.Write(value);
    }
}
