namespace Entities.Models;

/// <summary>Actions recorded in the audit log.</summary>
public static class AuditActions
{
    public const string Create = nameof(Create);
    public const string UserCreate = nameof(UserCreate);
    public const string UserUpdate = nameof(UserUpdate);
    public const string UserDelete = nameof(UserDelete);
    public const string PasswordSet = nameof(PasswordSet);

    /// <summary>Temporary password given by an admin (the person will have to change it).</summary>
    public const string PasswordReset = nameof(PasswordReset);

    /// <summary>Password changed by the person themselves ("My account").</summary>
    public const string PasswordChange = nameof(PasswordChange);

    /// <summary>Name or e-mail corrected by the person themselves ("My account").</summary>
    public const string AccountUpdate = nameof(AccountUpdate);

    /// <summary>Personal API token created or revoked by the person ("My account").</summary>
    public const string ApiTokenCreate = nameof(ApiTokenCreate);

    public const string ApiTokenRevoke = nameof(ApiTokenRevoke);
    public const string ApiTokenScope = nameof(ApiTokenScope);

    /// <summary>Mandate of an API/MCP key: given with the code · withdrawn · used (an action without asking for the code again) · lapsed.</summary>
    public const string ApiTokenMandateGive = nameof(ApiTokenMandateGive);

    public const string ApiTokenMandateWithdraw = nameof(ApiTokenMandateWithdraw);
    public const string ApiTokenMandateUse = nameof(ApiTokenMandateUse);
    public const string ApiTokenMandateFall = nameof(ApiTokenMandateFall);

    public const string GroupCreate = nameof(GroupCreate);
    public const string GroupUpdate = nameof(GroupUpdate);
    public const string GroupDelete = nameof(GroupDelete);
    public const string GroupMembers = nameof(GroupMembers);
    public const string RightGrant = nameof(RightGrant);
    public const string RightRevoke = nameof(RightRevoke);

    /// <summary>Removal of an admin role: requested, then confirmed or refused by another admin, or expired.</summary>
    public const string RightRevokeRequest = nameof(RightRevokeRequest);

    public const string RightRevokeConfirm = nameof(RightRevokeConfirm);
    public const string RightRevokeRefuse = nameof(RightRevokeRefuse);
    public const string RightRevokeExpire = nameof(RightRevokeExpire);

    /// <summary>New administrator: a person receives an admin role; "New administrator" notification and bell.</summary>
    public const string AdminGranted = nameof(AdminGranted);

    /// <summary>
    ///     Access request (no. 92·87 to 92·90): a person arrives through a linked group that would make them admin; requested, accepted or
    ///     refused by another admin, or expired.
    /// </summary>
    public const string AccessRequest = nameof(AccessRequest);

    public const string AccessRequestAccept = nameof(AccessRequestAccept);
    public const string AccessRequestRefuse = nameof(AccessRequestRefuse);
    public const string AccessRequestExpire = nameof(AccessRequestExpire);

    /// <summary>"Refresh" a linked group (no. 92·79): members read again right away in Graph, arrivals and departures in the detail.</summary>
    public const string LinkedGroupRefresh = nameof(LinkedGroupRefresh);

    /// <summary>Role created, edited (functions before → after), restored or deleted in the Rights page.</summary>
    public const string RoleCreate = nameof(RoleCreate);

    /// <summary>Object group created (Rights › Objects, no. 92·81): its objects in the detail.</summary>
    public const string ObjectGroupCreate = nameof(ObjectGroupCreate);

    /// <summary>
    ///     Object group edited (92·82): objects added and removed, people and keys affected; also each parent group from which a deleted
    ///     group is removed, under the number of the deletion.
    /// </summary>
    public const string ObjectGroupUpdate = nameof(ObjectGroupUpdate);

    /// <summary>Object group deleted (92·83); refusal (granted to someone, automatic) recorded as a failure under this code.</summary>
    public const string ObjectGroupDelete = nameof(ObjectGroupDelete);

    /// <summary>Scope changed by Proxmox (92·84): a VM changes pool, who newly sees it or no longer does; written by the system.</summary>
    public const string ObjectGroupPoolChange = nameof(ObjectGroupPoolChange);

    public const string RoleUpdate = nameof(RoleUpdate);
    public const string RoleDelete = nameof(RoleDelete);

    /// <summary>"View as": start and end (who is viewing whom).</summary>
    public const string ViewAsStart = nameof(ViewAsStart);

    public const string ViewAsStop = nameof(ViewAsStop);

    /// <summary>Local sign-in (sign-in page): successful, refused or blocked by the brute-force protection, with the IP.</summary>
    public const string LocalLogin = nameof(LocalLogin);

    /// <summary>Sign-in method added, edited or removed (OpenID provider, directory), never with the secret.</summary>
    public const string SignInMethod = nameof(SignInMethod);

    /// <summary>Test of a sign-in method (OpenID provider, directory), successful or not.</summary>
    public const string SignInTest = nameof(SignInTest);

    /// <summary>"Test an account": what a person would get before their first sign-in.</summary>
    public const string AccountPreview = nameof(AccountPreview);

    /// <summary>Audit log exported as CSV (filters and number of rows in the detail).</summary>
    public const string AuditExport = nameof(AuditExport);

    /// <summary>
    ///     Audit chain resumed: rows written without a hash by an older version after a rollback, covered by this
    ///     mark ("first-last" identifiers); written by the log itself, never by a person.
    /// </summary>
    public const string AuditChainResume = nameof(AuditChainResume);

    /// <summary>Resumption of the audit chain requested by an admin: only this request authorizes the next mark.</summary>
    public const string AuditChainResumeRequest = nameof(AuditChainResumeRequest);

    /// <summary>Vault recovery code created (encrypted copy of the secrets and of the audit key); never the code.</summary>
    public const string VaultRescueCreate = nameof(VaultRescueCreate);

    /// <summary>Vault restored with the recovery code, refusals included (wrong code, lockout); never the code.</summary>
    public const string VaultRescueRestore = nameof(VaultRescueRestore);

    /// <summary>Configuration exported (Administration › Export / Import): parts and secrets in the detail, never the password.</summary>
    public const string ConfigurationExport = nameof(ConfigurationExport);

    /// <summary>Configuration imported: parts, mode and file version in the detail, never the password.</summary>
    public const string ConfigurationImport = nameof(ConfigurationImport);

    /// <summary>Mail address verified with a code (My account): code sent, wrong code, address verified; never the code.</summary>
    public const string EmailVerification = nameof(EmailVerification);

    /// <summary>Container template downloaded from the Proxmox repository to a storage (New LXC).</summary>
    public const string TemplateDownload = nameof(TemplateDownload);

    /// <summary>Helper-Scripts LXC script run on a node with the maintenance SSH key (script version recorded), failure included.</summary>
    public const string HelperScript = nameof(HelperScript);

    /// <summary>New Docker stack created and started.</summary>
    public const string DockerStackCreate = nameof(DockerStackCreate);

    /// <summary>"Clean up" a Docker host: untagged images and build cache deleted, never the volumes.</summary>
    public const string DockerClean = nameof(DockerClean);

    /// <summary>"Roll back to the previous version" of a Docker stack: the images from before the last update pinned, services restarted.</summary>
    public const string DockerRevert = nameof(DockerRevert);
    public const string Clone = nameof(Clone);

    /// <summary>"New VM…": empty VM created (new disk, installation ISO, VNet).</summary>
    public const string VmCreate = nameof(VmCreate);

    public const string Destroy = nameof(Destroy);
    public const string LaboConfigure = nameof(LaboConfigure);
    public const string LaboCredentials = nameof(LaboCredentials);
    public const string LaboSettings = nameof(LaboSettings);
    public const string LaboEnvironment = nameof(LaboEnvironment);

    /// <summary>Lab "template → who" row added or removed.</summary>
    public const string LaboTemplateAccess = nameof(LaboTemplateAccess);

    /// <summary>Extension of a Lab environment, request to the administrators, approval or refusal.</summary>
    public const string LaboExtension = nameof(LaboExtension);

    /// <summary>Lab VM opened over RDP in the browser (Guacamole connection created, updated or removed), refusals included.</summary>
    public const string LaboRdpBrowser = nameof(LaboRdpBrowser);

    public const string Update = nameof(Update);
    public const string Delete = nameof(Delete);
    public const string TestConnection = nameof(TestConnection);
    public const string Arm = nameof(Arm);
    public const string Disarm = nameof(Disarm);

    /// <summary>Arming requested by an API token, then granted, refused or expired: all four under the number of the request.</summary>
    public const string TokenArmingRequest = nameof(TokenArmingRequest);

    public const string TokenArmingGrant = nameof(TokenArmingGrant);
    public const string TokenArmingRefuse = nameof(TokenArmingRefuse);
    public const string TokenArmingExpire = nameof(TokenArmingExpire);
    public const string AccessDenied = nameof(AccessDenied);

    /// <summary>
    ///     MCP action refused because of its parameters (name copied incorrectly, unknown parameter, value not in the list): VM and reason in
    ///     the detail.
    /// </summary>
    public const string ParameterRefused = nameof(ParameterRefused);
    public const string Start = nameof(Start);
    public const string Shutdown = nameof(Shutdown);
    public const string Stop = nameof(Stop);
    public const string Reboot = nameof(Reboot);
    public const string Reset = nameof(Reset);
    public const string Suspend = nameof(Suspend);
    public const string Resume = nameof(Resume);
    public const string SetOnboot = nameof(SetOnboot);

    /// <summary>Startup order of a VM (startup: order, delay, shutdown timeout), window of the "Autostart" card.</summary>
    public const string SetStartup = nameof(SetStartup);
    public const string SetAgent = nameof(SetAgent);
    public const string SnapshotCreate = nameof(SnapshotCreate);
    public const string SnapshotRollback = nameof(SnapshotRollback);
    public const string SnapshotDelete = nameof(SnapshotDelete);
    public const string Backup = nameof(Backup);

    /// <summary>Backup restored over the VM (it replaces its disks and its configuration).</summary>
    public const string Restore = nameof(Restore);

    /// <summary>vzdump backup of a VM deleted from a storage outside PBS (NAS, directory), along with the VM.</summary>
    public const string BackupDelete = nameof(BackupDelete);

