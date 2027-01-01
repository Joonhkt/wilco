using System.Security.Claims;

namespace Entities.Constants;

/// <summary>
///     wilco authorization roles. Two families of names, stored as is (database, tokens, settings) and therefore frozen:
///     <list type="bullet">
///         <item>base roles, received from an identity provider or from an account in the configuration (<see cref="Legacy" />);</item>
///         <item>function roles "Wilco.&lt;function&gt;", one per function of the Rights page (<see cref="Of" />).</item>
///     </list>
///     A set below answers "who can do this action": it is used for <c>[Authorize(Roles = …)]</c> on the API and web interface sides.
///     It only opens the door; the scope (datacenter, pool, VM, client) is then judged by the API.
/// </summary>
public static class UserRoles
{
    // ── Base roles ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Base role: equivalent to Infra admin.</summary>
    public const string DevOps = "DevOps";

    /// <summary>Base role: equivalent to Infra admin.</summary>
    public const string IT = "IT";

    /// <summary>Base role: all infrastructure functions.</summary>
    public const string Proxmox = "Proxmox";

    /// <summary>Base role: equivalent to Infra read.</summary>
    public const string Support = "Support";

    /// <summary>The four base roles, recognized without going through the Rights page.</summary>
    public static IReadOnlyList<string> Legacy { get; } = [DevOps, IT, Proxmox, Support];

    // ── Function roles ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Common prefix of function roles (and of module roles).</summary>
    public const string FunctionPrefix = "Wilco.";

    /// <summary>Role of the "use the Lab" function (historical short name).</summary>
    public const string WilcoLabo = FunctionPrefix + "Labo";

    /// <summary>Role of the "see clients" function (historical short name).</summary>
    public const string WilcoClients = FunctionPrefix + "Clients";

    /// <summary>Role of the "Management" function (historical short name).</summary>
    public const string WilcoPilotage = FunctionPrefix + "Pilotage";

    /// <summary>Technical role of the web interface: the only one allowed to have the API verify a local account password.</summary>
    public const string WilcoWeb = FunctionPrefix + "Web";

    // Functions whose role does not follow "prefix + identifier": two-way table.
    private static readonly Dictionary<string, string> _ShortRoleByFunction = new(StringComparer.Ordinal)
    {
        [Capabilities.LaboUse] = WilcoLabo,
        [Capabilities.ClientsView] = WilcoClients,
        [Capabilities.Pilotage] = WilcoPilotage
    };

    private static readonly Dictionary<string, string> _FunctionByShortRole =
        _ShortRoleByFunction.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

    /// <summary>Authorization role carried by a function of the Rights page.</summary>
    public static string Of(string function) =>
        _ShortRoleByFunction.TryGetValue(function, out var shortRole) ? shortRole : string.Concat(FunctionPrefix, function);

    /// <summary>Function behind a function role (inverse of <see cref="Of" />); null for a base or foreign role.</summary>
    public static string? FunctionOf(string role)
    {
        if (_FunctionByShortRole.TryGetValue(role, out var function))
            return function;
        return role.StartsWith(FunctionPrefix, StringComparison.Ordinal) ? role[FunctionPrefix.Length..] : null;
    }

    /// <summary>True if the person has at least one role of the set (their real roles, "view as" not included).</summary>
    public static bool AnyOf(ClaimsPrincipal user, string roleSet)
    {
        foreach (var role in roleSet.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (user.IsInRole(role))
                return true;
        }

        return false;
    }

