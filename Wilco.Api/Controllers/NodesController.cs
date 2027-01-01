using Entities.Constants;
using Entities.Resources;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Datacenters and hosts, read-only: list of datacenters with their nodes (Datacenters page), node page (detailed status,
///     graphs, network, disks, services, tasks). Same rights as the inventory.
/// </summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class NodesController(INodeService nodes, INodeShellService shells, IJobRunner jobs, ICurrentUserAccessor users, IAiExplainService ai, INodeHardwareService hardware,
    INodeTuningService tuning, IDiskEncryptionService encryption, IInventoryService inventory, IInfraScope scope) : ControllerBase
{
    /// <summary>Marks the nodes without a management card: a single pass per datacenter, on the database.</summary>
    private async Task<DatacenterNodesDto> WithCardsAsync(DatacenterNodesDto dc, CancellationToken ct)
    {
        if (dc.Nodes.Count == 0)
            return dc;
        var withCard = await hardware.NodesWithCardAsync(dc.Datacenter.Id, ct);
        return dc with { Nodes = [.. dc.Nodes.Select(n => n with { NoManagementCard = !withCard.Contains(n.Summary.Name) })] };
    }

    /// <summary>
    ///     Visible datacenters and their hosts: protection, arming, active URL, cluster, quorum, totals, HA, presence of Ceph; for each
    ///     node, inventory, Proxmox version, reboot required and pending updates (kept for a few minutes, Settings).
    /// </summary>
    /// <param name="refresh">Read the node versions and updates again right away.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One element per datacenter (Health.Reachable = false and no node if it does not respond).</response>
    [HttpGet("nodes")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterNodesDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterNodesDto>>>> GetAllAsync([FromQuery] bool refresh = false, CancellationToken ct = default) =>
        Ok(ApiResponse<IReadOnlyList<DatacenterNodesDto>>.Ok(
            await BoundedParallel.MapAsync(await nodes.GetAllAsync(users.Current, refresh, ct), 16, d => WithCardsAsync(d, ct), ct)));

    /// <summary>A datacenter and its hosts (node table of the datacenter page).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="refresh">Read the node versions and updates again right away.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Datacenter and nodes.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{datacenterId}/nodes")]
    [ProducesResponseType(typeof(ApiResponse<DatacenterNodesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterNodesDto>>> GetDatacenterAsync(string datacenterId, [FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<DatacenterNodesDto>.Ok(await WithCardsAsync(await nodes.GetDatacenterAsync(datacenterId, users.Current, refresh, ct), ct)));

    /// <summary>
    ///     Node page: detailed status (CPU, load, RAM, swap, system disk, kernel, boot), versions and updates, subscription,
    ///     certificates, VMs and CTs, storages, HA resources. Each unreadable part is reported without making the others fail.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="refresh">Read packages, versions, subscription and certificates again right away (kept for a few minutes, Settings).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page (StatusError filled in if the node is offline).</response>
    /// <response code="400">Invalid node name.</response>
    /// <response code="404">Unknown datacenter, or node absent from the cluster.</response>
    /// <response code="502">Datacenter unreachable.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeDetailDto>>> GetNodeAsync(string datacenterId, string node, [FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<NodeDetailDto>.Ok(await nodes.GetNodeAsync(datacenterId, node, users.Current, refresh, ct)));

    /// <summary>Hardware console of the node (iDRAC, iLO…): saved address, empty to remove it; nothing is written to Proxmox.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="request">Address (http or https), empty to remove it.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Kept address (null: removed).</response>
    /// <response code="400">Invalid address or node name.</response>
    /// <response code="404">Unknown datacenter or node.</response>
    [HttpPut("datacenters/{datacenterId}/nodes/{node}/console")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.SetNodeConsole)]
    [Function(Capabilities.Datacenters, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string?>>> SetConsoleAsync(string datacenterId, string node, [FromBody] NodeConsoleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<string?>.Ok(await nodes.SetConsoleAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>
    ///     Opens the node's shell in wilco (termproxy): single-use session, to be connected by WebSocket on /api/node-shell/ws/{sessionId}.
    ///     Arming required by the veto (no exemption: root shell of the host), audited at opening and closing; <c>aiConversation</c>: terminal ready, the
    ///     command proposed by this conversation will be typed without Enter, noted in the audit.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="aiConversation">Conversation whose command will be typed without Enter (terminal ready), or nothing.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Session opened.</response>
    /// <response code="403">Right on the whole datacenter missing (a member node is not enough), or Proxmox refuses (pam realm and Sys.Console required).</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline.</response>
    [HttpPost("datacenters/{datacenterId}/nodes/{node}/shell")]
    // The WebSocket relay refuses a personal token: the session does not open either.
    [NotByToken(nameof(Messages.Error_ApiToken_NoShell))]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.NodeShell)]
    // Root shell of a node = root on the whole cluster (shared /etc/pve, cluster SSH): the whole datacenter, never a member node
    // ("it is indeed a shell of the whole datacenter"), like the re-check of the relay (NodeShellRelay.CanOpen).
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<NodeShellSessionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeShellSessionDto>>> OpenShellAsync(string datacenterId, string node, [FromQuery] long? aiConversation,
        CancellationToken ct)
    {
        // Terminal ready: the person's conversation (404 otherwise), noted in the audit of the opening.
        if (aiConversation is { } id)
            await ai.TargetAsync(id, users.Current, ct);
        return Ok(ApiResponse<NodeShellSessionDto>.Ok(await shells.OpenAsync(datacenterId, node, users.Current, ct, aiConversation)));
    }

    /// <summary>
    ///     Abandons a shell that was opened but never connected (window closed while opening): the session is removed and its closing
    ///     recorded under the number of the opening. Unknown, already connected or belonging to another person: nothing.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="sessionId">Session returned by the opening.</param>
    /// <response code="200">Done (or nothing to do).</response>
    [HttpDelete("datacenters/{datacenterId}/nodes/{node}/shell/{sessionId}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.NodeShell)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> AbandonShellAsync(string datacenterId, string node, string sessionId)
    {
        await shells.AbandonAsync(datacenterId, node, sessionId, users.Current);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>History of the node (rrddata, AVERAGE consolidation): CPU, disk wait, load, RAM, swap, system disk, network.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="timeframe">hour, day, week, month or year.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Points, from oldest to most recent.</response>
    /// <response code="400">Invalid period or node name.</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline: this part is read on the node itself.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}/rrd")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<NodeRrdPointDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NodeRrdPointDto>>>> GetRrdAsync(string datacenterId, string node,
        [FromQuery] string timeframe = "hour", CancellationToken ct = default) =>
        Ok(ApiResponse<IReadOnlyList<NodeRrdPointDto>>.Ok(await nodes.GetRrdAsync(datacenterId, node, timeframe, users.Current, ct)));

    /// <summary>Network of the node: bridges, bonds, VLANs and cards, with addresses, gateways, ports, bond mode, state.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Interfaces (bridges, bonds, VLANs, cards, then the rest).</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline: this part is read on the node itself.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}/network")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<NodeInterfaceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NodeInterfaceDto>>>> GetNetworkAsync(string datacenterId, string node, CancellationToken ct)
    {
        var interfaces = await nodes.GetNetworkAsync(datacenterId, node, users.Current, ct);
        // Card speed: optional SSH reading, the list is shown without it if it fails.
        IReadOnlyDictionary<string, int> speeds = new Dictionary<string, int>();
        if (interfaces.Any(i => i.Type == "eth"))
        {
            try
            {
                speeds = await tuning.NicSpeedsAsync(datacenterId, node, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // No speed: the list is the Proxmox one.
            }
        }

        return Ok(ApiResponse<IReadOnlyList<NodeInterfaceDto>>.Ok(speeds.Count == 0 ? interfaces
            : [.. interfaces.Select(i => i.Type == "eth" && speeds.TryGetValue(i.Name, out var mbps) ? i with { LinkSpeedMbps = mbps } : i)]));
    }

    /// <summary>
    ///     Disks of the node: physical disks (model, size, type, SMART, wear), ZFS pools, LVM-thin (metadata), and Ceph on this node
    ///     (OSD, monitor, manager). Same thresholds as the Health page.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Disks (each unreadable part carries its reason).</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline: this part is read on the node itself.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}/disks")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeDisksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeDisksDto>>> GetDisksAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeDisksDto>.Ok(await nodes.GetDisksAsync(datacenterId, node, users.Current, ct)));

    /// <summary>
    ///     Hardware encryption (SED, TCG Opal) of each disk of the node, read through the SSH key ("disk-sed-scan", read-only: no arming and no
    ///     audit), kept for the time of the setting noeuds.chiffrement.cache. Unreadable node: the reason, without error.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Disks and their hardware encryption, or the reason.</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}/disks/sed")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeDiskSedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeDiskSedDto>>> GetDiskSedAsync(string datacenterId, string node, CancellationToken ct)
    {
        // Scope, known and online node: checked as for the Disks tab (kept reading, most often without a new call).
        await nodes.GetDisksAsync(datacenterId, node, users.Current, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return Ok(ApiResponse<NodeDiskSedDto>.Ok(await encryption.NodeAsync(datacenter, node, ct)));
    }

    /// <summary>Services of the node (pveproxy, pvedaemon, corosync, pve-cluster, pve-ha-lrm…) and state of the local HA agent.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Services, the Proxmox ones first; a service that failed or is stopped while enabled is reported.</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline: this part is read on the node itself.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}/services")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeServicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeServicesDto>>> GetServicesAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeServicesDto>.Ok(await nodes.GetServicesAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Recent tasks of the node (running ones included), most recent first; their number is set in Settings.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Tasks.</response>
    /// <response code="404">Unknown datacenter or node.</response>
    /// <response code="409">Node offline: this part is read on the node itself.</response>
    [HttpGet("datacenters/{datacenterId}/nodes/{node}/tasks")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<TaskDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskDto>>>> GetTasksAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<TaskDto>>.Ok(await jobs.LinkReadableTasksAsync(await nodes.GetTasksAsync(datacenterId, node, users.Current, ct), scope, datacenterId, ct)));
}
