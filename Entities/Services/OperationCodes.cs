using System.Globalization;
using System.Reflection;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Code of an operation (docs/numeros.md): the object (2 digits) then the function (family and action, 2 digits). E.g. 11 13: a
///     VM rebooted.
/// </summary>
/// <summary>Actions on a Gatus probe (object 99) without an audit action of their own: pause and resume.</summary>
public static class ProbeCodes
{
    public const int Pause = 77;
    public const int Resume = 78;
}

/// <summary>Actions on a Logs pattern alert (object 96) without an audit action of their own: pause and resume.</summary>
public static class LogAlertCodes
{
    public const int Pause = 77;
    public const int Resume = 78;
}

public readonly record struct OperationCode(int Object, int Function)
{
    /// <summary>The first 4 digits of the number ("1113").</summary>
    public override string ToString() => $"{Object:00}{Function:00}";
}

/// <summary>Objects of operations (docs/numeros.md, "Objects"): a code is never reused or changed.</summary>
public static class OperationObjects
{
    public const int Vm = 11;
    public const int Lxc = 12;
    public const int DockerContainer = 13;
    public const int Template = 14;
    public const int DockerStack = 15;
    public const int DockerHost = 16;
    public const int AppTemplate = 17;
    public const int Datacenter = 21;
    public const int Cluster = 22;
    public const int Host = 23;
    public const int Pbs = 31;
    public const int Ceph = 32;
    public const int Storage = 33;
    public const int Iso = 34;
    public const int Sdn = 41;
    public const int Firewall = 42;
    public const int Switch = 43;
    public const int OtherActive = 44;
    public const int Client = 51;
    public const int ClientCatalog = 52;
    public const int LaboEnvironment = 53;
    public const int LaboModel = 54;
    public const int Partner = 55;
    public const int Account = 91;
    public const int Group = 92;
    public const int Role = 93;
    public const int Setting = 94;
    public const int Integration = 95;
    public const int Health = 96;
    public const int Services = 97;
    public const int Vulnerability = 98;
    public const int Probe = 99;
}