    /// <summary>Note and protection of a backup outside PBS, from the VM page.</summary>
    public const string BackupVolumeEdit = nameof(BackupVolumeEdit);

    /// <summary>Files downloaded from a PBS backup (file as is, folder or selection as .zip): nothing is written, recorded under a number.</summary>
    public const string BackupFileDownload = nameof(BackupFileDownload);

    /// <summary>File from a PBS backup put back in the VM through the guest agent (60 KB at most).</summary>
    public const string BackupFileRestore = nameof(BackupFileRestore);
    public const string Migrate = nameof(Migrate);

    /// <summary>Relocate: VM to another datacenter (remote_migrate, or restore from the shared PBS), reminder about the original postponed.</summary>
    public const string Relocate = nameof(Relocate);
    public const string MoveDisk = nameof(MoveDisk);
    public const string HaAdd = nameof(HaAdd);
    public const string HaUpdate = nameof(HaUpdate);
    public const string HaRemove = nameof(HaRemove);
    public const string StopTask = nameof(StopTask);

    /// <summary>Leftover lock without a task removed from a VM (qm or pct unlock with the maintenance SSH key), refusals included.</summary>
    public const string GuestUnlock = nameof(GuestUnlock);

    /// <summary>Packages of a VM updated through the QEMU agent (pct exec for a container), with the maintenance SSH key.</summary>
    public const string GuestPackages = nameof(GuestPackages);

    /// <summary>Windows Defender of a VM: real-time protection re-enabled (SSH key → QEMU agent).</summary>
    public const string GuestDefenderOn = nameof(GuestDefenderOn);

    /// <summary>Windows Defender of a VM: real-time protection disabled.</summary>
    public const string GuestDefenderOff = nameof(GuestDefenderOff);
    public const string SetOsType = nameof(SetOsType);

    /// <summary>Minimum balloon memory of a VM set from its page or Health (<c>balloon</c>).</summary>
    public const string SetBalloon = nameof(SetBalloon);

    /// <summary>Balloon forced right away to a target memory (<c>balloon</c> command of the QEMU monitor).</summary>
    public const string BalloonNow = nameof(BalloonNow);

    /// <summary>Replication run again right away (Health "Run replication now", schedule_now).</summary>
    public const string ReplicationRun = nameof(ReplicationRun);

    /// <summary>CPU type of a VM changed from its page (best one common to the hosts).</summary>
    public const string SetCpuType = nameof(SetCpuType);

    /// <summary>CPU of a VM changed by the "Change the CPU" tool (type, sockets, cores, limit, weight, Tools › VMs in bulk).</summary>
    public const string SetCpu = nameof(SetCpu);

    /// <summary>RAM of a VM reclaimed by the "Free host RAM" tool (cache dropped, balloon inflated then released, Tools › VMs in bulk).</summary>
    public const string RamReclaim = nameof(RamReclaim);

    /// <summary>Network card of a VM or container plugged back in or unplugged from its page (<c>link_down</c> of netN).</summary>
    public const string GuestNicLink = nameof(GuestNicLink);

    /// <summary>I/O limit (throughput, operations) of a VM disk set or removed from Health.</summary>
    public const string GuestIoLimit = nameof(GuestIoLimit);

    /// <summary>"Keep current": a pending config change cancelled (revert of the key) from the Reboot window of the page.</summary>
    public const string PendingRevert = nameof(PendingRevert);
    public const string CloudInitMigrate = nameof(CloudInitMigrate);

    /// <summary>Note of a VM (Proxmox description) written from its page.</summary>
    public const string GuestNotes = nameof(GuestNotes);

    /// <summary>Proxmox protection of a VM set or removed (page or bulk bar).</summary>
    public const string GuestProtection = nameof(GuestProtection);
    public const string GuestTags = nameof(GuestTags);
    public const string GuestPool = nameof(GuestPool);

    /// <summary>Cloud-init of a VM saved (account, keys, network, DNS), image regenerated.</summary>
    public const string CloudInit = nameof(CloudInit);

    /// <summary>Team SSH key added, removed or changed (Settings).</summary>
    public const string CloudInitKey = nameof(CloudInitKey);

    /// <summary>Personal SSH key added or removed (My account › My SSH keys).</summary>
    public const string PersonalSshKey = nameof(PersonalSshKey);
    public const string PbsGarbageCollect = nameof(PbsGarbageCollect);

    /// <summary>Backup group deleted on a PBS (orphan from the PBS page, or along with its VM).</summary>
    public const string PbsGroupDelete = nameof(PbsGroupDelete);
    public const string PbsVerify = nameof(PbsVerify);

    /// <summary>PBS group given back to the expected owner (content of a datastore).</summary>
    public const string PbsChangeOwner = nameof(PbsChangeOwner);

    /// <summary>PBS sync job run again (Health, "Failed job" item).</summary>
    public const string PbsSyncRun = nameof(PbsSyncRun);

    /// <summary>PBS server started through its management card (Health, silent PBS).</summary>
    public const string PbsPowerOn = nameof(PbsPowerOn);

    /// <summary>PBS services restarted with the maintenance SSH key (Health, silent PBS).</summary>
    public const string PbsServiceRestart = nameof(PbsServiceRestart);

    /// <summary>Management card (IPMI, Redfish) of a PBS server saved or removed.</summary>
    public const string PbsManagementCard = nameof(PbsManagementCard);

    /// <summary>ZFS replication created for a VM (Health, VMs that cannot be relocated).</summary>
    public const string ReplicationAdd = nameof(ReplicationAdd);

    /// <summary>Replication edited: schedule, rate, comment (Replication tab of the datacenter).</summary>
    public const string ReplicationUpdate = nameof(ReplicationUpdate);

    /// <summary>Replication turned off or back on.</summary>
    public const string ReplicationToggle = nameof(ReplicationToggle);

    /// <summary>Replication deleted: the copy on the target is erased at the next run.</summary>
    public const string ReplicationDelete = nameof(ReplicationDelete);

    /// <summary>Proxmox resource pool created (Pools tab of the datacenter).</summary>
    public const string PoolCreate = nameof(PoolCreate);

    /// <summary>Resource pool edited: comment, storages (VMs added or removed are audited on each VM, GuestPool).</summary>
    public const string PoolUpdate = nameof(PoolUpdate);

    /// <summary>Empty resource pool deleted.</summary>
    public const string PoolDelete = nameof(PoolDelete);

    /// <summary>Protection of one or more PBS backups set or removed.</summary>
    public const string PbsProtect = nameof(PbsProtect);

    /// <summary>A PBS backup (snapshot) deleted.</summary>
    public const string PbsSnapshotDelete = nameof(PbsSnapshotDelete);

    /// <summary>Note of a PBS backup edited.</summary>
    public const string PbsNotes = nameof(PbsNotes);

    /// <summary>Scheduled prunes of a PBS datastore run right away ("Prune").</summary>
    public const string PbsPrune = nameof(PbsPrune);

    /// <summary>PBS job (sync, prune, verification) created, edited or deleted from the Jobs tab.</summary>
    public const string PbsJob = nameof(PbsJob);

    /// <summary>Remote of a PBS added or removed (Jobs tab); never its secret.</summary>
    public const string PbsRemote = nameof(PbsRemote);

    /// <summary>Namespace created in a PBS datastore (Datastores tab).</summary>
    public const string PbsNamespace = nameof(PbsNamespace);

    /// <summary>PBS datastore created in an existing directory or on a formatted free disk (Datastores tab).</summary>
    public const string PbsDatastoreCreate = nameof(PbsDatastoreCreate);

    /// <summary>
    ///     Sync between two PBS servers known to wilco set up (read account and token on the source, remote and job on the target);
    ///     never the secret.
    /// </summary>
    public const string PbsSyncPair = nameof(PbsSyncPair);
    public const string AptRefresh = nameof(AptRefresh);
    public const string RunTool = nameof(RunTool);

    /// <summary>Interruption of a job requested ("Stop" in the banner or on the job page), under the identity of whoever requested it.</summary>
    public const string JobCancel = nameof(JobCancel);
    public const string Console = nameof(Console);
    public const string UpdateConfig = nameof(UpdateConfig);
    public const string ResizeDisk = nameof(ResizeDisk);

    /// <summary>VM page, "Add a disk": new disk created on a storage of the node.</summary>
    public const string AddDisk = nameof(AddDisk);

    /// <summary>Disk removed from a VM: detached then deleted in one action.</summary>
    public const string RemoveDisk = nameof(RemoveDisk);

    /// <summary>VM page, "Add a network device": new card (netN) on a bridge or VNet of the node.</summary>
    public const string AddNetwork = nameof(AddNetwork);

    /// <summary>VM page, "Edit the card": network, VLAN, model, MAC address, rate, MTU, firewall of an existing card.</summary>
    public const string NetworkEdit = nameof(NetworkEdit);

    /// <summary>VM page, "Edit the disk": cache, discard, SSD, IO thread, I/O mode, backup of an existing disk.</summary>
    public const string EditDisk = nameof(EditDisk);

    /// <summary>VM page, "Detach" a disk: the volume stays, the key becomes unusedN.</summary>
    public const string DetachDisk = nameof(DetachDisk);

    /// <summary>VM page, "Attach" an unused volume: put back on a bus and a slot.</summary>
    public const string AttachDisk = nameof(AttachDisk);

    /// <summary>VM page, "Startup order": <c>boot: order=…</c>.</summary>
    public const string BootOrder = nameof(BootOrder);

    /// <summary>VM page, "Add a cloud-init drive": <c>ideN: stockage:cloudinit</c>.</summary>
    public const string AddCloudInitDrive = nameof(AddCloudInitDrive);

    /// <summary>CT page › "Container options": swap, DNS, domain, IPv6 of net0, features, console.</summary>
    public const string ContainerOptions = nameof(ContainerOptions);

    /// <summary>CT page › "Add a mount point": the mpN key, a new volume from a storage.</summary>
    public const string MountPointAdd = nameof(MountPointAdd);

    /// <summary>
    ///     CT page › "Convert": backup, restore under a new number as privileged or not, check and
    ///     switchover of the names; each action of the chain (and each refusal) is audited under this action.
    /// </summary>
    public const string ContainerConvert = nameof(ContainerConvert);

    /// <summary>VM page, "Remove the card": the netN line deleted from the configuration.</summary>
    public const string NetworkRemove = nameof(NetworkRemove);

