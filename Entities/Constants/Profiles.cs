using Entities.Models;

namespace Entities.Constants;

/// <summary>
///     Built-in wilco roles (stable identifiers: assignments and Lab quotas refer to them). Each one groups
///     functions (see <see cref="Capabilities" /> and <see cref="Services.FunctionCatalog" />); custom roles are added to them in
///     the Rights page.
/// </summary>
public static class Profiles
{
    /// <summary>
    ///     All functions on "all"; or, on a datacenter, those that can be granted there, on it alone (never Rights, Settings
    ///     or any "all only" function); locked (can be neither edited nor deleted).
    /// </summary>
    public const string AdminInfra = nameof(AdminInfra);

    /// <summary>Read access to the infrastructure (inventory, tasks, health, reports, Ceph, PBS), without any action.</summary>
    public const string LectureInfra = nameof(LectureInfra);

    /// <summary>Everyday VM operations: lifecycle, console, snapshots, backups; no deletion, no datacenters, no rights.</summary>
    public const string OperateurInfra = nameof(OperateurInfra);

    public const string OperateurClient = nameof(OperateurClient);
    public const string SupportClient = nameof(SupportClient);
    public const string Developpeur = nameof(Developpeur);

    /// <summary>Executives: the management dashboard (usage, capacity, costs), read-only.</summary>
    public const string Direction = nameof(Direction);

    /// <summary>
    ///     Blocked: no function, and it overrides everything else (the person's other roles, those of their groups and of their token no longer
    ///     count for anything); on "all" only; locked.
    /// </summary>
    public const string Bloque = nameof(Bloque);

    /// <summary>Built-in roles, in the order of the Rights page.</summary>
    public static IReadOnlyList<string> All { get; } =
        [AdminInfra, LectureInfra, OperateurInfra, OperateurClient, SupportClient, Developpeur, Direction, Bloque];

    /// <summary>Locked role (Infra admin, Blocked): can be neither edited nor deleted.</summary>
    public static bool IsLocked(string role) => role is AdminInfra or Bloque;

    /// <summary>
    ///     Scopes where a locked role can be granted: Infra admin on all, a datacenter or a group of objects (datacenters through
    ///     their automatic groups), Blocked on all; null for the other roles.
    /// </summary>
    public static IReadOnlyList<ScopeType>? LockedScopes(string role) => role switch
    {
        AdminInfra => [ScopeType.All, ScopeType.Datacenter, ScopeType.Group],
        Bloque => [ScopeType.All],
        _ => null
    };

    /// <summary>Can the role be granted on this kind of scope (only locked roles have a limit here; the others follow their functions)?</summary>
    public static bool AllowsScope(string role, ScopeType scope) => LockedScopes(role)?.Contains(scope) ?? true;
}

/// <summary>
///     Application functions ("capabilities"), checked by the API on a scope. Stable identifiers: a role stores them, and the
///     Lab, the clients and the management dashboard check them. Labels, descriptions, scopes and implications:
///     <see cref="Services.FunctionCatalog" />.
/// </summary>
public static class Capabilities
{
    // ------------------------------------------------------------------ Infrastructure

    /// <summary>See the infrastructure: datacenters, dashboard, inventory, VM pages, tasks, health, reports, tool previews, Ceph.</summary>
    public const string Infrastructure = nameof(Infrastructure);

    /// <summary>VM lifecycle: start, stop, reboot, suspend, resume, autostart.</summary>
    public const string VmPower = nameof(VmPower);

    public const string VmConsole = nameof(VmConsole);

    /// <summary>Run a free-form command in a VM or container (QEMU agent or SSH key), armed and traced: Infra admin by default.</summary>
    public const string VmCommand = nameof(VmCommand);

    /// <summary>Install an application in a VM from a template open to the person (without seeing or writing any command).</summary>
    public const string AppInstall = nameof(AppInstall);

    /// <summary>Take a snapshot, roll back to a snapshot.</summary>
    public const string VmSnapshots = nameof(VmSnapshots);

    public const string VmSnapshotsDelete = nameof(VmSnapshotsDelete);
    public const string VmBackups = nameof(VmBackups);

    /// <summary>Migrate a VM (and bulk migrations).</summary>
    public const string VmMigrate = nameof(VmMigrate);

    public const string VmHa = nameof(VmHa);

    /// <summary>Move a disk to another storage.</summary>
    public const string VmDisks = nameof(VmDisks);

    /// <summary>Edit the configuration: CPU, RAM, network cards, disk growth.</summary>
    public const string VmConfig = nameof(VmConfig);

    /// <summary>Create a VM from a template ("New VM…": VNet, IP, number derived from the IP), on all or a whole datacenter.</summary>
    public const string VmCreate = nameof(VmCreate);

    /// <summary>Stop a Proxmox task or a job.</summary>
    public const string TasksStop = nameof(TasksStop);

