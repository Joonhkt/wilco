using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: nodes": hardware mapping, adding a node (preview, entry, resumption), fixes of the new host
///     and of a node's settings, removal of a node, maintenance SSH key (create, delete, forget a fingerprint, try, script) and
///     optimizations (governor, subscription banner), of a datacenter or a PBS. Each tool takes over the checks of its API action
///     (<see cref="McpMirrorAttribute" />: roles, function and scope, node member of a group included, key limit, rate limit, refusals
///     audited), then the arming as on screen (object and value named in the request) and the same service. The root password of an addition
///     is write-only: never returned, logged or audited. The creation of the SSH key and its fingerprints only write in wilco (no
///     arming); deleting it cuts the maintenance of every node: a person agrees first.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SNoeudsMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    INodeDevicesService devices,
    INodeJoinService join,
    INodeOnboardingService onboarding,
    INodeRemovalService removal,
    INodeSshService ssh,
    IGuestServicesService services,
    IClusterNodeOpsService ops,
    INodeTuningService tuning,
    IPbsServerRepository pbsServers,
    IDatacenterRepository datacenters,
    IJobRunner jobs,
    ILogger<SNoeudsMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string NodeHelp = "Node name, as in list_nodes.";
    private const string HostHelp = "Datacenter (id, name or number) or PBS server (id or name) the host belongs to.";
    private const string PbsHelp = "PBS server id or name (see list_pbs).";
    private const string NewName = "Host name of the new node.";
    private const string NewAddress = "IPv4 address of the new node (SSH and first Corosync link).";
    private const string Link1 = "Address of the second Corosync link, when the cluster has two.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ mapping

    [McpServerTool(Name = "create_node_device_mapping", Title = "Create a PCI or USB mapping", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a PCI or USB mapping of the datacenter, one device per node (Datacenter > Mappings). Needs Mapping.Modify on the Proxmox token." + Arming)]
    [McpMirror(typeof(NodeDevicesController), nameof(NodeDevicesController.CreateMappingAsync))]
    public Task<string> CreateNodeDeviceMappingAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Mapping name.")] [Required] [MaxLength(64)] string name,
        [Description("pci or usb.")] [Required] [AllowedValues("pci", "usb")] string type,
        [Description("One device per node: node=path, node=path=vendor:device or node=path=vendor:device=iommuGroup (see get_node_device_hardware).")]
        [Required] [MaxLength(32)] string[] entries,
        [Description("Description.")] [MaxLength(255)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CreateNodeDeviceMappingAsync), datacenter, ct);
            var (parsed, error) = InfraMcpRules.MappingEntries(entries);
            if (error is not null || parsed.Count == 0)
                throw await RefusedAsync(gate, GetType(), nameof(CreateNodeDeviceMappingAsync), error ?? string.Format(C, Messages.Mcp_SNoeuds_BadEntry, ""));
            var request = new HardwareMappingCreateRequest { Name = name.Trim(), Type = type, Description = TextRules.NullIfBlank(description), Entries = parsed };
            return await ArmedAsync(gate, inventory, GetType(), nameof(CreateNodeDeviceMappingAsync), dc, TokenArmingRules.MappingCreate, $"{type} {request.Name}",
                async () => InfraMcpRules.Done(F(Messages.Mcp_SNoeuds_Mapping, request.Name),
                    InfraMcpRules.Mappings(await devices.CreateMappingAsync(dc.Id, request, gate.User, ct), InfraMcpRules.MaxLimit)), ct);
        });

    // ------------------------------------------------------------------ adding a node

    [McpServerTool(Name = "preview_node_join", Title = "Check before adding a node", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Checks before adding a node to the cluster (SSH key, name, version, VMs, quorum, Corosync network), read over the SSH key; nothing changes.")]
    [McpMirror(typeof(NodeJoinController), nameof(NodeJoinController.PreviewAsync))]
    public Task<string> PreviewNodeJoinAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NewName)] [Required] [MaxLength(63)] string name,
        [Description(NewAddress)] [Required] [MaxLength(45)] string address,
        [Description(Link1)] [MaxLength(45)] string? link1 = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = Tool();
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), tool, false, ct);
            return InfraMcpRules.NodeJoinPreview(await join.PreviewAsync(dc.Id, JoinRequest(name, address, link1, null), gate.User, ct));
        });

    [McpServerTool(Name = "join_node_join", Title = "Add a node to the cluster", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add the node to the cluster: checks again, then pvecm add over the SSH key and wait for it. Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(NodeJoinController), nameof(NodeJoinController.JoinAsync))]
    public Task<string> JoinNodeJoinAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NewName)] [Required] [MaxLength(63)] string name,
        [Description(NewAddress)] [Required] [MaxLength(45)] string address,
        [Description("Root password of a node of the cluster, typed by the user. Never logged, never returned.")] [Required] [MaxLength(256)] string password,
        [Description(Link1)] [MaxLength(45)] string? link1 = null,
        [Description("SSH fingerprint of the new node (preview_node_join), compared on the node by the user, who also ticks it in the interface.")] [MaxLength(128)] string? hostKey = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(JoinNodeJoinAsync), datacenter, ct);
            var request = JoinRequest(name, address, link1, password) with { HostKey = TextRules.NullIfBlank(hostKey) };
            return await ArmedAsync(gate, inventory, GetType(), nameof(JoinNodeJoinAsync), dc, TokenArmingRules.NodeJoinAdd, $"{request.Name} {request.Address}",
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SNoeuds_NewNode, request.Name), await join.JoinAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "resume_node_join", Title = "Resume adding a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Resume an add stopped after the node entered the cluster: same job, waits for the node and goes on, without pvecm add again." + Arming)]
    [McpMirror(typeof(NodeJoinController), nameof(NodeJoinController.ResumeAsync))]
    public Task<string> ResumeNodeJoinAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Job id of the add (see list_jobs).")] [Required] [MaxLength(64)] string jobId, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ResumeNodeJoinAsync), datacenter, ct);
            var id = jobId.Trim();
            // The request names the job by its title ("Ajouter le nœud pve4"), never by an identifier; a job of another datacenter is unknown.
            var job = jobs.Get(id) ?? await jobs.GetAsync(id, ct);
            if (job is null || !string.Equals(job.DatacenterId, dc.Id, StringComparison.Ordinal))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, Messages.Jobs_NotFound);
            return await ArmedAsync(gate, inventory, GetType(), nameof(ResumeNodeJoinAsync), dc, TokenArmingRules.NodeJoinResume, job.Title,
                async () => InfraMcpRules.EcrJob(job.Title, await join.ResumeAsync(dc.Id, id, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "fix_node_onboarding", Title = "Fix a check of a new node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Fix one check of the new host over the SSH key (the fix is computed by the application). Package updates start a job; renaming the cards reboots it." + Arming)]
    [McpMirror(typeof(NodeOnboardingController), nameof(NodeOnboardingController.FixAsync))]
    public Task<string> FixNodeOnboardingAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NewName)] [Required] [MaxLength(63)] string name,
        [Description(NewAddress)] [Required] [MaxLength(45)] string address,
        [Description("Check code: versions, repos, clock, dns, nics, mtu, corosync, pbs or tfa.")] [Required] [MaxLength(32)] string code,
        [Description(Link1)] [MaxLength(45)] string? link1 = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(FixNodeOnboardingAsync), datacenter, ct);
            var request = new NodeFixRequest { Name = name.Trim(), Address = address.Trim(), Link1 = TextRules.NullIfBlank(link1), Code = code.Trim() };
            return await ArmedAsync(gate, inventory, GetType(), nameof(FixNodeOnboardingAsync), dc, TokenArmingRules.NodePrepareFix, $"{request.Name} {request.Code}",
                async () => InfraMcpRules.NodeFix(F(Messages.Mcp_SNoeuds_NewNode, request.Name), await onboarding.FixAsync(dc.Id, request, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ removal and settings of a node

    [McpServerTool(Name = "remove_node_removal", Title = "Remove a node from the cluster", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove the node from the cluster in one job (VMs, HA, Ceph, config, shutdown, delnode); see get_node_removal. The user types " +
                 "the node name as confirmName; poweredOff only if they checked it is off." + Arming)]
    [McpMirror(typeof(NodeRemovalController), nameof(NodeRemovalController.RemoveAsync))]
    public Task<string> RemoveNodeRemovalAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("The exact node name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        [Description("Offline node whose plan says offUnproven: true once the user has checked it is powered off (never on your own).")] bool poweredOff = false,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(RemoveNodeRemovalAsync), datacenter, ct);
            var name = node.Trim();
            if (!InfraMcpRules.ConfirmsObject(confirmName, name))
                throw await RefusedAsync(gate, GetType(), nameof(RemoveNodeRemovalAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            return await ArmedAsync(gate, inventory, GetType(), nameof(RemoveNodeRemovalAsync), dc, TokenArmingRules.NodeRemoval, name,
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SNoeuds_Node, name),
                    await removal.RemoveAsync(dc.Id, name, new NodeRemovalRequest { Confirm = confirmName.Trim(), PoweredOff = poweredOff }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "fix_node_setting", Title = "Fix repos, NTP or DNS of a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Set the repositories, NTP or DNS of a node like the other nodes, over the SSH key (Configure the host). Returns the checks read again." + Arming)]
    [McpMirror(typeof(NodeSettingsController), nameof(NodeSettingsController.FixAsync))]
    public Task<string> FixNodeSettingAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("repos, clock or dns.")] [Required] [AllowedValues("repos", "clock", "dns")] string code, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = Tool();
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            var name = node.Trim();
            // Node member of an object group: this node only, like the API ("node" check of the action).
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, Node: name), tool, true, ct);
            return await ArmedAsync(gate, inventory, GetType(), nameof(FixNodeSettingAsync), dc, TokenArmingRules.NodeSettingFix, $"{name} {code}",
                async () => InfraMcpRules.NodeFix(F(Messages.Mcp_SNoeuds_Node, name), await onboarding.FixSettingAsync(dc.Id, name, code, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ maintenance SSH key

    [McpServerTool(Name = "create_node_ssh_key", Title = "Create the maintenance SSH key", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create the maintenance SSH key of the application (refused if one exists). The private key stays in the application; returns the public fingerprint and the " +
                 "command to paste on each node.")]
    [McpMirror(typeof(NodeSshController), nameof(NodeSshController.CreateKeyAsync))]
    public Task<string> CreateNodeSshKeyAsync(CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var status = await Audited(() => ssh.CreateKeyAsync(gate.User, ct));
            // Like the action: VMs that were unreadable for lack of a key are re-read right away.
            services.RetryUnreadable();
            return InfraMcpRules.NodeSshStatus(status);
        });

    [McpServerTool(Name = "delete_node_ssh_key", Title = "Delete the maintenance SSH key", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the maintenance SSH key and the pinned host fingerprints; it stays to remove from authorized_keys on the nodes. Ask the user " +
                 "to type the key fingerprint as confirmName." + Arming)]
    [McpMirror(typeof(NodeSshController), nameof(NodeSshController.DeleteKeyAsync))]
    public Task<string> DeleteNodeSshKeyAsync(
        [Description("The key fingerprint (SHA256:…), typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(128)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var status = await ssh.GetStatusAsync(ct);
            if (!status.HasKey || !InfraMcpRules.ConfirmsObject(confirmName, status.Fingerprint))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            return await SensitiveMcpSteps.ArmedOnProductionAsync(gate, datacenters, TokenArmingRules.NodeSshKeyDelete, status.Fingerprint!, () => Audited(async () =>
            {
                await ssh.DeleteKeyAsync(gate.User, ct);
                return InfraMcpRules.Done(Messages.Mcp_SNoeuds_SshKey);
            }), ct);
        });

    [McpServerTool(Name = "forget_node_ssh_host", Title = "Forget the pinned fingerprint of a host", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Forget the pinned SSH fingerprint of a node or PBS (reinstalled host): the next connection pins the new one.")]
    [McpMirror(typeof(NodeSshController), nameof(NodeSshController.ForgetHostAsync))]
    public Task<string> ForgetNodeSshHostAsync([Description(HostHelp)] [Required] [MaxLength(64)] string host,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var (endpoint, _) = await HostAsync(host, ct);
            var name = node.Trim();
            await Audited(async () =>
            {
                await ssh.ForgetHostAsync(endpoint.Id, name, gate.User, ct);
                return true;
            });
            return InfraMcpRules.Done(F(Messages.Mcp_SNoeuds_Node, name));
        });

    [McpServerTool(Name = "test_node_ssh", Title = "Try the SSH key on a host", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Try the maintenance SSH key on a node or PBS (script check command, nothing changes); pins its fingerprint the first time.")]
    [McpMirror(typeof(NodeSshController), nameof(NodeSshController.TestAsync))]
    public Task<string> TestNodeSshAsync([Description(HostHelp)] [Required] [MaxLength(64)] string host,
        [Description(NodeHelp + " For a PBS: its node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var (endpoint, _) = await HostAsync(host, ct);
            var name = node.Trim();
            var result = await Audited(() => ssh.TestAsync(endpoint.Id, name, gate.User, ct));
            if (result.Success)
                services.RetryUnreadable();
            return InfraMcpRules.NodeSshTest(F(Messages.Mcp_SNoeuds_Node, name), result);
        });

    [McpServerTool(Name = "update_node_ssh_script", Title = "Update the maintenance script of a host", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Replace the maintenance script of a node or PBS by the one of the application (self-update, script recent enough)." + Arming)]
    [McpMirror(typeof(NodeSshController), nameof(NodeSshController.UpdateScriptAsync))]
    public Task<string> UpdateNodeSshScriptAsync([Description(HostHelp)] [Required] [MaxLength(64)] string host,
        [Description(NodeHelp + " For a PBS: its node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var (endpoint, kind) = await HostAsync(host, ct);
            var name = node.Trim();
            return await gate.RunArmedAsync([new McpGesture(endpoint, TokenArmingRules.NodeScriptUpdate, null, TokenArmingRules.ObjectName(name), Kind: kind)],
                () => Audited(async () => InfraMcpRules.NodeSshTest(F(Messages.Mcp_SNoeuds_Node, name), await ssh.UpdateScriptAsync(endpoint.Id, name, gate.User, ct))), ct);
        });

    [McpServerTool(Name = "start_node_ssh_script_pbs", Title = "Update the script and banner of a PBS", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("On a PBS: update the maintenance script and/or remove the no-subscription banner, as one job (wait_job)." + Arming)]
    [McpMirror(typeof(NodeSshScriptsController), nameof(NodeSshScriptsController.StartPbsAsync))]
    public Task<string> StartNodeSshScriptPbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string pbs,
        [Description("Update the script (default true).")] bool updateScript = true,
        [Description("Remove the no-subscription banner (default true).")] bool removeNag = true, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await PbsAsync(pbs, ct);
            var what = string.Join(" + ", new[] { updateScript ? "script" : null, removeNag ? "nag" : null }.OfType<string>());
            return await gate.RunArmedAsync([new McpGesture(server, TokenArmingRules.PbsSshScripts, null, TokenArmingRules.ObjectName($"{server.Name} {what}"),
                    Kind: TokenArmingTarget.Pbs)],
                () => Audited(async () => InfraMcpRules.EcrJob(server.Name,
                    await ops.StartPbsScriptsAsync(server.Id, new NodeScriptsRequest { UpdateScript = updateScript, RemoveNag = removeNag }, gate.User, ct))), ct);
        });

    // ------------------------------------------------------------------ optimisations

    [McpServerTool(Name = "set_node_tuning_governor", Title = "Set the CPU governor of a node", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the CPU governor of a node (kept after a reboot) and remember it for the node, or follow the setting (followDefault)." + Arming)]
    [McpMirror(typeof(NodeTuningController), nameof(NodeTuningController.SetGovernorAsync))]
    public Task<string> SetNodeTuningGovernorAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Governor (performance, powersave, schedutil, ondemand, conservative); ignored with followDefault.")] [MaxLength(32)] string? governor = null,
        [Description("Follow the governor of the settings and forget the node's own choice.")] bool followDefault = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(SetNodeTuningGovernorAsync), datacenter, ct);
            var name = node.Trim();
            var wanted = followDefault ? Messages.Mcp_SNoeuds_DefaultGovernor : governor?.Trim() ?? "";
            if (wanted.Length == 0)
                throw await RefusedAsync(gate, GetType(), nameof(SetNodeTuningGovernorAsync), Messages.Mcp_SNoeuds_GovernorMissing);
            return await ArmedAsync(gate, inventory, GetType(), nameof(SetNodeTuningGovernorAsync), dc, TokenArmingRules.NodeGovernorSet, $"{name} → {wanted}",
                async () => InfraMcpRules.NodeTuning(F(Messages.Mcp_SNoeuds_Node, name),
                    await tuning.SetGovernorAsync(dc.Id, name, governor?.Trim() ?? "", gate.User, followDefault, ct)), ct);
        });

    [McpServerTool(Name = "remove_node_tuning_nag", Title = "Remove the subscription banner of a node", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Remove the no-subscription banner of a node (applied again after each update)." + Arming)]
    [McpMirror(typeof(NodeTuningController), nameof(NodeTuningController.RemoveNodeNagAsync))]
    public Task<string> RemoveNodeTuningNagAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(RemoveNodeTuningNagAsync), datacenter, ct);
            var name = node.Trim();
            return await ArmedAsync(gate, inventory, GetType(), nameof(RemoveNodeTuningNagAsync), dc, TokenArmingRules.NodeNag, name,
                async () => InfraMcpRules.NodeTuning(F(Messages.Mcp_SNoeuds_Node, name), await tuning.RemoveNagAsync(EndpointKind.Pve, dc.Id, name, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "remove_node_tuning_pbs_nag", Title = "Remove the subscription banner of a PBS", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Remove the no-subscription banner of a PBS (applied again after each update started by the application)." + Arming)]
    [McpMirror(typeof(NodeTuningController), nameof(NodeTuningController.RemovePbsNagAsync))]
    public Task<string> RemoveNodeTuningPbsNagAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string pbs, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await PbsAsync(pbs, ct);
            return await gate.RunArmedAsync([new McpGesture(server, TokenArmingRules.PbsNag, null, TokenArmingRules.ObjectName(server.Name), Kind: TokenArmingTarget.Pbs)],
                () => Audited(async () => InfraMcpRules.NodeTuning(server.Name,
                    await tuning.RemoveNagAsync(EndpointKind.Pbs, server.Id, NodeSshRules.PbsNode, gate.User, ct))), ct);
        });

    // ------------------------------------------------------------------ commun

    private static NodeJoinRequest JoinRequest(string name, string address, string? link1, string? password) =>
        new() { Name = name.Trim(), Address = address.Trim(), Link1 = TextRules.NullIfBlank(link1), Password = password };

    /// <summary>
    ///     Host of the SSH key (datacenter or PBS) then the checks of the mirrored action: a PBS by its identifier or its name, otherwise a
    ///     datacenter visible to the person (unknown: refusal traced).
    /// </summary>
    private async Task<(DatacenterRecord Endpoint, TokenArmingTarget Kind)> HostAsync(string host, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var tool = Tool(method);
        if (await FindPbsAsync(host, ct) is { } server)
        {
            await gate.CheckAsync(Mirror(method), new McpTarget(server.Id), tool, true, ct);
            // Name of both a PBS and a visible datacenter: neither one is chosen silently (said after the PBS gate, never to whoever does not see it).
            if (InfraMcpRules.AmbiguousHost(host, server.Id, await gate.FindDatacenterAsync(host, ct)) is { } ambiguous)
                throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, ambiguous);
            return (server, TokenArmingTarget.Pbs);
        }

        var dc = await gate.DatacenterAsync(host, ct, tool);
        await gate.CheckAsync(Mirror(method), new McpTarget(dc.Id), tool, true, ct);
        return (await inventory.GetDatacenterAsync(dc.Id, ct), TokenArmingTarget.Datacenter);
    }

    /// <summary>PBS server by its identifier or its name, then the checks of the mirrored action on it; unknown: refusal traced (404).</summary>
    private async Task<DatacenterRecord> PbsAsync(string pbs, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var tool = Tool(method);
        var server = await FindPbsAsync(pbs, ct);
        await gate.CheckAsync(Mirror(method), new McpTarget(server?.Id ?? pbs.Trim()), tool, true, ct);
        return server ?? throw await gate.RefusedAsync(tool, StatusCodes.Status404NotFound, F(Messages.Error_Pbs_NotFound, pbs.Trim()));
    }

    private async Task<DatacenterRecord?> FindPbsAsync(string id, CancellationToken ct)
    {
        var wanted = id.Trim();
        return await pbsServers.GetAsync(wanted, ct) is { Kind: EndpointKind.Pbs } byId
            ? byId
            : (await pbsServers.GetAllAsync(ct)).FirstOrDefault(s => s.Kind == EndpointKind.Pbs && string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Refusal of the service (right, unknown host or node): traced under "MCP outil"; a locked host is left to the arming.</summary>
    private async Task<T> Audited<T>(Func<Task<T>> act, [CallerMemberName] string method = "")
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(Tool(method), ex.StatusCode, ex.Message);
        }
    }

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