/// <summary>
///     Code catalog (docs/numeros.md): each audited action receives the object and function of its operation, each job those of its
///     tool. Pure core; <c>OperationCodesTests</c> checks that no audited action is missing one.
/// </summary>
public static class OperationCodes
{
    /// <summary>Objects of the catalog (<see cref="OperationObjects" />).</summary>
    private static readonly HashSet<int> _Objects =
    [
        .. typeof(OperationObjects).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (int)f.GetRawConstantValue()!)
    ];

    /// <summary>
    ///     True if <paramref name="code" /> is a code of the catalog: 4 digits, known object (docs/numeros.md, "Objects"), function from
    ///     11 to 99; a passkey scope signs no other.
    /// </summary>
    public static bool IsKnown(string? code) =>
        code is { Length: 4 } && code.All(char.IsAsciiDigit)
        && _Objects.Contains(int.Parse(code[..2], CultureInfo.InvariantCulture))
        && int.Parse(code[2..], CultureInfo.InvariantCulture) is >= 11 and <= 99;

    /// <summary>Update of a connector of a prod requested for its next window: "update" on the datacenter (2181).</summary>
    public static readonly OperationCode ConnectorUpdate = new(OperationObjects.Datacenter, 81);

    /// <summary>Core signing key changed: "modify" on the datacenter (2175), refusals included.</summary>
    public static readonly OperationCode CoreKeyRenew = new(OperationObjects.Datacenter, 75);

    /// <summary>Run a tool (job without its own code), on the datacenter.</summary>
    public static readonly OperationCode RunTool = new(OperationObjects.Datacenter, 97);

    /// <summary>Maintenance of a node or of the cluster started right away: "run a tool" on the host (2397), like the other tools.</summary>
    public static readonly OperationCode MaintenanceNow = new(OperationObjects.Host, 97);

    /// <summary>Physical cards pinned then node rebooted, one at a time ("Align names").</summary>
    public static readonly OperationCode NicPinning = new(OperationObjects.Host, 59);

    /// <summary>Maintenance started at its scheduled time: "schedule a maintenance" (2387).</summary>
    public static readonly OperationCode MaintenanceScheduled = new(OperationObjects.Host, 87);

    /// <summary>Firmwares of an empty host updated by its card (2352); "Empty then update" is a node maintenance (<see cref="MaintenanceNow" />).</summary>
    public static readonly OperationCode FirmwareUpdate = new(OperationObjects.Host, 52);

    /// <summary>Major version upgrade of a node (Proxmox VE 8 → 9): node maintenance, under "upgrade version" (2347).</summary>
    public static readonly OperationCode NodeMajorUpgrade = new(OperationObjects.Host, 47);

    /// <summary>Major version upgrade of a Debian VM (1147); in bulk: 97.</summary>
    public static readonly OperationCode GuestDistUpgrade = new(OperationObjects.Vm, 47);

    /// <summary>Lab actions on an environment: its job and audit entries carry the action's code.</summary>
    public static class LaboGestures
    {
        public static readonly OperationCode Create = new(OperationObjects.LaboEnvironment, 71);
        public static readonly OperationCode Snapshot = new(OperationObjects.LaboEnvironment, 41);
        public static readonly OperationCode Rollback = new(OperationObjects.LaboEnvironment, 42);
        public static readonly OperationCode SnapshotDelete = new(OperationObjects.LaboEnvironment, 43);
        public static readonly OperationCode Delete = new(OperationObjects.LaboEnvironment, 73);
        public static readonly OperationCode Configure = new(OperationObjects.LaboEnvironment, 51);
        public static readonly OperationCode Shutdown = new(OperationObjects.LaboEnvironment, 12);

        /// <summary>"Not tonight": skips tonight's shutdown (5354).</summary>
        public static readonly OperationCode SkipShutdown = new(OperationObjects.LaboEnvironment, 54);

        /// <summary>Environment note (why, ticket) modified on the page (5375).</summary>
        public static readonly OperationCode Note = new(OperationObjects.LaboEnvironment, 75);
    }

    /// <summary>
    ///     Docker host (docs/numeros.md): connect (1671), modify the connection (1675), forget it (1673), install the key through the
    ///     guest agent (1654), read only (1655), remove write access (1657), test it (1693); 1652 (key installed with the account
    ///     password) removed, kept for the audit; live logs (1391, 1591).
    /// </summary>
    public static class DockerHostGestures
    {
        public static readonly OperationCode Connect = new(OperationObjects.DockerHost, 71);
        public static readonly OperationCode Update = new(OperationObjects.DockerHost, 75);
        public static readonly OperationCode Forget = new(OperationObjects.DockerHost, 73);

        /// <summary>Key installed with the account password (1652): removed, kept to read the audit, never reused.</summary>
        public static readonly OperationCode InstallKey = new(OperationObjects.DockerHost, 52);

        /// <summary>"Connect automatically (guest agent)": the manual command run in the VM by the QEMU agent (1654).</summary>
        public static readonly OperationCode InstallKeyAgent = new(OperationObjects.DockerHost, 54);

        /// <summary>Read-only "Connect" through the guest agent: fixed read script, restricted key, sudo rule; outside the docker group (1655).</summary>
        public static readonly OperationCode ConnectRead = new(OperationObjects.DockerHost, 55);

        /// <summary>"Remove write access" through the guest agent: account removed from the docker group, then read only installed (1657).</summary>
        public static readonly OperationCode RemoveWrite = new(OperationObjects.DockerHost, 57);

        /// <summary>Code of an installation by the agent: read only (1655), read and write (1654, as before), removal of write access (1657).</summary>
        public static OperationCode ByAgent(DockerAccessStep step) => step switch
        {
            DockerAccessStep.Read => ConnectRead,
            DockerAccessStep.RemoveWrite => RemoveWrite,
            _ => InstallKeyAgent
        };

        /// <summary>"Test" the saved connection (1693).</summary>
        public static readonly OperationCode Test = new(OperationObjects.DockerHost, 93);

        /// <summary>Live logs of a container (1391) or a stack (1591).</summary>
        public static OperationCode Logs(bool stack) => new(stack ? OperationObjects.DockerStack : OperationObjects.DockerContainer, 91);

        /// <summary>Saving a connection: a new one is connected, an existing one modified.</summary>
        public static OperationCode Save(bool existing) => existing ? Update : Connect;
    }

    private static readonly Dictionary<string, OperationCode> _Actions = new(StringComparer.Ordinal)
    {
        // Machines: VM by default, LXC container according to the entity type (ForAudit).
        [AuditActions.Start] = Vm(11),
        [AuditActions.Shutdown] = Vm(12),
        [AuditActions.Reboot] = Vm(13),
        [AuditActions.Stop] = Vm(14),
        [AuditActions.Reset] = Vm(15),
        [AuditActions.Suspend] = Vm(16),
        [AuditActions.Resume] = Vm(17),
        [AuditActions.SetOnboot] = Vm(18),
        [AuditActions.SetStartup] = Vm(18),
        [AuditActions.Migrate] = Vm(21),
        [AuditActions.Relocate] = Vm(20),
        [AuditActions.MoveDisk] = Vm(22),
        [AuditActions.HaAdd] = Vm(23),
        [AuditActions.HaUpdate] = Vm(24),
        [AuditActions.HaRemove] = Vm(25),
        [AuditActions.Backup] = Vm(31),
        [AuditActions.Restore] = Vm(32),
        [AuditActions.BackupDelete] = Vm(37),
        [AuditActions.BackupFileDownload] = Vm(30),
        [AuditActions.BackupFileRestore] = Vm(32),
        [AuditActions.SnapshotCreate] = Vm(41),
        [AuditActions.SnapshotRollback] = Vm(42),
        [AuditActions.SnapshotDelete] = Vm(43),
        [AuditActions.UpdateConfig] = Vm(51),
        [AuditActions.SetAgent] = Vm(52),
        [AuditActions.SetOsType] = Vm(53),
        [AuditActions.SetCpuType] = Vm(59),
        [AuditActions.SetCpu] = Vm(85),
        [AuditActions.RamReclaim] = Vm(86),
        [AuditActions.SetBalloon] = Vm(65),
        [AuditActions.BalloonNow] = Vm(66),
        [AuditActions.ReplicationRun] = Vm(67),
        [AuditActions.ReplicationAdd] = Vm(82),
        [AuditActions.ReplicationUpdate] = Vm(87),
        [AuditActions.ReplicationToggle] = Vm(88),
        [AuditActions.ReplicationDelete] = Vm(89),
        [AuditActions.PendingRevert] = Vm(50),
        [AuditActions.CloudInit] = Vm(54),
        [AuditActions.CloudInitKey] = Vm(55),
        [AuditActions.PersonalSshKey] = Vm(76),
        [AuditActions.CloudInitMigrate] = Vm(56),
        [AuditActions.GuestUnlock] = Vm(57),
        [AuditActions.GuestPackages] = Vm(81),
        [AuditActions.GuestDefenderOn] = Vm(77),
        [AuditActions.GuestDefenderOff] = Vm(78),
        [AuditActions.GuestNotes] = Vm(58),
        [AuditActions.GuestProtection] = Vm(39),
        [AuditActions.GuestTags] = Vm(60),
        [AuditActions.GuestPool] = Vm(61),
        [AuditActions.GuestNicLink] = Vm(68),
        [AuditActions.GuestIoLimit] = Vm(84),
        [AuditActions.ResizeDisk] = Vm(62),
        [AuditActions.AddDisk] = Vm(63),
        [AuditActions.RemoveDisk] = Vm(80),
        [AuditActions.AddNetwork] = Vm(70),
        [AuditActions.NetworkEdit] = Vm(79),
        [AuditActions.NetworkRemove] = Vm(83),
        [AuditActions.ContainerOptions] = Vm(44),
        [AuditActions.MountPointAdd] = Vm(45),
        [AuditActions.ContainerConvert] = Vm(46),
        [AuditActions.EditDisk] = Vm(93),
        [AuditActions.DetachDisk] = Vm(94),
        [AuditActions.AttachDisk] = Vm(95),
        [AuditActions.BootOrder] = Vm(96),
        [AuditActions.AddCloudInitDrive] = Vm(98),
        [AuditActions.GuestPassword] = Vm(75),
        [AuditActions.Cdrom] = Vm(64),
        [AuditActions.VmCreate] = Vm(71),
        [AuditActions.Clone] = Vm(72),
        [AuditActions.Destroy] = Vm(73),
        [AuditActions.TemplateConvert] = Vm(74),
        [AuditActions.Console] = Vm(91),
        [AuditActions.DockerAction] = new(OperationObjects.DockerContainer, 11),
        [AuditActions.DockerTerminal] = new(OperationObjects.DockerContainer, 92),
        // "Run" a read command suggested by the AI: in VM 1190, container 1290, on the host 2390.
        [AuditActions.AiCommand] = Vm(90),
        [AuditActions.GuestCommand] = Vm(92),
        [AuditActions.AppTemplateCreate] = new(OperationObjects.AppTemplate, 71),
        [AuditActions.AppTemplateUpdate] = new(OperationObjects.AppTemplate, 75),
        [AuditActions.AppTemplateDelete] = new(OperationObjects.AppTemplate, 73),
        [AuditActions.AppInstall] = new(OperationObjects.AppTemplate, 88),
        // Restart a service in the VM (catalog action): Power family, action 9.
        [AuditActions.GuestRestartService] = Vm(19),
        [AuditActions.DockerFiles] = new(OperationObjects.DockerStack, 51),
        [AuditActions.DockerStackCreate] = new(OperationObjects.DockerStack, 71),
        [AuditActions.DockerHost] = new(OperationObjects.DockerHost, 71),
        [AuditActions.DockerClean] = new(OperationObjects.DockerHost, 37),
        [AuditActions.DockerRevert] = new(OperationObjects.DockerStack, 42),

        // Infrastructure: datacenter by default, PBS server according to the entity type or the endpoint (ForAudit).
        [AuditActions.Create] = Dc(71),
        [AuditActions.Update] = Dc(75),
        [AuditActions.Delete] = Dc(73),
        [AuditActions.TestConnection] = Dc(93),
        // Token created by wilco with a root account ("New datacenter" wizard).
        [AuditActions.DatacenterTokenBootstrap] = Dc(76),
        [AuditActions.Arm] = Dc(94),
        [AuditActions.Disarm] = Dc(95),
        [AuditActions.TokenArmingRequest] = Dc(51),
        [AuditActions.TokenArmingGrant] = Dc(52),
        [AuditActions.TokenArmingRefuse] = Dc(53),
        [AuditActions.TokenArmingExpire] = Dc(54),
        [AuditActions.AccessDenied] = Dc(96),
        [AuditActions.ParameterRefused] = Dc(92),
        [AuditActions.RunTool] = RunTool,
        [AuditActions.JobCancel] = Dc(98),
        [AuditActions.StopTask] = Dc(99),
        [AuditActions.BackupJob] = Dc(33),
        [AuditActions.BackupJobRun] = Dc(31),
        [AuditActions.HaRule] = new(OperationObjects.Cluster, 26),
        [AuditActions.HaPolicy] = new(OperationObjects.Cluster, 27),
        [AuditActions.PoolCreate] = new(OperationObjects.Cluster, 71),
        [AuditActions.PoolUpdate] = new(OperationObjects.Cluster, 75),
        [AuditActions.PoolDelete] = new(OperationObjects.Cluster, 73),
        [AuditActions.ClusterOptions] = new(OperationObjects.Cluster, 51),
        [AuditActions.NodeShutdown] = Host(12),
        [AuditActions.NodeReboot] = Host(13),
        [AuditActions.NodeHaMaintenance] = Host(28),
        [AuditActions.ReturnDismiss] = Host(29),
        [AuditActions.NodeAdd] = Host(71),
        [AuditActions.NodeSetup] = Host(52),
        [AuditActions.NodeNetwork] = Host(56),
        [AuditActions.NodeNetworkEdit] = Host(62),
        [AuditActions.NodeNetworkApply] = Host(63),
        [AuditActions.HardwareMapping] = new(OperationObjects.Cluster, 61),
        [AuditActions.GuestDeviceAdd] = Vm(40),
        [AuditActions.NetworkAlign] = Host(57),
        [AuditActions.NicPinning] = Host(59),
        [AuditActions.NodeIperf] = Host(93),
        [AuditActions.RootTwoFactor] = new(OperationObjects.Cluster, 52),
        [AuditActions.CorosyncLink] = new(OperationObjects.Cluster, 53),
        [AuditActions.CorosyncLinkEdit] = new(OperationObjects.Cluster, 58),
        [AuditActions.CorosyncLinkRemove] = new(OperationObjects.Cluster, 59),
        [AuditActions.HaDisarm] = new(OperationObjects.Cluster, 24),
        [AuditActions.HaArm] = new(OperationObjects.Cluster, 25),
        [AuditActions.CorosyncRestart] = new(OperationObjects.Cluster, 54),
        [AuditActions.QDeviceSetup] = new(OperationObjects.Cluster, 55),
        [AuditActions.QDeviceRestart] = new(OperationObjects.Cluster, 56),
        [AuditActions.NodeMtu] = Host(50),
        [AuditActions.NodeDiskClean] = Host(60),
        [AuditActions.ZfsDiskReplace] = Host(69),
        [AuditActions.NodeSmartTest] = Host(95),
        [AuditActions.NodeZfsArc] = Host(64),
        [AuditActions.ZfsScrub] = new(OperationObjects.Storage, 34),
        [AuditActions.ZfsClear] = new(OperationObjects.Storage, 36),
        [AuditActions.LvmThinMeta] = new(OperationObjects.Storage, 62),
        [AuditActions.StorageBackupDelete] = new(OperationObjects.Storage, 37),
        [AuditActions.BackupVolumeEdit] = new(OperationObjects.Storage, 39),
        [AuditActions.ProxmoxUserDisable] = new(OperationObjects.Cluster, 78),
        [AuditActions.ProxmoxIdentityCreate] = Dc(61),
        [AuditActions.ProxmoxIdentityUpdate] = Dc(62),
        [AuditActions.ProxmoxIdentityDelete] = Dc(63),
        [AuditActions.ProxmoxIdentityRefuse] = Dc(64),
        [AuditActions.ProxmoxIdentityShared] = Dc(65),
        [AuditActions.ProxmoxIdentityStop] = Dc(66),
        [AuditActions.ProxmoxIdentityPurge] = Dc(67),
        [AuditActions.ProxmoxIdentityToken] = Dc(68),
        [AuditActions.ProxmoxIdentityRun] = Dc(69),
        [AuditActions.ProxmoxRealmTfa] = new(OperationObjects.Cluster, 57),
        [AuditActions.NodeRemove] = Host(73),
        [AuditActions.NodeUpgrade] = Host(81),
        [AuditActions.NodeShell] = Host(92),
        [AuditActions.NodeHostBackup] = Host(31),
        [AuditActions.NodeHostBackupWaived] = Host(30),
        [AuditActions.NodeHostRestore] = Host(32),
        [AuditActions.NodePowerOn] = Host(11),
        [AuditActions.NodePowerCycle] = Host(15),
        [AuditActions.NodeManagementCard] = Host(51),
        [AuditActions.NodeFirmwareUpdate] = Host(52),
        [AuditActions.NodeMajorUpgrade] = Host(47),
        [AuditActions.GuestDistUpgrade] = Vm(47),
        [AuditActions.NodeScreen] = Host(91),
        [AuditActions.NodeManagementCardTest] = Host(94),
        [AuditActions.NodeIpmiCertificate] = Host(54),
        [AuditActions.NodeServiceRestart] = Host(61),
        [AuditActions.LoadCpuTarget] = Host(53),
        [AuditActions.LoadReference] = Dc(55),
        [AuditActions.NotificationSilence] = Dc(57),
        [AuditActions.NotificationSilenceEnd] = Dc(58),
        [AuditActions.ProxmoxAlertsOn] = Dc(77),
        [AuditActions.ProxmoxAlertsOff] = Dc(78),
        [AuditActions.AptRefresh] = Host(82),
        [AuditActions.NodeSshScript] = Host(83),
        [AuditActions.NodeSshScriptAuto] = Host(88),
        [AuditActions.NodeGovernor] = Host(84),
        [AuditActions.SubscriptionNag] = Host(85),
        [AuditActions.NodeCertificate] = Host(86),
        [AuditActions.NodeAcme] = Host(55),
        [AuditActions.DatacenterFingerprintAccept] = Dc(56),
        [AuditActions.WilcoCertificateImport] = Setting(76),
        [AuditActions.WilcoCertificateRegenerate] = Setting(86),
        [AuditActions.MaintenanceSchedule] = Host(87),
        [AuditActions.MaintenanceUnschedule] = Host(87),
        [AuditActions.ActionScheduleCreate] = Dc(81),
        [AuditActions.ActionScheduleUpdate] = Dc(82),
        [AuditActions.ActionScheduleDelete] = Dc(83),
        [AuditActions.ActionSchedulePause] = Dc(84),
        [AuditActions.ActionScheduleRun] = Dc(85),
        [AuditActions.ActionScheduleResume] = Dc(86),
        [AuditActions.MaintenanceResume] = Host(58),

        // Storage, backup and network.
        [AuditActions.PbsVerify] = Pbs(34),
        [AuditActions.PbsPrune] = Pbs(35),
        [AuditActions.PbsGarbageCollect] = Pbs(36),
        [AuditActions.PbsSnapshotDelete] = Pbs(37),
        [AuditActions.PbsGroupDelete] = Pbs(38),
        [AuditActions.PbsProtect] = Pbs(39),
        [AuditActions.PbsNotes] = Pbs(51),
        [AuditActions.PbsChangeOwner] = Pbs(52),
        [AuditActions.PbsSyncRun] = Pbs(89),
        [AuditActions.PbsJob] = Pbs(33),
        [AuditActions.PbsRemote] = Pbs(56),
        [AuditActions.PbsNamespace] = Pbs(57),
        [AuditActions.PbsDatastoreCreate] = Pbs(58),
        [AuditActions.PbsSyncPair] = Pbs(59),
        [AuditActions.PbsPowerOn] = Pbs(11),
        [AuditActions.PbsServiceRestart] = Pbs(54),
        [AuditActions.PbsManagementCard] = Pbs(55),
        [AuditActions.CephFlag] = new(OperationObjects.Ceph, 51),
        [AuditActions.CephPg] = new(OperationObjects.Ceph, 52),
        [AuditActions.CephSites] = new(OperationObjects.Ceph, 53),
        [AuditActions.CephPool] = new(OperationObjects.Ceph, 54),
        [AuditActions.CephScrub] = new(OperationObjects.Ceph, 55),
        [AuditActions.CephRepair] = new(OperationObjects.Ceph, 56),
        [AuditActions.CephAlign] = new(OperationObjects.Ceph, 81),
        [AuditActions.CephDaemonsRestart] = new(OperationObjects.Ceph, 13),
        [AuditActions.CephPoolCreate] = new(OperationObjects.Ceph, 57),
        [AuditActions.CephMdsCreate] = new(OperationObjects.Ceph, 58),
        [AuditActions.CephFsCreate] = new(OperationObjects.Ceph, 59),
        [AuditActions.CephPoolEdit] = new(OperationObjects.Ceph, 75),
        [AuditActions.CephPoolDestroy] = new(OperationObjects.Ceph, 73),
        [AuditActions.CephFsDestroy] = new(OperationObjects.Ceph, 74),
        [AuditActions.CephCrushRuleCreate] = new(OperationObjects.Ceph, 76),
        [AuditActions.CephCrushRuleEdit] = new(OperationObjects.Ceph, 77),
        [AuditActions.CephCrushRuleDelete] = new(OperationObjects.Ceph, 78),
        [AuditActions.CephCleanup] = new(OperationObjects.Ceph, 93),
        [AuditActions.CephCrash] = new(OperationObjects.Ceph, 91),
        [AuditActions.CephEvents] = new(OperationObjects.Ceph, 92),
        [AuditActions.CephOsd] = new(OperationObjects.Ceph, 61),
        [AuditActions.CephSetup] = new(OperationObjects.Ceph, 71),
        [AuditActions.StorageAdd] = new(OperationObjects.Storage, 71),
        [AuditActions.StorageEdit] = new(OperationObjects.Storage, 75),
        [AuditActions.StorageEnable] = new(OperationObjects.Storage, 77),
        [AuditActions.StorageDisable] = new(OperationObjects.Storage, 78),
        [AuditActions.StorageRemove] = new(OperationObjects.Storage, 73),
        [AuditActions.StoragePurge] = new(OperationObjects.Storage, 35),
        [AuditActions.StorageDirCreate] = new(OperationObjects.Storage, 51),
        [AuditActions.IsoUpload] = new(OperationObjects.Iso, 65),
        [AuditActions.IsoDelete] = new(OperationObjects.Iso, 66),
        [AuditActions.IsoRename] = new(OperationObjects.Iso, 75),
        [AuditActions.IsoMove] = new(OperationObjects.Iso, 22),
        [AuditActions.IsoCopy] = new(OperationObjects.Iso, 72),
        [AuditActions.CloudImageDownload] = new(OperationObjects.Iso, 67),
        [AuditActions.TemplateDownload] = new(OperationObjects.Iso, 67),
        [AuditActions.HelperScript] = new(OperationObjects.Lxc, 83),
        [AuditActions.Sdn] = new(OperationObjects.Sdn, 51),
        [AuditActions.Firewall] = new(OperationObjects.Firewall, 51),
        [AuditActions.FirewallProfileApply] = new(OperationObjects.Firewall, 52),
        [AuditActions.FirewallProfileRemove] = new(OperationObjects.Firewall, 53),
        [AuditActions.FirewallProfileCreate] = new(OperationObjects.Firewall, 71),
        [AuditActions.FirewallProfileUpdate] = new(OperationObjects.Firewall, 75),
        [AuditActions.FirewallProfileDelete] = new(OperationObjects.Firewall, 73),

        // Clients and lab.
        [AuditActions.ClientOperation] = Client(51),
        [AuditActions.ClientRun] = Client(52),
        [AuditActions.ClientRunEnd] = Client(53),
        [AuditActions.ClientRunStop] = Client(54),
        [AuditActions.ClientDeployRetry] = Client(58),
        [AuditActions.ClientDeployAbandon] = Client(59),
        [AuditActions.ClientCreate] = Client(71),
        [AuditActions.ClientDestroy] = Client(73),
        [AuditActions.ClientDelete] = Client(74),
        [AuditActions.ClientUpdate] = Client(75),
        [AuditActions.ClientImport] = Client(76),
        [AuditActions.ClientTakeOver] = Client(79),
        [AuditActions.ClientNetworkDeploy] = Client(56),
        [AuditActions.ClientNetworkPlanRefused] = Client(57),
        [AuditActions.AppPackageAdd] = Client(60),
        [AuditActions.AppPackageVerify] = Client(61),
        [AuditActions.ClientAppInstall] = Client(62),
        [AuditActions.ClientProbesCreate] = Client(63),
        [AuditActions.ClientActivate] = Client(77),
        [AuditActions.ClientDeactivate] = Client(78),
        [AuditActions.ClientDeploy] = Client(88),
        [AuditActions.ClientSemaphoreSync] = Client(89),
        [AuditActions.ClientCheck] = Client(93),
        [AuditActions.ClientServerClasses] = Client(55),
        [AuditActions.ClientPortalAccount] = Client(66),
        [AuditActions.ClientPortalAccountRemove] = Client(67),
        [AuditActions.ClientPortalGroup] = Client(68),
        [AuditActions.PartnerCreate] = new(OperationObjects.Partner, 71),
        [AuditActions.PartnerUpdate] = new(OperationObjects.Partner, 75),
        [AuditActions.PartnerAttach] = new(OperationObjects.Partner, 51),
        [AuditActions.PartnerDetach] = new(OperationObjects.Partner, 52),
        [AuditActions.PartnerDelete] = new(OperationObjects.Partner, 73),
        [AuditActions.ClientCatalogCreate] = new(OperationObjects.ClientCatalog, 71),
        [AuditActions.ClientCatalogUpdate] = new(OperationObjects.ClientCatalog, 75),
        [AuditActions.LaboEnvironment] = Labo(71),
        [AuditActions.LaboConfigure] = Labo(51),
        [AuditActions.LaboCredentials] = Labo(52),
        [AuditActions.LaboExtension] = Labo(53),
        [AuditActions.LaboRdpBrowser] = Labo(91),
        [AuditActions.LaboTemplateAccess] = new(OperationObjects.LaboModel, 51),

        // wilco itself: accounts, groups, roles, settings, integrations, health, probes.
        [AuditActions.UserCreate] = Account(71),
        [AuditActions.UserUpdate] = Account(75),
        [AuditActions.UserDelete] = Account(73),
        [AuditActions.PasswordSet] = Account(51),
        [AuditActions.PasswordReset] = Account(52),
        [AuditActions.PasswordChange] = Account(53),
        [AuditActions.AccountUpdate] = Account(54),
        [AuditActions.ApiTokenCreate] = Account(55),
        [AuditActions.ApiTokenRevoke] = Account(56),
        [AuditActions.ApiTokenScope] = Account(60),
        [AuditActions.ApiTokenMandateGive] = Account(61),
        [AuditActions.ApiTokenMandateWithdraw] = Account(62),
        [AuditActions.ApiTokenMandateUse] = Account(63),
        [AuditActions.ApiTokenMandateFall] = Account(64),
        [AuditActions.ViewAsStart] = Account(57),
        [AuditActions.ViewAsStop] = Account(58),
        [AuditActions.LocalLogin] = Account(59),
        [AuditActions.AccountPreview] = Account(93),
        [AuditActions.EmailVerification] = Account(77),
        [AuditActions.SignInMethod] = Setting(54),
        [AuditActions.SignInTest] = Setting(93),
        [AuditActions.AuditExport] = Setting(55),
        [AuditActions.AuditChainResume] = Setting(58),
        [AuditActions.AuditChainResumeRequest] = Setting(59),
        [AuditActions.VaultRescueCreate] = Setting(31),
        [AuditActions.VaultRescueRestore] = Setting(50),
        [AuditActions.ConfigurationExport] = Setting(56),
        [AuditActions.ConfigurationImport] = Setting(57),
        [AuditActions.GroupCreate] = Group(71),
        [AuditActions.GroupUpdate] = Group(75),
        [AuditActions.GroupDelete] = Group(73),
        [AuditActions.GroupMembers] = Group(51),
        [AuditActions.RightGrant] = Group(52),
        [AuditActions.RightRevoke] = Group(53),
        [AuditActions.RightRevokeRequest] = Group(54),
        [AuditActions.RightRevokeConfirm] = Group(55),
        [AuditActions.RightRevokeRefuse] = Group(56),
        [AuditActions.RightRevokeExpire] = Group(57),
        [AuditActions.AdminGranted] = Group(58),
        [AuditActions.LinkedGroupRefresh] = Group(79),
        [AuditActions.AccessRequest] = Group(87),
        [AuditActions.AccessRequestAccept] = Group(88),
        [AuditActions.AccessRequestRefuse] = Group(89),
        [AuditActions.AccessRequestExpire] = Group(90),
        [AuditActions.RoleCreate] = new(OperationObjects.Role, 71),
        [AuditActions.RoleUpdate] = new(OperationObjects.Role, 75),
        [AuditActions.RoleDelete] = new(OperationObjects.Role, 73),
        [AuditActions.ObjectGroupCreate] = Group(81),
        [AuditActions.ObjectGroupUpdate] = Group(82),
        [AuditActions.ObjectGroupDelete] = Group(83),
        [AuditActions.ObjectGroupPoolChange] = Group(84),
        [AuditActions.SettingUpdate] = Setting(51),
        [AuditActions.PublicAddressChange] = Setting(75),
        // Sites of a reverse proxy written from wilco: 4451, 4452, 4453.
        [AuditActions.ReverseProxySiteAdd] = new(OperationObjects.OtherActive, 51),
        [AuditActions.ReverseProxySiteEdit] = new(OperationObjects.OtherActive, 52),
        [AuditActions.ReverseProxySiteRemove] = new(OperationObjects.OtherActive, 53),
        [AuditActions.ReverseProxyWriteAccount] = new(OperationObjects.OtherActive, 54),
        [AuditActions.ReverseProxyReadAccount] = new(OperationObjects.OtherActive, 55),
        [AuditActions.ReverseProxyReadWriteAccount] = new(OperationObjects.OtherActive, 56),
        [AuditActions.ReverseProxyWriteRemove] = new(OperationObjects.OtherActive, 57),
        [AuditActions.LaboSettings] = Setting(52),
        [AuditActions.DashboardDefault] = Setting(53),
        [AuditActions.WallEdit] = Setting(94),
        // Trash: actions of the Backup family (restore, prune, clean up, delete) on the setting object.
        [AuditActions.TrashRestore] = Setting(32),
        [AuditActions.TrashPurge] = Setting(35),
        [AuditActions.TrashEmpty] = Setting(36),
        [AuditActions.TrashErase] = Setting(37),
        [AuditActions.WallLinkCreate] = Setting(71),
        [AuditActions.WallLinkRevoke] = Setting(73),
        [AuditActions.IntegrationSettings] = new(OperationObjects.Integration, 51),
        [AuditActions.NodeSshKey] = new(OperationObjects.Integration, 52),
        [AuditActions.IntegrationTest] = new(OperationObjects.Integration, 93),
        [AuditActions.GatusConfigWrite] = new(OperationObjects.Integration, 53),
        [AuditActions.ProbeMigrate] = new(OperationObjects.Probe, 76),
        [AuditActions.HealthIgnore] = new(OperationObjects.Health, 51),
        [AuditActions.HealthReactivate] = new(OperationObjects.Health, 52),
        [AuditActions.HealthAutoFix] = new(OperationObjects.Health, 53),
        [AuditActions.VulnerabilityMute] = new(OperationObjects.Vulnerability, 51),
        [AuditActions.VulnerabilityUnmute] = new(OperationObjects.Vulnerability, 52),
        [AuditActions.ServicesDetect] = new(OperationObjects.Services, 79),
        [AuditActions.VulnerabilityScan] = new(OperationObjects.Vulnerability, 79),
        [AuditActions.ReportMailSend] = new(OperationObjects.Setting, 97)
    };

    /// <summary>Same action, different object depending on the entity type traced (Network report, console link of a host).</summary>
    private static readonly Dictionary<(string Action, string EntityType), OperationCode> _ByEntity = new()
    {
        [(AuditActions.Update, AuditEntityTypes.Node)] = Host(75),
        // Deletion of a snapshot planned, cancelled or kept (SnapshotExpiryRules.AuditActionOf): the action of the VM's snapshot (1143, LXC
        // 1243), never the modification of the datacenter (21751).
        [(AuditActions.Update, AuditEntityTypes.VirtualMachine)] = Vm(43),
        [(AuditActions.Update, AuditEntityTypes.Container)] = new(OperationObjects.Lxc, 43),
        [(AuditActions.AiCommand, AuditEntityTypes.Node)] = Host(90),
        [(AuditActions.Create, AuditEntityTypes.Network)] = new(OperationObjects.OtherActive, 71),
        [(AuditActions.Update, AuditEntityTypes.Network)] = new(OperationObjects.OtherActive, 75),
        [(AuditActions.Delete, AuditEntityTypes.Network)] = new(OperationObjects.OtherActive, 73),
        // Outgoing webhooks: add, modify, remove an integration.
        [(AuditActions.Create, AuditEntityTypes.Integration)] = new(OperationObjects.Integration, 71),
        [(AuditActions.Update, AuditEntityTypes.Integration)] = new(OperationObjects.Integration, 75),
        [(AuditActions.Delete, AuditEntityTypes.Integration)] = new(OperationObjects.Integration, 73),
        // Sondes Gatus : 9971, 9975, 9973.
        [(AuditActions.Create, AuditEntityTypes.Probe)] = new(OperationObjects.Probe, 71),
        [(AuditActions.Update, AuditEntityTypes.Probe)] = new(OperationObjects.Probe, 75),
        [(AuditActions.Delete, AuditEntityTypes.Probe)] = new(OperationObjects.Probe, 73),
        // Logs pattern alerts: 9671, 9675, 9673.
        [(AuditActions.Create, AuditEntityTypes.LogAlert)] = new(OperationObjects.Health, 71),
        [(AuditActions.Update, AuditEntityTypes.LogAlert)] = new(OperationObjects.Health, 75),
        [(AuditActions.Delete, AuditEntityTypes.LogAlert)] = new(OperationObjects.Health, 73)
    };

    /// <summary>Jobs: the tool gives the code; without its own code, "run a tool" on the object it touches.</summary>
    private static readonly Dictionary<string, OperationCode> _Tools = new(StringComparer.Ordinal)
    {
        [ToolIds.Onboot] = Vm(18),
        [ToolIds.Ha] = Vm(23),
        [ToolIds.OsType] = Vm(53),
        [ToolIds.CpuBulk] = Vm(85),
        [ToolIds.FirewallProfiles] = new(OperationObjects.Firewall, 52),
        [ToolIds.RamReclaim] = Vm(86),
        [ToolIds.DiskMove] = Vm(22),
        [ToolIds.CloudInit] = Vm(56),
        [ToolIds.Migration] = Vm(21),
        [ToolIds.QemuRefresh] = Vm(26),
        [ToolIds.Relocation] = Vm(20),
        [ToolIds.BulkPower] = Vm(97),
        [ToolIds.ActionPlanner] = Dc(85),
        [ToolIds.BulkHa] = Vm(23),
        [ToolIds.BulkSnapshot] = Vm(41),
        [ToolIds.BulkProtection] = Vm(39),
        [ToolIds.BulkAgent] = Vm(52),
        [ToolIds.PackagesSnapshotDelete] = Vm(43),
        [ToolIds.SnapshotRollbackDelete] = Vm(42),
        [ToolIds.BulkSnapshotRollback] = Vm(42),
        [ToolIds.BulkSnapshotDelete] = Vm(43),
        [ToolIds.GuestPackages] = Vm(81),
        [ToolIds.BulkGuestPackages] = Vm(97),
        [ToolIds.GuestDelete] = Vm(73),
        [ToolIds.GuestRestore] = Vm(32),
        [ToolIds.ContainerConvert] = Vm(46),
        [ToolIds.NewVm] = Vm(71),
        [ToolIds.Clone] = Vm(72),
        [ToolIds.NewLxc] = new(OperationObjects.Lxc, 71),
        [ToolIds.HelperScript] = new(OperationObjects.Lxc, 83),
        [ToolIds.NewStack] = new(OperationObjects.DockerStack, 71),
        [ToolIds.ComposeApply] = new(OperationObjects.DockerStack, 51),
        [ToolIds.StackCopy] = new(OperationObjects.DockerStack, 72),
        [ToolIds.DockerClean] = new(OperationObjects.DockerHost, 37),
        [ToolIds.DockerRevert] = new(OperationObjects.DockerStack, 42),
        [ToolIds.IsoEject] = Vm(64),
        [ToolIds.IsoMove] = new(OperationObjects.Iso, 22),
        [ToolIds.StorageReclaim] = new(OperationObjects.Storage, 37),
        [ToolIds.RepositoriesSafe] = Host(52),
        [ToolIds.QDeviceAdd] = new(OperationObjects.Cluster, 55),
        [ToolIds.CorosyncLinkEdit] = new(OperationObjects.Cluster, 58),
        [ToolIds.CorosyncLinkRemove] = new(OperationObjects.Cluster, 59),
        [ToolIds.CloudTemplate] = new(OperationObjects.Template, 71),
        [ToolIds.CloudModel] = new(OperationObjects.Template, 71),
        [ToolIds.ReadyTemplate] = new(OperationObjects.Template, 71),
        [ToolIds.Docker] = new(OperationObjects.DockerContainer, 97),
        [ToolIds.Maintenance] = Host(87),
        [ToolIds.CpuGovernor] = Host(84),
        [ToolIds.SubscriptionNag] = Host(85),
        [ToolIds.NodeRemove] = Host(73),
        [ToolIds.NodeAdd] = Host(71),
        [ToolIds.NodeHaTest] = Host(21),
        [ToolIds.ClusterCertificates] = Host(86),
        [ToolIds.ClusterNodeScripts] = Host(83),
        [ToolIds.PbsGroups] = Pbs(97),
        [ToolIds.PbsRestoreTest] = Pbs(32),
        [ToolIds.PbsUpgrade] = Pbs(81),
        [ToolIds.PbsDatastore] = Pbs(58),
        [ToolIds.CephSetup] = new(OperationObjects.Ceph, 71),
        [ToolIds.CephOsd] = new(OperationObjects.Ceph, 61),
        [ToolIds.CephSites] = new(OperationObjects.Ceph, 53),
        [ToolIds.CephScrub] = new(OperationObjects.Ceph, 55),
        [ToolIds.CephAlign] = new(OperationObjects.Ceph, 81),
        [ToolIds.CephRestart] = new(OperationObjects.Ceph, 13),
        [ToolIds.CephPoolCreate] = new(OperationObjects.Ceph, 57),
        [ToolIds.CephFsCreate] = new(OperationObjects.Ceph, 59),
        [ToolIds.CephPoolEdit] = new(OperationObjects.Ceph, 75),
        [ToolIds.CephPoolDestroy] = new(OperationObjects.Ceph, 73),
        [ToolIds.CephFsDestroy] = new(OperationObjects.Ceph, 74),
        [ToolIds.CephCrushRuleCreate] = new(OperationObjects.Ceph, 76),
        [ToolIds.CephCrushRuleEdit] = new(OperationObjects.Ceph, 77),
        [ToolIds.CephCrushRuleDelete] = new(OperationObjects.Ceph, 78),
        [ToolIds.CephCleanup] = new(OperationObjects.Ceph, 93),
        [ToolIds.NetworkAlign] = Host(57),
        [ToolIds.StorageAdd] = new(OperationObjects.Storage, 71),
        [ToolIds.StoragePurge] = new(OperationObjects.Storage, 35),
        [ToolIds.AppInstall] = new(OperationObjects.AppTemplate, 88),
        [ToolIds.Sdn] = new(OperationObjects.Sdn, 51),
        [ToolIds.ClientRun] = Client(52),
        [ToolIds.ClientNetwork] = Client(56)
    };

    /// <summary>
    ///     Job that follows a client's Semaphore task: the code of its launch, deploy (5188) and destroy (5173) included, run (5152) for
    ///     a catalog operation or a big button.
    /// </summary>
    public static OperationCode ForClientRun(ClientRunKind kind) => kind switch
    {
        ClientRunKind.Deploy => Client(88),
        ClientRunKind.Destroy => Client(73),
        _ => Client(52)
    };

    /// <summary>Audited actions that have a code.</summary>
    public static IReadOnlyCollection<string> Actions => _Actions.Keys;

    /// <summary>
    ///     Code of an audited action: the object follows the entity type (LXC container, PBS server) and the endpoint (a PBS server for a
    ///     datacenter operation); null for an action without a code.
    /// </summary>
    public static OperationCode? ForAudit(string action, string? entityType, EndpointKind kind = EndpointKind.Pve)
    {
        if (entityType is not null && _ByEntity.TryGetValue((action, entityType), out var specific))
            return specific;
        if (!_Actions.TryGetValue(action, out var code))
            return Modules.ModuleCatalog.AuditAction(action)?.Code;
        if (code.Object == OperationObjects.Vm && entityType == AuditEntityTypes.Container)
            return code with { Object = OperationObjects.Lxc };
        // Operation of the datacenter or of a host (update, SSH script, banner) carried out on a PBS server: the object is the PBS.
        if ((code.Object is OperationObjects.Datacenter or OperationObjects.Host) && (entityType == AuditEntityTypes.PbsServer || kind == EndpointKind.Pbs))
            return code with { Object = OperationObjects.Pbs };
        return code;
    }

    /// <summary>
    ///     Stop a task (99): the object of the task, read from its type and target (VM 1199, LXC container 1299, host 2399), the PBS
    ///     (3199) for a task of a PBS server. <paramref name="isContainer" />: the guest targeted by a backup is a container.
    /// </summary>
    public static OperationCode ForStopTask(string? taskType, string? targetId, EndpointKind kind = EndpointKind.Pve, bool isContainer = false)
    {
        if (kind == EndpointKind.Pbs)
            return Pbs(99);
        var type = taskType ?? "";
        var guest = int.TryParse(targetId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0;
        // A backup (vzdump) targets a VM or a container: only the caller who knows the guest type can tell.
        if (guest && type == "vzdump")
            return isContainer ? new OperationCode(OperationObjects.Lxc, 99) : Vm(99);
        if (guest && type.StartsWith("qm", StringComparison.Ordinal))
            return Vm(99);
        if (guest && (type.StartsWith("vz", StringComparison.Ordinal) || type.StartsWith("pct", StringComparison.Ordinal)))
            return new OperationCode(OperationObjects.Lxc, 99);
        return Host(99);
    }

    /// <summary>Code of a job according to its tool; "run a tool" (2197, 3197 on a PBS) for a tool without its own code.</summary>
    public static OperationCode ForTool(string tool, EndpointKind kind = EndpointKind.Pve) =>
        _Tools.TryGetValue(tool, out var code) ? code
        : kind == EndpointKind.Pbs ? RunTool with { Object = OperationObjects.Pbs }
        : RunTool;

    private static OperationCode Vm(int function) => new(OperationObjects.Vm, function);
    private static OperationCode Dc(int function) => new(OperationObjects.Datacenter, function);
    private static OperationCode Host(int function) => new(OperationObjects.Host, function);
    private static OperationCode Pbs(int function) => new(OperationObjects.Pbs, function);
    private static OperationCode Client(int function) => new(OperationObjects.Client, function);
    private static OperationCode Labo(int function) => new(OperationObjects.LaboEnvironment, function);
    private static OperationCode Account(int function) => new(OperationObjects.Account, function);
    private static OperationCode Group(int function) => new(OperationObjects.Group, function);
    private static OperationCode Setting(int function) => new(OperationObjects.Setting, function);
}