    /// <summary>VM page, QEMU agent card › "Password": password of a VM account changed through the agent (never the password).</summary>
    public const string GuestPassword = nameof(GuestPassword);

    /// <summary>ISO inserted in a VM's CD drive, or ejected.</summary>
    public const string Cdrom = nameof(Cdrom);

    /// <summary>ISO uploaded from the workstation or downloaded by Proxmox (ISO page).</summary>
    public const string IsoUpload = nameof(IsoUpload);

    public const string IsoDelete = nameof(IsoDelete);

    /// <summary>ISO renamed on the storage ("iso-rename" of the node script).</summary>
    public const string IsoRename = nameof(IsoRename);

    /// <summary>ISO moved to another storage ("iso-move" of the node script, or downloaded again from its original address).</summary>
    public const string IsoMove = nameof(IsoMove);

    /// <summary>ISO copied to another storage, the original kept ("iso-move").</summary>
    public const string IsoCopy = nameof(IsoCopy);

    /// <summary>Official cloud image downloaded by Proxmox ("Prepare a template…", ISOs and images page).</summary>
    public const string CloudImageDownload = nameof(CloudImageDownload);

    /// <summary>VM converted to a template ("Prepare a template…").</summary>
    public const string TemplateConvert = nameof(TemplateConvert);
    public const string SettingUpdate = nameof(SettingUpdate);

    /// <summary>Application address changed (Settings › Security, armed); before → after in the detail.</summary>
    public const string PublicAddressChange = nameof(PublicAddressChange);

    /// <summary>Site added, edited, removed on a reverse proxy from wilco (no. 4451 to 4453), success as well as failure and rollback.</summary>
    public const string ReverseProxySiteAdd = nameof(ReverseProxySiteAdd);

    public const string ReverseProxySiteEdit = nameof(ReverseProxySiteEdit);
    public const string ReverseProxySiteRemove = nameof(ReverseProxySiteRemove);

    /// <summary>Write account of a reverse proxy installed through the guest agent of its VM (no. 4454), success as well as failure.</summary>
    public const string ReverseProxyWriteAccount = nameof(ReverseProxyWriteAccount);

    /// <summary>"Connect" a reverse proxy read-only through the guest agent of its VM (no. 4455), success as well as failure.</summary>
    public const string ReverseProxyReadAccount = nameof(ReverseProxyReadAccount);

    /// <summary>"Connect" a reverse proxy with read and write through the guest agent of its VM (no. 4456), success as well as failure.</summary>
    public const string ReverseProxyReadWriteAccount = nameof(ReverseProxyReadWriteAccount);

    /// <summary>wilco's write access removed from a reverse proxy through the guest agent of its VM (no. 4457), success as well as failure.</summary>
    public const string ReverseProxyWriteRemove = nameof(ReverseProxyWriteRemove);

    /// <summary>Settings of an integration saved (without the secret).</summary>
    public const string IntegrationSettings = nameof(IntegrationSettings);

    /// <summary>Test of an integration (test message, Odoo connection).</summary>
    public const string IntegrationTest = nameof(IntegrationTest);

    /// <summary>Gatus wilco.yaml written on the Docker host.</summary>
    public const string GatusConfigWrite = nameof(GatusConfigWrite);

    /// <summary>Migration of the probes from Uptime Kuma to Gatus (9976).</summary>
    public const string ProbeMigrate = nameof(ProbeMigrate);

    /// <summary>Default layout of a role saved or reset (editable dashboard).</summary>
    public const string DashboardDefault = nameof(DashboardDefault);

    /// <summary>Wall screen created, saved, duplicated or deleted.</summary>
    public const string WallEdit = nameof(WallEdit);
    public const string WallLinkCreate = nameof(WallLinkCreate);
    public const string WallLinkRevoke = nameof(WallLinkRevoke);

    /// <summary>Bin: object restored, erased by hand, bin emptied, purge of items that are too old.</summary>
    public const string TrashRestore = nameof(TrashRestore);
    public const string TrashErase = nameof(TrashErase);
    public const string TrashEmpty = nameof(TrashEmpty);
    public const string TrashPurge = nameof(TrashPurge);

    /// <summary>Node maintenance: reboot of the node (POST /nodes/{node}/status).</summary>
    public const string NodeReboot = nameof(NodeReboot);

    /// <summary>Node maintenance: shutdown of the node (POST /nodes/{node}/status command=shutdown); it is powered back on by hand.</summary>
    public const string NodeShutdown = nameof(NodeShutdown);

    /// <summary>Node maintenance: update started (Proxmox console or Semaphore template).</summary>
    public const string NodeUpgrade = nameof(NodeUpgrade);

    /// <summary>Shell of a node opened or closed in wilco (termproxy, exempt from arming).</summary>
    public const string NodeShell = nameof(NodeShell);

    /// <summary>Configuration of a host sent to the PBS with the SSH key ("Back up now" or at night), successful or not.</summary>
    public const string NodeHostBackup = nameof(NodeHostBackup);

    /// <summary>"Continue without backup": copy of the host failed before its update, skipped by the person's choice.</summary>
    public const string NodeHostBackupWaived = nameof(NodeHostBackupWaived);

    /// <summary>Copy of a host's configuration placed alongside on the node (/root/restauration-jj-mm), never over the existing files.</summary>
    public const string NodeHostRestore = nameof(NodeHostRestore);

    /// <summary>IPMI of a node (iDRAC, iLO, Redfish) saved, edited or removed; the password is never recorded.</summary>
    public const string NodeManagementCard = nameof(NodeManagementCard);

    /// <summary>Target CPU of a node (Load report, ordered hardware) saved, edited or removed; wilco data only.</summary>
    public const string LoadCpuTarget = nameof(LoadCpuTarget);

    /// <summary>Capacity reference of a datacenter (Load report, before / after) saved or removed.</summary>
    public const string LoadReference = nameof(LoadReference);

    /// <summary>Notifications of a datacenter turned off (1 h, 4 h, up to 8 h) or restored, datacenter page.</summary>
    public const string NotificationSilence = nameof(NotificationSilence);

    /// <summary>Proxmox alerts sent through the host's relay (wilco target and rule set).</summary>
    public const string ProxmoxAlertsOn = nameof(ProxmoxAlertsOn);

    /// <summary>Proxmox alerts given back to root@host (wilco target and rule removed).</summary>
    public const string ProxmoxAlertsOff = nameof(ProxmoxAlertsOff);

    public const string NotificationSilenceEnd = nameof(NotificationSilenceEnd);

    /// <summary>Powered-off host started through its IPMI (Redfish ComputerSystem.Reset "On"), refusals included.</summary>
    public const string NodePowerOn = nameof(NodePowerOn);

    /// <summary>Frozen node (powered on but silent) cold-restarted through its IPMI (power cycle, Health), refusals included.</summary>
    public const string NodePowerCycle = nameof(NodePowerCycle);

    /// <summary>Firmware of a host updated through its IPMI (Redfish SimpleUpdate, job), refusals included.</summary>
    public const string NodeFirmwareUpdate = nameof(NodeFirmwareUpdate);

    /// <summary>Major version upgrade of a Debian VM.</summary>
    public const string GuestDistUpgrade = nameof(GuestDistUpgrade);

    /// <summary>Major version upgrade of a Proxmox VE node (8 → 9): repositories and dist-upgrade, third-party repositories restored.</summary>
    public const string NodeMajorUpgrade = nameof(NodeMajorUpgrade);

    /// <summary>Screen of a host captured through its IPMI (iDRAC, during the shutdown and return of a maintenance), refusals included.</summary>
    public const string NodeScreen = nameof(NodeScreen);

    /// <summary>"Test" the IPMI of a host, without saving anything (failure included).</summary>
    public const string NodeManagementCardTest = nameof(NodeManagementCardTest);

    /// <summary>IPMI certificate of a host changed, connection refused before the password; or new certificate accepted.</summary>
    public const string NodeIpmiCertificate = nameof(NodeIpmiCertificate);
    public const string NodeServiceRestart = nameof(NodeServiceRestart);

    /// <summary>Ceph flag set or removed (noout during a maintenance).</summary>
    public const string CephFlag = nameof(CephFlag);

    /// <summary>PG count of a Ceph pool applied from the Ceph and PG report (pg_num: before → after).</summary>
    public const string CephPg = nameof(CephPg);

    /// <summary>Autoscaler or size quota of a Ceph pool changed (Ceph page, Pools tab), refusals included.</summary>
    public const string CephPool = nameof(CephPool);

    /// <summary>Deep scrub of a Ceph PG or pool started (Ceph page, "Check"), refusals included.</summary>
    public const string CephScrub = nameof(CephScrub);

    /// <summary>Damaged PG repaired (Ceph page, Placement groups tab, "Repair"), refusals included.</summary>
    public const string CephRepair = nameof(CephRepair);

    /// <summary>Configure Ceph: installation, initialization, monitor, manager or OSD created on a node.</summary>
    public const string CephSetup = nameof(CephSetup);

    /// <summary>OSD restarted or recreated (Ceph page): stop, out, in, deletion, creation, start.</summary>
    public const string CephOsd = nameof(CephOsd);

    /// <summary>Ceph sites (Ceph page): node placed in a site, distribution rule created, rule and copies of a pool.</summary>
    public const string CephSites = nameof(CephSites);

    /// <summary>Align Ceph (Ceph page): Ceph packages of an outdated node (SSH key), then its services restarted one by one.</summary>
    public const string CephAlign = nameof(CephAlign);

    /// <summary>Ceph daemons of a node restarted one by one (Tools › Ceph), including the active MDS handed over to a standby ("ceph-mds-fail").</summary>
    public const string CephDaemonsRestart = nameof(CephDaemonsRestart);

    /// <summary>Clean up the Ceph alerts (Ceph page, no. 32·91): recent daemon crashes archived (SSH key); a still active alert is never touched.</summary>
    public const string CephCrash = nameof(CephCrash);

    /// <summary>Clear past Ceph events (Ceph page, no. 32·92): transient alerts muted with a non-sticky mute (SSH key).</summary>
    public const string CephEvents = nameof(CephEvents);

    /// <summary>Ceph pool created (Ceph page, "New pool", no. 32·57) through the API.</summary>
    public const string CephPoolCreate = nameof(CephPoolCreate);