    // Function roles used by the sets (constants: an attribute only accepts constants).
    private static class Fn
    {
        public const string Administration = FunctionPrefix + Capabilities.Administration;
        public const string Arming = FunctionPrefix + Capabilities.Arming;
        public const string AuditRead = FunctionPrefix + Capabilities.AuditRead;
        public const string Certificates = FunctionPrefix + Capabilities.Certificates;
        public const string ClientsAccess = FunctionPrefix + Capabilities.ClientsAccess;
        public const string ClientsCatalog = FunctionPrefix + Capabilities.ClientsCatalog;
        public const string ClientsDeploy = FunctionPrefix + Capabilities.ClientsDeploy;
        public const string ClientsDestroy = FunctionPrefix + Capabilities.ClientsDestroy;
        public const string ClientsOperate = FunctionPrefix + Capabilities.ClientsOperate;
        public const string ClientsRegistry = FunctionPrefix + Capabilities.ClientsRegistry;
        public const string ClientsUpdate = FunctionPrefix + Capabilities.ClientsUpdate;
        public const string ConfigurationTransfer = FunctionPrefix + Capabilities.ConfigurationTransfer;
        public const string Datacenters = FunctionPrefix + Capabilities.Datacenters;
        public const string Infrastructure = FunctionPrefix + Capabilities.Infrastructure;
        public const string IntegrationsManage = FunctionPrefix + Capabilities.IntegrationsManage;
        public const string LaboExtensions = FunctionPrefix + Capabilities.LaboExtensions;
        public const string NodesMaintenance = FunctionPrefix + Capabilities.NodesMaintenance;
        public const string NodesUpdate = FunctionPrefix + Capabilities.NodesUpdate;
        public const string Pbs = FunctionPrefix + Capabilities.Pbs;
        public const string PbsOperate = FunctionPrefix + Capabilities.PbsOperate;
        public const string PilotageCosts = FunctionPrefix + Capabilities.PilotageCosts;
        public const string RightsManage = FunctionPrefix + Capabilities.RightsManage;
        public const string SettingsManage = FunctionPrefix + Capabilities.SettingsManage;
        public const string TasksStop = FunctionPrefix + Capabilities.TasksStop;
        public const string Tools = FunctionPrefix + Capabilities.Tools;
        public const string ViewAs = FunctionPrefix + Capabilities.ViewAs;
        public const string VmBackups = FunctionPrefix + Capabilities.VmBackups;
        public const string VmCommand = FunctionPrefix + Capabilities.VmCommand;
        public const string AppInstall = FunctionPrefix + Capabilities.AppInstall;
        public const string AppTemplatesManage = FunctionPrefix + Capabilities.AppTemplatesManage;
        public const string VmConfig = FunctionPrefix + Capabilities.VmConfig;
        public const string VmConsole = FunctionPrefix + Capabilities.VmConsole;
        public const string VmCreate = FunctionPrefix + Capabilities.VmCreate;
        public const string VmDisks = FunctionPrefix + Capabilities.VmDisks;
        public const string VmHa = FunctionPrefix + Capabilities.VmHa;
        public const string VmMigrate = FunctionPrefix + Capabilities.VmMigrate;
        public const string VmPower = FunctionPrefix + Capabilities.VmPower;
        public const string VmSnapshots = FunctionPrefix + Capabilities.VmSnapshots;
        public const string VmSnapshotsDelete = FunctionPrefix + Capabilities.VmSnapshotsDelete;
    }

    // ── Base role tiers ───────────────────────────────────────────────────────────────────────────────────────────
    // Each set starts from a tier, then adds the function roles that grant the action (alphabetical order).
    // Admin: DevOps and IT. Infra: Admin + Proxmox. Read: Infra + Support.

    private const string Admin = $"{DevOps},{IT}";
    private const string Infra = $"{Admin},{Proxmox}";
    private const string Reading = $"{Infra},{Support}";

    // ── Infrastructure : lecture ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>See the inventory (datacenters, nodes, VMs).</summary>
    public const string ReadInventory = $"{Reading},{Fn.Infrastructure}";

    /// <summary>Get a health alert explained.</summary>
    public const string ExplainAlerts = ReadInventory;

    /// <summary>Read a node's hardware.</summary>
    public const string ReadNodeHardware = ReadInventory;

    /// <summary>See Proxmox and PBS tasks.</summary>
    public const string ReadTasks = $"{Reading},{Fn.Infrastructure},{Fn.Pbs}";

    /// <summary>Follow one's running tasks (banner), Lab and Clients included.</summary>
    public const string FollowTasks = $"{Reading},{Fn.Infrastructure},{Fn.Pbs},{WilcoClients},{WilcoLabo}";

    /// <summary>See the dashboard.</summary>
    public const string ReadDashboard = $"{Reading},{Fn.Infrastructure},{WilcoPilotage}";

    /// <summary>See the backup servers (PBS).</summary>
    public const string ReadPbs = $"{Reading},{Fn.Pbs}";

    /// <summary>Open the console window (the API then judges the VM).</summary>
    public const string ConsoleWindow = $"{Reading},{Fn.ClientsAccess},{Fn.Infrastructure}";

    // ── Infrastructure : VM ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Start, stop, reboot a VM.</summary>
    public const string PowerVm = $"{Infra},{Fn.VmPower}";

    /// <summary>Open a VM's console.</summary>
    public const string ConsoleVm = $"{Infra},{Fn.VmConsole}";

    /// <summary>Docker relay: logs ("VM console") or terminal ("VM command"); the function of the session is then checked on the VM.</summary>
    public const string DockerSession = $"{Infra},{Fn.VmConsole},{Fn.VmCommand}";

    /// <summary>Console relay: infrastructure or client VM.</summary>
    public const string ConsoleRelay = $"{Infra},{Fn.ClientsAccess},{Fn.VmConsole}";

