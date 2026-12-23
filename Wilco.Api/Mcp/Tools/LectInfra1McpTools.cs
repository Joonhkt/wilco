using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: Infrastructure": availability, cloud-init templates, HA and cluster options, connections,
///     datacenters, wilco state, rights of a host, ISOs, links between services, pools, Proxmox alerts. Reads only: each tool
///     takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectInfra1McpTools(
    InfraMcpGate gate,
    IAvailabilityService availability,
    ICloudModelService cloudModels,
    IClusterConfigService config,
    IFleecingService fleecing,
    IConnectivityService connectivity,
    IAccessContext access,
    ILaboService labo,
    IDatacenterService datacenters,
    IInventoryService inventory,
    INetworkService network,
    ITokenRightsService tokenRights,
    IEtatWilcoService state,
    IHostRightsService hostRights,
    IDockerService docker,
    IIsoService isos,
    IGuestLinksService links,
    IPoolsService pools,
    IProxmoxAlertsService alerts,
    ILogger<LectInfra1McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    [McpServerTool(Name = "get_availability", Title = "Get the availability", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Availability of the hosts, clusters and PBS servers over 30 days, 90 days and 12 months (percent, outages, against the objective), from the connection checks. Optional: one datacenter or PBS id.")]
    [McpMirror(typeof(AvailabilityController), nameof(AvailabilityController.GetAsync))]
    public Task<string> GetAvailabilityAsync([Description("One datacenter or PBS id. Omit for all.")] [MaxLength(64)] string? id = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.AvailabilityReport(await availability.GetAsync(string.IsNullOrWhiteSpace(id) ? null : id, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cloud_models", Title = "Get the cloud-init models", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Cloud-init models of a datacenter: for each followed image, its template VM, state (absent, up to date, late), image date, node and linked clones; refresh and retention settings.")]
    [McpMirror(typeof(CloudModelsController), nameof(CloudModelsController.GetAsync))]
    public Task<string> GetCloudModelsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.CloudModelColumn(await cloudModels.GetColumnAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_latest_cloud_models", Title = "Get the latest cloud images", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("For each followed cloud image: date and version of the most recent image among the models, and in how many datacenters it is present.")]
    [McpMirror(typeof(CloudModelsLatestController), nameof(CloudModelsLatestController.GetAsync))]
    public Task<string> GetLatestCloudModelsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Lines(await cloudModels.LatestAsync(ct), InfraMcpRules.CloudImageLatest, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cluster_ha", Title = "Get the HA rules", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("HA of a datacenter: the node affinity rules (PVE 9) or groups (PVE 8) with nodes, priorities, strict, failback, VMs, and the HA resources.")]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.GetHaAsync))]
    public Task<string> GetClusterHaAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.HaRules(await config.GetHaAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cluster_folders", Title = "Get a folder of a host", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One folder of a Proxmox host, read only (fleecing choice): exists or not, free space, disk type and sub-folders; or why it cannot be read.")]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.GetFoldersAsync))]
    public Task<string> GetClusterFoldersAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("Absolute folder path. Omit for /var/lib/vz.")] [MaxLength(256)] string? path = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.HostFolders(await fleecing.FoldersAsync(dc, node, path, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cluster_options", Title = "Get the cluster options", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Datacenter options set in Proxmox (migration, bandwidth, HA and CRS, fencing, VMID range, tags, console, mail), one line each by Proxmox name; unset ones omitted.")]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.GetOptionsAsync))]
    public Task<string> GetClusterOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.ClusterOptions(await config.GetOptionsAsync(dc, ct)), ct);

    [McpServerTool(Name = "get_connectivity", Title = "Get the connections", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of each datacenter and PBS server I can see, from the last connection check: reachable, degraded or down, ping, quorum, nodes online, version, problems.")]
    [McpMirror(typeof(ConnectivityController), nameof(ConnectivityController.GetAsync))]
    public Task<string> GetConnectivityAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var viewer = await ConnectivityController.ViewerAsync(access, labo, ct);
            // Key restricted to object groups: a datacenter that it does not read in full is only a state, without the cluster
            // name, quorum, nodes or version (like a Lab account).
            if (Gate.Key?.Groups() is not null)
            {
                var read = access.Scope(Capabilities.Infrastructure);
                viewer = viewer with
                {
                    LaboOnly = new HashSet<string>([.. viewer.LaboOnly ?? new HashSet<string>(), .. viewer.Datacenters.Where(d => !read.CoversDatacenter(d))],
                        StringComparer.Ordinal)
                };
            }

            return InfraMcpRules.Lines(await connectivity.GetAsync(viewer, ct), InfraMcpRules.Connection, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_datacenter", Title = "Get a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Sheet of one datacenter: id, number, protection, armed or not, address in use and entry points, backup defaults, RAM thresholds. The token is never shown.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetAsync))]
    public Task<string> GetDatacenterAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.DatacenterSheet(await datacenters.GetAsync(dc, Gate.User, ct)), ct);

    [McpServerTool(Name = "get_datacenter_overview", Title = "Get a datacenter overview", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Overview of a datacenter: totals (nodes, VMs, CPU, RAM, storage), HA state, then its nodes and storages one line each.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetOverviewAsync))]
    public Task<string> GetDatacenterOverviewAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.DatacenterOverview(await inventory.GetOverviewAsync(dc, Gate.User, ct), InfraMcpRules.Limit(limit), (await inventory.GetDashboardAsync(dc, false, ct)).Guests), ct);

    [McpServerTool(Name = "get_datacenter_guest_ips", Title = "Get the IP addresses of the VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("IP addresses of the VMs of a datacenter from the last Network report read (nothing is read from Proxmox): one line per VM.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetGuestIpsAsync))]
    public Task<string> GetDatacenterGuestIpsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Lines(await network.GetGuestIpsAsync(dc, ct), InfraMcpRules.GuestIps, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_datacenter_guest_vnets", Title = "Get the VNets of the VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("SDN VNets of the VMs of a datacenter from the last Network report read (nothing is read from Proxmox): one line per VM.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetGuestVnetsAsync))]
    public Task<string> GetDatacenterGuestVnetsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Lines(await network.GetGuestVnetsAsync(dc, ct) ?? [], InfraMcpRules.GuestVnets, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_datacenter_guest_agent_gaps", Title = "Get the VMs without a QEMU agent", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("VMs of a datacenter without a working QEMU agent (option off, or silent agent), from the last Network report read: one line per VM with the gap.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetGuestAgentGapsAsync))]
    public Task<string> GetDatacenterGuestAgentGapsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Lines(await network.GetGuestAgentGapsAsync(dc, ct), InfraMcpRules.GuestAgentGap, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_datacenter_guest_agent_triage", Title = "Get the QEMU agent triage", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Guest agent tool: QEMU VMs of a datacenter without an answering agent (option off, silent, stopped), from the Network report; 'refresh' reads it again.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetGuestAgentTriageAsync))]
    public Task<string> GetDatacenterGuestAgentTriageAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Read the Network report again first (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.GuestAgentTriage(await network.GetGuestAgentTriageAsync(dc, refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_datacenter_token_rights_progress", Title = "Get a token rights check", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of a check of the Proxmox token rights started by a person from the app: functions checked so far, the missing privileges, the result when finished.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetTokenRightsProgress))]
    public Task<string> GetDatacenterTokenRightsProgressAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Check id (runId) shown by the app.")] [Required] [MaxLength(64)] string runId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, dc => Task.FromResult(InfraMcpRules.TokenRightsProgress(tokenRights.Progress(dc, runId.Trim(), Gate.User), InfraMcpRules.Limit(limit))), ct);

    [McpServerTool(Name = "get_app_status", Title = "Get the application status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of the application itself: core, database, portal, connectors and admin sessions (level, version, ping, uptime, certificate expiry), then the alerts.")]
    [McpMirror(typeof(EtatWilcoController), nameof(EtatWilcoController.GetAsync))]
    public Task<string> GetWilcoStatusAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.EtatWilco(await state.GetAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_rights", Title = "Check the rights on a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Check the rights of the datacenter token on one node, then the maintenance key (only if the node is joined): one line per function with its state and what is missing, and the fix commands.")]
    [McpMirror(typeof(HostRightsController), nameof(HostRightsController.NodeAsync))]
    public Task<string> GetNodeRightsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.HostRights(await hostRights.NodeAsync(dc, node, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_docker_host_rights", Title = "Check the rights on a Docker host", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Check the SSH account rights on a Docker host VM with a read-only probe: connection, docker group, plugins, stacks folder; one line per function and the fix commands.")]
    [McpMirror(typeof(HostRightsController), nameof(HostRightsController.DockerAsync))]
    public Task<string> GetDockerHostRightsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.HostRights(await docker.RightsAsync(dc, vmId, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_isos", Title = "List the ISO files", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Upload storage and every ISO of a datacenter: volume id, size, node, and the VMs that use it; storage space and maximum upload size.")]
    [McpMirror(typeof(IsosController), nameof(IsosController.GetAsync))]
    public Task<string> ListIsosAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.IsoLibrary(await isos.GetLibraryAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_service_links", Title = "List the links between services", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Links between services seen in the VMs, in Docker and by the firewalls, for the VMs I can see: from, to, port, service, source, firewall verdict; then the sources read and the published sites.")]
    [McpMirror(typeof(LinksController), nameof(LinksController.GetAllAsync))]
    public Task<string> ListServiceLinksAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ServiceLinks(await links.GetAllAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_guest_links", Title = "List the links of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Links of one VM or container, incoming and outgoing: from, to, port, service, source, firewall verdict.")]
    [McpMirror(typeof(LinksController), nameof(LinksController.GetGuestAsync))]
    public Task<string> ListGuestLinksAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.ServiceLinks(await links.GetGuestAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_pools", Title = "List the pools", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Resource pools of a datacenter: name, VMs, storages and comment.")]
    [McpMirror(typeof(PoolsController), nameof(PoolsController.GetAsync))]
    public Task<string> ListPoolsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Pools(await pools.GetAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_proxmox_alerts", Title = "Get the Proxmox alerts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of the native Proxmox alerts of a datacenter sent through the host relay: enabled or not, to which address, or why the notifications cannot be read.")]
    [McpMirror(typeof(ProxmoxAlertsController), nameof(ProxmoxAlertsController.GetAsync))]
    public Task<string> GetProxmoxAlertsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.ProxmoxAlerts(await alerts.GetAsync(dc, ct)), ct);
}