    /// <summary>Ceph pool edited (copies, minimum, target ratio, autoscaler, Ceph page).</summary>
    public const string CephPoolEdit = nameof(CephPoolEdit);

    /// <summary>Ceph pool destroyed (name retyped, destruction allowed for the duration of the action).</summary>
    public const string CephPoolDestroy = nameof(CephPoolDestroy);

    /// <summary>CRUSH rule created (CRUSH rules tab, no. 32·76) with the SSH key ("crush-rule-new").</summary>
    public const string CephCrushRuleCreate = nameof(CephCrushRuleCreate);

    /// <summary>CRUSH rule edited (rebuilt, pools switched over, renamed; no. 32·77).</summary>
    public const string CephCrushRuleEdit = nameof(CephCrushRuleEdit);

    /// <summary>CRUSH rule deleted (no pool uses it; no. 32·78).</summary>
    public const string CephCrushRuleDelete = nameof(CephCrushRuleDelete);

    /// <summary>"Make room" (Ceph): RBD trash emptied, upmap rebalancing, monitor database compacted, old logs (no. 32·93).</summary>
    public const string CephCleanup = nameof(CephCleanup);

    /// <summary>CephFS destroyed with its pools (name retyped, metadata servers stopped).</summary>
    public const string CephFsDestroy = nameof(CephFsDestroy);

    /// <summary>Metadata server (MDS) created on a node ("New CephFS", no. 32·58) through the API.</summary>
    public const string CephMdsCreate = nameof(CephMdsCreate);

    /// <summary>CephFS created (Ceph page, "New CephFS", no. 32·59) through the API: data and metadata pools, storage.</summary>
    public const string CephFsCreate = nameof(CephFsCreate);

    /// <summary>Node maintenance: HA maintenance set or removed with the application's SSH key (ha-manager node-maintenance).</summary>
    public const string NodeHaMaintenance = nameof(NodeHaMaintenance);

    /// <summary>HA policy of the datacenter changed (cluster/options, ha: shutdown_policy).</summary>
    public const string HaPolicy = nameof(HaPolicy);

    /// <summary>Return of the VMs evacuated from a node ignored ("Bring back" banner of the host page): they stay where they are.</summary>
    public const string ReturnDismiss = nameof(ReturnDismiss);

    /// <summary>HA group (PVE 8) or node affinity rule (PVE 9) created, edited or deleted (datacenter page, HA tab).</summary>
    public const string HaRule = nameof(HaRule);

    /// <summary>Scheduled backup (cluster/backup) created, edited or deleted (datacenter page, Backups tab).</summary>
    public const string BackupJob = nameof(BackupJob);

    /// <summary>Scheduled backup run right away: one vzdump per node with its settings and its VMs.</summary>
    public const string BackupJobRun = nameof(BackupJobRun);

    /// <summary>Datacenter options changed (cluster/options: migration, bandwidth limits).</summary>
    public const string ClusterOptions = nameof(ClusterOptions);

    /// <summary>SSH key for node maintenance created, or fingerprint of a node forgotten.</summary>
    public const string NodeSshKey = nameof(NodeSshKey);

    /// <summary>Maintenance script of a node or a PBS replaced with the SSH key ("self-update", version embedded in the application).</summary>
    public const string NodeSshScript = nameof(NodeSshScript);

    /// <summary>
    ///     Script of a node or a PBS updated when wilco starts (<c>WILCO_SCRIPTS_AUTO</c>): one row per server (success and
    ///     failure), and one summary row ("scripts-auto" setting), read by the admins' bell.
    /// </summary>
    public const string NodeSshScriptAuto = nameof(NodeSshScriptAuto);

    /// <summary>CPU governor of a node set with the SSH key (CPU governor tool), kept after a reboot.</summary>
    public const string NodeGovernor = nameof(NodeGovernor);

    /// <summary>"No subscription" banner removed on a node or a PBS with the SSH key (on request, or applied again after an update).</summary>
    public const string SubscriptionNag = nameof(SubscriptionNag);

    /// <summary>Datacenter firewall modified (options, rule, address list, alias), or modification refused.</summary>
    public const string Firewall = nameof(Firewall);

    /// <summary>Firewall profile created, duplicated or template restored (Tools › Firewall profiles); nothing sent to Proxmox.</summary>
    public const string FirewallProfileCreate = nameof(FirewallProfileCreate);

    /// <summary>Firewall profile edited (version +1); the update of its targets follows in a job (<see cref="FirewallProfileApply" />).</summary>
    public const string FirewallProfileUpdate = nameof(FirewallProfileUpdate);

    /// <summary>Firewall profile deleted; the rules it set remain in Proxmox.</summary>
    public const string FirewallProfileDelete = nameof(FirewallProfileDelete);

    /// <summary>Firewall profiles set on a VM, an LXC, a node or the datacenter (only their marked rules replaced), or refusal.</summary>
    public const string FirewallProfileApply = nameof(FirewallProfileApply);

    /// <summary>Firewall profile removed from a VM or an LXC ("Remove from this VM", only its marked rules removed), or refusal.</summary>
    public const string FirewallProfileRemove = nameof(FirewallProfileRemove);

    /// <summary>Certificate of a node renewed (ACME through the API, self-signed with the SSH key).</summary>
    public const string NodeCertificate = nameof(NodeCertificate);

    /// <summary>TLS fingerprint of a datacenter replaced with the one it presents, after confirmation (Certificates).</summary>
    public const string DatacenterFingerprintAccept = nameof(DatacenterFingerprintAccept);

    /// <summary>ACME enabled on a node by wilco (account, domain, challenge, order).</summary>
    public const string NodeAcme = nameof(NodeAcme);

    /// <summary>wilco HTTPS certificate imported.</summary>
    public const string WilcoCertificateImport = nameof(WilcoCertificateImport);

    /// <summary>Self-signed certificate of the web interface regenerated.</summary>
    public const string WilcoCertificateRegenerate = nameof(WilcoCertificateRegenerate);

    /// <summary>Node removed from the cluster (pvecm delnode with the SSH key, from another node), last-minute refusals included.</summary>
    public const string NodeRemove = nameof(NodeRemove);

    /// <summary>SDN (SDN page): zone, VNet or subnet created, edited or deleted; configuration applied; refusals included.</summary>
    public const string Sdn = nameof(Sdn);

    /// <summary>Node added to the cluster (pvecm add with the SSH key, run on the new node), failure included.</summary>
    public const string NodeAdd = nameof(NodeAdd);

    /// <summary>New host prepared with the SSH key ("Add a node"): clock, repositories, DNS, card names, accounts, exporter; removals included.</summary>
    public const string NodeSetup = nameof(NodeSetup);

    /// <summary>Network of the new host (bond, VLAN, jumbo) applied with automatic rollback, kept or reverted.</summary>
    public const string NodeNetwork = nameof(NodeNetwork);

    /// <summary>"Align names" (Health, network with different names): bridge renamed on a node, VM cards reconnected, applied; refusals and cancellation included.</summary>
    public const string NetworkAlign = nameof(NetworkAlign);

    /// <summary>"Pin and restart" (Align names): physical cards pinned then nodes rebooted one at a time; refusals included.</summary>
    public const string NicPinning = nameof(NicPinning);

    /// <summary>iperf3 throughput measured between the new host and a cluster host (iperf3 installed if it was missing).</summary>
    public const string NodeIperf = nameof(NodeIperf);

    /// <summary>TOTP of root@pam set or removed ("Add a node"); the address of the secret is never recorded.</summary>
    public const string RootTwoFactor = nameof(RootTwoFactor);

    /// <summary>Corosync link added (Health: single link or missing link): corosync.conf at version +1, backup and rollback in the detail.</summary>
    public const string CorosyncLink = nameof(CorosyncLink);

    /// <summary>Corosync link edited (address of one node at a time, priority): quorum before and after, rollback in the detail.</summary>
    public const string CorosyncLinkEdit = nameof(CorosyncLinkEdit);

    /// <summary>Corosync link removed: never link 0 nor the last reachable one; quorum before and after, rollback in the detail.</summary>
    public const string CorosyncLinkRemove = nameof(CorosyncLinkRemove);

    /// <summary>HA disarmed before the full shutdown of the cluster (PVE 9.1, disarm-ha, resources frozen).</summary>
    public const string HaDisarm = nameof(HaDisarm);

    /// <summary>HA armed again at the restart or when the shutdown is forgotten (PVE 9.1, arm-ha).</summary>
    public const string HaArm = nameof(HaArm);

    /// <summary>Network interface of a node written as pending: bridge, bond or VLAN created, edited or removed.</summary>
    public const string NodeNetworkEdit = nameof(NodeNetworkEdit);

    /// <summary>Network of a node applied with automatic rollback, kept, reverted, or pending changes discarded.</summary>
    public const string NodeNetworkApply = nameof(NodeNetworkApply);

    /// <summary>PCI or USB mapping of the datacenter created.</summary>
    public const string HardwareMapping = nameof(HardwareMapping);

    /// <summary>PCI or USB device passed to a VM through a mapping.</summary>
    public const string GuestDeviceAdd = nameof(GuestDeviceAdd);

    /// <summary>Corosync restarted on a node (Health, quorum lost, isolated node).</summary>
    public const string CorosyncRestart = nameof(CorosyncRestart);

    /// <summary>QDevice set up on the nodes (corosync-qdevice, pvecm qdevice setup).</summary>
    public const string QDeviceSetup = nameof(QDeviceSetup);

    /// <summary>Corosync-qdevice restarted on the nodes (Health "Restart the QDevice").</summary>
    public const string QDeviceRestart = nameof(QDeviceRestart);

    /// <summary>MTU aligned (bridge and ports, Health "Align the MTU"): applied, kept or reverted.</summary>
    public const string NodeMtu = nameof(NodeMtu);

    /// <summary>System disk cleaned up (journal, apt cache, unneeded packages, Health).</summary>
    public const string NodeDiskClean = nameof(NodeDiskClean);

    /// <summary>ZFS disk taken offline or replaced (Health "Replace the disk").</summary>
    public const string ZfsDiskReplace = nameof(ZfsDiskReplace);

    /// <summary>Long SMART test started on a disk (Health).</summary>
    public const string NodeSmartTest = nameof(NodeSmartTest);