    /// <summary>Run the bulk tools (autostart, HA, OS type, disks, evacuation, return, cloud-init).</summary>
    public const string Tools = nameof(Tools);

    /// <summary>Refresh the nodes' repositories (apt update).</summary>
    public const string NodesUpdate = nameof(NodesUpdate);

    /// <summary>Node maintenance wizard: evacuate, update, reboot the node, bring the VMs back (manual actions included).</summary>
    public const string NodesMaintenance = nameof(NodesMaintenance);

    /// <summary>Arm a production datacenter (implied by any function that writes to Proxmox).</summary>
    public const string Arming = nameof(Arming);

    /// <summary>See the Proxmox Backup Server servers.</summary>
    public const string Pbs = nameof(Pbs);

    /// <summary>Garbage collection and verification of PBS datastores, arming of PBS servers.</summary>
    public const string PbsOperate = nameof(PbsOperate);

    // ------------------------------------------------------------------ Labo

    /// <summary>Lab environments (quota of the role).</summary>
    public const string LaboUse = nameof(LaboUse);

    /// <summary>Administer the Lab: settings, templates, models, quotas, everyone's environments (historical identifier).</summary>
    public const string Administration = nameof(Administration);

    /// <summary>Grant or refuse Lab extension requests.</summary>
    public const string LaboExtensions = nameof(LaboExtensions);

    // ------------------------------------------------------------------ Clients

    public const string ClientsView = nameof(ClientsView);

    /// <summary>Open a client's Guacamole connections.</summary>
    public const string ClientsAccess = nameof(ClientsAccess);

    /// <summary>Reboot a client's VM, restart a service.</summary>
    public const string ClientsOperate = nameof(ClientsOperate);

    public const string ClientsUpdate = nameof(ClientsUpdate);
    public const string ClientsDeploy = nameof(ClientsDeploy);
    public const string ClientsDestroy = nameof(ClientsDestroy);

    /// <summary>Maintain the client registry (creation, linking of a pool, client page).</summary>
    public const string ClientsRegistry = nameof(ClientsRegistry);

    /// <summary>Maintain the catalog of operations offered on clients.</summary>
    public const string ClientsCatalog = nameof(ClientsCatalog);

    // ------------------------------------------------------------------ Administration

    /// <summary>Add, edit, delete, test datacenters and PBS servers.</summary>
    public const string Datacenters = nameof(Datacenters);

    /// <summary>Certificates page: view, import, enable ACME, regenerate the web interface certificate; Infra admin by default.</summary>
    public const string Certificates = nameof(Certificates);

    public const string AuditRead = nameof(AuditRead);

    /// <summary>Accounts, groups, roles and assignments.</summary>
    public const string RightsManage = nameof(RightsManage);

    /// <summary>"View as" another person (read-only).</summary>
    public const string ViewAs = nameof(ViewAs);

    public const string IntegrationsManage = nameof(IntegrationsManage);
    public const string SettingsManage = nameof(SettingsManage);

    /// <summary>Create, edit, delete application templates (root in the VMs): no scope, Infra admin by default, never through an API key.</summary>
    public const string AppTemplatesManage = nameof(AppTemplatesManage);

    /// <summary>Export and import the configuration: a separate function, for administrators only (can be delegated later).</summary>
    public const string ConfigurationTransfer = nameof(ConfigurationTransfer);

    // ------------------------------------------------------------------ Pilotage

    /// <summary>Management dashboard (Lab usage per team, capacity, costs, purchase forecast).</summary>
    public const string Pilotage = nameof(Pilotage);

    /// <summary>Adjust the management settings (Management group of the Settings page: cost of a GB of RAM, of a TB of storage…).</summary>
    public const string PilotageCosts = nameof(PilotageCosts);

    /// <summary>All functions, in catalog order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Infrastructure, VmPower, VmConsole, VmCommand, AppInstall, VmSnapshots, VmSnapshotsDelete, VmBackups, VmMigrate, VmHa, VmDisks, VmConfig, VmCreate, TasksStop, Tools,
        NodesUpdate, NodesMaintenance, Arming, Pbs, PbsOperate,
        LaboUse, Administration, LaboExtensions,
        ClientsView, ClientsAccess, ClientsOperate, ClientsUpdate, ClientsDeploy, ClientsDestroy, ClientsRegistry, ClientsCatalog,
        Datacenters, Certificates, AuditRead, RightsManage, ViewAs, IntegrationsManage, SettingsManage, ConfigurationTransfer, AppTemplatesManage,
        Pilotage, PilotageCosts,
        // Module functions (Entities/Modules, Functions), appended at the end.
        .. Modules.ModuleCatalog.Functions.Select(f => f.Id)
    ];
}

/// <summary>Areas of the interface.</summary>
public static class Spaces
{
    public const string Infrastructure = nameof(Infrastructure);
    public const string Labo = nameof(Labo);
    public const string Clients = nameof(Clients);
}
