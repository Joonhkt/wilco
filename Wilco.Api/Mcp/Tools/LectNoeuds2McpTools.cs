using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: nodes, settings and tools": settings of a node, maintenance SSH key, optimizations, page, network,
///     disks, services and tasks of a node, previews and reports of the Tools. Reads only: each tool takes over the checks of an API
///     action (<see cref="McpMirrorAttribute" />) and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectNoeuds2McpTools(
    InfraMcpGate gate,
    INodeOnboardingService onboarding,
    INodeSshService ssh,
    IClusterNodeOpsService ops,
    INodeTuningService tuning,
    INodeService nodes,
    INodeHardwareService hardware,
    IDiskEncryptionService encryption,
    IInventoryService inventory,
    IToolsService tools,
    IReportsService reports,
    IJobRunner jobs,
    IInfraScope scope,
    ILogger<LectNoeuds2McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string NodeHelp = "Node name (see list_nodes).";
    private const string RefreshHelp = "Read again without waiting (default false).";

    [McpServerTool(Name = "get_node_setting", Title = "Get the settings of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Repositories, time (NTP) and DNS of one node compared with the other nodes of the cluster: what differs and why. Nothing is changed.")]
    [McpMirror(typeof(NodeSettingsController), nameof(NodeSettingsController.GetAsync))]
    public Task<string> GetNodeSettingAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await onboarding.SettingsAsync(dc, node.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "get_node_ssh", Title = "Get the maintenance SSH key", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of the SSH maintenance key of the nodes: public key, fingerprint, install command to paste on a node, script version, hosts reached. The private key is never shown.")]
    [McpMirror(typeof(NodeSshController), nameof(NodeSshController.GetAsync))]
    public Task<string> GetNodeSshAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ssh.GetStatusAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_ssh_script", Title = "Get the script version of every host", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Version of the maintenance script on each reached host (nodes and PBS) against the one the app ships; the install command when a host must be pasted again. Nothing is read again.")]
    [McpMirror(typeof(NodeSshScriptsController), nameof(NodeSshScriptsController.GetAsync))]
    public Task<string> GetNodeSshScriptAsync([Description("Only one datacenter. Omit for all, PBS included.")] [MaxLength(64)] string? datacenter = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(datacenter)
            ? ReadAsync(async () => InfraMcpRules.Describe(await ops.ScriptHostsAsync(null, ct), InfraMcpRules.Limit(limit)), ct)
            : ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await ops.ScriptHostsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_tuning_datacenter", Title = "Get the optimisations of the nodes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Optimisations of each node of a datacenter: CPU governor in place, proposed and wanted, subscription banner, script version. Nothing is changed.")]
    [McpMirror(typeof(NodeTuningController), nameof(NodeTuningController.GetDatacenterAsync))]
    public Task<string> GetNodeTuningDatacenterAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await tuning.GetAsync(EndpointKind.Pve, dc, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_tuning_pbs", Title = "Get the optimisations of a PBS", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Optimisations of one PBS server: subscription banner and script version. Nothing is changed.")]
    [McpMirror(typeof(NodeTuningController), nameof(NodeTuningController.GetPbsAsync))]
    public Task<string> GetNodeTuningPbsAsync([Description("PBS server id, from list_pbs.")] [Required] [MaxLength(64)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await tuning.GetAsync(EndpointKind.Pbs, id.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_datacenters_nodes", Title = "List the datacenters with their nodes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Each datacenter I can see with its nodes: protection, quorum, totals, HA, then per node versions, reboot needed, pending updates and missing management card. Richer than list_nodes.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetAllAsync))]
    public Task<string> ListDatacentersNodesAsync([Description("Read the versions and updates again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var all = await nodes.GetAllAsync(Gate.User, refresh, ct);
            var marked = new List<DatacenterNodesDto>();
            foreach (var dc in all)
                marked.Add(InfraMcpRules.WithManagementCards(dc, dc.Nodes.Count == 0 ? new HashSet<string>() : await hardware.NodesWithCardAsync(dc.Datacenter.Id, ct)));
            return InfraMcpRules.Describe(marked, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_datacenter_nodes", Title = "Get the nodes of a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One datacenter and its nodes: protection, quorum, totals, HA, then per node versions, reboot needed, pending updates and missing management card.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetDatacenterAsync))]
    public Task<string> GetDatacenterNodesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Read the versions and updates again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var page = await nodes.GetDatacenterAsync(dc, Gate.User, refresh, ct);
            return InfraMcpRules.Describe(InfraMcpRules.WithManagementCards(page, page.Nodes.Count == 0 ? new HashSet<string>() : await hardware.NodesWithCardAsync(dc, ct)),
                InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_node", Title = "Get a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Sheet of one node: status (CPU, load, RAM, swap, system disk, kernel, boot), versions and updates, subscription, certificates, VMs and CTs, storages, HA resources.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetNodeAsync))]
    public Task<string> GetNodeAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Read packages, versions, subscription and certificates again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await nodes.GetNodeAsync(dc, node.Trim(), Gate.User, refresh, ct), InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "get_node_interfaces", Title = "Get the network interfaces of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Network of one node: bridges, bonds, VLANs and cards with addresses, gateways, ports, bond mode, state and link speed when it can be read. Nothing is changed.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetNetworkAsync))]
    public Task<string> GetNodeInterfacesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var interfaces = await nodes.GetNetworkAsync(dc, node.Trim(), Gate.User, ct);
            // Network card speed: optional SSH read, the list is shown without it if it fails (like the API).
            IReadOnlyDictionary<string, int> speeds = new Dictionary<string, int>();
            if (interfaces.Any(i => i.Type == "eth"))
            {
                try
                {
                    speeds = await tuning.NicSpeedsAsync(dc, node.Trim(), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // No speed: the list is the Proxmox one.
                }
            }

            return InfraMcpRules.Describe(InfraMcpRules.WithLinkSpeeds(interfaces, speeds), InfraMcpRules.Limit(limit));
        }, ct, node.Trim());

    [McpServerTool(Name = "get_node_disks", Title = "Get the disks of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Disks of one node: physical disks (model, size, type, SMART, wear), ZFS pools, LVM-thin, and Ceph on the node (OSD, monitor, manager). Same thresholds as Health.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetDisksAsync))]
    public Task<string> GetNodeDisksAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await nodes.GetDisksAsync(dc, node.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "get_node_disk_sed", Title = "Get the hardware encryption of the disks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Hardware encryption (self-encrypting drive, TCG Opal) of each disk of one node, read through the maintenance key and kept for a while. Unreadable node: the reason. Nothing is changed.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetDiskSedAsync))]
    public Task<string> GetNodeDiskSedAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            // Scope, node known and online: checked as for the Disks tab, then reading of the encryption (like the API).
            await nodes.GetDisksAsync(dc, node.Trim(), Gate.User, ct);
            return InfraMcpRules.Describe(await encryption.NodeAsync(await inventory.GetDatacenterAsync(dc, ct), node.Trim(), ct), InfraMcpRules.Limit(limit));
        }, ct, node.Trim());

    [McpServerTool(Name = "get_node_services", Title = "Get the services of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Services of one node (pveproxy, pvedaemon, corosync, pve-cluster, pve-ha-lrm...) and the state of the local HA agent; a failed or stopped enabled service is flagged.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetServicesAsync))]
    public Task<string> GetNodeServicesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await nodes.GetServicesAsync(dc, node.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "get_node_tasks", Title = "Get the tasks of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent tasks of one node, running ones included, newest first, linked to the app job that started them when there is one: type, state, start, end, user.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetTasksAsync))]
    public Task<string> GetNodeTasksAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(InfraMcpRules.ShownUpids(await jobs.LinkReadableTasksAsync(await nodes.GetTasksAsync(dc, node.Trim(), Gate.User, ct), scope, dc, ct)), InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "preview_tool", Title = "Preview a tool on a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a tool would do, VM by VM: onboot, ha, ostype, disk-move, evacuate, return, cloudinit or qemu-refresh. 'choice' is the tool's choice (source storage, node...). Read only: nothing is changed.")]
    [McpMirror(typeof(ToolsController), nameof(ToolsController.PreviewAsync))]
    public Task<string> PreviewToolAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Tool.")] [Required] [AllowedValues("onboot", "ha", "ostype", "disk-move", "evacuate", "return", "cloudinit", "qemu-refresh")] string tool,
        [Description("Choice of the tool (source storage, node to empty...). Omit when the tool has none.")] [MaxLength(128)] string? choice = null,
        [Description("Option of the tool (evacuate: include stopped VMs; qemu-refresh: every VM on Ceph). Default false.")] bool option = false,
        [Description("Evacuate: the node would first go into HA maintenance. Default false.")] bool haMaintenance = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await tools.PreviewAsync(dc, tool, string.IsNullOrWhiteSpace(choice) ? null : choice.Trim(), option, haMaintenance, ct),
            InfraMcpRules.Limit(limit)), ct, tool: tool);

    [McpServerTool(Name = "get_tool_evacuated", Title = "Get the VMs still away from their node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("VMs that left their node through a maintenance and are not back yet. Empty when none.")]
    [McpMirror(typeof(ToolsController), nameof(ToolsController.EvacuatedAsync))]
    public Task<string> GetToolEvacuatedAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await tools.EvacuatedAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_tool_capacity", Title = "Get the capacity report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Capacity of a datacenter: CPU and RAM overcommit per node, and whether the cluster holds when a node is lost. Last background reading; 'refresh' reads again.")]
    [McpMirror(typeof(ToolsController), nameof(ToolsController.CapacityAsync))]
    public Task<string> GetToolCapacityAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(RefreshHelp)] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await reports.CapacityAsync(dc, refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_tool_updates", Title = "Get the updates of the nodes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("apt updates available per node of a datacenter (a kernel means a reboot). Last background reading; 'refresh' reads again.")]
    [McpMirror(typeof(ToolsController), nameof(ToolsController.UpdatesAsync))]
    public Task<string> GetToolUpdatesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(RefreshHelp)] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await reports.UpdatesAsync(dc, refresh, ct), InfraMcpRules.Limit(limit)), ct);
}
