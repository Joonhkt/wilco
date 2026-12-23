using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Node maintenance" wizard: state of the nodes (VMs to bring back, maintenance in progress), preview of the checked operations
///     (checks, VMs, updates, plan), then start of a job in sub-tasks.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/maintenance")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class MaintenanceController(IMaintenanceService maintenance, IMaintenanceScheduleService schedules, ICurrentUserAccessor users)
    : ControllerBase
{
    /// <summary>Per node: evacuated VMs waiting to come back (number, date, author) and maintenance in progress (sub-task, link).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State of the nodes.</response>
    [HttpGet]
    // Member node: the state of their nodes only (the service filters), to open the wizard of their node.
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>>> StatusAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>.Ok(await maintenance.StatusAsync(datacenterId, ct)));

    /// <summary>Excerpt of the changelog of a pending package (Proxmox API apt/changelog, read-only): last entry, vulnerabilities cited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="package">Package ("pve-manager").</param>
    /// <param name="version">Expected version, absent: the latest.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Excerpt.</response>
    /// <response code="400">Invalid name or version.</response>
    [HttpGet("{node}/changelog")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<PackageChangelogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PackageChangelogDto>>> ChangelogAsync(string datacenterId, string node, [FromQuery] string package,
        [FromQuery] string? version, CancellationToken ct) =>
        Ok(ApiResponse<PackageChangelogDto>.Ok(await maintenance.ChangelogAsync(datacenterId, node, package, version, ct)));

    /// <summary>
    ///     Preview of a node's maintenance (nothing is changed): selected operations (dependencies imposed and explained),
    ///     checks (blocking or not), VMs of the node and their target, VMs to bring back, pending updates, update modes, plan.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Operations (operations=Prepare,Evacuate…), reboot, update mode, non-migratable VMs, parallelism.</param>
    /// <param name="shutdownVmIds">VMs to shut down during the maintenance instead of leaving (not enough space).</param>
    /// <param name="excludedNodes">Nodes excluded from the evacuation plan (one click in "Where the VMs go").</param>
    /// <param name="moveAnywayVmIds">VMs with no space under the reserve that the person moves anyway.</param>
    /// <param name="stoppedStayVmIds">Stopped VMs and containers left on the node (the others leave).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    /// <response code="400">Invalid request.</response>
    [HttpGet("{node}/preview")]
    // Member node of an object group: the preview of their node, only their nodes receive, the VMs they do not see counted.
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<MaintenancePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MaintenancePreviewDto>>> PreviewAsync(string datacenterId, string node, [FromQuery] MaintenanceRequest request,
        [FromQuery] int[]? shutdownVmIds, [FromQuery] string[]? excludedNodes, [FromQuery] int[]? moveAnywayVmIds, [FromQuery] int[]? stoppedStayVmIds, CancellationToken ct) =>
        // VMs to shut down (repeated parameter: shutdownVmIds=101&shutdownVmIds=102) and nodes excluded from the plan (excludedNodes=pve2), read
        // separately: the lists of the request are not filled from the query.
        Ok(ApiResponse<MaintenancePreviewDto>.Ok(await maintenance.PreviewAsync(datacenterId, node,
            request with { ShutdownVmIds = shutdownVmIds ?? [], ExcludedNodes = excludedNodes ?? [], MoveAnywayVmIds = moveAnywayVmIds ?? [],
                StoppedStayVmIds = stoppedStayVmIds ?? [] }, ct)));

    /// <summary>
    ///     Same preview, request in the body (POST, without writing): the VM lists of a big node do not fit in an address
    ///     (Kestrel refuses beyond a few KB). Used by the wizard; the GET remains for simple tools.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Operations, choices and VM lists of the preview.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    /// <response code="400">Invalid request.</response>
    [HttpPost("{node}/preview")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ReadOnlyAction]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<MaintenancePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MaintenancePreviewDto>>> PreviewFromBodyAsync(string datacenterId, string node,
        [FromBody] MaintenanceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MaintenancePreviewDto>.Ok(await maintenance.PreviewAsync(datacenterId, node, request, ct)));

    /// <summary>
    ///     Simulates the node's maintenance ("Confirm"): the checks of "Run" replayed (other maintenance in progress,
    ///     quorum, Ceph, HA, backups, maintenance key, evacuation plan, VMs that cannot leave and their reason), without writing anything
    ///     to Proxmox or asking for arming. Same core as the simulation of the whole cluster.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Operations and choices, as at launch.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The verdict (the one "Run" would give) and one line per check.</response>
    /// <response code="400">Invalid request.</response>
    [HttpPost("{node}/simulate")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ReadOnlyAction]
    // Each trial empties the inventory cache and reads the whole datacenter again: same rate as the neighbouring preview.
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<ClusterSimulationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterSimulationDto>>> SimulateAsync(string datacenterId, string node, [FromBody] MaintenanceRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterSimulationDto>.Ok(await maintenance.SimulateAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>"Upgrade to 9": cluster prerequisites, node's pve8to9, third-party repositories, "Confirm" still valid; nothing is written.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State of the upgrade.</response>
    [HttpGet("{node}/major")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<NodeMajorUpgradeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeMajorUpgradeDto>>> GetMajorAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeMajorUpgradeDto>.Ok(await maintenance.GetMajorAsync(datacenterId, node, users.Current, ct)));

    /// <summary>"Confirm" the upgrade (mandatory before "Run"): maintenance readings and prerequisites read again, nothing is written.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Accepted repositories and destination storages, as at launch.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Verdict, one line per check.</response>
    [HttpPost("{node}/major/validate")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ReadOnlyAction]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<NodeMajorUpgradeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeMajorUpgradeDto>>> ValidateMajorAsync(string datacenterId, string node, [FromBody] NodeMajorUpgradeRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeMajorUpgradeDto>.Ok(await maintenance.ValidateMajorAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>Starts the release upgrade of the node (after "Confirm", cluster name typed): one maintenance, one node at a time.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Accepted repositories, check input, destination storages.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Not confirmed, blocking prerequisite, wrong input.</response>
    /// <response code="409">A maintenance is already in progress.</response>
    [HttpPost("{node}/major")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartMajorAsync(string datacenterId, string node, [FromBody] NodeMajorUpgradeRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await maintenance.StartMajorAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>
    ///     Starts the node's maintenance: a job whose sub-tasks are the selected operations, checks first (redone at
    ///     launch). Refused if a check blocks, if a maintenance of the node is already in progress, or if the production datacenter
    ///     is not armed.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Operations and choices of the preview.</param>
    /// <param name="replaces">Schedule reopened then run "Now": removed once the job has started.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Blocking check, or maintenance already in progress.</response>
    [HttpPost("{node}")]
    // Member node: the maintenance of their node; whole-cluster steps refused by the preview ("Your nodes" check).
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync(string datacenterId, string node, [FromBody] MaintenanceRequest request,
        [FromQuery] int? replaces, CancellationToken ct)
    {
        var job = await maintenance.StartAsync(datacenterId, node, request, users.Current, ct);
        if (replaces is { } id)
            await schedules.ReplacedByLaunchAsync(id, datacenterId, users.Current, CancellationToken.None, node);
        return Ok(ApiResponse<JobDto>.Ok(job));
    }

    /// <summary>
    ///     Resumes a maintenance stopped before the end (interrupted, API restart, failure): same job, same number, continuing from
    ///     the first sub-task that did not succeed, in the person's name (noted next to the requester). Audited, refusals included.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="jobId">Maintenance job.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job resumed.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">A maintenance is already running on the datacenter.</response>
    /// <response code="422">Job that cannot be resumed.</response>
    [HttpPost("resume/{jobId}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ResumeAsync(string datacenterId, string jobId, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await maintenance.ResumeAsync(datacenterId, jobId, users.Current, ct)));

    /// <summary>
    ///     Schedules the maintenance of a node (or its evacuation, its return): run at the set time in the person's name, their rights
    ///     recomputed, the arming given now being valid for the planned time; checks redone then. Audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">The wizard's request and the time.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Scheduled.</response>
    /// <response code="400">Time in the past or too far ahead, invalid request.</response>
    /// <response code="403">Datacenter locked.</response>
    [HttpPost("{node}/schedule")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<ScheduledMaintenanceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ScheduledMaintenanceDto>>> ScheduleAsync(string datacenterId, string node,
        [FromBody] MaintenanceScheduleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ScheduledMaintenanceDto>.Ok(await schedules.ScheduleAsync(datacenterId, node, request, users.Current,
            WilcoClaimsTransformation.InputsOf(HttpContext), ct)));

    /// <summary>
    ///     Return ignored ("Bring back" banner of the host page): the VMs evacuated from the node stay where they are and no longer wait to
    ///     come back. Nothing is written to Proxmox; audited (ReturnDismiss).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node the VMs left from.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Number of VMs left where they are.</response>
    [HttpPost("{node}/dismiss-return")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> DismissReturnAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<int>.Ok(await maintenance.DismissReturnAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Preview of the update of the whole cluster (nothing is changed): servers in order, pending updates, mode, refusals.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="mode">Wanted update mode (empty: the first available).</param>
    /// <param name="rebootOnly">Old form of "action=Reboot" (rolling reboot), read if the action is not given.</param>
    /// <param name="action">Action on each server: Update (by default), Reboot or MoveOnly (no server skipped outside Update).</param>
    /// <param name="byZone">"Zone by zone": each group of servers says "together" or the reason for the fallback to node by node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    [HttpGet("cluster/preview")]
    // "Zone by zone": Ceph is queried over SSH for each group (answer kept for a while): same rate as the plan.
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClusterUpdatePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterUpdatePreviewDto>>> PreviewClusterAsync(string datacenterId, [FromQuery] MaintenanceUpdateMode? mode,
        [FromQuery] bool rebootOnly, [FromQuery] ClusterMaintenanceAction? action, [FromQuery] bool byZone, CancellationToken ct) =>
        Ok(ApiResponse<ClusterUpdatePreviewDto>.Ok(await maintenance.PreviewClusterAsync(datacenterId, mode, ClusterMaintenanceActions.Of(action, rebootOnly), ct, byZone)));

    /// <summary>
    ///     Migration plan of "The whole cluster" recomputed for the given order and choices (non-migratable VMs, VMs shut down during their
    ///     step, variant without VMs coming back): one step per server, the target of each VM, the RAM afterwards, the verdict (nothing is changed).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Order and choices, as at launch.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan.</response>
    /// <response code="400">Invalid server order.</response>
    [HttpPost("cluster/plan")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClusterPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterPlanDto>>> PlanClusterAsync(string datacenterId, [FromBody] ClusterUpdateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterPlanDto>.Ok(await maintenance.PlanClusterAsync(datacenterId, request, ct)));

    /// <summary>
    ///     Simulates the maintenance of the whole cluster ("Simulate"): the launch checks replayed for each server in
    ///     order (quorum, Ceph, migration plan, blocked VMs, arming, updates), without writing anything to Proxmox or asking for arming.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Action, order and choices, as at launch.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One line per server and the verdict.</response>
    /// <response code="400">Invalid server order or choices.</response>
    [HttpPost("cluster/simulate")]
    [ReadOnlyAction]
    // Each trial empties the inventory cache and reads the whole datacenter again: same rate as the neighbouring preview.
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<ClusterSimulationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterSimulationDto>>> SimulateClusterAsync(string datacenterId, [FromBody] ClusterUpdateRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterSimulationDto>.Ok(await maintenance.SimulateClusterAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Starts the update of the whole cluster: the full maintenance of each server (noout, evacuate, update, reboot if
    ///     needed or always, check, reintegrate), one after the other in the chosen or proposed order (HA master last; already up to
    ///     date: skipped), stopping at the first failure. Refused (audited) if the order is invalid, if quorum does not hold without one server, if Ceph
    ///     is not healthy, if a server is offline, if a maintenance is in progress, or if the datacenter is not armed.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Update mode, server order, reboot.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid server order.</response>
    /// <response code="409">Refusal (quorum, Ceph not healthy, server offline, maintenance in progress, everything is up to date).</response>
    [HttpPost("cluster")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.UpdateCluster)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartClusterAsync(string datacenterId, [FromBody] ClusterUpdateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await maintenance.StartClusterAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Switches the datacenter's HA shutdown policy to "migrate" (cluster/options): a node that is rebooted or shut down then goes into
    ///     HA maintenance on its own. Arming required, audited (HaPolicy).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Previous policy.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Already "migrate".</response>
    [HttpPost("ha-policy")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string>>> SetHaMigratePolicyAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<string>.Ok(await maintenance.SetHaMigratePolicyAsync(datacenterId, users.Current, ct)));
}
