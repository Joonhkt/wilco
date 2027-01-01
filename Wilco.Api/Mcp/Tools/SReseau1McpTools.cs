using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: network (1)": corosync links, aligned network names, network of a node (written as pending,
///     applied with automatic rollback, kept, reverted) and devices, tunnels and VLANs of the Network report. Each tool takes over the checks of
///     its API action (<see cref="McpMirrorAttribute" />): the network of a node, checked on the node by the API, is checked here on the whole
///     datacenter (never more open). Actions towards Proxmox are armed as on screen (object and value named in the request); the Network
///     report only writes to the database, without arming, as on screen.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SReseau1McpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    ICorosyncLinksService corosync,
    INetworkService network,
    INetworkAlignmentService alignment,
    INodeNetworkEditService nodes,
    IAccessContext access,
    ILogger<SReseau1McpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Node = "Node name.";
    private const string Typed = "The exact name, typed by the user to confirm (never filled in by you).";
    private const string Cluster = "The cluster name, typed by the user to confirm (never filled in by you).";
    private const string Link = "Corosync link number, 1 to 7 (link 0 is never touched).";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ corosync

    [McpServerTool(Name = "edit_corosync_link", Title = "Change a corosync link", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change corosync link 1-7 (addresses, priority), one node at a time, rolled back if the quorum drops. See get_corosync_link. " +
                 "Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(CorosyncLinksController), nameof(CorosyncLinksController.EditAsync))]
    public Task<string> EditCorosyncLinkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Link)] [Range(1, 7)] int link,
        [Description(Cluster)] [Required] [MaxLength(64)] string confirmName,
        [Description("New addresses as node=address; nodes left out keep theirs.")] [MaxLength(64)] string[]? addresses = null,
        [Description("knet priority 0-255. Omit to keep it.")] [Range(0, 255)] int? priority = null,
        [Description("Remove the priority.")] bool clearPriority = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(EditCorosyncLinkAsync), datacenter, ct);
            var wanted = InfraMcpRules.CorosyncAddresses(addresses)
                         ?? throw await RefusedAsync(gate, GetType(), nameof(EditCorosyncLinkAsync), Messages.Mcp_SReseau_CorosyncAddressesBad);
            await ConfirmClusterAsync(nameof(EditCorosyncLinkAsync), dc, confirmName, ct);
            var request = new CorosyncLinkEditRequest
            {
                Link = link, Addresses = new Dictionary<string, string>(wanted, StringComparer.Ordinal), Priority = priority, ClearPriority = clearPriority,
                Confirm = confirmName.Trim()
            };
            return await ArmedAsync(gate, inventory, GetType(), nameof(EditCorosyncLinkAsync), dc, TokenArmingRules.CorosyncLinkEdit,
                InfraMcpRules.CorosyncEditName(link, wanted, priority, clearPriority), async () =>
                    InfraMcpRules.EcrJob(F(Messages.Mcp_SReseau_CorosyncLink, link), await corosync.EditAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "remove_corosync_link", Title = "Remove a corosync link", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove corosync link 1-7; never link 0 nor the last reachable one; rolled back if the quorum drops. Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(CorosyncLinksController), nameof(CorosyncLinksController.RemoveAsync))]
    public Task<string> RemoveCorosyncLinkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Link)] [Range(1, 7)] int link,
        [Description(Cluster)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(RemoveCorosyncLinkAsync), datacenter, ct);
            await ConfirmClusterAsync(nameof(RemoveCorosyncLinkAsync), dc, confirmName, ct);
            var request = new CorosyncLinkRemoveRequest { Link = link, Confirm = confirmName.Trim() };
            return await ArmedAsync(gate, inventory, GetType(), nameof(RemoveCorosyncLinkAsync), dc, TokenArmingRules.CorosyncLinkRemove,
                string.Create(CultureInfo.InvariantCulture, $"link{link}"), async () =>
                    InfraMcpRules.EcrJob(F(Messages.Mcp_SReseau_CorosyncLink, link), await corosync.RemoveAsync(dc.Id, request, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ Network report (database only)

    [McpServerTool(Name = "add_network_device", Title = "Declare a network device", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Declare a gateway, firewall, router or switch in the Network report (the application only, nothing in Proxmox). One address per device.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.AddDeviceAsync))]
    public Task<string> AddNetworkDeviceAsync([Description("Name.")] [Required] [MaxLength(128)] string name,
        [Description("IPv4 or IPv6 address.")] [Required] [MaxLength(64)] string ip,
        [Description("Role.")] [AllowedValues("Gateway", "Firewall", "Router", "Switch")] string role = "Gateway",
        [Description("Description.")] [MaxLength(500)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(AddNetworkDeviceAsync), null, async _ =>
        {
            var saved = await network.SaveDeviceAsync(null, Device(name, ip, role, description), gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Device, $"{saved.Name} ({saved.Ip}) id={saved.Id}"));
        }, ct));

    [McpServerTool(Name = "update_network_device", Title = "Change a network device", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a device of the Network report (id from get_network_report); what is left out is kept. The application only, nothing in Proxmox.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.UpdateDeviceAsync))]
    public Task<string> UpdateNetworkDeviceAsync([Description("Device id.")] [Required] [MaxLength(64)] string id,
        [Description("Name. Omit to keep it.")] [MaxLength(128)] string? name = null,
        [Description("Address. Omit to keep it.")] [MaxLength(64)] string? ip = null,
        [Description("Role. Omit to keep it.")] [AllowedValues("Gateway", "Firewall", "Router", "Switch")] string? role = null,
        [Description("Description; empty to clear. Omit to keep it.")] [MaxLength(500)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(UpdateNetworkDeviceAsync), null, async _ =>
        {
            var current = await DeviceAsync(id, ct);
            var request = Device(name ?? current.Name, ip ?? current.Ip, role ?? current.Role.ToString(), description is null ? current.Description : description);
            var saved = await network.SaveDeviceAsync(current.Id, request, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Device, $"{saved.Name} ({saved.Ip})"));
        }, ct));

    [McpServerTool(Name = "delete_network_device", Title = "Delete a network device", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a device of the Network report; ask the user to type its name as confirmName. The application only, nothing in Proxmox.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.DeleteDeviceAsync))]
    public Task<string> DeleteNetworkDeviceAsync([Description("Device id.")] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(128)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(DeleteNetworkDeviceAsync), null, async _ =>
        {
            var current = await DeviceAsync(id, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, current.Name))
                throw await RefusedAsync(gate, GetType(), nameof(DeleteNetworkDeviceAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            await network.DeleteDeviceAsync(current.Id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Device, current.Name));
        }, ct));

    [McpServerTool(Name = "add_network_tunnel", Title = "Declare an IPsec tunnel", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Declare an IPsec VPN tunnel in the Network report: both ends and the networks they link (the application only, nothing in Proxmox).")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.AddTunnelAsync))]
    public Task<string> AddNetworkTunnelAsync([Description("Name.")] [Required] [MaxLength(128)] string name,
        [Description("End A (address or name).")] [Required] [MaxLength(255)] string endpointA,
        [Description("End B (address or name).")] [Required] [MaxLength(255)] string endpointB,
        [Description("Networks of side A, CIDR, space-separated.")] [MaxLength(1000)] string networksA = "",
        [Description("Networks of side B, CIDR, space-separated.")] [MaxLength(1000)] string networksB = "",
        [Description("Notes.")] [MaxLength(1000)] string? notes = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(AddNetworkTunnelAsync), null, async _ =>
        {
            var request = new NetworkTunnelRequest { Name = name, EndpointA = endpointA, EndpointB = endpointB, NetworksA = networksA, NetworksB = networksB, Notes = notes };
            var saved = await network.SaveTunnelAsync(null, request, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Tunnel, $"{saved.Name} id={saved.Id}"));
        }, ct));

    [McpServerTool(Name = "update_network_tunnel", Title = "Change a declared tunnel", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a declared tunnel (id from get_network_report); what is left out is kept. The application only, nothing in Proxmox.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.UpdateTunnelAsync))]
    public Task<string> UpdateNetworkTunnelAsync([Description("Tunnel id.")] [Required] [MaxLength(64)] string id,
        [Description("Name. Omit to keep it.")] [MaxLength(128)] string? name = null,
        [Description("End A. Omit to keep it.")] [MaxLength(255)] string? endpointA = null,
        [Description("End B. Omit to keep it.")] [MaxLength(255)] string? endpointB = null,
        [Description("Networks of side A, space-separated. Omit to keep them.")] [MaxLength(1000)] string? networksA = null,
        [Description("Networks of side B, space-separated. Omit to keep them.")] [MaxLength(1000)] string? networksB = null,
        [Description("Notes; empty to clear. Omit to keep them.")] [MaxLength(1000)] string? notes = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(UpdateNetworkTunnelAsync), null, async _ =>
        {
            var current = await TunnelAsync(id, ct);
            var request = new NetworkTunnelRequest
            {
                Name = name ?? current.Name, EndpointA = endpointA ?? current.EndpointA, EndpointB = endpointB ?? current.EndpointB,
                NetworksA = networksA ?? string.Join(' ', current.NetworksA), NetworksB = networksB ?? string.Join(' ', current.NetworksB), Notes = notes ?? current.Notes
            };
            var saved = await network.SaveTunnelAsync(current.Id, request, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Tunnel, saved.Name));
        }, ct));

    [McpServerTool(Name = "delete_network_tunnel", Title = "Delete a declared tunnel", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a declared tunnel of the Network report; ask the user to type its name as confirmName. The application only, nothing in Proxmox.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.DeleteTunnelAsync))]
    public Task<string> DeleteNetworkTunnelAsync([Description("Tunnel id.")] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(128)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(DeleteNetworkTunnelAsync), null, async _ =>
        {
            var current = await TunnelAsync(id, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, current.Name))
                throw await RefusedAsync(gate, GetType(), nameof(DeleteNetworkTunnelAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            await network.DeleteTunnelAsync(current.Id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Tunnel, current.Name));
        }, ct));

    [McpServerTool(Name = "save_network_vlan", Title = "Name a VLAN", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Name a VLAN of a datacenter and give it a color #RRGGBB; both empty: the default ones. The application only, nothing in Proxmox.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.SaveVlanAsync))]
    public Task<string> SaveNetworkVlanAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VLAN tag.")] [Range(1, 4094)] int tag,
        [Description("Name; empty for the default.")] [MaxLength(64)] string? name = null,
        [Description("Color #RRGGBB; empty for the default.")] [MaxLength(7)] string? color = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => WilcoAsync(nameof(SaveNetworkVlanAsync), datacenter, async dcId =>
        {
            var request = new NetworkVlanRequest { Name = Blank(name), Color = Blank(color) };
            var saved = await network.SaveVlanAsync(dcId!, tag, request, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReseau_Vlan, $"{saved.Tag} {saved.Name ?? "-"} {saved.Color ?? "-"}"));
        }, ct));

    // ------------------------------------------------------------------ aligned network names

    [McpServerTool(Name = "apply_network_alignment", Title = "Align the network names", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Rename minority bridges as proposed by get_network_alignment (lines node:old:new), one node at a time, VM cards replugged. " +
                 "Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(NetworkAlignmentController), nameof(NetworkAlignmentController.ApplyAsync))]
    public Task<string> ApplyNetworkAlignmentAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Lines node:old:new, from get_network_alignment.")] [Required] [MaxLength(64)] string[] changes, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ApplyNetworkAlignmentAsync), datacenter, ct);
            var picks = InfraMcpRules.AlignmentPicks(changes)
                        ?? throw await RefusedAsync(gate, GetType(), nameof(ApplyNetworkAlignmentAsync), Messages.Mcp_SReseau_AlignmentBad);
            return await ArmedAsync(gate, inventory, GetType(), nameof(ApplyNetworkAlignmentAsync), dc, TokenArmingRules.NetworkAlign,
                InfraMcpRules.AlignmentName(picks), async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SReseau_Alignment, dc.Name),
                    await alignment.ApplyAsync(dc.Id, new NetworkAlignmentApplyRequest { Changes = picks }, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ network of a node

    [McpServerTool(Name = "save_node_network", Title = "Write a node interface as pending", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Create or change a bridge, bond or VLAN of a node, written as pending (apply with apply_node_network). Changing an existing one " +
                 "keeps what is left out." + Arming)]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.SaveAsync))]
    public Task<string> SaveNodeNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Node)] [Required] [MaxLength(64)] string node,
        [Description("Kind.")] [Required] [AllowedValues("Bridge", "Bond", "Vlan")] string kind,
        [Description("Name (vmbrN, bondN); for a VLAN, omit for device.tag.")] [MaxLength(64)] string? name = null,
        [Description("Comment.")] [MaxLength(255)] string? comment = null,
        [Description("Bridge ports or bond members. Omit to keep them.")] [MaxLength(64)] string[]? ports = null,
        [Description("VLAN aware bridge.")] bool? vlanAware = null,
        [Description("IPv4 CIDR; empty to remove.")] [MaxLength(64)] string? cidr = null,
        [Description("IPv4 gateway; empty to remove.")] [MaxLength(64)] string? gateway = null,
        [Description("MTU.")] [Range(576, 65520)] int? mtu = null,
        [Description("Bond mode (active-backup, 802.3ad, balance-alb...).")] [MaxLength(32)] string? bondMode = null,
        [Description("Bond hash policy (layer2, layer2+3, layer3+4).")] [MaxLength(16)] string? hashPolicy = null,
        [Description("VLAN: carrying interface.")] [MaxLength(64)] string? rawDevice = null,
        [Description("VLAN: tag.")] [Range(1, 4094)] int? vlanId = null,
        [Description("The user confirmed console access to this node (needed to touch the management chain).")] bool consoleAccess = false,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(SaveNodeNetworkAsync), datacenter, ct, node.Trim());
            var host = node.Trim();
            var sort = Enum.Parse<NodeIfaceKind>(kind, true);
            var target = NodeNetworkEditRules.NameOf(new NodeIfaceEditRequest { Kind = sort, Name = name, RawDevice = rawDevice, VlanId = vlanId });
            var current = (await nodes.GetAsync(dc.Id, host, ct)).Interfaces.FirstOrDefault(i => i.Name == target);
            var request = InfraMcpRules.NodeIface(current, sort, target, comment, ports, vlanAware, cidr, gateway, mtu, bondMode, hashPolicy, rawDevice, vlanId,
                consoleAccess);
            return await ArmedAsync(gate, inventory, GetType(), nameof(SaveNodeNetworkAsync), dc, TokenArmingRules.NodeNetSave,
                InfraMcpRules.NodeIfaceName(host, request), async () => NodeDone(host, await nodes.SaveAsync(dc.Id, host, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "delete_node_network", Title = "Remove a node interface as pending", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a node interface, written as pending; never the management chain nor one still used. Ask the user to type its name as " +
                 "confirmName." + Arming)]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.DeleteAsync))]
    public Task<string> DeleteNodeNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Node)] [Required] [MaxLength(64)] string node,
        [Description("Interface name.")] [Required] [MaxLength(64)] string iface,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(DeleteNodeNetworkAsync), datacenter, ct, node.Trim());
            var (host, name) = (node.Trim(), iface.Trim());
            if (!InfraMcpRules.ConfirmsObject(confirmName, name))
                throw await RefusedAsync(gate, GetType(), nameof(DeleteNodeNetworkAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            return await ArmedAsync(gate, inventory, GetType(), nameof(DeleteNodeNetworkAsync), dc, TokenArmingRules.NodeNetDelete, $"{host} {name}",
                async () => NodeDone(host, await nodes.DeleteAsync(dc.Id, host, name, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "cancel_node_network", Title = "Cancel the pending node network", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Cancel the pending network changes of a node (nothing applied is touched)." + Arming)]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.CancelAsync))]
    public Task<string> CancelNodeNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Node)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        NodeStepAsync(nameof(CancelNodeNetworkAsync), datacenter, node, TokenArmingRules.NodeNetCancel,
            (id, host, user, token) => nodes.CancelAsync(id, host, user, token), ct);

    [McpServerTool(Name = "apply_node_network", Title = "Apply the node network", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Apply the pending network of a node with automatic rollback (timer set first); then keep_node_network or " +
                 "revert_node_network. One node at a time." + Arming)]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.ApplyAsync))]
    public Task<string> ApplyNodeNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Node)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        NodeStepAsync(nameof(ApplyNodeNetworkAsync), datacenter, node, TokenArmingRules.NodeNetApply,
            (dc, host, user, token) => nodes.ApplyAsync(dc, host, user, token), ct, memberRefusal: true);

    [McpServerTool(Name = "keep_node_network", Title = "Keep the applied node network", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Keep the network just applied to a node (stops its rollback timer); refused if the application no longer reaches the node." + Arming)]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.KeepAsync))]
    public Task<string> KeepNodeNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Node)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        NodeStepAsync(nameof(KeepNodeNetworkAsync), datacenter, node, TokenArmingRules.NodeNetKeep, nodes.KeepAsync, ct);

    [McpServerTool(Name = "revert_node_network", Title = "Put back the old node network", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Put back the node network as it was before apply_node_network, now." + Arming)]
    [McpMirror(typeof(NodeNetworkEditController), nameof(NodeNetworkEditController.RevertAsync))]
    public Task<string> RevertNodeNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Node)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        NodeStepAsync(nameof(RevertNodeNetworkAsync), datacenter, node, TokenArmingRules.NodeNetRevert, nodes.RevertAsync, ct);

    // ------------------------------------------------------------------ common steps

    /// <summary>
    ///     Action on the network of a node with no other argument: checks on the node (member of an object group: its node), arming (the node
    ///     named), the screen's service. <paramref name="memberRefusal" />: the API's refusal when other VMs run on a member's
    ///     node, replayed before any arming request.
    /// </summary>
    private Task<string> NodeStepAsync(string method, string datacenter, string node, string gesture,
        Func<string, string, AppUser, CancellationToken, Task<NodeNetworkStateDto>> act, CancellationToken ct, bool memberRefusal = false) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), method, datacenter, ct, host);
            if (memberRefusal && await nodes.MemberApplyRefusalAsync(dc.Id, host, access.Scope(Capabilities.NodesMaintenance), access.Scope(Capabilities.VmPower), ct)
                    is { } refusal)
                throw await gate.RefusedAsync(McpMirrors.ToolName(GetType(), method), StatusCodes.Status403Forbidden, refusal);

            return await ArmedAsync(gate, inventory, GetType(), method, dc, gesture, host, async () => NodeDone(host, await act(dc.Id, host, gate.User, ct)), ct);
        });

    private static string NodeDone(string node, NodeNetworkStateDto state) =>
        InfraMcpRules.Done(F(Messages.Mcp_SReseau_NodeNetwork, node), InfraMcpRules.NodeReport(state, InfraMcpRules.Limit(null)));

    /// <summary>Cluster name retyped by the person, re-read before any arming request; wrong: refusal traced, nothing is requested or done.</summary>
    private async Task ConfirmClusterAsync(string method, DatacenterDto dc, string confirmName, CancellationToken ct)
    {
        if (!InfraMcpRules.ConfirmsObject(confirmName, (await corosync.GetAsync(dc.Id, ct)).ClusterName))
            throw await RefusedAsync(gate, GetType(), method, Messages.Mcp_SReseau_ClusterNotConfirmed);
    }

    /// <summary>
    ///     Write of the Network report (database only, without arming as on screen): visible datacenter if there is one, checks of the mirrored
    ///     action; a refusal of the service (unknown device, datacenter outside the scope) is traced.
    /// </summary>
    private async Task<string> WilcoAsync(string method, string? datacenter, Func<string?, Task<string>> act, CancellationToken ct)
    {
        var tool = McpMirrors.ToolName(GetType(), method);
        var dcId = datacenter is null ? null : (await gate.DatacenterAsync(datacenter, ct, tool)).Id;
        await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dcId ?? ""), tool, true, ct);
        try
        {
            return await act(dcId);
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
        {
            throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
        }
    }

    private async Task<NetworkDeviceDto> DeviceAsync(string id, CancellationToken ct) =>
        (await network.GetReportAsync(false, ct)).Devices.FirstOrDefault(d => d.Id == id.Trim()) ?? throw ApiException.NotFound(Messages.Error_Network_DeviceNotFound);

    private async Task<NetworkTunnelRecordDto> TunnelAsync(string id, CancellationToken ct) =>
        (await network.GetReportAsync(false, ct)).Tunnels.Select(t => t.Record).FirstOrDefault(t => t.Id == id.Trim())
        ?? throw ApiException.NotFound(Messages.Error_Network_TunnelNotFound);

    private static NetworkDeviceRequest Device(string name, string ip, string role, string? description) => new()
    {
        Name = name.Trim(), Ip = ip.Trim(), Role = Enum.Parse<NetworkDeviceRole>(role, true), Description = Blank(description)
    };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