    /// <summary>ZFS ARC maximum of a node set with the SSH key (Health "Reduce the ZFS ARC").</summary>
    public const string NodeZfsArc = nameof(NodeZfsArc);

    /// <summary>Scrub of a ZFS pool started (Health).</summary>
    public const string ZfsScrub = nameof(ZfsScrub);

    /// <summary>Errors of a ZFS pool cleared, zpool clear (Health).</summary>
    public const string ZfsClear = nameof(ZfsClear);

    /// <summary>Metadata of an LVM-thin pool grown (Health).</summary>
    public const string LvmThinMeta = nameof(LvmThinMeta);

    /// <summary>Old backup deleted from a full storage (Health, "Free"): never the last one of a VM nor a protected one.</summary>
    public const string StorageBackupDelete = nameof(StorageBackupDelete);

    /// <summary>Proxmox account disabled (Health: without 2FA or token, inactive, <c>enable=0</c>); refusals included.</summary>
    public const string ProxmoxUserDisable = nameof(ProxmoxUserDisable);

    /// <summary>
    ///     Proxmox identity of a person ("wilco" realm): user or token created, group changed, token or user deleted, or
    ///     provisioning refused (suspicious group, doubtful person), successful or failed. Never the secret of a token.
    /// </summary>
    public const string ProxmoxIdentityCreate = nameof(ProxmoxIdentityCreate);

    public const string ProxmoxIdentityUpdate = nameof(ProxmoxIdentityUpdate);
    public const string ProxmoxIdentityDelete = nameof(ProxmoxIdentityDelete);
    public const string ProxmoxIdentityRefuse = nameof(ProxmoxIdentityRefuse);
    public const string ProxmoxIdentityShared = nameof(ProxmoxIdentityShared);

    /// <summary>Proxmox identities stopped on a datacenter, accounts kept ("Stop only" rollback).</summary>
    public const string ProxmoxIdentityStop = nameof(ProxmoxIdentityStop);

    /// <summary>Proxmox identities stopped and accounts deleted ("Stop and delete", name retyped).</summary>
    public const string ProxmoxIdentityPurge = nameof(ProxmoxIdentityPurge);

    /// <summary>Account creation token placed in the vault ("Proxmox identities" block); refusals included, never the secret.</summary>
    public const string ProxmoxIdentityToken = nameof(ProxmoxIdentityToken);

    /// <summary>Proxmox identities run requested on a datacenter ("Run the pass again"): this datacenter only.</summary>
    public const string ProxmoxIdentityRun = nameof(ProxmoxIdentityRun);

    /// <summary>Datacenter token created by wilco with a root account ("New datacenter" wizard); failure included, never the password.</summary>
    public const string DatacenterTokenBootstrap = nameof(DatacenterTokenBootstrap);

    /// <summary>2FA enforced on a Proxmox realm (Health, "Enforce 2FA on the realm", <c>tfa=type=oath</c>); refusals included.</summary>
    public const string ProxmoxRealmTfa = nameof(ProxmoxRealmTfa);

    /// <summary>NFS or PBS storage added to the whole cluster (datacenter page), last-minute refusals included.</summary>
    public const string StorageAdd = nameof(StorageAdd);

    /// <summary>Storage edited (content, nodes, retention) from the Storage tab, refusals included.</summary>
    public const string StorageEdit = nameof(StorageEdit);

    /// <summary>Storage re-enabled ("disable" removed).</summary>
    public const string StorageEnable = nameof(StorageEnable);

    /// <summary>Storage disabled (declared, no longer mounted), refusals included.</summary>
    public const string StorageDisable = nameof(StorageDisable);

    /// <summary>Storage removed from Proxmox (configuration only, data kept), refusals included.</summary>
    public const string StorageRemove = nameof(StorageRemove);

    /// <summary>Storage pruned by its retention rule (Storage tab): backups that the rule removes.</summary>
    public const string StoragePurge = nameof(StoragePurge);

    /// <summary>Directory of a "Directory" storage created on a node ("dir-create" of the SSH key), refusals included.</summary>
    public const string StorageDirCreate = nameof(StorageDirCreate);

    /// <summary>Maintenance or evacuation scheduled, cancelled, started at the set time or refused then.</summary>
    public const string MaintenanceSchedule = nameof(MaintenanceSchedule);

    /// <summary>Maintenance schedule removed with "Unschedule" (not to be confused with "Scheduled maintenance").</summary>
    public const string MaintenanceUnschedule = nameof(MaintenanceUnschedule);

    /// <summary>Action planner: schedule created, edited, deleted, paused or resumed, run (or refused) at the set time.</summary>
    public const string ActionScheduleCreate = nameof(ActionScheduleCreate);

    public const string ActionScheduleUpdate = nameof(ActionScheduleUpdate);
    public const string ActionScheduleDelete = nameof(ActionScheduleDelete);
    public const string ActionSchedulePause = nameof(ActionSchedulePause);
    public const string ActionScheduleResume = nameof(ActionScheduleResume);
    public const string ActionScheduleRun = nameof(ActionScheduleRun);

    /// <summary>Maintenance stopped before the end resumed from its page (same job, same number), refusals included.</summary>
    public const string MaintenanceResume = nameof(MaintenanceResume);

    /// <summary>Client registry record created by hand.</summary>
    public const string ClientCreate = nameof(ClientCreate);

    /// <summary>Registry record created by importing the pools of a datacenter.</summary>
    public const string ClientImport = nameof(ClientImport);

    /// <summary>Detected client (zone VLANs, pool, OpenTofu state) taken over in the registry as read-only, refusals included.</summary>
    public const string ClientTakeOver = nameof(ClientTakeOver);

    /// <summary>Network of a client (3 VLANs, pool) deployed by OpenTofu, run by Semaphore or Terrakube: start, end, refusals included.</summary>
    public const string ClientNetworkDeploy = nameof(ClientNetworkDeploy);

    /// <summary>OpenTofu plan of a client's network refused (it destroys or replaces, or is unreadable): nothing is applied.</summary>
    public const string ClientNetworkPlanRefused = nameof(ClientNetworkPlanRefused);

    /// <summary>Application package added (downloaded, checksum compared, description read), refusals included.</summary>
    public const string AppPackageAdd = nameof(AppPackageAdd);

    /// <summary>Checksum of an application package checked again (on request or before an installation): matching, or package withdrawn.</summary>
    public const string AppPackageVerify = nameof(AppPackageVerify);

    /// <summary>Application package installed by Ansible (Semaphore) on a client's machine, or the failure.</summary>
    public const string ClientAppInstall = nameof(ClientAppInstall);

    /// <summary>Probes of a composed environment created and client record activated.</summary>
    public const string ClientProbesCreate = nameof(ClientProbesCreate);

    /// <summary>Registry record edited (fields before → after).</summary>
    public const string ClientUpdate = nameof(ClientUpdate);

    /// <summary>Client disabled (removed from the home page, record and history kept) or re-enabled.</summary>
    public const string ClientDeactivate = nameof(ClientDeactivate);

    public const string ClientActivate = nameof(ClientActivate);

    /// <summary>Machines of a client sorted (environment, role): classification in wilco only, nothing written to Proxmox.</summary>
    public const string ClientServerClasses = nameof(ClientServerClasses);

    /// <summary>
    ///     Portal account of a client created, taken over or replaced in the client directory (member of the "client-&lt;name&gt;" group),
    ///     or its role changed.
    /// </summary>
    public const string ClientPortalAccount = nameof(ClientPortalAccount);

    /// <summary>Portal account of a client removed (taken out of the group, deleted if it is in no other); the group is recreated empty.</summary>
    public const string ClientPortalAccountRemove = nameof(ClientPortalAccountRemove);

    /// <summary>"client-&lt;name&gt;" group of the client directory created, renamed or deleted by the group pass.</summary>
    public const string ClientPortalGroup = nameof(ClientPortalGroup);

    /// <summary>Partner created or edited.</summary>
    public const string PartnerCreate = nameof(PartnerCreate);

    public const string PartnerUpdate = nameof(PartnerUpdate);

    /// <summary>Clients linked to a partner (a client of another partner is removed from it); removal of a client.</summary>
    public const string PartnerAttach = nameof(PartnerAttach);

    public const string PartnerDetach = nameof(PartnerDetach);

    /// <summary>Partner deleted (no linked client or group, name retyped).</summary>
    public const string PartnerDelete = nameof(PartnerDelete);

    /// <summary>Operation on a VM started from a client page (success as well as failure; the VM also has its own row).</summary>
    public const string ClientOperation = nameof(ClientOperation);

    /// <summary>Catalog operation started from a client page (Semaphore task), or refused by Semaphore.</summary>
    public const string ClientRun = nameof(ClientRun);

    /// <summary>End of a Semaphore task started for a client (success, failure, stop), recorded in the name of the person who started it.</summary>
    public const string ClientRunEnd = nameof(ClientRunEnd);

    /// <summary>Stop requested for a Semaphore task started for a client.</summary>
    public const string ClientRunStop = nameof(ClientRunStop);

    /// <summary>Deployment of a new client started (Semaphore environment, inactive record, deployment task).</summary>
    public const string ClientDeploy = nameof(ClientDeploy);

    /// <summary>Destruction of a client's environment started (Destroy the environment), with its reason.</summary>
    public const string ClientDestroy = nameof(ClientDestroy);

    /// <summary>Record of a client that was never deployed deleted from the registry (no VM or content in its pool), or deletion refused.</summary>
    public const string ClientDelete = nameof(ClientDelete);

    /// <summary>Failed deployment retried (same Semaphore environment, new task), or retry refused.</summary>
    public const string ClientDeployRetry = nameof(ClientDeployRetry);

    /// <summary>Failed deployment abandoned (the wizard's Semaphore environment deleted, record removed, code released), or refused.</summary>
    public const string ClientDeployAbandon = nameof(ClientDeployAbandon);

    /// <summary>Semaphore environment of a client written by the application (created, matched, company name or version updated), or failed.</summary>
    public const string ClientSemaphoreSync = nameof(ClientSemaphoreSync);

    /// <summary>Check of a client started from its page ("Check all", VPN, firewall rules: Semaphore templates), or refused.</summary>
    public const string ClientCheck = nameof(ClientCheck);

    /// <summary>Operation added to the catalog of client operations.</summary>
    public const string ClientCatalogCreate = nameof(ClientCatalogCreate);

