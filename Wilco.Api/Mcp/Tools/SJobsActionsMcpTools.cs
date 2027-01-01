using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: job steps and scheduler": schedules of the action scheduler (create, modify, delete and
///     resume require arming; pause: in the database only, rechecked by the service); answer to a manual step, step skipped or
///     relaunched, job continued or part retried. Each tool takes over the checks of its action (<see cref="McpMirrorAttribute" />), the job
///     rechecked like the controller (function on its datacenter, or job launched by the person; refusals audited), then the arming of the job's
///     datacenter as on screen (the job named in the request); a job still armed for the person who launched it does not require it.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SJobsActionsMcpTools(
    InfraMcpGate gate,
    IActionPlannerService planner,
    IJobRunner jobs,
    IInfraScope scope,
    IAuditService audit,
    IInventoryService inventory,
    IArmingService arming,
    IMaintenanceViews views,
    IHttpContextAccessor http,
    ILogger<SJobsActionsMcpTools> logger)
{
    private const string ScheduleHelp = "Schedule as JSON, the body of POST /api/action-planner (name, targetKind, vmIds or nodeNames, steps, when, active; " +
                                        "see get_planner). The datacenter is the tool's.";
    private const string IdHelp = "Schedule id (see list_planner).";
    private const string JobHelp = "Job id (see list_jobs or get_job).";
    private const string StepHelp = "Step number of the job (see get_job).";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ planificateur d'actions

    [McpServerTool(Name = "create_planner", Title = "Create a schedule", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a schedule of the action planner (Tools > Planner): actions on VMs or nodes of a datacenter, once or repeated. Each action is " +
                 "checked on my rights." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.CreateAsync))]
    public Task<string> CreatePlannerAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(ScheduleHelp)] [Required] [MaxLength(65536)] string schedule, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var request = await RequestAsync(schedule, dc.Id);
            return await PlannerArmedAsync(dc.Id, TokenArmingRules.PlannerCreate, request.Name, async () =>
            {
                var created = await planner.CreateAsync(request, gate.User, Inputs, ct);
                return F(Messages.Mcp_SJobs_PlannerCreated, created.Name, created.Id);
            }, ct);
        });

    [McpServerTool(Name = "update_planner", Title = "Change a schedule", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Replace a schedule of the action planner with the JSON given (same shape as create_planner; read it first with get_planner). Who changes " +
                 "it becomes its author. Sent active, a stopped one goes on." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.UpdateAsync))]
    public Task<string> UpdatePlannerAsync([Description(IdHelp)] [Range(1, int.MaxValue)] int id,
        [Description(ScheduleHelp)] [Required] [MaxLength(65536)] string schedule, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var current = await ScheduleAsync(id, ct);
            var request = await RequestAsync(schedule, current.DatacenterId);
            return await PlannerArmedAsync(current.DatacenterId, TokenArmingRules.PlannerUpdate, current.Name, async () =>
            {
                var saved = await planner.UpdateAsync(id, request, gate.User, Inputs, ct);
                return F(Messages.Mcp_SJobs_PlannerUpdated, saved.Name, saved.Id);
            }, ct);
        });

    [McpServerTool(Name = "delete_planner", Title = "Delete a schedule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a schedule of the action planner. Ask the user to type the schedule name and pass it as confirmName." +
                 InfraMcpGestures.Arming)]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.DeleteAsync))]
    public Task<string> DeletePlannerAsync([Description(IdHelp)] [Range(1, int.MaxValue)] int id,
        [Description("The schedule name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(200)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var current = await ScheduleAsync(id, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, current.Name))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, F(Messages.Error_Mcp_EcrVm_KeyNotConfirmed, current.Name));
            return await PlannerArmedAsync(current.DatacenterId, TokenArmingRules.PlannerDelete, $"{current.Name} (id {id})", async () =>
            {
                await planner.DeleteAsync(id, gate.User, ct);
                return F(Messages.Mcp_SJobs_PlannerDeleted, current.Name);
            }, ct);
        });

    [McpServerTool(Name = "pause_planner", Title = "Pause a schedule", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Pause a schedule of the action planner: it no longer runs until resumed.")]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.PauseAsync))]
    public Task<string> PausePlannerAsync([Description(IdHelp)] [Range(1, int.MaxValue)] int id, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await ScheduleAsync(id, ct);
            var saved = await RefusedAsAuditedAsync(() => planner.SetActiveAsync(id, false, gate.User, Inputs, ct));
            return F(Messages.Mcp_SJobs_PlannerPaused, saved.Name);
        });

    [McpServerTool(Name = "resume_planner", Title = "Resume a schedule", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Resume a paused schedule of the action planner (next run computed again). Refused for a one-time schedule already past." +
                 InfraMcpGestures.Arming)]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.ResumeAsync))]
    public Task<string> ResumePlannerAsync([Description(IdHelp)] [Range(1, int.MaxValue)] int id, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var current = await ScheduleAsync(id, ct);
            return await PlannerArmedAsync(current.DatacenterId, TokenArmingRules.PlannerResume, $"{current.Name} (id {id})", async () =>
            {
                var saved = await planner.SetActiveAsync(id, true, gate.User, Inputs, ct);
                return F(Messages.Mcp_SJobs_PlannerResumed, saved.Name);
            }, ct);
        });

    // ------------------------------------------------------------------ job steps

    [McpServerTool(Name = "resolve_job_manual", Title = "Answer a manual step of a job", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Answer a step that waits for a person: Done once the user did it, or Skipped; 'choice' when it offers some." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.ResolveManualAsync))]
    public Task<string> ResolveJobManualAsync([Description(JobHelp)] [Required] [MaxLength(64)] string id,
        [Description(StepHelp)] [Range(0, 10000)] int index,
        [Description("Done (the user did it) or Skipped.")] [AllowedValues("Done", "Skipped")] string resolution = "Done",
        [Description("Choice of the step, when it offers some (see get_job).")] [MaxLength(200)] string? choice = null, CancellationToken ct = default) =>
        JobActAsync(id, job => JobPassRules.Capability(job.Tool), TokenArmingRules.JobManual, index,
            AuditDetail.Of(nameof(Messages.AuditText_JobManualAnswer), index),
            () => jobs.ResolveManualAsync(id.Trim(), index, Enum.Parse<JobManualResolution>(resolution), gate.User, string.IsNullOrWhiteSpace(choice) ? null : choice.Trim(), scope.EnsureFunction), ct);

    [McpServerTool(Name = "pass_job_step", Title = "Skip a step of a job", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Skip a step of a job that allows it (wait cut short, step left as done by hand), like 'Pass' on the job page." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.PassStepAsync))]
    public Task<string> PassJobStepAsync([Description(JobHelp)] [Required] [MaxLength(64)] string id,
        [Description(StepHelp)] [Range(0, 10000)] int index, CancellationToken ct = default) =>
        JobActAsync(id, job => JobPassRules.Capability(job.Tool), TokenArmingRules.JobPass, index, AuditDetail.Of(nameof(Messages.AuditText_JobPassStep), index),
            () => jobs.PassStepAsync(id.Trim(), index, gate.User), ct);

    [McpServerTool(Name = "continue_job", Title = "Continue a job after a failure", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Continue a job that stopped on a failed part and waits for a decision ('Continue anyway' on the job page)." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.ContinueAsync))]
    public Task<string> ContinueJobAsync([Description(JobHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        JobActAsync(id, _ => Capabilities.Datacenters, TokenArmingRules.JobContinue, null, AuditDetail.Of(nameof(Messages.AuditText_JobContinueAnyway)),
            () => jobs.ContinueAsync(id.Trim(), gate.User), ct);

    [McpServerTool(Name = "retry_job_phase", Title = "Retry the failed part of a job", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Retry the failed part of a job that waits for a decision ('Retry' on the job page): its failed steps run again." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.RetryPhaseAsync))]
    public Task<string> RetryJobPhaseAsync([Description(JobHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        JobActAsync(id, _ => Capabilities.Datacenters, TokenArmingRules.JobRetryPhase, null, AuditDetail.Of(nameof(Messages.AuditText_JobRetryPhase)),
            () => jobs.RetryPhaseAsync(id.Trim(), gate.User), ct);

    [McpServerTool(Name = "retry_job_step", Title = "Retry a step of a job", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a failed step of a job again ('Retry' on the step), under the job's number." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.RetryStepAsync))]
    public Task<string> RetryJobStepAsync([Description(JobHelp)] [Required] [MaxLength(64)] string id,
        [Description(StepHelp)] [Range(0, 10000)] int index, CancellationToken ct = default) =>
        JobActAsync(id, _ => Capabilities.TasksStop, TokenArmingRules.JobRetryStep, index, AuditDetail.Of(nameof(Messages.AuditText_JobRetryTask), index),
            () => jobs.RetryStepAsync(id.Trim(), index, gate.User), ct);

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Action on a job, like the controller: checks of the action (roles, token, rate limit), unknown job refused with a trace, function on
    ///     its datacenter or job of the person (refusal audited on the job), then the arming of the job's datacenter (unless the job is still armed
    ///     for them),
    ///     the service, and the job shown as on screen (VMs they do not see masked).
    /// </summary>
    private Task<string> JobActAsync(string id, Func<JobDto, string> function, string gesture, int? index, AuditDetail what, Func<Task<JobDto>> act,
        CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = Tool(method);
            await gate.CheckAsync(Mirror(method), new McpTarget(""), tool, true, ct);
            var job = jobs.Get(id.Trim()) ?? await jobs.GetAsync(id.Trim(), ct)
                      ?? throw await gate.RefusedAsync(tool, StatusCodes.Status404NotFound, Messages.Jobs_NotFound);
            try
            {
                scope.EnsureJob(function(job), job);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(gate.User, AuditActions.AccessDenied, AuditEntityTypes.Job, job.Id,
                    new AuditContext { EntityName = job.Title, Success = false, Detail = what + " : " + ex.Message });
                throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
            }

            var record = await inventory.GetDatacenterAsync(job.DatacenterId, ct);
            var user = gate.User;
            // Like the screen: the still running job of the person who launched it keeps its arming, nothing is requested.
            var heldByJob = !job.IsFinished && job.RequestedById == user.Id && arming.JobArmedUntil(job.Id, user.ArmingId, record) is not null;
            var label = TokenArmingRules.FindGesture(gesture)?.Label ?? gesture;
            var name = TokenArmingRules.ObjectName(index is { } step ? string.Create(CultureInfo.InvariantCulture, $"{job.Title} ({step})") : job.Title);
            return await gate.RunArmedAsync([new McpGesture(record, gesture, null, name)], () => RefusedAsAuditedAsync(async () =>
            {
                var done = await act();
                var shown = await views.CallerMaskAsync(done, ct) is { } mask ? MaintenanceProjection.Job(done, mask) : done with { Steps = [], Phases = [] };
                return InfraMcpRules.JobAction(label, shown);
            }, method), ct, armFirst: !heldByJob);
        });

    /// <summary>
    ///     Creating, modifying, deleting or resuming a schedule requires the datacenter to be armed (the service refuses otherwise): the arming first, the
    ///     schedule named in the request; a test datacenter, or one already armed, lets the action through.
    /// </summary>
    private async Task<string> PlannerArmedAsync(string datacenterId, string gesture, string name, Func<Task<string>> act, CancellationToken ct,
        [CallerMemberName] string method = "")
    {
        var record = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await gate.RunArmedAsync([new McpGesture(record, gesture, null, TokenArmingRules.ObjectName(name.Length > 0 ? name : record.Name))],
            () => RefusedAsAuditedAsync(act, method), ct);
    }

    /// <summary>Schedule by its number; unknown: refusal traced (404), like any refused MCP action.</summary>
    private async Task<ActionScheduleDto> ScheduleAsync(int id, CancellationToken ct, [CallerMemberName] string method = "")
    {
        await gate.CheckAsync(Mirror(method), new McpTarget(""), Tool(method), true, ct);
        try
        {
            return await planner.GetAsync(id, ct);
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
        {
            throw await gate.RefusedAsync(Tool(method), ex.StatusCode, ex.Message);
        }
    }

    /// <summary>Schedule read from the JSON; unreadable: "Paramètre refusé" traced, like any refused MCP action.</summary>
    private async Task<ActionScheduleRequest> RequestAsync(string json, string datacenterId, [CallerMemberName] string method = "")
    {
        var (request, error) = InfraMcpRules.Schedule(json, datacenterId);
        return request ?? throw await gate.RefusedAsync(Tool(method), StatusCodes.Status400BadRequest, error!);
    }

    private AccessInputs? Inputs => http.HttpContext is { } context ? WilcoClaimsTransformation.InputsOf(context) : null;

    /// <summary>Refusal of the service (right, unknown object): traced under "MCP outil", then returned; a locked datacenter is left to the arming.</summary>
    private async Task<T> RefusedAsAuditedAsync<T>(Func<Task<T>> act, [CallerMemberName] string method = "")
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

    private static string F(string format, params object?[] args) => string.Format(C, format, args);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
