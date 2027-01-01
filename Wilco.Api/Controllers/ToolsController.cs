using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Tools: preview then execution as a job.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/tools")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class ToolsController(IToolsService tools, IReportsService reports, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Preview of a tool: what would be done, VM by VM (nothing is changed). Account limited to pools or VMs: "VM object"
    ///     tools only, on their VMs (ToolsService.PreviewPerimeter).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="tool">onboot, ha, ostype, disk-move, evacuate, return, cloudinit.</param>
    /// <param name="choice">Choice of the tool (source storage, node to drain...).</param>
    /// <param name="option">Option of the tool (evacuation: include stopped VMs).</param>
    /// <param name="haMaintenance">Evacuation: the node will first be put in HA maintenance (notes, VMs under HA ticked by default).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    [HttpGet("{tool}/preview")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter)]
    [ProducesResponseType(typeof(ApiResponse<ToolPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ToolPreviewDto>>> PreviewAsync(string datacenterId, string tool, [FromQuery] string? choice,
        [FromQuery] bool option = false, [FromQuery] bool haMaintenance = false, CancellationToken ct = default) =>
        Ok(ApiResponse<ToolPreviewDto>.Ok(await tools.PreviewAsync(datacenterId, tool, choice, option, haMaintenance, ct)));

    /// <summary>
    ///     Runs the tool on the retained VMs (background job, one audited operation per VM). Without "Tools" on the whole datacenter: "VM
    ///     object" tool on their VMs only, checked again one by one (ToolsService.EnsureLaunchPerimeterAsync).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    [HttpPost("{tool}/apply")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ApplyToolsOnGuests)]
    [Function(Capabilities.Tools, Check = FunctionCheck.InDatacenter, Or = Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ApplyAsync(string datacenterId, string tool, [FromBody] ToolApplyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await tools.ApplyAsync(datacenterId, tool, request, users.Current, ct)));

    /// <summary>VMs moved off their node by a maintenance and not brought back yet: badge on a VM page, "Evacuated" tile of the Inventory.</summary>
    /// <response code="200">Evacuated VMs (empty: none).</response>
    [HttpGet("~/api/datacenters/{datacenterId}/evacuated")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<EvacuatedGuestDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<EvacuatedGuestDto>>>> EvacuatedAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<EvacuatedGuestDto>>.Ok(await tools.EvacuatedAsync(datacenterId, ct)));

    /// <summary>
    ///     Capacity: CPU/RAM overcommit per node, and resilience to the loss of a node. Last background reading; refresh=true reads again.
    /// </summary>
    /// <response code="200">Report.</response>
    [HttpGet("~/api/datacenters/{datacenterId}/capacity")]
    [ProducesResponseType(typeof(ApiResponse<CapacityReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CapacityReportDto>>> CapacityAsync(string datacenterId, [FromQuery] bool refresh, CancellationToken ct) =>
        Ok(ApiResponse<CapacityReportDto>.Ok(await reports.CapacityAsync(datacenterId, refresh, ct)));

    /// <summary>Available apt updates per node (kernel → reboot needed). Last background reading; refresh=true reads again.</summary>
    /// <response code="200">Updates.</response>
    [HttpGet("~/api/datacenters/{datacenterId}/updates")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<NodeUpdatesDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NodeUpdatesDto>>>> UpdatesAsync(string datacenterId, [FromQuery] bool refresh, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<NodeUpdatesDto>>.Ok(await reports.UpdatesAsync(datacenterId, refresh, ct)));

    /// <summary>Reads a node's repositories again (apt update).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task started.</response>
    [HttpPost("~/api/datacenters/{datacenterId}/updates/{node}/refresh")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.RefreshNodeUpdates)]
    [Function(Capabilities.NodesUpdate, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RefreshUpdatesAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await tools.RefreshUpdatesAsync(datacenterId, node, users.Current, ct)));
}

/// <summary>Jobs of the tools and the lab: running, recent, and history kept in the database ("jobs.historique.retention" setting, 90 days by default).</summary>
[ApiController]
[Route("api/jobs")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class JobsController(IJobRunner jobs, IInfraScope scope, IAuditService audit, ICurrentUserAccessor users, IMaintenanceService maintenance,
    IMaintenanceViews views, IArmingService arming, IEndpointResolver endpoints) : ControllerBase
{
    /// <summary>
    ///     Recent jobs: running, and last finished ones (including those from before an API restart); for a restricted person, those
    ///     of the datacenters they read entirely and their own.
    /// </summary>
    /// <response code="200">Jobs.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<JobDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<JobDto>>>> GetAllAsync(CancellationToken ct)
    {
        var shown = new List<JobDto>();
        foreach (var job in jobs.GetRecent().Where(j => scope.SeesJob(j.DatacenterId, j.RequestedById)))
        {
            if (await ShownAsync(job, ct) is { } seen)
                shown.Add(seen);
        }

        return Ok(ApiResponse<IReadOnlyList<JobDto>>.Ok(shown));
    }

    /// <summary>
    ///     Maintenance started by a member node: the VMs they do not see are masked; null if their names cannot be read (nothing
    ///     is shown). Any other job, or read by someone who sees the whole datacenter: as is.
    /// </summary>
    private async Task<JobDto?> ShownAsync(JobDto job, CancellationToken ct) =>
        await views.CallerMaskAsync(job, ct) is { } mask ? MaintenanceProjection.Job(job, mask) : null;

    /// <summary>
    ///     Job history, most recent first. Filters: tool, state, requester (e-mail or username, contains), datacenter,
    ///     start period (from inclusive, to exclusive), title text (contains). Tool, state and datacenter accept several values,
    ///     as repeated parameters (tools=evacuate&amp;tools=labo, states=Error&amp;states=Interrupted, datacenterIds=…): a job passes if it
    ///     carries one of them; the old single-value parameters (tool, state, datacenterId) are still accepted and add to them.
    ///     Pagination: page (1 by default) and pageSize (1 to 200, 50 by default).
    /// </summary>
    /// <param name="query">Filters and page.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page of the history, with the total number of jobs matching the filters.</response>
    /// <response code="400">Invalid filter (reversed period, text too long, unknown state, more than 200 values in a filter).</response>
    [HttpGet("history")]
    [ProducesResponseType(typeof(ApiResponse<JobPage>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobPage>>> GetHistoryAsync([FromQuery] JobQuery query, CancellationToken ct) =>
        Ok(ApiResponse<JobPage>.Ok(await jobs.SearchAsync(query with { Scope = scope.JobScope() }, ct)));

    /// <summary>A job and its steps: running, recent, or read back from the history.</summary>
    /// <param name="id">Identifier of the job.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job.</response>
    /// <response code="404">Unknown job, or dropped from the history.</response>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> GetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await jobs.GetAsync(id, ct) is { } job && scope.SeesJob(job.DatacenterId, job.RequestedById)
                                  && await ShownAsync(job with { ResumeRefused = await maintenance.ResumeRefusalAsync(job, ct) }, ct) is { } shown
            ? shown
            : throw ApiException.NotFound(Messages.Jobs_NotFound)));

    /// <summary>
    ///     Stops a job: no further step is started, the running ones go to completion. "Stop" function on the whole datacenter of the
    ///     job, or job started by the caller (whoever started it can always stop it, even without the function). Refusal logged in the audit.
    /// </summary>
    /// <response code="200">Request taken into account.</response>
    /// <response code="403">Neither the function on the job's datacenter, nor the person who started it; API key, and the production is not armed for it.</response>
    [HttpPost("{id}/cancel")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CancelJobs)]
    [Function(Capabilities.TasksStop)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> CancelAsync(string id, CancellationToken ct)
    {
        // Unknown job: 404 as for a step to retry, never a 200 "false" that looks like an already finished job.
        var job = (jobs.Get(id) ?? await jobs.GetAsync(id, ct)) ?? throw ApiException.NotFound(Messages.Jobs_NotFound);
        try
        {
            scope.EnsureJob(Capabilities.TasksStop, job);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.AccessDenied, AuditEntityTypes.Job, job.Id,
                new AuditContext { EntityName = job.Title, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_JobStopRefused), ex.Message) });
            throw;
        }

        await arming.RequireForKeyAsync(users.Current, job, endpoints, ct);
        return Ok(ApiResponse<bool>.Ok(await jobs.CancelAsync(id, users.Current)));
    }
}

/// <summary>
///     Health: what needs a look, across all datacenters and PBS servers. The checks run at API startup then
///     every N hours ("sante.intervalle" setting), or on demand; reading returns the last result without calling Proxmox.
/// </summary>
[ApiController]
[Route("api/health")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class HealthController(IHealthService health, IHealthClientTagger clients, ICurrentUserAccessor users, IHealthFixService fixes) : ControllerBase
{
    /// <summary>
    ///     Diagnosis of an item ("Set up" window): the cause found and the action wilco will take, read-only. The item is looked up in the
    ///     last result, as the caller sees it.
    /// </summary>
    /// <param name="check">Identifier of the check (HealthCheckIds).</param>
    /// <param name="subject">Object of the item (empty if it has none).</param>
    /// <param name="target">Datacenter or PBS of the item (block identifier).</param>
    /// <param name="shown">Window choice to diagnose (network and addresses of the corosync link); empty: the one wilco proposes.</param>
    /// <param name="light">Light reading of the row (in the background): kept 30 s, without the items whose diagnosis pings the nodes or reads their IPMI (404).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Diagnosis.</response>
    /// <response code="404">Item absent from the last result (or, in light reading, with a heavy diagnosis).</response>
    [HttpGet("fix/{check}/{**subject}")]
    [ProducesResponseType(typeof(ApiResponse<HealthFixDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthFixDto>>> DiagnoseAsync(string check, string? subject, [FromQuery] string target,
        [FromQuery] string? shown, [FromQuery] bool light, CancellationToken ct) =>
        await fixes.DiagnoseAsync(users.Current, target, check, NoSubject(subject), ct, shown, light) is { } fix
            ? Ok(ApiResponse<HealthFixDto>.Ok(fix))
            : NotFound(ApiResponse<HealthFixDto>.Fail("not_found", Messages.Sante_Fix_NotFound));

    /// <summary>
    ///     Light diagnoses of the rows of a block (verb of each item's "Set up" button), in one call: the same as
    ///     <c>GET fix/{check}/{subject}?light=true</c> item by item.
    /// </summary>
    /// <param name="target">Datacenter or PBS of the block.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Diagnoses of the items that have a light one (the others are absent).</response>
    [HttpGet("fix-rows")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<HealthFixDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HealthFixDto>>>> DiagnoseRowsAsync([FromQuery] string target, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<HealthFixDto>>.Ok(await fixes.DiagnoseRowsAsync(users.Current, target, ct)));

    /// <summary>
    ///     Action of an item ("Set up" window, arming required by the veto on the write), then the block's Health run again: the item disappears
    ///     if it is fixed. The action is audited under its own code.
    /// </summary>
    /// <param name="check">Identifier of the check.</param>
    /// <param name="subject">Object of the item.</param>
    /// <param name="target">Datacenter or PBS of the item.</param>
    /// <param name="shown">What the window showed (<c>HealthFixDto.Shown</c>): refused if things on the ground have changed since. Long lists go through <paramref name="body" />.</param>
    /// <param name="body">Same as <paramref name="shown" />, in the body (takes priority).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Action started (task or job followed by the banner).</response>
    /// <response code="404">Item absent, without an action, or action opened from the item's button.</response>
    [HttpPost("fix/{check}/{**subject}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.FixHealthPoints)]
    [Function(Capabilities.NodesMaintenance, Or = Capabilities.PbsOperate)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> FixAsync(string check, string? subject, [FromQuery] string target,
        [FromQuery] string? shown, [FromBody] HealthFixRequest? body, CancellationToken ct) =>
        await fixes.ApplyAsync(users.Current, target, check, NoSubject(subject), ct, body?.Shown ?? shown) is { } result
            ? Ok(ApiResponse<OperationResult>.Ok(result))
            : NotFound(ApiResponse<OperationResult>.Fail("not_found", Messages.Sante_Fix_NoGesture));

    /// <summary>
    ///     "Set up root 2FA", step 1 (account-2fa item): TOTP secret drawn and shown only once, node chosen; nothing is written.
    ///     Infra admin only; refused if root@pam already has 2FA.
    /// </summary>
    /// <param name="target">Datacenter of the item.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Secret, otpauth:// address and node.</response>
    /// <response code="404">Item absent from the last result.</response>
    [HttpPost("root-totp/secret")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance)]
    [ProducesResponseType(typeof(ApiResponse<RootTotpSecretDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RootTotpSecretDto>>> StartRootTotpAsync([FromQuery] string target, CancellationToken ct) =>
        await fixes.StartRootTotpAsync(users.Current, target, ct) is { } secret
            ? Ok(ApiResponse<RootTotpSecretDto>.Ok(secret))
            : NotFound(ApiResponse<RootTotpSecretDto>.Fail("not_found", Messages.Sante_Fix_NotFound));

    /// <summary>
    ///     "Set up root 2FA", step 2: code checked again before writing, TOTP set up with the SSH key (arming required), then the recovery
    ///     codes, returned only once. Audited (success and failure) without the secret or the codes.
    /// </summary>
    /// <param name="target">Datacenter of the item.</param>
    /// <param name="request">Address of step 1 and 6-digit code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">TOTP set up; recovery codes (or the reason they are missing).</response>
    /// <response code="404">Item absent from the last result.</response>
    [HttpPost("root-totp")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance)]
    [ProducesResponseType(typeof(ApiResponse<RootTotpResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RootTotpResultDto>>> ApplyRootTotpAsync([FromQuery] string target, [FromBody] RootTotpRequest request,
        CancellationToken ct) =>
        await fixes.ApplyRootTotpAsync(users.Current, target, request, ct) is { } result
            ? Ok(ApiResponse<RootTotpResultDto>.Ok(result))
            : NotFound(ApiResponse<RootTotpResultDto>.Fail("not_found", Messages.Sante_Fix_NotFound));

    /// <summary>"-" or empty: item without an object.</summary>
    private static string? NoSubject(string? subject) => string.IsNullOrEmpty(subject) || subject == "-" ? null : subject;

    /// <summary>Client badge on the items that target its VMs: only for whoever sees the Clients space.</summary>
    private async Task<HealthReportDto> TagAsync(HealthReportDto report, CancellationToken ct) =>
        UserRoles.AnyOf(User, UserRoles.UseClients) ? await clients.TagAsync(report, ct) : report;

    /// <summary>
    ///     Last result (date, trigger, blocks per datacenter / PBS server, running execution, next due time), reduced to the
    ///     datacenters the caller reads entirely: no call to Proxmox. refresh=true (old usage, kept for compatibility) first runs
    ///     all the checks again like POST /api/health/refresh, except in "view as" (read-only: the last result).
    /// </summary>
    /// <param name="refresh">Run all the checks again before reading (prefer POST /api/health/refresh).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Last result.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<HealthReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthReportDto>>> GetAsync([FromQuery] bool refresh = false, CancellationToken ct = default)
    {
        var viewAs = HttpContext.Items.ContainsKey(WilcoClaimsTransformation.ViewAsItem);
        return Ok(ApiResponse<HealthReportDto>.Ok(await TagAsync(await health.GetReportAsync(users.Current, refresh && !viewAs, ct), ct)));
    }

    /// <summary>
    ///     Runs all the checks again ("Run the checks again" button): joins the running execution, otherwise starts one;
    ///     answers at the end with the new result. A restricted caller only runs their own datacenters again. The other open pages are notified through SignalR (HealthUpdated).
    /// </summary>
    /// <param name="ct">Cancellation (the execution continues if the request is abandoned).</param>
    /// <response code="200">New result.</response>
    /// <response code="403">"View as": read-only.</response>
    [HttpPost("refresh")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<HealthReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthReportDto>>> RefreshAsync(CancellationToken ct) =>
        Ok(ApiResponse<HealthReportDto>.Ok(await TagAsync(await health.RefreshAsync(users.Current, null, ct), ct)));

    /// <summary>Runs the checks of a single datacenter or PBS server again (button of its block), same mechanism.</summary>
    /// <param name="targetId">Identifier of the datacenter or PBS server.</param>
    /// <param name="ct">Cancellation (the execution continues if the request is abandoned).</param>
    /// <response code="200">New result (all blocks, this one up to date).</response>
    /// <response code="404">Unknown datacenter or PBS server.</response>
    [HttpPost("{targetId}/refresh")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<HealthReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthReportDto>>> RefreshTargetAsync(string targetId, CancellationToken ct) =>
        Ok(ApiResponse<HealthReportDto>.Ok(await TagAsync(await health.RefreshAsync(users.Current, targetId, ct), ct)));

    /// <summary>
    ///     Running execution (progress), last complete execution and next automatic execution. Restricted caller: reduced
    ///     to their datacenters (progress and counters recalculated, requester masked if the execution touched something else).
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State.</response>
    [HttpGet("status")]
    [ProducesResponseType(typeof(ApiResponse<HealthStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthStatusDto>>> GetStatusAsync(CancellationToken ct) =>
        Ok(ApiResponse<HealthStatusDto>.Ok(await health.GetStatusAsync(users.Current, ct)));

    /// <summary>
    ///     Summary per datacenter / PBS server: items by severity, date of the last check, link to the filtered Health page
    ///     (dashboard widget, Datacenters page). Reads the last result, runs nothing again.
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Summary.</response>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<HealthSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HealthSummaryDto>>>> GetSummaryAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<HealthSummaryDto>>.Ok(await health.GetSummaryAsync(users.Current, ct)));

    /// <summary>
    ///     Last executions (date, trigger, requester, duration, items by severity), most recent first. Restricted caller:
    ///     executions outside their datacenters hidden, the others reduced to their blocks.
    /// </summary>
    /// <param name="count">Number of executions (by default: all those kept, "sante.historique" setting).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">History.</response>
    [HttpGet("history")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<HealthRunDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HealthRunDto>>>> GetHistoryAsync([FromQuery] int? count, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<HealthRunDto>>.Ok(await health.GetHistoryAsync(users.Current, count ?? 0, ct)));

    /// <summary>
    ///     "Ignore" decisions: the running ones first, then the most recent already finished ones (reactivated, expired, lifted because
    ///     the alert gets worse), at most the "sante.ignorer.historique" setting. A decision on an alert is only seen with its
    ///     datacenter; an "everywhere" decision is seen by everyone.
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Decisions.</response>
    [HttpGet("decisions")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<HealthDecisionDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HealthDecisionDto>>>> GetDecisionsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<HealthDecisionDto>>.Ok(await health.GetDecisionsAsync(users.Current, ct)));

    /// <summary>
    ///     Ignores an alert of the last result, found by its key: mandatory reason (mandatory comment for an accepted risk),
    ///     duration among those offered or until further notice, scope "this alert" ("Node maintenance" on its datacenter) or
    ///     "this type of check everywhere" (administrators). The alert leaves the counters until the deadline, or earlier if it gets worse.
    ///     Logged in the audit.
    /// </summary>
    /// <param name="request">Key of the alert, reason, comment, duration, scope.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Decision saved.</response>
    /// <response code="400">Invalid request (reason, duration not offered, missing comment).</response>
    /// <response code="403">"everywhere" scope without being an administrator, or function missing on this datacenter.</response>
    /// <response code="404">Alert absent from the last result.</response>
    /// <response code="409">Alert already ignored.</response>
    [HttpPost("decisions")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.IgnoreHealthAlerts)]
    [Function(Capabilities.NodesMaintenance)]
    [ProducesResponseType(typeof(ApiResponse<HealthDecisionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthDecisionDto>>> IgnoreAsync([FromBody] HealthIgnoreRequest request, CancellationToken ct) =>
        Ok(ApiResponse<HealthDecisionDto>.Ok(await health.IgnoreAsync(users.Current, request, EverywhereAllowed, ct)));

    /// <summary>Reactivates an ignored alert: the decision ends, the alert counts again. Same rights as for ignoring it; logged in the audit.</summary>
    /// <param name="id">Identifier of the decision.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Decision ended.</response>
    /// <response code="403">"everywhere" decision without being an administrator, or function missing on this datacenter.</response>
    /// <response code="404">Unknown or already ended decision.</response>
    [HttpDelete("decisions/{id:long}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.IgnoreHealthAlerts)]
    [Function(Capabilities.NodesMaintenance)]
    [ProducesResponseType(typeof(ApiResponse<HealthDecisionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthDecisionDto>>> ReactivateAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<HealthDecisionDto>.Ok(await health.ReactivateAsync(users.Current, id, EverywhereAllowed, ct)));

    /// <summary>Scope "this type of check everywhere": reserved to the <see cref="UserRoles.IgnoreHealthChecks" /> set.</summary>
    private bool EverywhereAllowed => UserRoles.AnyOf(User, UserRoles.IgnoreHealthChecks);
}
