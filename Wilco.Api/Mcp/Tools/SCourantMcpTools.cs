using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: power, cluster and management cards": certificates and SSH script of all nodes, full
///     shutdown of the cluster and bringing it back up, management card of a node (saved, tested), power on, shutdown and forced restart through
///     it, firmware. Each tool takes over the checks of its action (<see cref="McpMirrorAttribute" />), on the node when the API checks it
///     on the node, then the screen's arming (node or datacenter named in the request) and the same service. The card's password:
///     write-only, never returned or logged. Shutting down the cluster or a node: its name retyped by the person.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SCourantMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IClusterNodeOpsService nodeOps,
    IClusterPowerService power,
    INodeHardwareService hardware,
    ILogger<SCourantMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string NodeHelp = "Node name.";
    private const string TypedNode = "The node name, typed by the user to confirm (never filled in by you).";
    private const string LimitHelp = "Lines at most in the answer (default 100).";
    private const string Never = " Never logged, never returned.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    [McpServerTool(Name = "start_cluster_node_certificates", Title = "Renew the certificates of the nodes", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Renew the certificates of all nodes (ACME, or self-signed through the SSH key), or of one node: a job, one node after the other. " +
                 "See preview_cluster_node_certificates." + Arming)]
    [McpMirror(typeof(ClusterNodeOpsController), nameof(ClusterNodeOpsController.StartCertificatesAsync))]
    public Task<string> StartClusterNodeCertificatesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("One node only. Omit for all.")] [MaxLength(64)] string? node = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(StartClusterNodeCertificatesAsync), datacenter, ct);
            var one = string.IsNullOrWhiteSpace(node) ? null : node.Trim();
            // Same check as the action: an invalid node name is refused before any call.
            if (one is not null && ProxmoxValidator.NodeName(one) is { } invalid)
                throw await RefusedAsync(gate, GetType(), nameof(StartClusterNodeCertificatesAsync), invalid);
            return await ArmedAsync(gate, inventory, GetType(), nameof(StartClusterNodeCertificatesAsync), dc, TokenArmingRules.ClusterCertificates, one ?? dc.Name,
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SCourant_Certificates, dc.Name), await nodeOps.StartCertificatesAsync(dc.Id, gate.User, ct, one)), ct);
        });

    [McpServerTool(Name = "start_cluster_node_scripts", Title = "Update the SSH script of the nodes", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Update the SSH script and remove the subscription banner on the nodes (all joined by default): a job, one node after the other." + Arming)]
    [McpMirror(typeof(ClusterNodeOpsController), nameof(ClusterNodeOpsController.StartScriptsAsync))]
    public Task<string> StartClusterNodeScriptsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Nodes. Omit for all joined nodes.")] [MaxLength(64)] string[]? nodes = null,
        [Description("Update the SSH script (default true).")] bool updateScript = true,
        [Description("Remove the subscription banner (default true).")] bool removeNag = true, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(StartClusterNodeScriptsAsync), datacenter, ct);
            var chosen = (nodes ?? []).Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            var request = new NodeScriptsRequest { Nodes = chosen, UpdateScript = updateScript, RemoveNag = removeNag };
            return await ArmedAsync(gate, inventory, GetType(), nameof(StartClusterNodeScriptsAsync), dc, TokenArmingRules.ClusterScripts,
                chosen.Count == 0 ? dc.Name : string.Join(' ', chosen),
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SCourant_Scripts, dc.Name), await nodeOps.StartScriptsAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "shutdown_cluster_power", Title = "Shut down the whole cluster", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Full ordered shutdown: VMs stopped, Ceph paused, nodes off (see get_cluster_power). The user types the datacenter name as confirmName." + Arming)]
    [McpMirror(typeof(ClusterPowerController), nameof(ClusterPowerController.ShutdownAsync))]
    public Task<string> ShutdownClusterPowerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("The datacenter name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ShutdownClusterPowerAsync), datacenter, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, dc.Name))
                throw await RefusedAsync(gate, GetType(), nameof(ShutdownClusterPowerAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            return await ArmedAsync(gate, inventory, GetType(), nameof(ShutdownClusterPowerAsync), dc, TokenArmingRules.ClusterShutdown, dc.Name, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SCourant_Shutdown, dc.Name), await power.ShutdownAsync(dc.Id, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "start_cluster_power", Title = "Start the cluster again", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("After a full shutdown, nodes powered on by hand: wait for nodes and quorum, clear the Ceph flags, start the kept VMs in boot " +
                 "order. Returns the job." + Arming)]
    [McpMirror(typeof(ClusterPowerController), nameof(ClusterPowerController.StartAsync))]
    public Task<string> StartClusterPowerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(StartClusterPowerAsync), datacenter, ct);
            return await ArmedAsync(gate, inventory, GetType(), nameof(StartClusterPowerAsync), dc, TokenArmingRules.ClusterStart, dc.Name, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SCourant_Start, dc.Name), await power.StartAsync(dc.Id, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "forget_cluster_power", Title = "Forget the kept full shutdown", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Forget a kept full shutdown (interrupted, or cluster restarted by hand): Ceph flags it set are cleared, HA re-armed, nothing left " +
                 "to restart." + Arming)]
    [McpMirror(typeof(ClusterPowerController), nameof(ClusterPowerController.ForgetAsync))]
    public Task<string> ForgetClusterPowerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ForgetClusterPowerAsync), datacenter, ct);
            return await ArmedAsync(gate, inventory, GetType(), nameof(ForgetClusterPowerAsync), dc, TokenArmingRules.ClusterForget, dc.Name, async () =>
                InfraMcpRules.Done(F(Messages.Mcp_SCourant_Forget, dc.Name),
                    InfraMcpRules.NodeReport(await power.ForgetAsync(dc.Id, gate.User, ct), InfraMcpRules.Limit(limit))), ct);
        });

    [McpServerTool(Name = "save_node_hardware_card", Title = "Save the management card of a node", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Save the management card (iDRAC, iLO, Redfish, IPMI) of a node: address, account, password (empty: kept if address and account " +
                 "stay). Nothing is sent to the host; the password is never shown.")]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.SaveCardAsync))]
    public Task<string> SaveNodeHardwareCardAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Card kind.")] [Required] [AllowedValues("Idrac", "Ilo", "Redfish", "Ipmi")] string kind,
        [Description("Card address (host or IP).")] [Required] [MaxLength(255)] string address,
        [Description("Card account.")] [Required] [MaxLength(128)] string username,
        [Description("Card password. Omit to keep it." + Never)] [MaxLength(512)] string? password = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(SaveNodeHardwareCardAsync), datacenter, ct, host);
            var request = Card(kind, address, username, password);
            return await RefusingAsync(gate, GetType(), nameof(SaveNodeHardwareCardAsync), async () =>
                InfraMcpRules.Done(F(Messages.Mcp_SCourant_Card, host),
                    InfraMcpRules.NodeReport(await hardware.SaveCardAsync(dc.Id, host, request, gate.User, ct), InfraMcpRules.Limit(limit))));
        });

    [McpServerTool(Name = "test_node_hardware_card", Title = "Test a management card", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Read a management card as typed without saving or changing anything (password omitted: the saved one): reachable, power state, " +
                 "or the error. The password is never shown.")]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.TestCardAsync))]
    public Task<string> TestNodeHardwareCardAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Card kind.")] [Required] [AllowedValues("Idrac", "Ilo", "Redfish", "Ipmi")] string kind,
        [Description("Card address (host or IP).")] [Required] [MaxLength(255)] string address,
        [Description("Card account.")] [Required] [MaxLength(128)] string username,
        [Description("Card password. Omit for the saved one." + Never)] [MaxLength(512)] string? password = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(TestNodeHardwareCardAsync), datacenter, ct, host);
            var request = Card(kind, address, username, password);
            return await RefusingAsync(gate, GetType(), nameof(TestNodeHardwareCardAsync), async () =>
                InfraMcpRules.NodeReport(await hardware.TestCardAsync(dc.Id, host, request, gate.User, ct), InfraMcpRules.MaxLimit));
        });

    [McpServerTool(Name = "power_node_hardware_on", Title = "Power on a node by its card", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Power on a node that is off through its management card. Returns the hardware read again." + Arming)]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.PowerOnAsync))]
    public Task<string> PowerNodeHardwareOnAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        PowerAsync(nameof(PowerNodeHardwareOnAsync), datacenter, node, null, TokenArmingRules.BmcPowerOn, Messages.Mcp_SCourant_PowerOn,
            (dc, host) => hardware.PowerOnAsync(dc, host, gate.User, ct), limit, ct);

    [McpServerTool(Name = "power_node_hardware_off", Title = "Shut down a node by its card", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Clean shutdown of a node through its management card; refused while VMs run on it or if the quorum would be lost. Ask the user to " +
                 "type the node name as confirmName." + Arming)]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.PowerOffAsync))]
    public Task<string> PowerNodeHardwareOffAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(TypedNode)] [Required] [MaxLength(64)] string confirmName,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        PowerAsync(nameof(PowerNodeHardwareOffAsync), datacenter, node, confirmName, TokenArmingRules.BmcPowerOff, Messages.Mcp_SCourant_PowerOff,
            (dc, host) => hardware.PowerOffAsync(dc, host, gate.User, ct), limit, ct);

    [McpServerTool(Name = "power_node_hardware_cycle", Title = "Force-restart a frozen node", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Force-restart a frozen node through its management card; refused if it still answers Proxmox, is off or runs VMs. Ask the user to " +
                 "type the node name as confirmName." + Arming)]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.PowerCycleAsync))]
    public Task<string> PowerNodeHardwareCycleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(TypedNode)] [Required] [MaxLength(64)] string confirmName,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        PowerAsync(nameof(PowerNodeHardwareCycleAsync), datacenter, node, confirmName, TokenArmingRules.BmcPowerCycle, Messages.Mcp_SCourant_PowerCycle,
            (dc, host) => hardware.PowerCycleAsync(dc, host, gate.User, ct), limit, ct);

    [McpServerTool(Name = "update_node_hardware_firmware", Title = "Update the firmwares of a node", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Update the chosen firmwares (all pending by default) through the card, one at a time, host rebooted if needed. Returns the job." + Arming)]
    [McpMirror(typeof(NodeHardwareController), nameof(NodeHardwareController.UpdateFirmwareAsync))]
    public Task<string> UpdateNodeHardwareFirmwareAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Firmware keys (see get_node_hardware). Omit for all pending.")] [MaxLength(64)] string[]? keys = null,
        [Description("Empty the node first by its maintenance (default false: refused while VMs run).")] bool drain = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(UpdateNodeHardwareFirmwareAsync), datacenter, ct, host);
            var request = new FirmwareUpdateRequest { Keys = keys is { Length: > 0 } ? [.. keys.Select(k => k.Trim())] : null, Drain = drain };
            return await ArmedAsync(gate, inventory, GetType(), nameof(UpdateNodeHardwareFirmwareAsync), dc, TokenArmingRules.FirmwareUpdate, host, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SCourant_Firmware, host), await hardware.UpdateFirmwareAsync(dc.Id, host, request, gate.User, ct)), ct);
        });

    /// <summary>Power of a node through its card: checks on the node, retyped name if required, arming (node named), hardware re-read.</summary>
    private Task<string> PowerAsync(string method, string datacenter, string node, string? confirmName, string gesture, string what,
        Func<string, string, Task<NodeHardwareDto>> act, int? limit, CancellationToken ct) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), method, datacenter, ct, host);
            if (confirmName is not null && !InfraMcpRules.ConfirmsObject(confirmName, host))
                throw await RefusedAsync(gate, GetType(), method, Messages.Mcp_EcrInfra_NotConfirmed);
            return await ArmedAsync(gate, inventory, GetType(), method, dc, gesture, host, async () =>
                InfraMcpRules.Done(F(what, host), InfraMcpRules.NodeReport(await act(dc.Id, host), InfraMcpRules.Limit(limit))), ct);
        });

    private static ManagementCardRequest Card(string kind, string address, string username, string? password) => new()
    {
        Kind = Enum.Parse<ManagementCardKind>(kind, true), Address = address.Trim(), Username = username.Trim(),
        Password = string.IsNullOrEmpty(password) ? null : password
    };

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