    /// <summary>Catalog operation edited (fields before → after), disabled or re-enabled.</summary>
    public const string ClientCatalogUpdate = nameof(ClientCatalogUpdate);

    /// <summary>Health alert ignored (reason, duration, scope, comment).</summary>
    public const string HealthIgnore = nameof(HealthIgnore);

    /// <summary>Health alert back: reactivated by hand, duration elapsed, or lifted because it is getting worse (with the reason).</summary>
    public const string HealthReactivate = nameof(HealthReactivate);

    /// <summary>Safe action done by Health on its own upon detection (report: item, action, result; "auto" in the detail).</summary>
    public const string HealthAutoFix = nameof(HealthAutoFix);

    /// <summary>Vulnerability or package muted: reason, review date.</summary>
    public const string VulnerabilityMute = nameof(VulnerabilityMute);

    /// <summary>Mute lifted by hand: the vulnerability or package counts again.</summary>
    public const string VulnerabilityUnmute = nameof(VulnerabilityUnmute);

    /// <summary>"Run the detection" (Reports › Services › Reading): the reading of all VMs started by hand; the identifier is the job.</summary>
    public const string ServicesDetect = nameof(ServicesDetect);

    /// <summary>Vulnerability scan of a datacenter started by the planner: success and failure.</summary>
    public const string VulnerabilityScan = nameof(VulnerabilityScan);

    /// <summary>Report sent by mail right away by the planner: success and failure.</summary>
    public const string ReportMailSend = nameof(ReportMailSend);

    /// <summary>Docker host connected, edited or forgotten, wilco Docker key created.</summary>
    public const string DockerHost = nameof(DockerHost);

    /// <summary>Action on a Docker stack or container (start, stop, restart, update, delete).</summary>
    public const string DockerAction = nameof(DockerAction);

    /// <summary>compose.yaml and .env of a Docker stack saved.</summary>
    public const string DockerFiles = nameof(DockerFiles);

    /// <summary>Terminal opened in a Docker container.</summary>
    public const string DockerTerminal = nameof(DockerTerminal);

    /// <summary>
    ///     Read command suggested by the AI and run with "Run": on the node, in the VM or the container, with the SSH key
    ///     ("run-readonly"); armed, successful, refused (not in the allowlist) or failed.
    /// </summary>
    public const string AiCommand = nameof(AiCommand);

    /// <summary>
    ///     Free-form command run in a VM or container by the MCP tool run_guest_command (SSH key "guest-run"): command,
    ///     exit code, duration and bounded output in the detail, successful or failed.
    /// </summary>
    public const string GuestCommand = nameof(GuestCommand);

    /// <summary>Application template created, edited (file included), deleted (docs/numeros.md: 1771, 1775, 1773).</summary>
    public const string AppTemplateCreate = nameof(AppTemplateCreate);

    public const string AppTemplateUpdate = nameof(AppTemplateUpdate);
    public const string AppTemplateDelete = nameof(AppTemplateDelete);

    /// <summary>Application installed in a VM from a template: steps, and refusals before launch (1788).</summary>
    public const string AppInstall = nameof(AppInstall);

    /// <summary>Service restarted in a VM ("vm.redemarrer-service" action of the connector catalog): successful or failed.</summary>
    public const string GuestRestartService = nameof(GuestRestartService);

    /// <summary>All actions: those defined here, in filter order, then those of the modules (<see cref="Modules.ModuleCatalog.AuditActions" />).</summary>
    public static IReadOnlyList<string> All => _All.Value;

    private static readonly Lazy<IReadOnlyList<string>> _All = new(() => [.. _BuiltIn!, .. Modules.ModuleCatalog.AuditActions.Select(a => a.Action)]);

    private static readonly IReadOnlyList<string> _BuiltIn =
    [
        Create, Update, Delete, TestConnection, DatacenterTokenBootstrap, Arm, Disarm, AccessDenied, ParameterRefused, Start, Shutdown, Stop, Reboot, Reset, Suspend, Resume,
        SetOnboot, SetStartup, SetAgent, SnapshotCreate, SnapshotRollback, SnapshotDelete, Backup, Restore, BackupDelete, BackupVolumeEdit, BackupFileDownload, BackupFileRestore, Migrate, Relocate, MoveDisk, HaAdd, HaUpdate, HaRemove, StopTask, GuestUnlock, GuestNotes, GuestProtection, GuestTags, GuestPool, GuestNicLink, GuestIoLimit, SetOsType, SetCpuType, SetCpu, RamReclaim, SetBalloon, BalloonNow, PendingRevert, ReplicationRun, ReplicationAdd,
        CloudInitMigrate, CloudInit, CloudInitKey, PersonalSshKey, PbsGarbageCollect, PbsGroupDelete, PbsVerify, PbsChangeOwner, PbsProtect, PbsSnapshotDelete, PbsNotes, PbsPrune, PbsJob, PbsRemote, PbsNamespace, PbsDatastoreCreate, PbsSyncPair, PbsSyncRun, PbsPowerOn, PbsServiceRestart, PbsManagementCard, AptRefresh, RunTool, JobCancel, Console, UpdateConfig, ResizeDisk, AddDisk, RemoveDisk, Cdrom, IsoUpload, IsoDelete, VmCreate,
        IsoRename, IsoMove, IsoCopy, CloudImageDownload, TemplateConvert, GuestPackages, GuestDistUpgrade, GuestDefenderOn, GuestDefenderOff, GuestRestartService, MaintenanceResume,
        UserCreate, UserUpdate, UserDelete, PasswordSet, GroupCreate, GroupUpdate, GroupDelete, GroupMembers, RightGrant, RightRevoke,
        RightRevokeRequest, RightRevokeConfirm, RightRevokeRefuse, RightRevokeExpire, AdminGranted,
        AccessRequest, AccessRequestAccept, AccessRequestRefuse, AccessRequestExpire, LinkedGroupRefresh,
        PasswordReset, PasswordChange, AccountUpdate, ApiTokenCreate, ApiTokenRevoke, ApiTokenScope, ApiTokenMandateGive, ApiTokenMandateWithdraw,
        ApiTokenMandateUse, ApiTokenMandateFall,
        Clone, Destroy, LaboConfigure, LaboCredentials, LaboSettings, LaboEnvironment, LaboTemplateAccess, LaboExtension, LaboRdpBrowser, SettingUpdate, PublicAddressChange, ReverseProxySiteAdd, ReverseProxySiteEdit, ReverseProxySiteRemove, ReverseProxyWriteAccount, ReverseProxyReadAccount, ReverseProxyReadWriteAccount, ReverseProxyWriteRemove,
        IntegrationSettings, IntegrationTest, GatusConfigWrite, ProbeMigrate, DashboardDefault, WallEdit, WallLinkCreate, WallLinkRevoke, TrashRestore, TrashErase, TrashEmpty, TrashPurge,
        RoleCreate, RoleUpdate, RoleDelete, ObjectGroupCreate, ObjectGroupUpdate, ObjectGroupDelete, ObjectGroupPoolChange, ViewAsStart, ViewAsStop, LocalLogin, SignInMethod, SignInTest, AccountPreview, AuditExport, AuditChainResume, AuditChainResumeRequest, VaultRescueCreate, VaultRescueRestore, ConfigurationExport, ConfigurationImport, EmailVerification, TemplateDownload, HelperScript, DockerStackCreate, DockerClean, DockerRevert,
        ProxmoxIdentityCreate, ProxmoxIdentityUpdate, ProxmoxIdentityDelete, ProxmoxIdentityRefuse, ProxmoxIdentityShared, ProxmoxIdentityStop, ProxmoxIdentityPurge, ProxmoxIdentityToken, ProxmoxIdentityRun,
        NodeReboot, NodeShutdown, NodeUpgrade, NodeShell, NodeHostBackup, NodeHostBackupWaived, NodeHostRestore, CephFlag, CephPg, CephPool, CephScrub, CephRepair, CephSetup, CephOsd, CephSites, CephAlign, CephDaemonsRestart, CephCrash, CephEvents, CephPoolCreate, CephMdsCreate, CephFsCreate, CephPoolEdit, CephPoolDestroy, CephFsDestroy, CephCrushRuleCreate, CephCrushRuleEdit, CephCrushRuleDelete, CephCleanup, NodeHaMaintenance, HaPolicy, NodeSshKey, NodeSshScript, NodeSshScriptAuto, NodeGovernor, SubscriptionNag, Firewall, FirewallProfileCreate, FirewallProfileUpdate, FirewallProfileDelete, FirewallProfileApply, FirewallProfileRemove, NodeCertificate, NodeRemove, NodeAdd, NodeSetup, NodeNetwork, NodeNetworkEdit, NodeNetworkApply, NetworkAlign, NicPinning, NodeIperf, RootTwoFactor, StorageAdd, StorageEdit, StorageEnable, StorageDisable, StorageRemove, StoragePurge, StorageDirCreate, Sdn, MaintenanceSchedule, MaintenanceUnschedule, ActionScheduleCreate, ActionScheduleUpdate, ActionScheduleDelete, ActionSchedulePause, ActionScheduleResume, ActionScheduleRun, ReturnDismiss, HaRule, PoolCreate, PoolUpdate, PoolDelete, ReplicationUpdate, ReplicationToggle, ReplicationDelete, BackupJob, BackupJobRun, ClusterOptions, CorosyncLink, CorosyncLinkEdit, CorosyncLinkRemove, HaDisarm, HaArm, HardwareMapping, GuestDeviceAdd, CorosyncRestart, QDeviceSetup, QDeviceRestart, NodeMtu, NodeDiskClean, ZfsDiskReplace, NodeSmartTest, NodeZfsArc, ZfsScrub, ZfsClear, LvmThinMeta, StorageBackupDelete, ProxmoxUserDisable, ProxmoxRealmTfa, NodeAcme, WilcoCertificateImport, WilcoCertificateRegenerate,
        ClientCreate, ClientImport, ClientTakeOver, ClientNetworkDeploy, ClientNetworkPlanRefused, AppPackageAdd, AppPackageVerify, ClientAppInstall, ClientProbesCreate, ClientUpdate, ClientDeactivate, ClientActivate, ClientOperation,
        ClientRun, ClientRunEnd, ClientRunStop, ClientDeploy, ClientDestroy, ClientCatalogCreate, ClientCatalogUpdate,
        ClientDeployRetry, ClientDeployAbandon, ClientDelete, ClientSemaphoreSync, ClientCheck, ClientServerClasses, ClientPortalAccount, ClientPortalAccountRemove, ClientPortalGroup, PartnerCreate, PartnerUpdate, PartnerAttach, PartnerDetach, PartnerDelete, HealthIgnore, HealthReactivate, HealthAutoFix, VulnerabilityMute, VulnerabilityUnmute, ServicesDetect, VulnerabilityScan, ReportMailSend,
        DockerHost, DockerAction, DockerFiles, DockerTerminal, AiCommand, GuestCommand, AppTemplateCreate, AppTemplateUpdate, AppTemplateDelete, AppInstall, DatacenterFingerprintAccept,
        TokenArmingRequest, TokenArmingGrant, TokenArmingRefuse, TokenArmingExpire,
        NodeManagementCard, NodePowerOn, NodePowerCycle, NodeFirmwareUpdate, NodeMajorUpgrade, NodeScreen, NodeManagementCardTest, NodeIpmiCertificate, NodeServiceRestart, LoadCpuTarget, LoadReference, AddNetwork, NetworkEdit, NetworkRemove, ContainerOptions, MountPointAdd, ContainerConvert, EditDisk, DetachDisk, AttachDisk, BootOrder, AddCloudInitDrive, GuestPassword, NotificationSilence, NotificationSilenceEnd, ProxmoxAlertsOn, ProxmoxAlertsOff
    ];

