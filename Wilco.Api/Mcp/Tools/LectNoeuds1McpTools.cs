using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: Nodes and maintenance": state and previews of maintenance, cluster power, Corosync,
///     host backup, disks and hardware of a node, network, adding and removing a node. Reads only: each tool takes over the
///     checks of an API action and calls the same service; a preview launches nothing. No password is taken or returned.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectNoeuds1McpTools(
    InfraMcpGate gate,
    IClusterNodeOpsService nodeOps,
    IClusterPowerService power,
    ICorosyncLinksService corosync,
    IHostBackupService hostBackups,
    IMaintenanceService maintenance,
    IMaintenanceScheduleService schedules,
    INodeDevicesService devices,
    INodeHardwareService hardware,
    INodeNetworkEditService network,
    INodeOnboardingService onboarding,
    INodeRemovalService removal,
    ILogger<LectNoeuds1McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string NodeHelp = "Node name.";
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    internal const string UpdateModeHelp = "Update mode: 'ssh', 'semaphore', 'console' or 'manual'. Omit for the first one available.";
    internal const string RebootHelp = "Reboot: 'IfRequired' (default), 'Always' or 'Never'.";
    internal const string NonMigratableHelp = "VMs that cannot migrate: 'Cancel' (default, refuse) or 'Shutdown' (stop them during the step).";

    [McpServerTool(Name = "preview_cluster_node_certificates", Title = "Preview the certificate renewal", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Preview of the certificate renewal of a datacenter: for each node the method (ACME, self-signed via the SSH key, or skipped) and the expiry. Nothing is renewed.")]
    [McpMirror(typeof(ClusterNodeOpsController), nameof(ClusterNodeOpsController.PreviewCertificatesAsync))]
    public Task<string> PreviewClusterNodeCertificatesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("One node only. Omit for all.")] [MaxLength(64)] string? node = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await nodeOps.PreviewCertificatesAsync(dc, ct, string.IsNullOrWhiteSpace(node) ? null : node), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cluster_power", Title = "Get the cluster power state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a cluster shutdown would do (nodes and running VMs in stop order, Ceph, HA), or what it stopped and what restarts. Reachable, blocked reasons, active job. Nothing is changed.")]
    [McpMirror(typeof(ClusterPowerController), nameof(ClusterPowerController.GetAsync))]
    public Task<string> GetClusterPowerAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await power.GetAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_corosync_link", Title = "Get the Corosync links", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Corosync links of the cluster, quorum read now (votes present, expected, needed), nodes, and the reason no link can be touched now. Nothing is changed.")]
    [McpMirror(typeof(CorosyncLinksController), nameof(CorosyncLinksController.GetAsync))]
    public Task<string> GetCorosyncLinkAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await corosync.GetAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_host_backup", Title = "Get the host backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Host backup of a node: where copies go (PBS, datastore, namespace), the copies there, the last nights, nightly setting, and what prevents a backup. Nothing is started.")]
    [McpMirror(typeof(HostBackupController), nameof(HostBackupController.GetAsync))]
    public Task<string> GetHostBackupAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await hostBackups.GetAsync(dc, node, ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "get_maintenance_status", Title = "Get the maintenance state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Per node: online, VMs waiting to come back, last evacuation, maintenance running now (job, phase), running guests, RAM, HA maintenance. Nothing is changed.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.StatusAsync))]
    public Task<string> GetMaintenanceStatusAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await maintenance.StatusAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_maintenance_changelog", Title = "Get a package changelog", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last entries of the changelog of a package waiting for an update on a node, with the fixed CVEs cited. Nothing is installed.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.ChangelogAsync))]
    public Task<string> GetMaintenanceChangelogAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Package name.")] [Required] [MaxLength(128)] string package,
        [Description("Version. Omit for the pending one.")] [MaxLength(128)] string? version = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await maintenance.ChangelogAsync(dc, node, package, string.IsNullOrWhiteSpace(version) ? null : version, ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "preview_maintenance_from_body", Title = "Preview a node maintenance", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Preview of a maintenance of one node with the chosen steps: checks, blocked reason, plan, guests, target nodes and their RAM, packages. Nothing is started.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.PreviewFromBodyAsync))]
    public Task<string> PreviewMaintenanceFromBodyAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(OperationsHelp)] [MaxLength(128)] string? operations = null,
        [Description(UpdateModeHelp)] [AllowedValues("ssh", "semaphore", "console", "manual")] string? updateMode = null,
        [Description(RebootHelp)] [AllowedValues("IfRequired", "Always", "Never")] string? reboot = null,
        [Description(NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Update in place only: nothing is emptied or restarted (default false).")] bool updateInPlace = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await maintenance.PreviewAsync(dc, node, NodeRequest(operations, updateMode, reboot, nonMigratable, updateInPlace), ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "get_maintenance_simulate", Title = "Simulate a node maintenance", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Dry run of the evacuation of one node with the chosen steps: where each VM would go, RAM of the targets before and after, what is refused. Nothing is moved.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.SimulateAsync))]
    public Task<string> GetMaintenanceSimulateAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(OperationsHelp)] [MaxLength(128)] string? operations = null,
        [Description(UpdateModeHelp)] [AllowedValues("ssh", "semaphore", "console", "manual")] string? updateMode = null,
        [Description(RebootHelp)] [AllowedValues("IfRequired", "Always", "Never")] string? reboot = null,
        [Description(NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Update in place only: nothing is emptied or restarted (default false).")] bool updateInPlace = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await maintenance.SimulateAsync(dc, node, NodeRequest(operations, updateMode, reboot, nonMigratable, updateInPlace), Gate.User, ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "preview_maintenance_cluster", Title = "Preview a cluster update", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Preview of the update of the whole cluster, server by server: nodes, update modes, checks (quorum, Ceph), HA master, blocked reason, proposed plan. Nothing is started.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.PreviewClusterAsync))]
    public Task<string> PreviewMaintenanceClusterAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(UpdateModeHelp)] [AllowedValues("ssh", "semaphore", "console", "manual")] string? updateMode = null,
        [Description(ActionHelp)] [AllowedValues("Update", "Reboot", "MoveOnly")] string? action = null,
        [Description(ByZoneHelp)] bool byZone = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await maintenance.PreviewClusterAsync(dc, Parse<MaintenanceUpdateMode>(updateMode, nameof(updateMode)),
                ClusterMaintenanceActions.Of(Parse<ClusterMaintenanceAction>(action, nameof(action)), false), ct, byZone), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_maintenance_plan_cluster", Title = "Get a cluster update plan", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Migration plan of a cluster update in the chosen server order (default: HA master last): per step the VMs moved, RAM of the targets, what stays or is stopped. Nothing is started.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.PlanClusterAsync))]
    public Task<string> GetMaintenancePlanClusterAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(ClusterOrderHelp)] [MaxLength(512)] string? order = null,
        [Description(ActionHelp)] [AllowedValues("Update", "Reboot", "MoveOnly")] string? action = null,
        [Description(NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Do not bring the moved VMs back between two servers (default false).")] bool keepMoved = false,
        [Description(ByZoneHelp)] bool byZone = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await maintenance.PlanClusterAsync(dc, ClusterRequest(order, action, nonMigratable, keepMoved, byZone), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_maintenance_simulate_cluster", Title = "Simulate a cluster update", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Dry run of a cluster update in the chosen server order: step by step where the VMs go, RAM of the targets, what is refused. Nothing is moved.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.SimulateClusterAsync))]
    public Task<string> GetMaintenanceSimulateClusterAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(ClusterOrderHelp)] [MaxLength(512)] string? order = null,
        [Description(ActionHelp)] [AllowedValues("Update", "Reboot", "MoveOnly")] string? action = null,
        [Description(NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Do not bring the moved VMs back between two servers (default false).")] bool keepMoved = false,
        [Description(ByZoneHelp)] bool byZone = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await maintenance.SimulateClusterAsync(dc, ClusterRequest(order, action, nonMigratable, keepMoved, byZone), Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_maintenance_schedule", Title = "List the scheduled maintenances", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Scheduled maintenances, nearest first: date, datacenter, node, who planned it, state (waiting, refused at the set time, or that of the job it started). Nothing is started.")]
    [McpMirror(typeof(MaintenanceSchedulesController), nameof(MaintenanceSchedulesController.ListAsync))]
    public Task<string> ListMaintenanceScheduleAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.MaintenanceSchedules(await schedules.ListAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_device_smart", Title = "Get the SMART of a disk", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("SMART of one disk of a node as Proxmox reads it (health, attributes). No test is started.")]
    [McpMirror(typeof(NodeDevicesController), nameof(NodeDevicesController.GetSmartAsync))]
    public Task<string> GetNodeDeviceSmartAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Disk, e.g. sda or /dev/sda.")] [Required] [MaxLength(128)] string disk,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await devices.GetSmartAsync(dc, node, InfraMcpRules.DevicePath(disk), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_device_hardware", Title = "Get the PCI and USB devices", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("PCI and USB devices of a node (for passthrough): id, vendor, class, IOMMU group, mapping. Nothing is changed.")]
    [McpMirror(typeof(NodeDevicesController), nameof(NodeDevicesController.GetHardwareAsync))]
    public Task<string> GetNodeDeviceHardwareAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await devices.GetHardwareAsync(dc, node.Trim(), ct), InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "get_node_device_mappings", Title = "Get the hardware mappings", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("PCI and USB hardware mappings of a datacenter (cluster-wide names for passthrough devices) and the VMs using them. Nothing is changed.")]
    [McpMirror(typeof(NodeDevicesController), nameof(NodeDevicesController.GetMappingsAsync))]
    public Task<string> GetNodeDeviceMappingsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await devices.GetMappingsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_hardware", Title = "Get the hardware of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Management card registered for a node and the hardware it reads (power, model, firmwares against the catalogue). The card password is never shown. Nothing is changed.")]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.GetAsync))]
    public Task<string> GetNodeHardwareAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await hardware.GetAsync(dc, node, ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "get_node_hardware_events", Title = "Get the hardware events", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Hardware event log of a node read from its management card (date, severity, text), one line each. Nothing is cleared.")]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.GetEventsAsync))]
    public Task<string> GetNodeHardwareEventsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await hardware.EventsAsync(dc, node, ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "get_node_network", Title = "Get the network of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Network of a node: interfaces, the management chain, pending changes, automatic rollback in progress. Nothing is changed.")]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.GetAsync))]
    public Task<string> GetNodeNetworkAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await network.GetAsync(dc, node, ct), InfraMcpRules.Limit(limit)), ct, node);

    [McpServerTool(Name = "get_node_onboarding_checks", Title = "Check a node to add", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Checks of a new host before joining the cluster: versions, repositories, clock, DNS, cards, MTU, Corosync, PBS, 2FA. No password is taken; nothing is changed.")]
    [McpMirror(typeof(NodeOnboardingController), nameof(NodeOnboardingController.ChecksAsync))]
    public Task<string> GetNodeOnboardingChecksAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Host name of the new node.")] [Required] [MaxLength(64)] string name,
        [Description("IPv4 address of the new node.")] [Required] [MaxLength(64)] string address,
        [Description("Address of the second Corosync link, if the cluster has two.")] [MaxLength(64)] string? link1 = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await onboarding.ChecksAsync(dc, new NodeJoinRequest { Name = name, Address = address, Link1 = string.IsNullOrWhiteSpace(link1) ? null : link1 }, Gate.User, ct),
            InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_onboarding_reachable", Title = "Test that a new node answers", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether a new host answers on its address (SSH with the application key) before joining the cluster. No password is taken; nothing is changed.")]
    [McpMirror(typeof(NodeOnboardingController), nameof(NodeOnboardingController.ReachableAsync))]
    public Task<string> GetNodeOnboardingReachableAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Host name of the new node.")] [Required] [MaxLength(64)] string name,
        [Description("IPv4 address of the new node.")] [Required] [MaxLength(64)] string address, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReachable(
            await onboarding.ReachableAsync(dc, new NodeJoinRequest { Name = name, Address = address }, Gate.User, ct)), ct);

    [McpServerTool(Name = "get_node_onboarding_cluster_state", Title = "Get the cluster state of a new node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Cluster state of a new host before joining: already in a cluster or not, its name and address as seen. Nothing is changed.")]
    [McpMirror(typeof(NodeOnboardingController), nameof(NodeOnboardingController.ClusterStateAsync))]
    public Task<string> GetNodeOnboardingClusterStateAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Host name of the new node.")] [Required] [MaxLength(64)] string name,
        [Description("IPv4 address of the new node.")] [Required] [MaxLength(64)] string address,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(
            await onboarding.ClusterStateAsync(dc, new NodeStepRequest { Name = name, Address = address }, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_removal", Title = "Get the node removal plan", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Nodes of a datacenter and, for the node chosen, the removal plan: steps, quorum without it, what refuses. Nothing is removed.")]
    [McpMirror(typeof(NodeRemovalController), nameof(NodeRemovalController.GetAsync))]
    public Task<string> GetNodeRemovalAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node to plan the removal of. Omit to list the nodes.")] [MaxLength(64)] string? node = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await removal.PageAsync(dc, string.IsNullOrWhiteSpace(node) ? null : node, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    internal const string OperationsHelp = "Steps kept, comma-separated among prepare, haMaintenance, evacuate, backupHost, update, reboot, control, haExit, return, shutdown. Omit for all.";
    internal const string ActionHelp = "'Update' (default), 'Reboot' (restart only) or 'MoveOnly' (empty then bring back, no update).";
    internal const string ClusterOrderHelp = "Server order, comma-separated node names, each once. Omit for the proposed order.";

    internal static MaintenanceRequest NodeRequest(string? operations, string? updateMode, string? reboot, string? nonMigratable, bool updateInPlace) =>
        new()
        {
            Operations = Operations(operations),
            UpdateMode = Parse<MaintenanceUpdateMode>(updateMode, nameof(updateMode)),
            Reboot = Parse<MaintenanceRebootMode>(reboot, nameof(reboot)) ?? MaintenanceRebootMode.IfRequired,
            NonMigratable = Parse<MaintenanceNonMigratable>(nonMigratable, nameof(nonMigratable)) ?? MaintenanceNonMigratable.Cancel,
            UpdateInPlace = updateInPlace
        };

    /// <summary>"Zone by zone": the same text for the four cluster maintenance tools.</summary>
    internal const string ByZoneHelp = "Nodes of one Ceph zone together (default false).";

    internal static ClusterUpdateRequest ClusterRequest(string? order, string? action, string? nonMigratable, bool keepMoved, bool byZone = false) =>
        new()
        {
            ByZone = byZone,
            Order = string.IsNullOrWhiteSpace(order) ? null : [.. order.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            Action = Parse<ClusterMaintenanceAction>(action, nameof(action)) ?? ClusterMaintenanceAction.Update,
            NonMigratable = Parse<MaintenanceNonMigratable>(nonMigratable, nameof(nonMigratable)) ?? MaintenanceNonMigratable.Cancel,
            KeepMoved = keepMoved
        };

    private static MaintenanceOperations Operations(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return MaintenanceOperations.All;
        var all = MaintenanceOperations.None;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            all |= Parse<MaintenanceOperations>(part, "operations") ?? MaintenanceOperations.None;
        return all;
    }

    internal static T? Parse<T>(string? text, string name)
        where T : struct, Enum =>
        string.IsNullOrWhiteSpace(text) ? null
            : Enum.TryParse<T>(text, true, out var value) && Enum.IsDefined(value) ? value
            : throw ApiException.BadRequest(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Mcp_LectN1_BadValue, name, text));
}
