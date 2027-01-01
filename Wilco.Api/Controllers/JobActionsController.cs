using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Job sub-tasks: answer to a manual action ("Done", "Skip"), decision after the failure of a blocking
///     sub-task ("continue anyway", reserved to admins), technical output of a step. Each answer is audited; the scope is
///     checked as for interruption (function on the job's whole datacenter, or job started by the caller), a refusal is traced.
/// </summary>
[ApiController]
[Route("api/jobs/{id}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class JobActionsController(IJobRunner jobs, IInfraScope scope, IAuditService audit, ICurrentUserAccessor users, JobStepScreens screens,
    IMaintenanceViews views) : ControllerBase
{
    /// <summary>
    ///     Answers the manual action of a waiting step: "Done" (done: the step succeeds, the job continues) or "Skipped"
    ///     (skipped: the step ends as not run). The production datacenter must be armed by the person answering. Same rights as
    ///     "Skip": "Node maintenance" for a maintenance, "Tools" for Evacuate or Reintegrate (<see cref="JobPassRules.Capability" />).
    /// </summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="index">Step number.</param>
    /// <param name="request">Outcome of the action.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Answer taken into account (the job resumes, its state arrives through SignalR).</response>
    /// <response code="403">Datacenter locked, or neither the function on the job's datacenter, nor the one who started it.</response>
    /// <response code="404">Unknown job or step.</response>
    /// <response code="409">The step is not waiting for any action, or the job is finished.</response>
    [HttpPost("steps/{index:int}/manual")]
    [Function(Capabilities.NodesMaintenance, Or = Capabilities.Tools)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.PassJobSteps)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ResolveManualAsync(string id, int index, [FromBody] JobManualRequest request, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Resolution))
            throw ApiException.Validation(Messages.SousTaches_Manual_InvalidResolution);
        await EnsureAsync(id, job => JobPassRules.Capability(job.Tool), AuditDetail.Of(nameof(Messages.AuditText_JobManualAnswer), index), ct);
        return Ok(ApiResponse<JobDto>.Ok(await ShownAsync(await jobs.ResolveManualAsync(id, index, request.Resolution, users.Current, request.Choice, scope.EnsureFunction), ct)));
    }

    /// <summary>
    ///     "Skip" a step that moves a VM or a disk (<see cref="JobStepDto.CanPass" />), without confirmation: waiting for its turn,
    ///     it is not run; running, the Proxmox task is stopped (under the arming veto, audited) and the VM stays on its source.
    ///     Rights of whoever started the job: "Node maintenance" for a maintenance, "Tools" for Rebalance, Move disks,
    ///     Evacuate or Reintegrate (<see cref="JobPassRules.Capability" />); the job continues.
    /// </summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="index">Step number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Step skipped (the job resumes, its state arrives through SignalR).</response>
    /// <response code="403">Datacenter locked, or neither the function on the job's datacenter, nor the one who started it.</response>
    /// <response code="404">Unknown job or step.</response>
    /// <response code="409">The step moves neither a VM nor a disk, or it is already finished.</response>
    [HttpPost("steps/{index:int}/pass")]
    [Function(Capabilities.NodesMaintenance, Or = Capabilities.Tools)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.PassJobSteps)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> PassStepAsync(string id, int index, CancellationToken ct)
    {
        await EnsureAsync(id, job => JobPassRules.Capability(job.Tool), AuditDetail.Of(nameof(Messages.AuditText_JobPassStep), index), ct);
        return Ok(ApiResponse<JobDto>.Ok(await ShownAsync(await jobs.PassStepAsync(id, index, users.Current), ct)));
    }

    /// <summary>
    ///     Makes a job suspended by the failure of a blocking sub-task continue: the following sub-tasks are run despite the failure.
    ///     Reserved to admins; the production datacenter must be armed. To stop, interrupt the job.
    /// </summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Decision taken into account.</response>
    /// <response code="403">Datacenter locked, or datacenter administration missing on the job's one.</response>
    /// <response code="409">The job is not waiting for any decision.</response>
    [HttpPost("continue")]
    [Function(Capabilities.Datacenters)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ContinueAsync(string id, CancellationToken ct)
    {
        await EnsureAsync(id, Capabilities.Datacenters, AuditDetail.Of(nameof(Messages.AuditText_JobContinueAnyway)), ct);
        return Ok(ApiResponse<JobDto>.Ok(await ShownAsync(await jobs.ContinueAsync(id, users.Current), ct)));
    }

    /// <summary>
    ///     "Fixed, try again" on a job suspended by the failure of a blocking sub-task: its failed steps run again, then its
    ///     final check; if all succeed, the rest resumes, otherwise the job stays suspended. Same rights as "continue anyway"; the
    ///     production datacenter must be armed.
    /// </summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Sub-task rerun (its state arrives through SignalR).</response>
    /// <response code="403">Datacenter locked, or datacenter administration missing on the job's one.</response>
    /// <response code="409">The job is not waiting for any decision, nothing to replay, or a rerun is already in progress.</response>
    [HttpPost("retry-phase")]
    [Function(Capabilities.Datacenters)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RetryPhaseAsync(string id, CancellationToken ct)
    {
        await EnsureAsync(id, Capabilities.Datacenters, AuditDetail.Of(nameof(Messages.AuditText_JobRetryPhase)), ct);
        return Ok(ApiResponse<JobDto>.Ok(await ShownAsync(await jobs.RetryPhaseAsync(id, users.Current), ct)));
    }

    /// <summary>
    ///     "Retry the task" of a step whose task was lost with its node (node silent beyond the maximum wait, task
    ///     not found, cut off by the node shutting down): this step alone runs again, job finished or suspended on its sub-task. Like stopping:
    ///     "Stop" function on the job's datacenter, or the one who started it; the datacenter must be armed.
    /// </summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="index">Step number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Step rerun (its state arrives through SignalR).</response>
    /// <response code="403">Datacenter locked, or neither the function on the job's datacenter, nor the one who started it.</response>
    /// <response code="404">Unknown job or step.</response>
    /// <response code="409">Step that cannot be rerun, job still running, or a rerun is already in progress.</response>
    [HttpPost("steps/{index:int}/retry")]
    [Function(Capabilities.TasksStop)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.RetryJobSteps)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RetryStepAsync(string id, int index, CancellationToken ct)
    {
        await EnsureAsync(id, Capabilities.TasksStop, AuditDetail.Of(nameof(Messages.AuditText_JobRetryTask), index), ct);
        return Ok(ApiResponse<JobDto>.Ok(await ShownAsync(await jobs.RetryStepAsync(id, index, users.Current), ct)));
    }

    /// <summary>Technical output of a step (log of a node update, of a Semaphore task), last lines kept.</summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="index">Step number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Output (empty if the step has none).</response>
    /// <response code="404">Unknown job or step, or job the caller does not see (datacenter they do not read entirely, someone else's job).</response>
    [HttpGet("steps/{index:int}/output")]
    [ProducesResponseType(typeof(ApiResponse<JobStepOutputDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobStepOutputDto>>> GetOutputAsync(string id, int index, CancellationToken ct)
    {
        // As for reading the job: what the caller does not see does not exist for them.
        var job = await FindAsync(id, ct);
        if (job is not null && !scope.SeesJob(job.DatacenterId, job.RequestedById))
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        var output = await jobs.GetStepOutputAsync(id, index, ct);
        // Maintenance of a member node: nothing from a step that names a VM they do not see, the other lines masked.
        if (job is not null && await views.CallerMaskAsync(job, ct) is var mask && !ReferenceEquals(mask, GuestMask.None))
            output = mask is null ? new JobStepOutputDto { Running = output.Running }
                : MaintenanceProjection.Output(output, mask, job.Steps.FirstOrDefault(s => s.Index == index) is { } step && MaintenanceProjection.Hides(step, mask));
        return Ok(ApiResponse<JobStepOutputDto>.Ok(output with { ScreenAt = screens.Get(id, index)?.At }));
    }

    /// <summary>Last capture of the server screen taken during the step (waiting for a node to shut down or come back, iDRAC card).</summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="index">Step number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Image (PNG or JPEG).</response>
    /// <response code="404">No capture, job unknown or not seen by the caller (same rule as for the output).</response>
    [HttpGet("steps/{index:int}/screen")]
    [Produces("image/png", "image/jpeg")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetScreenAsync(string id, int index, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } job || !scope.SeesJob(job.DatacenterId, job.RequestedById) || screens.Get(id, index) is not { } screen)
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        Response.Headers.CacheControl = "no-store";
        return File(screen.Image, screen.ContentType);
    }

    /// <summary>
    ///     wilco log of a job, of one of its sub-tasks (<c>phase</c>) or of one of its steps (<c>step</c>): start, messages, decisions,
    ///     Proxmox tasks started (UPID), summarized technical output, end. No secrets. Live while the job is running.
    /// </summary>
    /// <param name="id">Job identifier.</param>
    /// <param name="step">Step number (optional).</param>
    /// <param name="phase">Sub-task number (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Log (empty if nothing has been done yet).</response>
    /// <response code="404">Unknown job or step, or job the caller does not see.</response>
    [HttpGet("journal")]
    [ProducesResponseType(typeof(ApiResponse<JobJournalDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobJournalDto>>> GetJournalAsync(string id, [FromQuery] int? step, [FromQuery] int? phase, CancellationToken ct)
    {
        // As for reading the job: what the caller does not see does not exist for them.
        var job = await FindAsync(id, ct);
        if (job is not null && !scope.SeesJob(job.DatacenterId, job.RequestedById))
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        var journal = await jobs.GetJournalAsync(id, step, phase, ct);
        // Maintenance of a member node: the VMs they do not see are never named.
        if (job is not null && await views.CallerMaskAsync(job, ct) is var mask && !ReferenceEquals(mask, GuestMask.None))
            journal = mask is null ? new JobJournalDto { Running = journal.Running } : MaintenanceProjection.Journal(journal, job.Steps, mask);
        return Ok(ApiResponse<JobJournalDto>.Ok(journal));
    }

    private async Task<JobDto?> FindAsync(string id, CancellationToken ct) => jobs.Get(id) ?? await jobs.GetAsync(id, ct);

    /// <summary>
    ///     Job returned after an action: maintenance of a member node without the VMs they do not see; unreadable names: neither step nor
    ///     sub-task (nothing extra).
    /// </summary>
    private async Task<JobDto> ShownAsync(JobDto job, CancellationToken ct) =>
        await views.CallerMaskAsync(job, ct) is { } mask ? MaintenanceProjection.Job(job, mask) : job with { Steps = [], Phases = [] };

    /// <summary>
    ///     The function on the job's whole datacenter, or job started by the caller (as for interruption); refusal traced in the audit. An unknown
    ///     job passes: the service answers 404.
    /// </summary>
    private Task EnsureAsync(string id, string function, AuditDetail what, CancellationToken ct) => EnsureAsync(id, _ => function, what, ct);

    /// <summary>As above, the function being read on the job (the one that started it).</summary>
    private async Task EnsureAsync(string id, Func<JobDto, string> function, AuditDetail what, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } job)
            return;
        try
        {
            scope.EnsureJob(function(job), job);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.AccessDenied, AuditEntityTypes.Job, job.Id,
                new AuditContext { EntityName = job.Title, Success = false, Detail = what + " : " + ex.Message });
            throw;
        }
    }
}