    /// <summary>Audit action matching a lifecycle action.</summary>
    public static string FromPower(PowerAction action) => action.ToString();
}

/// <summary>Types d'entites tracees.</summary>
public static class AuditEntityTypes
{
    public const string Datacenter = nameof(Datacenter);
    public const string VirtualMachine = nameof(VirtualMachine);
    public const string Container = nameof(Container);
    public const string Task = nameof(Task);
    public const string Security = nameof(Security);
    public const string PbsServer = nameof(PbsServer);
    public const string Node = nameof(Node);
    public const string Job = nameof(Job);
    public const string User = nameof(User);
    public const string Group = nameof(Group);
    public const string LaboEnvironment = nameof(LaboEnvironment);
    public const string Setting = nameof(Setting);
    public const string AppTemplate = nameof(AppTemplate);

    /// <summary>Integration (mail, Teams, Odoo…): the identifier is its type.</summary>
    public const string Integration = nameof(Integration);

    /// <summary>Sonde Gatus.</summary>
    public const string Probe = nameof(Probe);

    /// <summary>Dashboard: the identifier is "dashboard/role" (home/DevOps).</summary>
    public const string Dashboard = nameof(Dashboard);

    /// <summary>Role of the Rights page: the identifier is that of the role.</summary>
    public const string Role = nameof(Role);

    /// <summary>Object group (Rights › Objects): the identifier is that of the group.</summary>
    public const string ObjectGroup = nameof(ObjectGroup);

    /// <summary>Hosted clients of the registry: the identifier is the client's code.</summary>
    public const string Client = nameof(Client);

    /// <summary>Partner of the Clients area: the identifier is its code.</summary>
    public const string Partner = nameof(Partner);

    /// <summary>Operation of the catalog of client operations: the identifier is its number.</summary>
    public const string ClientCatalog = nameof(ClientCatalog);

    /// <summary>Network report: device added, tunnel declared or VLAN named (identifier: "appareil/…", "tunnel/…", "vlan/dc/n").</summary>
    public const string Network = nameof(Network);

    /// <summary>Health alert ignored or reactivated: the identifier is its key ("dc/check/object"), or "*/check" everywhere.</summary>
    public const string HealthAlert = nameof(HealthAlert);

    /// <summary>Vulnerability or package muted: the identifier is the number of the mute.</summary>
    public const string VulnerabilityMute = nameof(VulnerabilityMute);

    /// <summary>Pattern alert of the Logs: the identifier is its number.</summary>
    public const string LogAlert = nameof(LogAlert);

    public static readonly IReadOnlyList<string> All =
    [
        Datacenter, VirtualMachine, Container, Task, Security, PbsServer, Node, Job, User, Group, LaboEnvironment, Setting, Integration, Probe, Dashboard, Role, Client,
        ClientCatalog, Network, HealthAlert, VulnerabilityMute, LogAlert, Partner, ObjectGroup, AppTemplate
    ];

    public static string FromGuest(GuestType type) => type == GuestType.Lxc ? Container : VirtualMachine;
}

