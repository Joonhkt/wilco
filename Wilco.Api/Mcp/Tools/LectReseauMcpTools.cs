using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: network, SDN and firewall": firewall of the datacenter, of a node and of a VNet, firewall profiles,
///     Network report, alignment of bridge names, SDN and addresses of a VNet. Reads only: each tool takes over the checks of an
///     API action (<see cref="McpMirrorAttribute" />) and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectReseauMcpTools(
    InfraMcpGate gate,
    IClusterFirewallService firewall,
    IFirewallProfileService profiles,
    INetworkService network,
    INetworkAlignmentService alignment,
    ISdnService sdn,
    IJobRunner jobs,
    ILogger<LectReseauMcpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string NodeHelp = "Node name (see list_nodes).";
    private const string VnetHelp = "VNet name (see get_sdn).";

    [McpServerTool(Name = "get_firewall", Title = "Get the firewall of a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Datacenter firewall: options, rules in order, address lists, aliases, security groups, and the access the app keeps to the nodes according to them. Nothing is changed.")]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.GetAsync))]
    public Task<string> GetFirewallAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await firewall.GetAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_firewall_node", Title = "Get the firewall of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall of one node: options, rules, the access the app keeps to it and the locked rules. Nothing is changed.")]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.GetNodeAsync))]
    public Task<string> GetFirewallNodeAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await firewall.GetNodeAsync(dc, node.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_firewall_node_log", Title = "Get the firewall log of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last lines of the firewall log of one node: time, verdict, rule, source and destination. Read only.")]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.GetNodeLogAsync))]
    public Task<string> GetFirewallNodeLogAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await firewall.GetNodeLogAsync(dc, node.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_firewall_group_usage", Title = "Get where security groups are used", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Where each security group is cited: rules of the datacenter, nodes and VMs. Read only.")]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.GetGroupUsageAsync))]
    public Task<string> GetFirewallGroupUsageAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await firewall.GetGroupUsageAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_firewall_vnet", Title = "Get the firewall of a VNet", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall of one SDN VNet (Proxmox 8.3 and later): options and forwarding rules. Nothing is changed.")]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.GetVnetAsync))]
    public Task<string> GetFirewallVnetAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VnetHelp)] [Required] [MaxLength(64)] string vnet,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await firewall.GetVnetAsync(dc, vnet.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_firewall_profile", Title = "List the firewall profiles", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall profiles, shipped templates first, with their rules and the number of targets they are applied to.")]
    [McpMirror(typeof(FirewallProfilesController), nameof(FirewallProfilesController.ListAsync))]
    public Task<string> ListFirewallProfileAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await profiles.ListAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_network_report", Title = "Get the network report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Network report of the datacenters I read in full (and PBS): hosts, addresses, networks, gateways, VMs per VLAN, open ports, devices, tunnels, VLAN names. 'refresh' reads again as a job.")]
    [McpMirror(typeof(NetworkController), nameof(NetworkController.GetAsync))]
    public Task<string> GetNetworkReportAsync([Description("Read Proxmox and the PBS again now, as a job seen in Tasks (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            if (!refresh)
                return InfraMcpRules.Describe(await network.GetReportAsync(false, ct), InfraMcpRules.Limit(limit));
            // Like the API: a re-read job in the caller's name, the response arrives when it ends.
            NetworkReportDto? report = null;
            await jobs.RunReadAsync(Messages.ReportRead_Network, Gate.User,
                [(Messages.ReportRead_NetworkStep, async token => report = await network.GetReportAsync(true, token))], ct);
            return InfraMcpRules.Describe(report, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_network_alignment", Title = "Get the proposal to align network names", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Proposal to align the bridge names across the nodes: for each minority name the target name and the VMs touched, or why it is left out; cards to pin. Read only: nothing is applied.")]
    [McpMirror(typeof(NetworkAlignmentController), nameof(NetworkAlignmentController.GetAsync))]
    public Task<string> GetNetworkAlignmentAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await alignment.GetAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_network_pin_arrivals", Title = "Get the arrival storages to pin and restart", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Before pinning the card names of some nodes: the arrival storage to choose per target node for VMs with local disks, empty when there is nothing to choose. Read only: nothing is pinned.")]
    [McpMirror(typeof(NetworkAlignmentController), nameof(NetworkAlignmentController.PinArrivalsAsync))]
    public Task<string> PinNetworkAlignmentArrivalsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Nodes to pin, in order.")] [Required] [MinLength(1)] [MaxLength(64)] string[] nodes,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await alignment.PinArrivalsAsync(dc,
            new NicPinRequest { Nodes = [.. nodes.Select(n => n.Trim())] }, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_sdn", Title = "Get the SDN of a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("SDN of a datacenter: zones, VNets, subnets with their pending changes, nodes (bridges, zone state) and the SDN job running. Error text if the SDN is unreadable. Nothing is changed.")]
    [McpMirror(typeof(SdnController), nameof(SdnController.GetAsync))]
    public Task<string> GetSdnAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await sdn.GetPageAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_sdn_vnet_ips", Title = "Get the addresses of a VNet", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Addresses of one VNet from the IPAM of its zone: reserved, used, first free. Error text if the IPAM is unreadable or external. Read only.")]
    [McpMirror(typeof(SdnController), nameof(SdnController.GetVnetIpsAsync))]
    public Task<string> GetSdnVnetIpsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VnetHelp)] [Required] [MaxLength(64)] string vnet,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await sdn.GetVnetIpsAsync(dc, vnet.Trim(), ct), InfraMcpRules.Limit(limit)), ct);
}