    /// <summary>Run a command in a VM (guest agent).</summary>
    public const string GuestCommand = $"{DevOps},{Fn.VmCommand}";

    /// <summary>Manage application templates (root in the VMs): Infra admin and the dedicated function only.</summary>
    public const string ManageAppTemplates = $"{DevOps},{Fn.AppTemplatesManage}";

    /// <summary>Run an application template: the function on the VM, or the Lab (one's own environments, template open to the person).</summary>
    public const string InstallApp = $"{DevOps},{Fn.AppInstall},{Fn.AppTemplatesManage},{WilcoLabo}";

    /// <summary>Tools › App templates page offered (palette): without the Lab, whose users install from their environment.</summary>
    public const string BrowseAppTemplates = $"{DevOps},{Fn.AppInstall},{Fn.AppTemplatesManage}";

    /// <summary>Read a VM's logs.</summary>
    public const string ReadLogs = GuestCommand;

    /// <summary>Take a snapshot.</summary>
    public const string SnapshotVm = $"{Infra},{Fn.VmSnapshots}";

    /// <summary>Delete a snapshot.</summary>
    public const string DeleteSnapshotVm = $"{Infra},{Fn.VmSnapshotsDelete}";

    /// <summary>Back up a VM.</summary>
    public const string BackupVm = $"{Infra},{Fn.VmBackups}";

    /// <summary>Restore from PBS (creates a VM from a backup).</summary>
    public const string RestoreFromPbs = $"{Infra},{Fn.VmBackups},{Fn.VmCreate}";

    /// <summary>Migrate a VM.</summary>
    public const string MigrateVm = $"{Infra},{Fn.VmMigrate}";

    /// <summary>High availability of a VM.</summary>
    public const string HaVm = $"{Infra},{Fn.VmHa}";

    /// <summary>Move or grow a disk.</summary>
    public const string MoveDiskVm = $"{Infra},{Fn.VmDisks}";

    /// <summary>Edit a VM's configuration.</summary>
    public const string ConfigureVm = $"{Infra},{Fn.VmConfig}";

    /// <summary>Update a VM's packages.</summary>
    public const string UpdatePackagesVm = ConfigureVm;

    /// <summary>Silence a known vulnerability.</summary>
    public const string MuteVulnerabilities = ConfigureVm;

    /// <summary>Create a VM or CT.</summary>
    public const string CreateVm = $"{Infra},{Fn.VmCreate}";

    /// <summary>Delete a VM or CT.</summary>
    public const string DeleteVm = CreateVm;

    // ── Infrastructure: tasks, jobs, tools ────────────────────────────────────────────────────────────────────────

    /// <summary>Stop one's own tasks.</summary>
    public const string StopTasks = $"{Infra},{Fn.TasksStop}";

    /// <summary>Stop any task, PBS included.</summary>
    public const string StopAnyTask = $"{Infra},{Fn.PbsOperate},{Fn.TasksStop}";

    /// <summary>Cancel a job (maintenance, tool, task).</summary>
    public const string CancelJobs = $"{Infra},{Fn.NodesMaintenance},{Fn.TasksStop},{Fn.Tools}";

    /// <summary>Retry a job step.</summary>
    public const string RetryJobSteps = CancelJobs;

    /// <summary>Skip a job step.</summary>
    public const string PassJobSteps = $"{Infra},{Fn.NodesMaintenance},{Fn.Tools}";

    /// <summary>Apply a tool.</summary>
    public const string ApplyTools = $"{Infra},{Fn.Tools}";

    /// <summary>Apply a tool to VMs.</summary>
    public const string ApplyToolsOnGuests = $"{Infra},{Fn.Tools},{Fn.VmConfig},{Fn.VmDisks}";

    /// <summary>
    ///     Schedule an action on VMs: node maintenance, then the functions that act on a VM, in the order of
    ///     <c>ActionPlannerScope.GuestFunctions</c> (the service checks them again VM by VM).
    /// </summary>
    public const string ScheduleGuestActions =
        $"{MaintainNodes},{Fn.VmPower},{Fn.VmSnapshots},{Fn.VmSnapshotsDelete},{Fn.VmBackups},{Fn.VmMigrate},{Fn.VmConfig},{Fn.VmDisks},{Fn.VmHa}";

    // ── Infrastructure: nodes and cluster (maintenance) ───────────────────────────────────────────────────────────

    /// <summary>Node maintenance: the base of the cluster actions below.</summary>
    public const string MaintainNodes = $"{Infra},{Fn.NodesMaintenance}";