/// <summary>Grouping of actions by module, for the filters of the audit page.</summary>
public static class AuditModules
{
    /// <summary>Actions per filter module: those defined here, then those declared by the modules (<see cref="Modules.ModuleAuditAction.Filter" />).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Actions => _Actions.Value;

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> _Actions = new(() =>
    {
        var merged = _BuiltIn!.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        foreach (var group in Modules.ModuleCatalog.AuditActions.GroupBy(a => a.Filter, StringComparer.Ordinal))
            merged[group.Key] = [.. merged.GetValueOrDefault(group.Key) ?? [], .. group.Select(a => a.Action)];
        return merged;
    });

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _BuiltIn = new Dictionary<string, IReadOnlyList<string>>
    {
        ["Datacenters"] = [AuditActions.PoolCreate, AuditActions.PoolUpdate, AuditActions.PoolDelete, AuditActions.Create, AuditActions.Update, AuditActions.Delete, AuditActions.TestConnection, AuditActions.DatacenterTokenBootstrap, AuditActions.DatacenterFingerprintAccept, AuditActions.NotificationSilence, AuditActions.NotificationSilenceEnd, AuditActions.ProxmoxAlertsOn, AuditActions.ProxmoxAlertsOff],
        ["Cycle de vie"] =
        [
            AuditActions.Start, AuditActions.Shutdown, AuditActions.Stop, AuditActions.Reboot, AuditActions.Reset,
            AuditActions.Suspend, AuditActions.Resume, AuditActions.SetOnboot, AuditActions.SetStartup, AuditActions.StopTask, AuditActions.Console, AuditActions.VmCreate, AuditActions.HelperScript
        ],
        ["Configuration"] =
            [AuditActions.UpdateConfig, AuditActions.ResizeDisk, AuditActions.AddDisk, AuditActions.RemoveDisk, AuditActions.Cdrom, AuditActions.SetAgent, AuditActions.CloudInit, AuditActions.CloudInitKey, AuditActions.PersonalSshKey, AuditActions.GuestUnlock,
                AuditActions.GuestNotes, AuditActions.GuestProtection, AuditActions.GuestTags, AuditActions.GuestPool, AuditActions.GuestNicLink, AuditActions.GuestDeviceAdd, AuditActions.GuestIoLimit, AuditActions.AddNetwork, AuditActions.NetworkEdit, AuditActions.NetworkRemove, AuditActions.ContainerOptions, AuditActions.MountPointAdd, AuditActions.ContainerConvert, AuditActions.EditDisk, AuditActions.DetachDisk, AuditActions.AttachDisk, AuditActions.BootOrder, AuditActions.AddCloudInitDrive, AuditActions.GuestPassword, AuditActions.GuestPackages, AuditActions.GuestDistUpgrade, AuditActions.GuestDefenderOn, AuditActions.GuestDefenderOff, AuditActions.SetCpuType, AuditActions.SetCpu, AuditActions.RamReclaim, AuditActions.SetBalloon, AuditActions.BalloonNow, AuditActions.ReplicationRun, AuditActions.ReplicationAdd, AuditActions.PendingRevert],
        ["ISO"] = [AuditActions.IsoUpload, AuditActions.IsoDelete, AuditActions.IsoRename, AuditActions.IsoMove, AuditActions.IsoCopy, AuditActions.CloudImageDownload, AuditActions.TemplateConvert, AuditActions.TemplateDownload],
        ["Snapshots"] = [AuditActions.SnapshotCreate, AuditActions.SnapshotRollback, AuditActions.SnapshotDelete],
        ["Sauvegardes"] = [AuditActions.Backup, AuditActions.Restore, AuditActions.BackupDelete, AuditActions.BackupVolumeEdit, AuditActions.StorageBackupDelete, AuditActions.BackupFileDownload, AuditActions.BackupFileRestore, AuditActions.BackupJob, AuditActions.BackupJobRun],
        ["Migration & HA"] = [AuditActions.Migrate, AuditActions.Relocate, AuditActions.MoveDisk, AuditActions.HaAdd, AuditActions.HaUpdate, AuditActions.HaRemove, AuditActions.HaRule, AuditActions.ReplicationUpdate, AuditActions.ReplicationToggle, AuditActions.ReplicationDelete],
        ["Outils"] = [AuditActions.AiCommand, AuditActions.GuestCommand, AuditActions.AppTemplateCreate, AuditActions.AppTemplateUpdate, AuditActions.AppTemplateDelete, AuditActions.AppInstall, AuditActions.GuestRestartService, AuditActions.RunTool, AuditActions.JobCancel, AuditActions.SetOsType, AuditActions.CloudInitMigrate, AuditActions.AptRefresh],
        ["Maintenance des nœuds"] =
        [
            AuditActions.NodeReboot, AuditActions.NodeShutdown, AuditActions.NodeUpgrade, AuditActions.NodeShell, AuditActions.CephFlag, AuditActions.CephPg, AuditActions.CephPool, AuditActions.CephScrub, AuditActions.CephRepair, AuditActions.CephSetup,
            AuditActions.CephOsd, AuditActions.CephSites, AuditActions.CephAlign, AuditActions.CephDaemonsRestart, AuditActions.CephCrash, AuditActions.CephEvents,
            AuditActions.CephPoolCreate, AuditActions.CephMdsCreate, AuditActions.CephFsCreate, AuditActions.CephPoolEdit, AuditActions.CephPoolDestroy, AuditActions.CephFsDestroy, AuditActions.CephCrushRuleCreate, AuditActions.CephCrushRuleEdit, AuditActions.CephCrushRuleDelete, AuditActions.CephCleanup, AuditActions.NodeHaMaintenance,
            AuditActions.HaPolicy, AuditActions.NodeSshKey, AuditActions.NodeSshScript, AuditActions.NodeSshScriptAuto, AuditActions.NodeGovernor, AuditActions.SubscriptionNag,
            AuditActions.NodeCertificate, AuditActions.NodeAcme, AuditActions.WilcoCertificateImport, AuditActions.WilcoCertificateRegenerate, AuditActions.NodeRemove, AuditActions.NodeAdd, AuditActions.MaintenanceSchedule, AuditActions.MaintenanceUnschedule, AuditActions.ActionScheduleCreate, AuditActions.ActionScheduleUpdate,
            AuditActions.ActionScheduleDelete, AuditActions.ActionSchedulePause, AuditActions.ActionScheduleResume, AuditActions.ActionScheduleRun, AuditActions.ReturnDismiss,
            AuditActions.NodeHostBackup, AuditActions.NodeHostBackupWaived, AuditActions.NodeHostRestore, AuditActions.NodeSetup, AuditActions.NodeNetwork, AuditActions.NodeNetworkEdit, AuditActions.NodeNetworkApply, AuditActions.NetworkAlign, AuditActions.NicPinning, AuditActions.NodeIperf,
            AuditActions.NodeMtu, AuditActions.NodeDiskClean, AuditActions.ZfsDiskReplace, AuditActions.NodeSmartTest, AuditActions.NodeZfsArc,
            AuditActions.RootTwoFactor, AuditActions.NodeManagementCard, AuditActions.NodePowerOn, AuditActions.NodePowerCycle, AuditActions.NodeFirmwareUpdate, AuditActions.NodeMajorUpgrade, AuditActions.NodeScreen, AuditActions.NodeManagementCardTest, AuditActions.NodeIpmiCertificate, AuditActions.NodeServiceRestart, AuditActions.MaintenanceResume
        ],
        // Cluster configuration from the datacenter page: firewall, SDN, shared storages, options (migration, bandwidth).
        ["Cluster"] = [AuditActions.Firewall, AuditActions.FirewallProfileCreate, AuditActions.FirewallProfileUpdate, AuditActions.FirewallProfileDelete, AuditActions.FirewallProfileApply, AuditActions.FirewallProfileRemove, AuditActions.Sdn, AuditActions.StorageAdd, AuditActions.StorageEdit, AuditActions.StorageEnable, AuditActions.StorageDisable, AuditActions.StorageRemove, AuditActions.StoragePurge, AuditActions.StorageDirCreate, AuditActions.ClusterOptions, AuditActions.CorosyncLink, AuditActions.CorosyncLinkEdit, AuditActions.CorosyncLinkRemove, AuditActions.HaDisarm, AuditActions.HaArm, AuditActions.HardwareMapping, AuditActions.CorosyncRestart, AuditActions.QDeviceSetup, AuditActions.QDeviceRestart, AuditActions.ZfsScrub, AuditActions.ZfsClear, AuditActions.LvmThinMeta, AuditActions.ProxmoxUserDisable, AuditActions.ProxmoxRealmTfa,
            AuditActions.ProxmoxIdentityCreate, AuditActions.ProxmoxIdentityUpdate, AuditActions.ProxmoxIdentityDelete, AuditActions.ProxmoxIdentityRefuse,
            AuditActions.ProxmoxIdentityShared, AuditActions.ProxmoxIdentityStop, AuditActions.ProxmoxIdentityPurge, AuditActions.ProxmoxIdentityToken,
            AuditActions.ProxmoxIdentityRun],
        ["PBS"] =
        [
            AuditActions.PbsGarbageCollect, AuditActions.PbsVerify, AuditActions.PbsGroupDelete, AuditActions.PbsChangeOwner, AuditActions.PbsProtect,
            AuditActions.PbsSnapshotDelete, AuditActions.PbsNotes, AuditActions.PbsPrune, AuditActions.PbsJob, AuditActions.PbsRemote, AuditActions.PbsNamespace, AuditActions.PbsDatastoreCreate, AuditActions.PbsSyncPair, AuditActions.PbsSyncRun, AuditActions.PbsPowerOn, AuditActions.PbsServiceRestart, AuditActions.PbsManagementCard
        ],
        ["Docker"] = [AuditActions.DockerHost, AuditActions.DockerAction, AuditActions.DockerFiles, AuditActions.DockerTerminal, AuditActions.DockerStackCreate, AuditActions.DockerClean, AuditActions.DockerRevert],
        ["Sécurité"] =
        [
            AuditActions.Arm, AuditActions.Disarm, AuditActions.AccessDenied, AuditActions.ParameterRefused, AuditActions.TokenArmingRequest, AuditActions.TokenArmingGrant,
            AuditActions.TokenArmingRefuse, AuditActions.TokenArmingExpire, AuditActions.AuditExport, AuditActions.AuditChainResume, AuditActions.AuditChainResumeRequest, AuditActions.VaultRescueCreate, AuditActions.VaultRescueRestore, AuditActions.ConfigurationExport, AuditActions.ConfigurationImport
        ],
        ["Labo"] =
        [
            AuditActions.LaboEnvironment, AuditActions.Clone, AuditActions.Destroy, AuditActions.LaboConfigure, AuditActions.LaboCredentials,
            AuditActions.LaboSettings, AuditActions.LaboTemplateAccess, AuditActions.LaboExtension, AuditActions.LaboRdpBrowser
        ],
        ["Droits"] =
        [
            AuditActions.UserCreate, AuditActions.UserUpdate, AuditActions.UserDelete, AuditActions.PasswordSet, AuditActions.GroupCreate,
            AuditActions.GroupUpdate, AuditActions.GroupDelete, AuditActions.GroupMembers, AuditActions.RightGrant, AuditActions.RightRevoke,
            AuditActions.RightRevokeRequest, AuditActions.RightRevokeConfirm, AuditActions.RightRevokeRefuse, AuditActions.RightRevokeExpire,
            AuditActions.AdminGranted, AuditActions.AccessRequest, AuditActions.AccessRequestAccept, AuditActions.AccessRequestRefuse,
            AuditActions.AccessRequestExpire, AuditActions.LinkedGroupRefresh,
            AuditActions.PasswordReset, AuditActions.PasswordChange, AuditActions.AccountUpdate, AuditActions.ApiTokenCreate, AuditActions.ApiTokenRevoke, AuditActions.ApiTokenScope, AuditActions.ApiTokenMandateGive,
            AuditActions.ApiTokenMandateWithdraw, AuditActions.ApiTokenMandateUse, AuditActions.ApiTokenMandateFall, AuditActions.RoleCreate, AuditActions.RoleUpdate,
            AuditActions.RoleDelete, AuditActions.ObjectGroupCreate, AuditActions.ObjectGroupUpdate, AuditActions.ObjectGroupDelete,
            AuditActions.ObjectGroupPoolChange, AuditActions.ViewAsStart, AuditActions.ViewAsStop, AuditActions.LocalLogin, AuditActions.AccountPreview,
            AuditActions.EmailVerification
        ],
        ["Paramètres"] = [AuditActions.TrashRestore, AuditActions.TrashErase, AuditActions.TrashEmpty, AuditActions.TrashPurge, AuditActions.SettingUpdate, AuditActions.PublicAddressChange, AuditActions.SignInMethod, AuditActions.SignInTest, AuditActions.ReportMailSend, AuditActions.LoadCpuTarget, AuditActions.LoadReference],
        ["Santé"] = [AuditActions.HealthIgnore, AuditActions.HealthReactivate, AuditActions.HealthAutoFix],
        ["Failles"] = [AuditActions.VulnerabilityMute, AuditActions.VulnerabilityUnmute, AuditActions.VulnerabilityScan],
        ["Services"] = [AuditActions.ServicesDetect],
        ["Intégrations"] = [AuditActions.IntegrationSettings, AuditActions.IntegrationTest, AuditActions.GatusConfigWrite, AuditActions.ProbeMigrate, AuditActions.ReverseProxySiteAdd, AuditActions.ReverseProxySiteEdit,
            AuditActions.ReverseProxySiteRemove, AuditActions.ReverseProxyWriteAccount, AuditActions.ReverseProxyReadAccount,
            AuditActions.ReverseProxyReadWriteAccount, AuditActions.ReverseProxyWriteRemove],
        ["Tableaux de bord"] = [AuditActions.DashboardDefault, AuditActions.WallEdit, AuditActions.WallLinkCreate, AuditActions.WallLinkRevoke],
        ["Clients"] =
        [
            AuditActions.ClientCreate, AuditActions.ClientImport, AuditActions.ClientTakeOver, AuditActions.ClientNetworkDeploy, AuditActions.ClientNetworkPlanRefused, AuditActions.AppPackageAdd, AuditActions.AppPackageVerify, AuditActions.ClientAppInstall, AuditActions.ClientProbesCreate, AuditActions.ClientUpdate, AuditActions.ClientDeactivate, AuditActions.ClientActivate,
            AuditActions.ClientOperation, AuditActions.ClientRun, AuditActions.ClientRunEnd, AuditActions.ClientRunStop, AuditActions.ClientDeploy,
            AuditActions.ClientDestroy, AuditActions.ClientCatalogCreate, AuditActions.ClientCatalogUpdate, AuditActions.ClientDeployRetry,
            AuditActions.ClientDeployAbandon, AuditActions.ClientDelete, AuditActions.ClientSemaphoreSync, AuditActions.ClientCheck, AuditActions.ClientServerClasses,
            AuditActions.ClientPortalAccount, AuditActions.ClientPortalAccountRemove, AuditActions.ClientPortalGroup,
            AuditActions.PartnerCreate, AuditActions.PartnerUpdate, AuditActions.PartnerAttach, AuditActions.PartnerDetach,
            AuditActions.PartnerDelete
        ]
    };

    public static IReadOnlyList<string> Names { get; } = [.. Actions.Keys];

    /// <summary>Displayed name of a module in the person's language (the French name remains the identifier of the filters).</summary>
    public static string Label(string module) =>
        Entities.Localization.Text.T(Entities.Localization.Text.English.ContainsKey(module + "@@module") ? module + "@@module" : module);
}

/// <summary>Origin of a log entry: the screen, an API token, the MCP tool, or the system (background processing).</summary>
public static class AuditOrigins
{
    public const string Ui = "ui";
    public const string Token = "token";
    public const string Mcp = "mcp";
    public const string System = "system";

    public static readonly IReadOnlyList<string> All = [Ui, Token, Mcp, System];
}
