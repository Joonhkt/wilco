using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: operations, tasks and jobs", with <c>get_job</c> and <c>wait_job</c> which follow a job launched by a
///     wilco action. Reads only: each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls
///     the same service; a job that the person does not see does not exist for them (404), as in the API.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectJobsMcpTools(
    InfraMcpGate gate,
    IActionPlannerService planner,
    IBackupPlannerService backupPlanner,
    IJobRunner jobs,
    IJobRepository jobRepository,
    IInfraScope scope,
    IMaintenanceService maintenance,
    JobStepScreens screens,
    IAuditRepository audits,
    IAccessContext access,
    ITaskQueryService tasks,
    ITaskTracker tracker,
    ISettingsService settings,
    TimeProvider time,
    ILogger<LectJobsMcpTools> logger,
    IMaintenanceViews views) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string JobIdHelp = "Job id, as returned by the tool that started it or listed by list_jobs.";

    [McpServerTool(Name = "list_planner", Title = "List the scheduled actions", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Scheduled actions of the action planner (a series of actions on VMs, once or repeated), with the scheduled maintenances and evacuations, nearest first. Optional datacenter.")]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.ListAsync))]
    public Task<string> ListPlannerAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await planner.ListAsync(await DatacenterIdAsync(datacenter, ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_planner_agenda", Title = "Get the planner agenda", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Planned runs of the action planner between two dates (62 days at most), optionally for one datacenter or one VM.")]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.AgendaAsync))]
    public Task<string> GetPlannerAgendaAsync([Description("Start of the period (included), ISO date or date-time, e.g. 2026-11-01.")] DateTimeOffset from,
        [Description("End of the period (excluded), ISO date or date-time.")] DateTimeOffset to,
        [Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Only the schedules that target this VM or container number.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int? vmId = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await planner.AgendaAsync(from, to, await DatacenterIdAsync(datacenter, ct), vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_planner", Title = "Get a scheduled action", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One scheduled action of the action planner (number from list_planner): its steps, targets, schedule, state and last runs.")]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.GetAsync))]
    public Task<string> GetPlannerAsync([Description("Schedule number, from list_planner.")] [Range(1, int.MaxValue)] int id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await planner.GetAsync(id, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backup_planner", Title = "Get the backup planner", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Scheduled backups of every datacenter read in full: estimated duration and recent runs. 'refresh' reads Proxmox again instead of the kept reading.")]
    [McpMirror(typeof(BackupPlannerController), nameof(BackupPlannerController.GetAsync))]
    public Task<string> GetBackupPlannerAsync([Description("Read Proxmox again instead of the kept reading.")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await backupPlanner.GetAsync(refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backup_planner_run", Title = "Get a backup run", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One backup run (the link of the report mail): each VM read in the logs of its tasks. Give the scheduled backup and its planned time, or the task UPID of an unscheduled run.")]
    [McpMirror(typeof(BackupPlannerController), nameof(BackupPlannerController.GetRunAsync))]
    public Task<string> GetBackupPlannerRunAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Scheduled backup id, with 'at'.")] [MaxLength(128)] string? job = null,
        [Description("Planned time of the run, in Unix seconds, with 'job'.")] [Range(0, long.MaxValue)] long? at = null,
        [Description("Task UPID of a run outside the schedule.")] [MaxLength(256)] string? upid = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await backupPlanner.GetRunAsync(dc, string.IsNullOrWhiteSpace(job) ? null : job.Trim(), at,
            string.IsNullOrWhiteSpace(upid) ? null : upid.Trim(), ct) ?? throw ApiException.NotFound(Messages.Planner_RunNotFound), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_job_output", Title = "Get the output of a job step", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Technical output of one step of a job (node upgrade log, Semaphore task), last lines only. A job I cannot see does not exist for me.")]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.GetOutputAsync))]
    public Task<string> GetJobOutputAsync([Description(JobIdHelp)] [Required] [MaxLength(64)] string jobId,
        [Description("Step number, from get_job.")] [Range(0, 100000)] int step,
        [Description("Last lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var id = jobId.Trim();
            var (job, mask) = await EnsureSeenAsync(id, ct);
            var output = await jobs.GetStepOutputAsync(id, step, ct);
            // Maintenance of a member node: nothing from a step that names a VM they do not see, the other lines masked.
            output = mask is null ? new JobStepOutputDto { Running = output.Running }
                : MaintenanceProjection.Output(output, mask, job?.Steps.FirstOrDefault(s => s.Index == step) is { } seen && MaintenanceProjection.Hides(seen, mask));
            return InfraMcpRules.JobOutput(output with { ScreenAt = screens.Get(id, step)?.At }, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_job_screen", Title = "Get the screen capture of a job step", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last capture of the server screen taken during a step (wait for a node to stop or return, management card): when, type and size. The image itself is only shown in the app.")]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.GetScreenAsync))]
    public Task<string> GetJobScreenAsync([Description(JobIdHelp)] [Required] [MaxLength(64)] string jobId,
        [Description("Step number, from get_job.")] [Range(0, 100000)] int step, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var id = jobId.Trim();
            var job = await FindJobAsync(id, ct);
            return job is null || !scope.SeesJob(job.DatacenterId, job.RequestedById) || screens.Get(id, step) is not { } screen
                ? throw ApiException.NotFound(Messages.Jobs_NotFound)
                : InfraMcpRules.JobScreen(screen.At, screen.ContentType, screen.Image.Length);
        }, ct);

    [McpServerTool(Name = "get_job_journal", Title = "Get the journal of a job", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Journal of a job, of one of its sub-tasks (phase) or steps: start, messages, decisions, Proxmox tasks (UPID), summarised output, end. No secret. Last lines only.")]
    [McpMirror(typeof(JobActionsController), nameof(JobActionsController.GetJournalAsync))]
    public Task<string> GetJobJournalAsync([Description(JobIdHelp)] [Required] [MaxLength(64)] string jobId,
        [Description("Only this step number.")] [Range(0, 100000)] int? step = null,
        [Description("Only this sub-task number.")] [Range(0, 100000)] int? phase = null,
        [Description("Last lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var id = jobId.Trim();
            var (job, mask) = await EnsureSeenAsync(id, ct);
            var journal = await jobs.GetJournalAsync(id, step, phase, ct);
            return InfraMcpRules.JobJournal(mask is null ? new JobJournalDto { Running = journal.Running } : MaintenanceProjection.Journal(journal, job?.Steps ?? [], mask),
                InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "list_jobs", Title = "List the recent jobs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent jobs, running and finished, newest first: number, title, state, datacenter, who started it, steps done and failed. For one job use get_job; older ones: get_job_history.")]
    [McpMirror(typeof(JobsController), nameof(JobsController.GetAllAsync))]
    public Task<string> ListJobsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var shown = new List<JobDto>();
            foreach (var job in jobs.GetRecent().Where(j => scope.SeesJob(j.DatacenterId, j.RequestedById)))
            {
                if (await views.CallerMaskAsync(job, ct) is { } mask)
                    shown.Add(MaintenanceProjection.Job(job, mask));
            }

            return InfraMcpRules.JobList(shown, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_job_history", Title = "Search the job history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("History of jobs, newest first, with the total and the page. Filters: tool, state, who started it (contains), datacenter, period, text of the title (contains).")]
    [McpMirror(typeof(JobsController), nameof(JobsController.GetHistoryAsync))]
    public Task<string> GetJobHistoryAsync([Description("Tool of the job, e.g. evacuate, maintenance.")] [MaxLength(64)] string? tool = null,
        [Description("State of the job.")] [AllowedValues(null, "Pending", "Running", "Ok", "Warning", "Error", "Cancelled", "Skipped", "Interrupted", "Waiting")] string? state = null,
        [Description("Who started it: e-mail or id, contains.")] [MaxLength(128)] string? requestedBy = null,
        [Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Started from (included), ISO date or date-time.")] DateTimeOffset? from = null,
        [Description("Started until (excluded), ISO date or date-time.")] DateTimeOffset? to = null,
        [Description("Text of the title (contains).")] [MaxLength(200)] string? search = null,
        [Description("Page number, from 1.")] [Range(1, 100000)] int page = 1,
        [Description("Jobs per page (default 100, at most 200).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var size = Math.Min(InfraMcpRules.Limit(limit), JobQuery.MaxPageSize);
            var query = new JobQuery
            {
                Tool = string.IsNullOrWhiteSpace(tool) ? null : tool.Trim(),
                State = Enum.TryParse<JobState>(state, out var parsed) ? parsed : null,
                RequestedBy = string.IsNullOrWhiteSpace(requestedBy) ? null : requestedBy.Trim(),
                DatacenterId = await DatacenterIdAsync(datacenter, ct),
                From = from,
                To = to,
                Search = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                Page = page,
                PageSize = size,
                Scope = scope.JobScope()
            };
            return InfraMcpRules.JobHistory(await jobs.SearchAsync(query, ct), size);
        }, ct);

    [McpServerTool(Name = "get_job", Title = "Get a job", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One job with its sub-tasks and steps (state, message, Proxmox task UPID, what it waits for): follow a job started by another tool. A long one: wait_job. A job I cannot see does not exist for me.")]
    [McpMirror(typeof(JobsController), nameof(JobsController.GetAsync))]
    public Task<string> GetJobAsync([Description(JobIdHelp)] [Required] [MaxLength(64)] string jobId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.JobSheet(await SeenJobAsync(jobId.Trim(), true, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "wait_job", Title = "Wait for a job to end", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Wait for a job (id from the tool that started it) to end, then give its sheet. 'seconds' shortens the wait (setting by default); still running or waiting, call again.")]
    [McpMirror(typeof(JobsController), nameof(JobsController.GetAsync))]
    public Task<string> WaitJobAsync([Description(JobIdHelp)] [Required] [MaxLength(64)] string jobId,
        [Description("Seconds to wait at most (default and cap: the setting).")] [Range(0, 600)] int? seconds = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var id = jobId.Trim();
            var cap = settings.GetInteger(ApiTokenSettings.McpWaitSeconds);
            var waited = (int)Math.Clamp(seconds ?? cap, 0, cap);
            JobDto? job = null;
            // A "pending" job is waiting for a person: waiting for it here would be useless.
            bool finished;
            try
            {
                finished = await McpWait.UntilDoneAsync(async () =>
                {
                    job = await SeenJobAsync(id, false, ct);
                    return !job.IsFinished && !job.IsWaiting;
                }, time, TimeSpan.FromSeconds(waited), TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ApiTokenSettings.McpPollSeconds))), ct);
            }
            catch (OperationCanceledException)
            {
                // Wait cut off (call cancelled, read too slow): never an unhandled error in the log; the job goes on.
                return job is null
                    ? throw new ModelContextProtocol.McpException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_Job_WaitInterrupted, id))
                    : InfraMcpRules.JobWait(job, InfraMcpRules.Limit(limit), false, waited);
            }

            // Read again with the reason of the refused resume, masked like the rest.
            job = await SeenJobAsync(id, true, ct);
            return InfraMcpRules.JobWait(job, InfraMcpRules.Limit(limit), finished, waited);
        }, ct);

    [McpServerTool(Name = "get_operation", Title = "Get an operation by its number", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One numbered operation (e.g. 26A-42, short or full form): the job that ran it and its audit lines. An unknown number and one I cannot see answer the same.")]
    [McpMirror(typeof(OperationsController), nameof(OperationsController.GetAsync))]
    public Task<string> GetOperationAsync([Description("Operation number, full (11131.26A-42) or short (26A-42).")] [Required] [MaxLength(64)] string number,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var seesAudit = UserRoles.ReadAudit.Split(',').Any(r => Gate.User.Roles.Contains(r));
            var operation = await OperationReader.ReadAsync(number, seesAudit, access.Scope(Capabilities.AuditRead), audits, jobRepository, scope, views, ct);
            return InfraMcpRules.OperationSheet(operation, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_task_page", Title = "Get a page of the Tasks screen", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("A slice of the Tasks page: running and finished Proxmox tasks (live and archive), newest first, within my scope. Older ones: call again with the 'before' and 'upid' it gives.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetPageAsync))]
    public Task<string> GetTaskPageAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Marker: start (Unix seconds) of the last task of the previous slice.")] [Range(0, long.MaxValue)] long? before = null,
        [Description("Marker: its UPID.")] [MaxLength(256)] string? upid = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.TaskPage(await tasks.GetPageAsync(await DatacenterIdAsync(datacenter, ct), Cursor(before, upid), ct), InfraMcpRules.Limit(limit), TaskCursorProtection.Hide), ct);

    [McpServerTool(Name = "get_task_gone_guest_page", Title = "Get the tasks of a deleted VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("A slice of the Tasks tab of a deleted VM: those of its last life kept by the archive, newest first. Needs the right on the whole datacenter.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetGoneGuestPageAsync))]
    public Task<string> GetTaskGoneGuestPageAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Number the VM had.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Marker: start (Unix seconds) of the last task of the previous slice.")] [Range(0, long.MaxValue)] long? before = null,
        [Description("Marker: its UPID.")] [MaxLength(256)] string? upid = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.TaskPage(await tasks.GetGoneGuestPageAsync(dc, vmId, Cursor(before, upid), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_task_guest_life", Title = "Get the life of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The life of a VM (its Tasks tab): from creation to today, its Proxmox tasks and the operations of the app together, oldest first.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetGuestLifeAsync))]
    public Task<string> GetTaskGuestLifeAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.GuestLife(await tasks.GetGuestLifeAsync(dc, vmId, false, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_task_gone_guest_life", Title = "Get the life of a deleted VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The last life of a deleted VM, from its creation to its deletion: Proxmox tasks and app operations together, oldest first. Needs the right on the whole datacenter.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetGoneGuestLifeAsync))]
    public Task<string> GetTaskGoneGuestLifeAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Number the VM had.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.GuestLife(await tasks.GetGuestLifeAsync(dc, vmId, true, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_task_tracked", Title = "Get the tasks started from the app", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Proxmox tasks started from the app, running and recently finished, within my scope and mine: the 'My tasks' list. Tasks started elsewhere: get_task_follow.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetTrackedAsync))]
    public Task<string> GetTaskTrackedAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Lines([.. await scope.FilterTasksAsync(tracker.GetRecent(), ct)], InfraMcpRules.Task, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_task_follow", Title = "Follow a running task", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Follow a running Proxmox task started outside the app (UPID): it joins my tasks list. Changes nothing in Proxmox; only a task within my read scope is accepted.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.FollowAsync))]
    public Task<string> GetTaskFollowAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Task UPID (UPID:node:…).")] [Required] [MaxLength(256)] string upid, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Task(await tasks.FollowAsync(dc, upid.Trim(), Gate.User, ct)), ct);

    private static TaskCursor? Cursor(long? before, string? upid) => before is { } at ? new TaskCursor(at, upid ?? "") : null;

    private async Task<string?> DatacenterIdAsync(string? datacenter, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(datacenter) ? null : (await Gate.DatacenterAsync(datacenter, ct)).Id;

    private async Task<JobDto?> FindJobAsync(string id, CancellationToken ct) => jobs.Get(id) ?? await jobs.GetAsync(id, ct);

    /// <summary>Like reading the job in the API: what the person does not see does not exist for them (an unknown job passes, the service answers).</summary>
    /// <remarks>
    ///     Returns the job and the mask of the VMs that the person does not see (maintenance of a member node); null mask: names unreadable,
    ///     nothing is shown.
    /// </remarks>
    private async Task<(JobDto? Job, GuestMask? Mask)> EnsureSeenAsync(string id, CancellationToken ct)
    {
        var job = await FindJobAsync(id, ct);
        if (job is null)
            return (null, GuestMask.None);
        if (!scope.SeesJob(job.DatacenterId, job.RequestedById))
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        return (job, await views.CallerMaskAsync(job, ct));
    }

    private async Task<JobDto> SeenJobAsync(string id, bool withResumeRefusal, CancellationToken ct) =>
        await jobs.GetAsync(id, ct) is { } job && scope.SeesJob(job.DatacenterId, job.RequestedById) && await views.CallerMaskAsync(job, ct) is { } mask
            ? MaintenanceProjection.Job(withResumeRefusal ? job with { ResumeRefused = await maintenance.ResumeRefusalAsync(job, ct) } : job, mask)
            : throw ApiException.NotFound(Messages.Jobs_NotFound);
}