    /// <summary>Refresh a node's available updates.</summary>
    public const string RefreshNodeUpdates = $"{Infra},{Fn.NodesUpdate}";

    /// <summary>Fix a health item (node or PBS).</summary>
    public const string FixHealthPoints = $"{Infra},{Fn.NodesMaintenance},{Fn.PbsOperate}";

    /// <summary>Apply a firewall profile to VMs.</summary>
    public const string ApplyFirewall = $"{Infra},{Fn.NodesMaintenance},{Fn.VmConfig}";

    /// <summary>Schedule an action.</summary>
    public const string ScheduleActions = MaintainNodes;

    /// <summary>Update the cluster.</summary>
    public const string UpdateCluster = MaintainNodes;

    /// <summary>Remove a node from the cluster.</summary>
    public const string RemoveClusterNodes = MaintainNodes;

    /// <summary>Add a node to the cluster.</summary>
    public const string AddClusterNodes = MaintainNodes;

    /// <summary>Shut down or start the cluster.</summary>
    public const string PowerCluster = MaintainNodes;

    /// <summary>Change the corosync links.</summary>
    public const string ChangeCorosyncLinks = MaintainNodes;

    /// <summary>Change a node's network.</summary>
    public const string ChangeNodeNetwork = MaintainNodes;

    /// <summary>Manage hardware mappings.</summary>
    public const string ManageHardwareMappings = MaintainNodes;

    /// <summary>Add a storage to the cluster.</summary>
    public const string AddClusterStorage = MaintainNodes;

    /// <summary>Apply the Ceph PG count.</summary>
    public const string ApplyCephPg = MaintainNodes;

    /// <summary>Manage Ceph.</summary>
    public const string ManageCeph = MaintainNodes;

    /// <summary>Mettre Ceph en pause.</summary>
    public const string PauseCeph = MaintainNodes;

    /// <summary>Manage HA rules.</summary>
    public const string ManageHaRules = MaintainNodes;

    /// <summary>Manage backup jobs.</summary>
    public const string ManageBackupJobs = MaintainNodes;

    /// <summary>Manage cluster options.</summary>
    public const string ManageClusterOptions = MaintainNodes;

    /// <summary>Manage the SDN.</summary>
    public const string ManageSdn = MaintainNodes;

    /// <summary>Manage the firewall.</summary>
    public const string ManageFirewall = MaintainNodes;

    /// <summary>Renew node certificates.</summary>
    public const string RenewCertificates = MaintainNodes;

    /// <summary>Back up the hosts' configuration.</summary>
    public const string BackupHosts = MaintainNodes;

    /// <summary>Restore the hosts' configuration.</summary>
    public const string RestoreHosts = MaintainNodes;

    /// <summary>Update the nodes' script.</summary>
    public const string UpdateNodeScripts = MaintainNodes;

    /// <summary>Ignore a health alert.</summary>
    public const string IgnoreHealthAlerts = MaintainNodes;

    /// <summary>Manage a node's hardware.</summary>
    public const string ManageNodeHardware = MaintainNodes;

    /// <summary>Open a node's shell.</summary>
    public const string NodeShell = MaintainNodes;

    /// <summary>Run a helper script on a node.</summary>
    public const string LaunchHelperScripts = MaintainNodes;

    /// <summary>Arm a datacenter.</summary>
    public const string ArmDatacenter = $"{Infra},{Fn.Arming}";

    /// <summary>Operate a PBS server.</summary>
    public const string OperatePbs = $"{Infra},{Fn.PbsOperate}";

    /// <summary>Open the bin.</summary>
    public const string OpenTrash = $"{Infra},{Fn.IntegrationsManage},{Fn.NodesMaintenance},{Fn.SettingsManage}";

    // ── Administration ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Manage wilco's certificates.</summary>
    public const string ManageCertificates = $"{DevOps},{Fn.Certificates}";

    /// <summary>Manage datacenters.</summary>
    public const string ManageDatacenters = $"{Admin},{Fn.Datacenters}";

    /// <summary>Read wilco's internal state.</summary>
    public const string ReadWilcoState = ManageDatacenters;

    /// <summary>Manage the capacity plan.</summary>
    public const string ManageCapacityPlan = ManageDatacenters;

    /// <summary>Manage the network (addresses).</summary>
    public const string ManageNetwork = ManageDatacenters;

    /// <summary>Configure a node's console.</summary>
    public const string SetNodeConsole = ManageDatacenters;

    /// <summary>Lire l'audit.</summary>
    public const string ReadAudit = $"{Admin},{Fn.AuditRead}";

    /// <summary>Manage rights.</summary>
    public const string ManageRights = $"{Admin},{Fn.RightsManage}";

    /// <summary>Manage Proxmox identities.</summary>
    public const string ManageProxmoxIdentities = ManageRights;

    /// <summary>Manage the reverse proxy.</summary>
    public const string ManageReverseProxy = ManageRights;

    /// <summary>View as another person.</summary>
    public const string ViewAs = $"{Admin},{Fn.ViewAs}";

    /// <summary>List accounts.</summary>
    public const string ReadAccounts = $"{Admin},{Fn.RightsManage},{Fn.ViewAs}";

    /// <summary>Manage settings.</summary>
    public const string ManageSettings = $"{Admin},{Fn.SettingsManage}";

    /// <summary>
    ///     Read the /metrics page with the Prometheus scrape key: admins only, read-only admin ("Audit log" on all) or
    ///     full admin; the function is checked again on "all".
    /// </summary>
    public const string ReadMetrics = $"{Admin},{Fn.AuditRead}";

    /// <summary>See the state of the Prometheus scrape (never the key): read-only admin or settings admin; create or revoke: <see cref="ManageSettings" />.</summary>
    public const string ReadMetricsCollect = $"{Admin},{Fn.AuditRead},{Fn.SettingsManage}";

    /// <summary>Ignore a health check.</summary>
    public const string IgnoreHealthChecks = ManageSettings;

    /// <summary>Manage dashboards.</summary>
    public const string ManageDashboards = ManageSettings;

    /// <summary>Manage themes.</summary>
    public const string ManageThemes = ManageSettings;

    /// <summary>Open the Settings page (settings or costs).</summary>
    public const string OpenSettings = $"{Admin},{Fn.PilotageCosts},{Fn.SettingsManage}";

    /// <summary>Export or import the configuration.</summary>
    public const string TransferConfiguration = $"{Admin},{Fn.ConfigurationTransfer}";

    /// <summary>Manage integrations.</summary>
    /// <summary>Vault recovery code (create it, restore the vault with it): Infra admin only, no function grants it.</summary>
    public const string ManageVaultRescue = Admin;

    public const string ManageIntegrations = $"{Admin},{Fn.IntegrationsManage}";

    /// <summary>Read the probes.</summary>
    public const string ReadProbes = $"{Admin},{Fn.IntegrationsManage},{WilcoClients}";

    // ── Lab and Management ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Use the Lab.</summary>
    public const string UseLabo = $"{Admin},{WilcoLabo}";

    /// <summary>Administer the Lab.</summary>
    public const string ManageLabo = $"{Admin},{Fn.Administration}";

    /// <summary>Approve Lab extensions.</summary>
    public const string ApproveLaboExtensions = $"{Admin},{Fn.LaboExtensions}";

    /// <summary>See the Management dashboard.</summary>
    public const string ReadPilotage = $"{Admin},{WilcoPilotage}";

    /// <summary>Manage the Management dashboard costs.</summary>
    public const string ManagePilotageCosts = $"{Admin},{Fn.PilotageCosts}";

    // ── Clients ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>See clients.</summary>
    public const string UseClients = $"{Admin},{WilcoClients}";

    /// <summary>Access a client's VMs.</summary>
    public const string AccessClients = $"{Admin},{Fn.ClientsAccess}";

    /// <summary>Operate a client (support).</summary>
    public const string OperateClients = $"{Admin},{Fn.ClientsOperate}";

    /// <summary>Run an operation on a client.</summary>
    public const string RunClientOperations = $"{Admin},{Fn.ClientsOperate},{Fn.ClientsUpdate}";

    /// <summary>Run an action on a client.</summary>
    public const string RunClientActions = RunClientOperations;

    /// <summary>Arm a client.</summary>
    public const string ArmClients = $"{Admin},{Fn.ClientsDestroy},{Fn.ClientsOperate},{Fn.ClientsUpdate}";

    /// <summary>Stop a running sequence on a client.</summary>
    public const string StopClientRuns = $"{Admin},{Fn.ClientsDeploy},{Fn.ClientsDestroy},{Fn.ClientsOperate},{Fn.ClientsUpdate}";

    /// <summary>Deploy a client.</summary>
    public const string DeployClients = $"{Admin},{Fn.ClientsDeploy}";

    /// <summary>Destroy a client's environment.</summary>
    public const string DestroyClients = $"{Admin},{Fn.ClientsDestroy}";

    /// <summary>Manage the client registry.</summary>
    public const string ManageClientsRegistry = $"{Admin},{Fn.ClientsRegistry}";

    /// <summary>Manage the client catalog.</summary>
    public const string ManageClientsCatalog = $"{Admin},{Fn.ClientsCatalog}";
}
