using Entities.Constants;
using Entities.Settings;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IJobRunner
{
    /// <summary>A job has just finished (successful, with warning or failed): its last state. Subscribers do not block the job.</summary>
    event Action<JobDto>? Finished;

    /// <summary>
    ///     Starts a job in the background and returns it right away (state pushed by SignalR and written to the database at each step). A single
    ///     sequence of steps (implicit subtask): a failed step does not stop the others. The last parameter, optional, is the page that
    ///     starts the job (relative path, "Back to the origin" link of the operation page). <paramref name="code" />: code of the ID when
    ///     the tool alone does not tell it (lab actions), otherwise that of the tool.
    /// </summary>
    Task<JobDto> StartAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobStep> steps, int parallelism,
        string? origin = null, OperationCode? code = null);

    /// <summary>
    ///     Follows as a one-step job an action started and authorized elsewhere (Semaphore task of a client): seen in My tasks, the banner and
    ///     Tasks like the other jobs, audited and numbered under <paramref name="code" />. Neither arming nor write: the confirmation (and
    ///     arming according to its level) was done when the action was started.
    /// </summary>
    Task<JobDto> FollowAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, JobStep step, string origin, OperationCode code) =>
        FollowAsync(tool, title, datacenter, user, [step], origin, code);

    /// <summary>The same with steps around the one that was authorized, run in order.</summary>
    Task<JobDto> FollowAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobStep> steps, string origin, OperationCode code);

    /// <summary>
    ///     Starts a job with subtasks, run in order (the steps of each computed when it starts); a failed blocking subtask
    ///     suspends the rest until a decision.
    /// </summary>
    Task<JobDto> StartPhasesAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobPhase> phases,
        string? origin = null, string? resumeData = null, OperationCode? code = null);

    /// <summary>
    ///     Re-reading of a report (<see cref="ToolIds.ReportRead" />), as a job without a datacenter of its own (<see cref="JobRules.AllDatacentersId" />):
    ///     seen in Tasks by whoever reads the whole infrastructure and by its starter (<see cref="AppUser.System" /> for the background). Read only:
    ///     neither arming, nor audit, nor ID. Run here and awaited, one reading after another (a failed one does not stop the following ones); the
    ///     first error is rethrown at the end, once the job is written (unless <paramref name="throwOnFailure" /> is false: the returned job tells
    ///     each failure). Finished, it leaves memory (the history keeps it). <paramref name="tool" />: <see cref="ToolIds.VulnerabilityScan" />
    ///     for a re-reading started by the person and shown by default in Tasks; <paramref name="started" />: called as soon as the job is written
    ///     (its ID).
    /// </summary>
    Task<JobDto> RunReadAsync(string title, AppUser user, IReadOnlyList<(string Label, Func<CancellationToken, Task> Read)> reads, CancellationToken ct,
        bool throwOnFailure = true, string tool = ToolIds.ReportRead, Action<JobDto>? started = null);

    /// <summary>
    ///     Resumes a job with subtasks stopped before the end (JobResume): same job, same ID, same subtasks (<paramref name="phases" />,
    ///     in the same order); the successful ones remain, the rest starts again in the name of <paramref name="user" />, noted beside the requester.
    /// </summary>
    Task<JobDto> ResumePhasesAsync(JobDto stored, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobPhase> phases, IReadOnlyCollection<int>? alsoRedo = null,
        Func<IReadOnlyList<JobPhase>>? rebuild = null);

    /// <summary>Running and last finished jobs (in memory, reloaded from the database at startup), most recent first.</summary>
    IReadOnlyList<JobDto> GetRecent();

    /// <summary>Job in memory (running or recent), without reading the database: used to know whether a job is still running.</summary>
    JobDto? Get(string id);

    /// <summary>Job in memory, otherwise re-read from the database history; null if it does not exist (any more).</summary>
    Task<JobDto?> GetAsync(string id, CancellationToken ct);

    /// <summary>Filtered and paginated history (database); a job still in memory appears in it with its real-time state.</summary>
    Task<JobPage> SearchAsync(JobQuery query, CancellationToken ct);

    /// <summary>
    ///     No more steps started; the running ones go to completion (a migration is not interrupted halfway). The request is
    ///     audited in the name of <paramref name="user" /> (only once, even if requested twice).
    /// </summary>
    Task<bool> CancelAsync(string id, AppUser user);

    /// <summary>
    ///     Answer to the manual action of a pending step: "Done" or "Skip" (audited). <paramref name="ensureFunction" />:
    ///     scope check of the caller (function, datacenter of the job) for a choice reserved to a function; it throws a refusal.
    /// </summary>
    Task<JobDto> ResolveManualAsync(string id, int stepIndex, JobManualResolution resolution, AppUser user, string? choice = null,
        Action<string, DatacenterRecord>? ensureFunction = null);

    /// <summary>
    ///     "Skip" a step that moves a VM or a disk (<see cref="JobStepDto.CanPass" />): waiting, it is not started; running,
    ///     the Proxmox task is stopped and the step waits for the VM to settle on its source. Same rights as the manual action; audited.
    /// </summary>
    Task<JobDto> PassStepAsync(string id, int stepIndex, AppUser user);

    /// <summary>Makes a job suspended by the failure of a blocking subtask continue (reserved to admins, audited).</summary>
    Task<JobDto> ContinueAsync(string id, AppUser user);

    /// <summary>
    ///     "Retry the task" of a step whose task was lost with its node (<see cref="JobStepDto.CanRetry" />): this step alone
    ///     runs again, once the job is finished or when it is waiting for a decision on its subtask (arming required, audited). If it succeeds during an
    ///     expected decision, the rest of the job resumes as if the step had not failed.
    /// </summary>
    Task<JobDto> RetryStepAsync(string id, int stepIndex, AppUser user);

    /// <summary>
    ///     Action offered by a step of the job ("Repair the HA service"): its writes pass under the job's arming (its flow,
    ///     its ID) if the job is running, under its authorization, on this datacenter, if a step failed on this VM and if it is its person
    ///     acting; null otherwise (the veto then asks for personal arming). Dispose restores the previous context.
    /// </summary>
    IDisposable? EnterStepArming(string id, string datacenterId, int vmId, AppUser user);

    /// <summary>
    ///     "Fixed, try again" on a failed blocking subtask (job suspended): its failed steps run again (with those that a
    ///     failed precondition did not start), then its end check if it failed; all successful, the rest resumes as if nothing
    ///     had failed, otherwise the job stays suspended. Arming required, audited.
    /// </summary>
    Task<JobDto> RetryPhaseAsync(string id, AppUser user);

    /// <summary>Technical output of a step (memory during the job, database afterwards).</summary>
    Task<JobStepOutputDto> GetStepOutputAsync(string id, int stepIndex, CancellationToken ct);

    /// <summary>
    ///     wilco log of a job, a subtask (<paramref name="phase" />) or a step (<paramref name="step" />): in memory during the
    ///     job (live), in the database afterwards.
    /// </summary>
    Task<JobJournalDto> GetJournalAsync(string id, int? step, int? phase, CancellationToken ct);

    /// <summary>Completed Proxmox tasks of the job, each of which is a step (jobs in memory, then history in the database).</summary>
    Task<IReadOnlyList<TaskDto>> LinkTasksAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct);

    /// <summary>
    ///     Demo: finished jobs of an origin (page of a lab environment) moved to the name of the one who seeded them (memory and database); the
    ///     presenting person did not start them.
    /// </summary>
    Task HandOverFinishedAsync(string origin, string requestedBy, CancellationToken ct);

    /// <summary>
    ///     Replacement of the whole database: refused, naming them, while jobs run or wait (their rows would be gone, their next steps would find
    ///     neither database nor token); no job starts until the returned scope is closed.
    /// </summary>
    IDisposable EnterDatabaseReplacement();

    /// <summary>
    ///     Database replaced (<see cref="EnterDatabaseReplacement" /> still held): memory takes the jobs of the new one, those it has "running" become
    ///     "interrupted", as at startup.
    /// </summary>
    Task DatabaseReplacedAsync(CancellationToken ct);
}

/// <summary>
///     Execution of the tools, in the manner of operations scripts: N operations at a time (JOBS / -j),
///     each Proxmox task awaited, a failed step not stopping the others, summary at the end. A job can also be split into
///     subtasks (maintenance of a node): run in order by the pure sequencer <see cref="JobPhases" />, each with its
///     parallelism and its rule on failure, with manual actions (the job waits for a person) and decision after a blocking failure.
///     Memory remains the real-time reference (SignalR); each job is also written to the database at its start, on each step
///     change and at its end, for a history that survives restarts. A failed write never makes the job fail.
/// </summary>
internal sealed partial class JobRunner(
    ITaskTracker tracker,
    IArmingService arming,
    ITokenArmingGrants tokenGrants,
    IAuditService audit,
    IHubNotifier notifier,
    IJobRepository store,
    INotificationService notifications,
    INotificationEvents events,
    ISettingsService settings,
    TimeProvider time,
    HealthAfterChange health,
    ILogger<JobRunner> logger,
    IServiceProvider? provider = null,
    IAccessContext? access = null) : IJobRunner
{
    /// <summary>Finished jobs kept in memory (setting "jobs.recents.max"); older ones remain in the database.</summary>
    private int MaxJobs => (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.RecentMaxJobs));

    private readonly ConcurrentDictionary<string, RunningJob> _Jobs = new(StringComparer.Ordinal);

    /// <summary>Jobs being resumed, not in memory yet.</summary>
    private readonly ConcurrentDictionary<string, byte> _Resuming = new(StringComparer.Ordinal);

    /// <summary>The jobs cut by the previous shutdown have been read (<see cref="RecoverAsync(CancellationToken)" />).</summary>
    internal bool Recovered { get; private set; }

    public event Action<JobDto>? Finished;

    /// <summary>
    ///     Every job of this process is started after the service is created: a job still "running" in the database and started before can
    ///     only be that of a stopped process (a single API instance per database).
    /// </summary>
    private readonly DateTimeOffset _CreatedAt = time.GetUtcNow();

    public async Task<JobDto> StartAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobStep> steps,
        int parallelism, string? origin = null, OperationCode? code = null)
    {
        if (steps.Count == 0)
            throw ApiException.Validation(Messages.Error_Bulk_Empty);
        await EnsureArmedAsync(tool, title, datacenter, user, AuditDetail.Of(nameof(Messages.Jobs_Audit_Steps), steps.Count), steps);

        var job = new RunningJob(JobTexts.InEachLanguage(NewJob(tool, title, datacenter, user, origin) with
        {
            // Configurable cap (Settings › maximum parallel moves), whatever the choice at start.
            Parallelism = ClampParallelism(parallelism),
            Steps = steps.Select((s, i) => new JobStepDto
            {
                Index = i, Label = s.Label, CanPass = s.Pass is not null, Guest = s.Guest, ExpectedSeconds = (int?)s.ExpectedDuration?.TotalSeconds
            }).ToList()
        }), datacenter, user, []) { Code = code, BindsPasskeyScope = true };
        for (var i = 0; i < steps.Count; i++)
            job.StepDefs[i] = steps[i];

        return await LaunchAsync(job, $"{tool} : {steps.Count} étape(s), {job.Snapshot.Parallelism} à la fois");
    }

    public async Task<JobDto> FollowAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobStep> steps, string origin,
        OperationCode code)
    {
        var job = new RunningJob(JobTexts.InEachLanguage(NewJob(tool, title, datacenter, user, origin) with
        {
            Parallelism = 1, Steps = [.. steps.Select((s, i) => new JobStepDto { Index = i, Label = s.Label, CanPass = s.Pass is not null, Guest = s.Guest })]
        }), datacenter, user, []) { Code = code };
        for (var i = 0; i < steps.Count; i++)
            job.StepDefs[i] = steps[i];
        return await LaunchAsync(job, $"{tool} : suivi de « {title} »");
    }

    public async Task<JobDto> StartPhasesAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobPhase> phases,
        string? origin = null, string? resumeData = null, OperationCode? code = null)
    {
        if (phases.Count == 0)
            throw ApiException.Validation(Messages.Error_Bulk_Empty);
        await EnsureArmedAsync(tool, title, datacenter, user, AuditDetail.Of(nameof(Messages.Jobs_Audit_Phases), phases.Count),
            phases.All(p => p.Known is not null && p.Gate is null) ? [.. phases.SelectMany(p => p.Known!)] : null);

        var dtos = phases.Select((p, i) => new JobPhaseDto
        {
            Index = i, Label = p.Label, Description = p.Description, Parallelism = ClampParallelism(p.Parallelism), Blocking = p.Blocking, Group = p.Group,
            GuestMoves = p.GuestMoves
        }).ToList();
        var job = new RunningJob(JobTexts.InEachLanguage(NewJob(tool, title, datacenter, user, origin) with
        {
            Parallelism = dtos.Max(p => p.Parallelism), Phases = dtos, ResumeData = resumeData
        }), datacenter, user, phases) { Code = code, BindsPasskeyScope = true };
        return await LaunchAsync(job, $"{tool} : {phases.Count} sous-tâche(s) : {string.Join(", ", phases.Select(p => p.Label))}");
    }

    public async Task<JobDto> RunReadAsync(string title, AppUser user, IReadOnlyList<(string Label, Func<CancellationToken, Task> Read)> reads,
        CancellationToken ct, bool throwOnFailure = true, string tool = ToolIds.ReportRead, Action<JobDto>? started = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(reads.Count);
        var datacenter = new DatacenterRecord { Id = JobRules.AllDatacentersId, Name = Messages.Jobs_AllDatacenters, ApiUrl = "", TokenId = "", TokenSecret = "" };
        ExceptionDispatchInfo? failure = null;
        // The step also follows the caller's token (API shutdown, request abandoned): a reading holds nothing.
        var steps = reads.Select(r => new JobStep(r.Label, async (_, token) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, ct);
            try
            {
                await r.Read(linked.Token);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(ex), null);
                throw;
            }

            return null;
        })).ToList();
        var job = new RunningJob(JobTexts.InEachLanguage(NewJob(tool, title, datacenter, user, null) with
        {
            Steps = steps.Select((s, i) => new JobStepDto { Index = i, Label = s.Label, CanPass = s.Pass is not null, Guest = s.Guest }).ToList()
        }), datacenter, user, []) { Audited = false };
        for (var i = 0; i < steps.Count; i++)
            job.StepDefs[i] = steps[i];

        _Jobs[job.Snapshot.Id] = job;
        Trim();
        await PersistAsync(job.Snapshot.Id, token => store.SaveAsync(job.Snapshot, token));
        await notifier.JobUpdatedAsync(job.Snapshot);
        started?.Invoke(job.Snapshot);
        try
        {
            await using (ct.Register(() => job.Cancellation.Cancel()))
                await RunAsync(job);
        }
        finally
        {
            if (job.Snapshot.IsFinished)
                _Jobs.TryRemove(job.Snapshot.Id, out _);
        }

        if (throwOnFailure)
            failure?.Throw();
        return job.Snapshot;
    }

    public async Task<JobDto> ResumePhasesAsync(JobDto stored, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobPhase> phases,
        IReadOnlyCollection<int>? alsoRedo = null, Func<IReadOnlyList<JobPhase>>? rebuild = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        // Two people resume the same job at the same moment: only one goes on, the job is in memory a while later only.
        if (!_Resuming.TryAdd(stored.Id, 0))
            throw ApiException.Conflict(Messages.Jobs_ResumeRunning);
        try
        {
            return await ResumeReservedAsync(stored, datacenter, user, phases, alsoRedo, rebuild);
        }
        finally
        {
            _Resuming.TryRemove(stored.Id, out _);
        }
    }

    private async Task<JobDto> ResumeReservedAsync(JobDto stored, DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobPhase> phases,
        IReadOnlyCollection<int>? alsoRedo, Func<IReadOnlyList<JobPhase>>? rebuild)
    {
        // Running, or resumed and finished since it was read: its done steps would be done again.
        if (_Jobs.TryGetValue(stored.Id, out var live) && (!live.Snapshot.IsFinished || live.Snapshot.EndedAt > stored.EndedAt))
            throw ApiException.Conflict(Messages.Jobs_ResumeRunning);
        // Labels rebuilt in each language (rebuild, without side effects): the job may have been started in another language than that
        // of the person resuming; without rebuild, only in the current language.
        if (!JobResume.SamePhases(stored, () => (rebuild?.Invoke() ?? phases).Select(p => p.Label)))
            throw ApiException.InvalidState(Messages.Jobs_ResumeMismatch);
        RefuseDuringReplacement();
        var first = JobResume.FirstToRedo(stored);
        // Interrupted by an API restart, resumed by its person within the maximum duration: no arming, the job authorization is
        // set again until the same deadline; stopped by someone, failed or with warning: arming asked again.
        var jobMax = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours)));
        var keepsArming = JobArmingRules.ResumeKeepsArming(stored, user.Id, user.TokenId is not null, time.GetUtcNow(), jobMax);
        if (!keepsArming)
            await EnsureArmedAsync(stored.Tool, stored.Title, datacenter, user, AuditDetail.Of(nameof(Messages.Jobs_Audit_Resume)), null);

        var snapshot = JobResume.Prepare(stored, user.Email, time.GetUtcNow(), alsoRedo);
        var job = new RunningJob(snapshot, datacenter, user, phases) { BindsPasskeyScope = true };
        // Tied before anything else (authorization set again, entry in memory): a refusal leaves nothing behind and keeps the finished job as is.
        await BindOrRefuseAsync(job);
        if (keepsArming)
            arming.HoldForResumedJob(snapshot.Id, user.ArmingId, datacenter, JobArmingRules.ResumeDeadline(stored, jobMax));
        // The log from before the resume remains: memory starts again from what the database keeps, otherwise the first output write would overwrite it.
        await SeedJournalAsync(job);
        Hold(job);
        Trim();
        // Same ID as the start: the resume and the following steps attach to it.
        await audit.LogAsync(user, AuditActions.MaintenanceResume, AuditEntityTypes.Job, snapshot.Id, new AuditContext
        {
            EntityName = snapshot.Title, Datacenter = datacenter, OperationNumber = snapshot.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_Resumed), snapshot.Tool, first is { } index ? stored.Phases[index].Label : "?", stored.RequestedBy)
        });
        await PersistAsync(snapshot.Id, ct => WriteAsync(job, () => store.SaveAsync(Latest(job), ct), ct));
        await notifier.JobUpdatedAsync(snapshot);
        job.Launcher = access?.Current;
        _ = Task.Run(() => AsLauncherAsync(job.Launcher, () => RunAsync(job)));
        return snapshot;
    }

    /// <summary>Puts back in memory the events and outputs already written of a resumed job; an unreadable database leaves memory empty (logged).</summary>
    private async Task SeedJournalAsync(RunningJob job)
    {
        try
        {
            job.Seed(await store.GetStepEventsAsync(job.Snapshot.Id, CancellationToken.None), await store.GetStepOutputsAsync(job.Snapshot.Id, CancellationToken.None),
                (int)settings.GetInteger(MaintenanceSettings.StepOutputMaxLines));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Job {Job} : journal d'avant la reprise illisible", job.Snapshot.Id);
        }
    }

    public IReadOnlyList<JobDto> GetRecent() => _Jobs.Values.Select(j => j.Snapshot).OrderByDescending(j => j.StartedAt).ToList();

    public async Task HandOverFinishedAsync(string origin, string requestedBy, CancellationToken ct)
    {
        foreach (var job in _Jobs.Values.Where(j => j.Snapshot.IsFinished && j.Snapshot.Origin == origin).ToList())
        {
            lock (job.Lock)
                job.Snapshot = job.Snapshot with { RequestedBy = requestedBy, RequestedById = null };
            await PersistAsync(job.Snapshot.Id, token => WriteAsync(job, () => store.SaveAsync(Latest(job), token), token));
        }
    }

    public JobDto? Get(string id) => _Jobs.TryGetValue(id, out var job) ? job.Snapshot : null;

    public async Task<JobDto?> GetAsync(string id, CancellationToken ct) => Get(id) ?? await store.GetAsync(id, ct);

    public async Task<JobPage> SearchAsync(JobQuery query, CancellationToken ct)
    {
        if (HistoryValidator.Jobs(query) is { } error)
            throw ApiException.Validation(error);

        var page = await store.SearchAsync(query, ct);
        // The database may be one write behind on a running job: memory is authoritative.
        return page with { Items = page.Items.Select(i => _Jobs.TryGetValue(i.Id, out var live) ? JobRules.Summary(live.Snapshot) : i).ToList() };
    }

    public bool Cancel(string id)
    {
        if (!_Jobs.TryGetValue(id, out var job) || job.Snapshot.IsFinished)
            return false;
        job.Cancellation.Cancel();
        return true;
    }

    public async Task<bool> CancelAsync(string id, AppUser user)
    {
        if (!_Jobs.TryGetValue(id, out var job))
            return false;
        // Already requested: always taken into account, even if the job has just finished on that request (double click).
        var already = job.Cancellation.IsCancellationRequested;
        if (!already && !Cancel(id))
            return false;
        if (!already)
        {
            // Who interrupted: the end of the job ("interrupted on request") is noted under the identity of the starter, not of the person.
            await audit.LogAsync(user, AuditActions.JobCancel, AuditEntityTypes.Job, id, new AuditContext
            {
                EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_CancelRequested), job.Snapshot.Tool)
            });
            // Open pages see it right away ("stop requested"), without waiting for the end of the running steps.
            await UpdateAsync(job, current => current.IsFinished ? current : current with { CancelRequested = true });
        }

        return true;
    }

    public async Task<JobDto> ResolveManualAsync(string id, int stepIndex, JobManualResolution resolution, AppUser user, string? choice = null,
        Action<string, DatacenterRecord>? ensureFunction = null)
    {
        var job = Live(id);
        var step = job.Snapshot.Steps.FirstOrDefault(s => s.Index == stepIndex) ?? throw ApiException.NotFound(Messages.SousTaches_StepNotFound);
        if (step.State != JobState.Waiting || !job.Manual.TryGetValue(stepIndex, out var waiter))
            throw ApiException.InvalidState(Messages.SousTaches_Manual_NotWaiting);
        if (resolution == JobManualResolution.Detected)
            throw ApiException.Validation(Messages.SousTaches_Manual_InvalidResolution);
        // Multiple-choice question: the answer is one of the choices asked ("Done" with its id), never "Skip".
        var chosen = step.Manual?.Choices.FirstOrDefault(c => c.Id == choice);
        if (step.Manual is { Choices.Count: > 0 } && (resolution != JobManualResolution.Done || chosen is null))
            throw ApiException.Validation(Messages.SousTaches_Manual_InvalidChoice);
        if (step.Manual is not { Choices.Count: > 0 } && choice is not null)
            throw ApiException.Validation(Messages.SousTaches_Manual_InvalidChoice);
        // Reserved choice ("Remove the VM from HA": HA right): re-checked for the person answering, not for the one who started the job.
        if (chosen is not null && job.ManualRoles.TryGetValue(stepIndex, out var reserved) && reserved.TryGetValue(chosen.Id, out var roles)
            && !roles.Split(',').Any(r => user.Roles.Contains(r, StringComparer.Ordinal)))
            throw ApiException.Forbidden(F(Messages.Ha_Repair_NoRight, user.Email));
        // The role does not say where: the reserved function must hold on the datacenter of the job, not on another.
        // Without a scope check provided, a reserved choice is refused: a caller's omission never reopens the flaw.
        if (chosen is not null && job.ManualRoles.TryGetValue(stepIndex, out var reservedRoles) && reservedRoles.TryGetValue(chosen.Id, out var functionRoles))
        {
            if (ensureFunction is null)
                throw ApiException.Forbidden(F(Messages.Ha_Repair_NoRight, user.Email));
            foreach (var function in ReservedFunctions(functionRoles))
                ensureFunction(function, job.Datacenter);
        }
        if (resolution == JobManualResolution.Skipped && step.Manual?.CanSkip == false)
            throw ApiException.Validation(Messages.SousTaches_Manual_CannotSkip);
        await EnsureResolverArmedAsync(job, user, AuditDetail.Verbatim(step.Label) + " : " + (chosen is null ? ResolutionDetail(resolution) : AuditDetail.Verbatim(chosen.Label)));
        // "Done" on an action that can be observed: re-read first; nothing observed, the step stays pending (refusal audited).
        var early = resolution != JobManualResolution.Done ? null
            : job.ManualDetect.TryGetValue(stepIndex, out var detect) && !await SeenAsync(job, stepIndex, detect) ? Messages.SousTaches_Manual_NotSeen
            : job.ManualNotYet.TryGetValue(stepIndex, out var notYet) ? notYet() : null;
        if (early is not null)
        {
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, id, new AuditContext
            {
                EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ManualNotSeen), job.Snapshot.Tool, step.Label)
            });
            throw ApiException.InvalidState(early);
        }

        // Two simultaneous answers: the noted choice and the taken answer go together (the second touches neither), so the choice
        // executed is the one audited.
        lock (waiter)
        {
            if (waiter.Task.IsCompleted)
                throw ApiException.InvalidState(Messages.SousTaches_Manual_NotWaiting);
            if (chosen is not null)
                job.ManualChoice[stepIndex] = chosen.Id;
            if (!waiter.TrySetResult((resolution, user)))
            {
                job.ManualChoice.TryRemove(stepIndex, out _);
                throw ApiException.InvalidState(Messages.SousTaches_Manual_NotWaiting);
            }
        }

        await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ManualAnswer), job.Snapshot.Tool, step.Label, chosen is null ? ResolutionDetail(resolution) : chosen.Label)
        });
        return job.Snapshot;
    }

    /// <summary>Functions (other than reading the infrastructure) carried by a list of roles reserved to a choice: "Wilco.VmHa" gives "VmHa".</summary>
    private static IEnumerable<string> ReservedFunctions(string roles) =>
        roles.Split(',').Where(r => r.StartsWith(UserRoles.FunctionPrefix, StringComparison.Ordinal))
            .Select(r => r[UserRoles.FunctionPrefix.Length..]).Where(f => f != Capabilities.Infrastructure && FunctionCatalog.IsKnown(f));

    public async Task<JobDto> ContinueAsync(string id, AppUser user)
    {
        var job = Live(id);
        if (await SettledReplayAsync(job))
            return job.Snapshot;
        var phase = JobPhases.AwaitingDecision(job.Snapshot);
        if (phase is null || job.Decision is not { } decision)
            throw ApiException.InvalidState(Messages.SousTaches_Decision_NotWaiting);
        // A retried step is still running: the rest waits for its outcome (it may lift the blocking).
        if (job.Retrying != 0)
            throw ApiException.Conflict(Messages.Jobs_Retry_Busy);
        await EnsureResolverArmedAsync(job, user, AuditDetail.Of(nameof(Messages.Jobs_Audit_ContinueAfter), phase.Label));

        if (job.TryDecide(decision, user) is not { } decided)
            throw ApiException.InvalidState(Messages.SousTaches_Decision_NotWaiting);
        if (!decided)
            throw ApiException.Conflict(Messages.Jobs_Retry_Busy);
        await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ContinueAnyway2), job.Snapshot.Tool, phase.Label, phase.Message)
        });
        return job.Snapshot;
    }

    public IDisposable? EnterStepArming(string id, string datacenterId, int vmId, AppUser user)
    {
        if (!_Jobs.TryGetValue(id, out var job) || job.Snapshot.IsFinished || job.User.Id != user.Id || job.Datacenter.Id != datacenterId
            || !job.Snapshot.Steps.Any(s => s.State == JobState.Error && HaRepairRules.VmIdInStepFailure(s.Message) == vmId)
            || arming.JobArmedUntil(id, user.ArmingId, job.Datacenter) is null)
            return null;
        var operation = OperationScope.Current;
        OperationScope.Current = job.Snapshot.OperationNumber;
        return new StepArming(arming.EnterJob(id), operation);
    }

    /// <summary>Job flow opened for an action of one of its steps: on exit, the previous context and operation ID.</summary>
    /// <summary>
    ///     Maximum duration of a step, excluding waiting for a person: the timeout stops during a question and resumes with what was left
    ///     ("jobs.etape.duree-max": "a manual action is not concerned").
    /// </summary>
    private sealed class StepBudget(CancellationTokenSource timeout, TimeSpan max)
    {
        private readonly Lock _Gate = new();
        private TimeSpan _Left = max;
        private int _Paused;
        private long _Since = System.Diagnostics.Stopwatch.GetTimestamp();

        public void Pause()
        {
            lock (_Gate)
            {
                if (_Paused++ > 0 || timeout.IsCancellationRequested)
                    return;
                _Left -= System.Diagnostics.Stopwatch.GetElapsedTime(_Since);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        public void Resume()
        {
            lock (_Gate)
            {
                if (--_Paused > 0 || timeout.IsCancellationRequested)
                    return;
                _Since = System.Diagnostics.Stopwatch.GetTimestamp();
                timeout.CancelAfter(_Left > TimeSpan.FromMilliseconds(1) ? _Left : TimeSpan.FromMilliseconds(1));
            }
        }
    }

    private sealed class StepArming(IDisposable scope, string? operation) : IDisposable
    {
        public void Dispose()
        {
            scope.Dispose();
            OperationScope.Current = operation;
        }
    }

    public async Task<JobDto> RetryStepAsync(string id, int stepIndex, AppUser user)
    {
        if (!_Jobs.TryGetValue(id, out var job))
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        await SettledReplayAsync(job);
        RefuseDuringReplacement();
        // Operation of the lab retried from the list of operations: the arming of the lab still covers it.
        using var labo = job.Snapshot.Tool == LaboService.ToolId ? arming.EnterLabo() : null;
        var step = job.Snapshot.Steps.FirstOrDefault(s => s.Index == stepIndex) ?? throw ApiException.NotFound(Messages.SousTaches_StepNotFound);
        if (!step.CanRetry || step.State != JobState.Error || !job.StepDefs.ContainsKey(stepIndex))
            throw ApiException.InvalidState(Messages.Jobs_Retry_NotPossible);
        if (!TaskNodeWaitRules.CanRetry(job.Snapshot, step) || (!job.Snapshot.IsFinished && job.Decision is null))
            throw ApiException.InvalidState(Messages.Jobs_Retry_WhileRunning);
        if (job.Cancellation.IsCancellationRequested)
            throw ApiException.InvalidState(Messages.Jobs_Retry_Interrupted);
        // Cluster busy (Restart Ceph, OSD, another maintenance…): the retry is refused like the start.
        if (CephSetupRules.ClusterBusyFor(GetRecent(), job.Snapshot) is { } busy)
            throw ApiException.Conflict(F(Messages.Ceph_Busy, busy.Title));
        var what = AuditDetail.Of(nameof(Messages.Jobs_Audit_RetryLostTask), step.Label);
        await EnsureResolverArmedAsync(job, user, what);
        // Job finished: its arming is returned; the step writes in the name of its starter, who must be armed.
        if (job.Snapshot.IsFinished && job.User.Id != user.Id && !arming.IsArmed(job.User.ArmingId, job.Datacenter))
            throw ApiException.Locked(F(Messages.Jobs_Retry_RequesterNotArmed, job.Snapshot.RequestedBy, job.Datacenter.Name),
                job.Datacenter.Name);
        if (job.TryStartRetry(needsDecision: !job.Snapshot.IsFinished) is not { } taken)
            throw ApiException.InvalidState(Messages.Jobs_Retry_WhileRunning);
        if (!taken)
            throw ApiException.Conflict(Messages.Jobs_Retry_Busy);

        bool reopen;
        try
        {
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, id, new AuditContext
            {
                EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_LostTask), job.Snapshot.Tool, what)
            });
            reopen = job.Snapshot.IsFinished;
            await NoteAsync(job, stepIndex, JobJournalKind.Decision, F(Messages.Journal_Retried, user.Email));
            await UpdateAsync(job, current => current with
            {
                State = reopen ? JobState.Running : current.State, EndedAt = reopen ? null : current.EndedAt,
                Steps = current.Steps.Select(s => s.Index == stepIndex ? s with { State = JobState.Pending, CanRetry = false, EndedAt = null, Message = null } : s).ToList()
            });
        }
        catch
        {
            Interlocked.Exchange(ref job.Retrying, 0);
            throw;
        }

        // Rights of the job starter; job started without a person (background processing): those of whoever retries, never "everything".
        var launcher = job.Launcher ?? access?.Current;
        job.Replay = Task.Run(() => AsLauncherAsync(launcher, () => RetryAsync(job, stepIndex, user, reopen)));
        return job.Snapshot;
    }

    /// <summary>
    ///     Retried step, run under the job's ID and arming: job finished, it is closed again with its new summary; decision expected, a
    ///     success that lifts the blocking resumes the rest (without "continue anyway").
    /// </summary>
    private async Task RetryAsync(RunningJob job, int index, AppUser user, bool reopened)
    {
        OperationScope.Current = job.Snapshot.OperationNumber;
        using var armingScope = arming.EnterJob(job.Snapshot.Id);
        try
        {
            await RunStepAsync(job, index);
            if (reopened)
            {
                await RunFollowersAsync(job, index);
                await FinishAsync(job, JobPhases.FinalState(job.Snapshot, cancelled: false));
            }
            else if (JobPhases.Next(job.Snapshot, cancelled: false).Kind != JobNextKind.AwaitDecision && job.Decision is { } decision)
            {
                job.ClearedByRetry = true;
                decision.TrySetResult(user);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} : relance de l'étape {Index} en échec inattendu", job.Snapshot.Id, index);
            if (reopened && !job.Snapshot.IsFinished)
                await FinishAsync(job, JobState.Error);
        }
        finally
        {
            if (reopened)
                arming.ReleaseJob(job.Snapshot.Id);
            Interlocked.Exchange(ref job.Retrying, 0);
        }
    }

    /// <summary>Steps that the failure of this precondition had ruled out, run now that its retry succeeded (<see cref="JobStep.FollowsRetry" />).</summary>
    private async Task RunFollowersAsync(RunningJob job, int index)
    {
        if (job.Snapshot.Steps.First(s => s.Index == index) is not { State: JobState.Ok or JobState.Warning } retried || !job.StepDefs[index].Guard)
            return;
        var followers = job.Snapshot.Steps.Where(s => s.Index > index && s.Phase == retried.Phase && s is { State: JobState.Skipped, StartedAt: null }
                                                      && !JobRules.WasPassed(s) && job.StepDefs.TryGetValue(s.Index, out var def) && def.FollowsRetry)
            .Select(s => s.Index).ToList();
        foreach (var follower in followers)
        {
            if (job.Cancellation.IsCancellationRequested)
                return;
            await UpdateStepAsync(job, follower, s => s with { State = JobState.Pending, EndedAt = null, Message = null });
            await RunStepAsync(job, follower);
        }
    }

    public async Task<JobJournalDto> GetJournalAsync(string id, int? step, int? phase, CancellationToken ct)
    {
        // A job re-read from the database at startup is in memory without its step definitions: its log comes from the database.
        var live = _Jobs.TryGetValue(id, out var running) && (!running.StepDefs.IsEmpty || !running.Snapshot.IsFinished) ? running : null;
        if ((live?.Snapshot ?? await GetAsync(id, ct)) is not { } snapshot)
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        var steps = JobJournal.Select(snapshot, step, phase);
        if (step is not null && steps.Count == 0)
            throw ApiException.NotFound(Messages.SousTaches_StepNotFound);
        IReadOnlyDictionary<int, IReadOnlyList<JobJournalEvent>> events;
        IReadOnlyDictionary<int, IReadOnlyList<string>> outputs;
        if (live is not null)
        {
            events = steps.ToDictionary(s => s.Index, s => live.EventsOf(s.Index));
            outputs = steps.ToDictionary(s => s.Index, s => live.OutputOf(s.Index));
        }
        else
        {
            events = await store.GetStepEventsAsync(id, ct);
            outputs = await store.GetStepOutputsAsync(id, ct);
        }

        return JobJournal.Assemble(snapshot, steps, events, outputs, labelled: step is null, phase: step is null ? phase : null);
    }

    public async Task<JobStepOutputDto> GetStepOutputAsync(string id, int stepIndex, CancellationToken ct)
    {
        if (_Jobs.TryGetValue(id, out var job) && job.StepDefs.ContainsKey(stepIndex))
        {
            var step = job.Snapshot.Steps.FirstOrDefault(s => s.Index == stepIndex);
            return new JobStepOutputDto { Lines = job.OutputOf(stepIndex), Running = step?.State is JobState.Running or JobState.Waiting };
        }

        if (await GetAsync(id, ct) is not { } stored)
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        if (stored.Steps.All(s => s.Index != stepIndex))
            throw ApiException.NotFound(Messages.SousTaches_StepNotFound);
        return new JobStepOutputDto { Lines = await store.GetStepOutputAsync(id, stepIndex, ct) };
    }

    public async Task<IReadOnlyList<TaskDto>> LinkTasksAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        var links = new Dictionary<string, (string JobId, string Title, bool Passed)>(StringComparer.Ordinal);
        foreach (var job in _Jobs.Values.Select(j => j.Snapshot))
        {
            foreach (var step in job.Steps.Where(s => s.Upid is not null))
                links[step.Upid!] = (job.Id, job.Title, step is { State: JobState.Skipped, Passed: true });
        }

        var missing = tasks.Where(t => (t.JobId is null || t.State == TaskState.Error) && !links.ContainsKey(t.Upid)).Select(t => t.Upid).ToList();
        if (missing.Count > 0)
        {
            try
            {
                foreach (var (upid, link) in await store.FindByUpidsAsync(missing, ct))
                    links[upid] = link;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The link to the job is a bonus: without the database, the tasks remain displayed.
                logger.LogWarning(ex, "Tâches Proxmox → jobs : lecture de l'historique impossible");
            }
        }

        var linked = tasks.Select(t => links.TryGetValue(t.Upid, out var link) ? Linked(t, link.JobId, link.Title, link.Passed) : t).ToList();
        return await NumberTasksAsync(linked, ct);
    }

    /// <summary>
    ///     Task linked to its job; that of a skipped step ("Skip") that Proxmox ends in "unexpected status" is "Interrupted"
    ///     (warning), never a failure nor counted in the errors.
    /// </summary>
    internal static TaskDto Linked(TaskDto task, string jobId, string title, bool passed)
    {
        var linked = task.JobId is null ? task with { JobId = jobId, JobTitle = title } : task;
        return passed && linked.State == TaskState.Error ? linked with { State = TaskState.Warning, ExitStatus = TaskExitRules.InterruptedBySignal } : linked;
    }

    /// <summary>
    ///     Operation ID of the tasks that carry none (tracking finished, restart): that of the job in memory of which they are a step,
    ///     otherwise that of the audit or of the job history. A failed reading leaves the tasks without ID.
    /// </summary>
    private async Task<IReadOnlyList<TaskDto>> NumberTasksAsync(List<TaskDto> tasks, CancellationToken ct)
    {
        for (var i = 0; i < tasks.Count; i++)
        {
            if (tasks[i].OperationNumber is null && tasks[i].JobId is { } jobId && _Jobs.TryGetValue(jobId, out var job) && job.Snapshot.OperationNumber is { } own)
                tasks[i] = tasks[i] with { OperationNumber = own };
        }

        var missing = tasks.Where(t => t.OperationNumber is null).Select(t => t.Upid).ToList();
        if (missing.Count == 0)
            return tasks;
        try
        {
            var numbers = await store.FindOperationNumbersAsync(missing, ct);
            return tasks.Select(t => t.OperationNumber is null && numbers.TryGetValue(t.Upid, out var number) ? t with { OperationNumber = number } : t).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Tâches Proxmox → n° des opérations : lecture impossible");
            return tasks;
        }
    }

    /// <summary>
    ///     API startup: the jobs left "running" in the database (process stopped in mid-execution) become "interrupted"
    ///     (audited like an end of job), then the last jobs are reloaded into memory for the job panel. A database error is
    ///     logged, never blocking, and leaves <see cref="Recovered" /> false: to try again (<see cref="JobMaintenance" />). Returns the interrupted
    ///     jobs (noout left by a Ceph job, removed afterwards).
    /// </summary>
    internal Task<IReadOnlyList<JobDto>> RecoverAsync(CancellationToken ct) => RecoverAsync(_CreatedAt, ct);

    private async Task<IReadOnlyList<JobDto>> RecoverAsync(DateTimeOffset startedBefore, CancellationToken ct)
    {
        var cut = new List<JobDto>();
        try
        {
            foreach (var stale in await store.GetUnfinishedAsync(startedBefore, ct))
            {
                // Resumed since the startup: it is running, not interrupted.
                if (_Jobs.TryGetValue(stale.Id, out var live) && !live.Snapshot.IsFinished)
                    continue;
                var interrupted = JobRules.Interrupt(stale, time.GetUtcNow());
                await store.SaveAsync(interrupted, ct);
                cut.Add(interrupted);
                logger.LogWarning("Job {Tool} {JobId} ({Title}) interrompu par le redémarrage de l'API : {Done}/{Total} étape(s) menée(s)",
                    interrupted.Tool, interrupted.Id, interrupted.Title, stale.Done, stale.Steps.Count);
                await AuditEndAsync(interrupted, AuditDatacenter(interrupted), Requester(interrupted));
                NotifyInterrupted(interrupted, stale.Done);
            }

            var now = time.GetUtcNow();
            // Finished re-readings: only the history keeps them (they would push people's jobs out of memory).
            foreach (var job in (await store.GetRecentAsync(MaxJobs, ct)).Where(j => !(j.IsFinished && j.Tool == ToolIds.ReportRead)))
            {
                // A job left "running" (write above failed) must not seem to be still running (the lab would think it busy).
                _Jobs.TryAdd(job.Id, new RunningJob(job.IsFinished ? job : JobRules.Interrupt(job, now), AuditDatacenter(job), Requester(job), []));
            }

            Trim();
            Recovered = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Reprise de l'historique des jobs impossible");
        }

        return cut;
    }

    /// <summary>
    ///     Retention: deletes finished jobs started more than N days ago (setting "jobs.historique.retention"), in the database and in memory. Retention
    ///     zero: nothing is deleted. A database error is logged, never propagated.
    /// </summary>
    /// <returns>Number of jobs deleted from the database.</returns>
    internal async Task<int> PurgeAsync(CancellationToken ct)
    {
        var days = (int)settings.GetInteger(MaintenanceSettings.RetentionDays);
        if (JobRules.RetentionCutoff(time.GetUtcNow(), days) is not { } cutoff)
            return 0;

        try
        {
            var purged = await store.PurgeAsync(cutoff, ct);
            foreach (var old in _Jobs.Values.Where(j => JobRules.IsExpired(j.Snapshot, cutoff)).ToList())
                _Jobs.TryRemove(old.Snapshot.Id, out _);
            if (purged > 0)
                logger.LogInformation("Historique des jobs : {Count} job(s) lancé(s) il y a plus de {Days} jours supprimé(s)", purged, days);
            return purged;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Purge de l'historique des jobs impossible");
            return 0;
        }
    }

    // ============================================================================ lancement

    private JobDto NewJob(string tool, string title, DatacenterRecord datacenter, AppUser user, string? origin) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Tool = tool,
        // "Mise à jour de openssl" → "d'openssl", like the toast (title in French only).
        Title = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr" ? FrenchText.Elide(title) : title,
        DatacenterId = datacenter.Id,
        DatacenterName = datacenter.Name,
        RequestedBy = user.Email,
        RequestedById = user.Id,
        CorrelationId = user.CorrelationId,
        StartedAt = time.GetUtcNow(),
        State = JobState.Running,
        Origin = JobRules.SafeOrigin(origin)
    };

    private int ClampParallelism(int parallelism) =>
        Math.Clamp(parallelism, 1, (int)Math.Max(1, settings.GetInteger(OperationsSettings.MigrationParallelMax)));

    /// <summary>
    ///     Outright refusal rather than a series of steps all failing; traced like the refusal of an operation on a VM. An API token also
    ///     passes if a current grant covers the action announced by each of the steps (<paramref name="planned" />, known in advance); its
    ///     writes then go through the veto again one by one.
    /// </summary>
    private async Task EnsureArmedAsync(string tool, string title, DatacenterRecord datacenter, AppUser user, AuditDetail what, IReadOnlyList<JobStep>? planned)
    {
        if (arming.IsArmed(user.ArmingId, datacenter) || await GrantedToTokenAsync(datacenter, user, planned))
            return;
        var locked = ApiException.Locked(F(Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name);
        await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ToolWhatRefused), tool, title, what, locked.Message)
        });
        throw locked;
    }

    /// <summary>
    ///     Production under "Production arming by passkey": the job ties to the signed scope of its person, which then covers it
    ///     up to its maximum duration (job setting) instead of the 30 min of the scope; without a scope covering the action of its
    ///     ID, refusal audited at start rather than a series of refused writes. Outside passkey mode: nothing changes.
    /// </summary>
    private async Task<bool> BindPasskeyScopeAsync(RunningJob job)
    {
        var until = time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours)));
        // Null (or empty): tied, or outside passkey mode.
        if (arming.BindJobScope(job.Snapshot.Id, job.User.Id, job.Datacenter, job.Snapshot.OperationNumber, until) is not { Length: > 0 } refus)
            return true;
        var locked = F(Messages.Error_Datacenter_Locked, job.Datacenter.Name);
        logger.LogWarning("Job {JobId} refusé au lancement : aucune portée passkey ne le couvre ({Code})", job.Snapshot.Id, refus);
        await audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber, Success = false,
            Detail = AuditDetail.Failure(AuditDetail.Of(nameof(Messages.Jobs_Audit_PasskeyScope), refus), locked)
        });
        return false;
    }

    /// <summary>
    ///     Ties the job to its passkey scope before it starts: a refusal throws "locked" (the caller forgets the job), so that it undoes what it
    ///     reserved (quota, names, addresses) instead of leaving a dead job that never ends.
    /// </summary>
    private async Task BindOrRefuseAsync(RunningJob job)
    {
        if (!job.BindsPasskeyScope)
            return;
        if (!await BindPasskeyScopeAsync(job))
        {
            throw ApiException.Locked(F(Messages.Error_Datacenter_Locked, job.Datacenter.Name), job.Datacenter.Name);
        }

        job.PasskeyScopeBound = true;
    }

    private async Task<bool> GrantedToTokenAsync(DatacenterRecord datacenter, AppUser user, IReadOnlyList<JobStep>? planned)
    {
        if (user.TokenId is null || planned is not { Count: > 0 } || planned.Any(s => s.TokenWrite is null))
            return false;
        return await tokenGrants.CoversAsync(user, datacenter, [.. planned.Select(s => s.TokenWrite!)], CancellationToken.None);
    }

    /// <summary>
    ///     Answering a job (manual action, continue) restarts writes on the datacenter: the person must have armed it, as
    ///     for starting the job (refusal audited); the one who started the running job answers it under the job's authorization, without re-arming.
    ///     This check authorizes nothing by itself: the writes that follow go through the veto again, in the job's flow.
    /// </summary>
    private async Task EnsureResolverArmedAsync(RunningJob job, AppUser user, AuditDetail what)
    {
        using var labo = job.Snapshot.Tool == LaboService.ToolId ? arming.EnterLabo() : null;
        if (arming.IsArmed(user.ArmingId, job.Datacenter)
            || (!job.Snapshot.IsFinished && user.Id == job.User.Id && arming.JobArmedUntil(job.Snapshot.Id, user.ArmingId, job.Datacenter) is not null))
            return;
        var datacenter = job.Datacenter;
        var locked = ApiException.Locked(F(Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name);
        await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = datacenter, OperationNumber = job.Snapshot.OperationNumber, Success = false, Detail = AuditDetail.Failure(what, locked.Message)
        });
        throw locked;
    }

    private async Task<JobDto> LaunchAsync(RunningJob job, string details)
    {
        Hold(job);
        Trim();

        // ID of the operation, given at start by the audit entry of the start (a job started by another's step has its own), then
        // written with the job before the first step: each step then updates its own row.
        OperationScope.Current = null;
        var number = await audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, Details = details,
            Code = job.Code ?? OperationCodes.ForTool(job.Snapshot.Tool, job.Datacenter.Kind)
        });
        if (!string.IsNullOrEmpty(number))
            job.Snapshot = job.Snapshot with { OperationNumber = number };
        try
        {
            await BindOrRefuseAsync(job);
        }
        catch (ApiException)
        {
            _Jobs.TryRemove(job.Snapshot.Id, out _);
            throw;
        }

        await PersistAsync(job.Snapshot.Id, ct => store.SaveAsync(job.Snapshot, ct));
        await notifier.JobUpdatedAsync(job.Snapshot);

        // The job outlives the HTTP request that started it: neither its cancellation token nor its context. Its rights do: taken here, in the request.
        job.Launcher = access?.Current;
        _ = Task.Run(() => AsLauncherAsync(job.Launcher, () => RunAsync(job)));
        return job.Snapshot;
    }

    /// <summary>
    ///     Body of a job under the rights of the person who started it (taken from their request): the request over, its reads remain
    ///     filtered as during the request, never "everything" (background processing). Without a person (scheduler, background service): unchanged.
    /// </summary>
    private async Task AsLauncherAsync(EffectiveAccessDto? launcher, Func<Task> body)
    {
        using (launcher is null || access is null ? null : access.As(launcher))
            await body();
    }

    private RunningJob Live(string id) =>
        _Jobs.TryGetValue(id, out var job)
            ? job.Snapshot.IsFinished ? throw ApiException.InvalidState(Messages.SousTaches_NotRunning) : job
            : throw ApiException.NotFound(Messages.Jobs_NotFound);

    // ============================================================================ sequencing

    private async Task RunAsync(RunningJob job)
    {
        // Steps, audit entries and followed tasks of the job: its ID. Its writes: under the arming kept for it (HoldForJob).
        OperationScope.Current = job.Snapshot.OperationNumber;
        using var armingScope = arming.EnterJob(job.Snapshot.Id);
        try
        {
            // Most often already tied at start (BindOrRefuseAsync); here only for a job that did not go through it.
            if (job.BindsPasskeyScope && !job.PasskeyScopeBound && !await BindPasskeyScopeAsync(job))
            {
                await FinishAsync(job, JobState.Error);
                return;
            }

            while (true)
            {
                var next = JobPhases.Next(job.Snapshot, job.Cancellation.IsCancellationRequested);
                if (next.Kind == JobNextKind.Finish)
                {
                    // Retried step still running (job interrupted during "Retry"): the job does not end under it, it only returns
                    // its arming at its outcome (its next writes would be refused by the veto, and its end would change a finished job).
                    if (Volatile.Read(ref job.Retrying) != 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(250), time);
                        continue;
                    }

                    await FinishAsync(job, next.FinalState);
                    return;
                }

                if (next.Kind == JobNextKind.RunPhase)
                    await RunPhaseAsync(job, next.Phase);
                else
                    await AwaitDecisionAsync(job, next.Phase);
            }
        }
        catch (Exception ex)
        {
            // Safety net: a job must never stay "running" forever.
            logger.LogError(ex, "Job {JobId} ({Title}) arrêté par une erreur inattendue", job.Snapshot.Id, job.Snapshot.Title);
            await FinishAsync(job, JobState.Error);
        }
        finally
        {
            arming.ReleaseJob(job.Snapshot.Id);
        }
    }

    private async Task RunStepAsync(RunningJob job, int index)
    {
        if (job.Cancellation.IsCancellationRequested && !job.StepDefs[index].Always && !PreviousDone(job, index))
            return;

        // The requester's arming is kept for this job alone while it runs (migration, return of a node, Ceph, update…): the next
        // step still writes, even after a wait longer than its duration, without the person staying armed for the rest.
        arming.HoldForJob(job.Snapshot.Id, job.User.ArmingId, job.Datacenter);
        // End of the authorization shown in the interface: its person answers the job without re-arming.
        if (arming.JobArmedUntil(job.Snapshot.Id, job.User.ArmingId, job.Datacenter) is var until && until != job.Snapshot.ArmedUntil)
            await KeepArmedUntilAsync(job, until);
        await RunStepCoreAsync(job, index);
    }

    /// <summary>Step tied to the previous one (<see cref="JobStep.WithPrevious" />) whose previous one, of the same subtask, succeeded.</summary>
    private static bool PreviousDone(RunningJob job, int index) =>
        job.StepDefs[index].WithPrevious && job.Snapshot.Steps.FirstOrDefault(s => s.Index == index) is { } step
                                         && job.Snapshot.Steps.FirstOrDefault(s => s.Index == index - 1) is { State: JobState.Ok or JobState.Warning } previous
                                         && previous.Phase == step.Phase;

    private async Task RunStepCoreAsync(RunningJob job, int index)
    {
        var step = job.StepDefs[index];
        // Started after the interruption ("always" closing, tied step): it cannot have been cut by it.
        var startedAfterInterruption = job.Cancellation.IsCancellationRequested;
        // Skipped before its turn ("Skip" while waiting): already finished, nothing to start; otherwise it starts, and "Skip" will see it running.
        await job.PassGate.WaitAsync();
        try
        {
            if (job.PassedBeforeStart.TryRemove(index, out _))
                return;
            await UpdateStepAsync(job, index, s => s with { State = JobState.Running, StartedAt = time.GetUtcNow() });
        }
        finally
        {
            job.PassGate.Release();
        }

        // A started step runs to completion: its wait does not follow the job cancellation.
        var maxDuration = step.MaxDuration ?? TimeSpan.FromHours(Math.Max(1, settings.GetInteger(MaintenanceSettings.StepMaxHours)));
        using var timeout = new CancellationTokenSource(maxDuration);
        // Waiting for a person (question) does not count in the step duration: the timeout stops during that time.
        var budget = new StepBudget(timeout, maxDuration);
        // "Skip" while running cuts that wait only, without touching the step timeout or the job interruption.
        using var passCancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var stepToken = passCancel.Token;
        // Task followed by the step itself (FollowAsync): attached to the job and watched (silent node) once, not again at the end.
        string? followed = null;
        JobStepContext? self = null;
        var context = new JobStepContext(job.Snapshot.Id, index,
            async message =>
            {
                await UpdateStepAsync(job, index, s => s with { Message = message });
                if (!string.IsNullOrWhiteSpace(message))
                    await NoteAsync(job, index, JobJournalKind.Message, message);
            },
            lines => AppendOutputAsync(job, index, lines), async watch =>
            {
                await UpdateStepAsync(job, index, s => s with { Watch = watch });
                // One line per measure that changes, not one per check (the wait can last hours).
                if (watch is not null)
                    await NoteAsync(job, index, JobJournalKind.Watch, JobJournalRules.WatchLine(watch));
            },
            link => UpdateStepAsync(job, index, s => s with { Link = link }), action => AskAsync(job, index, action, budget, by => self!.AnsweredBy = by),
            async upid =>
            {
                await UpdateStepAsync(job, index, s => s with { Upid = upid, ProgressUpid = null });
                await tracker.AttachJobAsync(upid, job.Snapshot.Id, job.Snapshot.Title,
                    progressUpid => UpdateStepAsync(job, index, s => s with { ProgressUpid = progressUpid }));
                followed = upid;
                await tracker.WatchNodeAsync(upid, wait => NodeWaitAsync(self!, wait));
            }, label => UpdateStepAsync(job, index, s => s with { Label = label, LabelTexts = null }),
            () => job.PassedWhileRunning.ContainsKey(index), recovery => UpdateStepAsync(job, index, s => s with { Recovery = recovery }),
            lift: (kind, message) => LiftWarningsAsync(job, kind, message), interrupted: job.Cancellation.Token,
            nodeReturn: r => UpdateStepAsync(job, index, s => s with { Return = r }),
            nodeUpgrade: update => UpdateStepAsync(job, index, s => s with { Upgrade = update }),
            keepLog: upid => KeepTaskLogAsync(job, index, upid, stepToken, always: true));
        self = context;
        // An operation on a locked VM waits for its release on this step instead of failing (GuestOperationsService).
        GuestLockWaiter.Step.Value = context;
        OperationScope.Job = (job.Snapshot.Id, job.Snapshot.Title);
        OperationScope.Closing = step.Always || step.GivesBack || PreviousDone(job, index);
        try
        {
            if (step.Pass is not null)
                job.Passable[index] = new RunningJob.PassableStep(passCancel, context);
            var upid = step.Run is { } run ? await run(context, stepToken) : await step.Execute(stepToken);
            var state = JobState.Ok;
            var message = context.LastMessage;
            var lost = false;
            if (upid is not null)
            {
                // Not a UPID (text returned by mistake): fail right away, rather than waiting until the timeout for a task that does not exist.
                if (!Upid.TryParse(upid, out _))
                    throw new InvalidOperationException(F(Messages.Error_Task_InvalidUpid, upid));
                if (upid != followed)
                {
                    await UpdateStepAsync(job, index, s => s with { Upid = upid });
                    // Migration requested from HA: the step progress bar reads the log of the real migration, once found.
                    await tracker.AttachJobAsync(upid, job.Snapshot.Id, job.Snapshot.Title,
                        progressUpid => UpdateStepAsync(job, index, s => s with { ProgressUpid = progressUpid }));
                    // Silent node during tracking: the step waits for its return in yellow.
                    await tracker.WatchNodeAsync(upid, wait => NodeWaitAsync(context, wait));
                }

                var task = await tracker.WaitAsync(upid, stepToken);
                // "Skip" marked before stopping the task: its failure ("interrupted by signal") is not that of the step.
                context.ThrowIfPassed();
                await KeepTaskLogAsync(job, index, upid, stepToken);
                state = task.State switch { TaskState.Ok => JobState.Ok, TaskState.Warning => JobState.Warning, _ => JobState.Error };
                lost = task.Lost && state == JobState.Error;
                // Successful with something to say ("Deleted · 4 disks already missing"): it stays in the step.
                // Stopped on request ("interrupted by signal"): said "Interrupted", never successful (TaskExitRules).
                message = TaskExitRules.IsInterrupted(task.ExitStatus) ? Messages.Tasks_Interrupted
                    : task.State != TaskState.Ok ? task.ExitStatus
                    : task.ExitStatus is { Length: > 0 } said && !said.Equals("OK", StringComparison.OrdinalIgnoreCase) ? said : message;
                if (state == JobState.Error && step.Explain is not null && !TaskExitRules.IsInterrupted(task.ExitStatus))
                    message = await step.Explain(message, timeout.Token) ?? message;
            }
            else if (followed is not null)
                // Task followed by the step (FollowAsync) without being returned: its log also stays in the output.
                await KeepTaskLogAsync(job, index, followed, stepToken);

            if (state is JobState.Ok or JobState.Warning && step.Verify is not null)
            {
                await step.Verify(context, timeout.Token);
                if (state == JobState.Ok && context.LastMessage is { } verified)
                    message = verified;
            }

            if (context.Warning is { } warning && state == JobState.Ok)
            {
                (state, message) = (JobState.Warning, warning);
                if (context.WarningKind is { } kind)
                    await UpdateStepAsync(job, index, s => s with { WarningKind = kind });
            }

            if (state is JobState.Ok or JobState.Warning && step.OnSuccess is not null)
                await step.OnSuccess(timeout.Token);

            await EndStepAsync(job, index, state, message, canRetry: lost);
        }
        catch (JobManualActionRequiredException manual)
        {
            await RunManualAsync(job, index, step, manual.Action);
        }
        catch (OperationCanceledException) when (step.Pass is { } pass && job.PassedWhileRunning.TryGetValue(index, out var passedBy))
        {
            await EndPassedAsync(job, index, pass, context, passedBy, timeout.Token);
        }
        catch (JobStepSkippedException skipped)
        {
            job.SkippedByChoice[index] = true;
            await EndStepAsync(job, index, JobState.Skipped, skipped.Message);
        }
        catch (OperationCanceledException ex) when (job.Cancellation.IsCancellationRequested && !timeout.IsCancellationRequested && !startedAfterInterruption
                                                    && ex.InnerException is not TimeoutException)
        {
            // Wait stopped by the job interruption (nothing was being written).
            await EndStepAsync(job, index, JobState.Cancelled, Messages.SousTaches_WaitInterrupted);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // Maximum step duration exceeded: a clear message rather than "The operation was canceled".
            await EndStepAsync(job, index, JobState.Error,
                F(Messages.SousTaches_StepTimedOut, Math.Max(1, (int)Math.Ceiling(maxDuration.TotalHours))));
        }
        catch (Exception ex)
        {
            // Any error ends the step as failed: a step must never stay "running" forever.
            if (ex is not (ApiException or OperationCanceledException))
                logger.LogError(ex, "Étape {Index} du job {JobId} en échec inattendu", index, job.Snapshot.Id);
            await EndStepAsync(job, index, JobState.Error, ex.Message);
        }
        finally
        {
            // Nothing left to skip: a later cancellation of the same step (retry, timeout) is not read as "Skip".
            job.Passable.TryRemove(index, out _);
            job.PassedWhileRunning.TryRemove(index, out _);
        }
    }

    /// <summary>Waiting for the node of the step's task, in yellow (like waiting for a lock); null: the node is back.</summary>
    private Task NodeWaitAsync(JobStepContext context, TaskNodeWait? wait)
    {
        if (wait is null)
            return context.WatchAsync(null);
        var now = time.GetUtcNow();
        return context.WatchAsync(new JobWatchDto
        {
            Reason = F(Messages.Tasks_NodeWait_Reason, wait.Node),
            Measure = F(Messages.Tasks_NodeWait_Measure, JobRules.Elapsed(wait.Since, now, now)),
            Trend = WatchTrend.Stable, StartedAt = wait.Since, MeasuredAt = wait.MeasuredAt, NextCheckAt = wait.NextCheckAt, Deadline = wait.Deadline
        });
    }

    /// <summary>
    ///     Job cut off by a restart: the requester is notified by email in their language, as for a failed end ("jobs.coupe.notifier").
    ///     In the background: a slow mail server does not hold up startup; a failed send is only logged.
    /// </summary>
    private void NotifyInterrupted(JobDto job, int done)
    {
        if (!settings.GetBoolean(MaintenanceSettings.NotifyInterrupted) || JobRules.RequesterMail(job.RequestedBy) is not { } requesterMail)
            return;
        _ = SendAsync();

        async Task SendAsync()
        {
            try
            {
                await notifications.SendToUserAsync(requesterMail, () => new NotificationText(
                        F(Messages.Jobs_Notify_InterruptedSubject, job.Title),
                        F(Messages.Jobs_Notify_InterruptedBody, job.Title, job.DatacenterName, done, job.Steps.Count)),
                    new NotificationLink(AuditEntityTypes.Job, job.Id, JobRules.PagePath(job.Id)), AppUser.System);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Job {JobId} coupé : notification du demandeur impossible", job.Id);
            }
        }
    }
}

/// <summary>
///     Job history: at startup, before serving, resumption of the jobs interrupted by the previous shutdown, and purge; then one
///     purge per day (setting "jobs.historique.retention"); the bin is purged at the same pace ("Bin: duration"), as are the
///     other histories (<see cref="HistoryPurge" />).
/// </summary>
internal sealed class JobMaintenance(JobRunner runner, ITrashService trash, HistoryPurge history, TimeProvider time, ICephSetupService ceph, ICephManageService cephManage,
    IHostApplicationLifetime lifetime, IGuestStopStore stops, PbsKeylessRestore keyless,
    IInventoryService inventory, IArmingService arming, ILogger<JobMaintenance> logger) : BackgroundService
{
    private static readonly TimeSpan _PurgeInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan _RecoverInterval = TimeSpan.FromMinutes(1);

    /// <summary>Jobs interrupted by the previous shutdown: their Ceph noout is removed in the background, after startup.</summary>
    private IReadOnlyList<JobDto> _Interrupted = [];

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Awaited before requests: the job panel and the lab see the resumed state right away.
        _Interrupted = await runner.RecoverAsync(cancellationToken);
        await runner.PurgeAsync(cancellationToken);
        if (arming is ArmingService service)
            service.Disarmed += Disarmed;
        await base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        if (arming is ArmingService service)
            service.Disarmed -= Disarmed;
        return base.StopAsync(cancellationToken);
    }

    private void Disarmed(string userId, string datacenterId) => _ = runner.ForgetArmingAsync(userId, datacenterId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Database that did not answer at startup: without another reading, the jobs cut by the restart stay "running" and their noout is never lifted.
        while (!runner.Recovered)
        {
            await Task.Delay(_RecoverInterval, time, stoppingToken);
            _Interrupted = [.. _Interrupted, .. await runner.RecoverAsync(stoppingToken)];
        }

        if (_Interrupted.Count > 0)
        {
            await WarnGuestsLeftOffAsync(stoppingToken);
            // After full startup (connector, vault): before that, Ceph cannot be read and noout would be wrongly left.
            var started = new TaskCompletionSource();
            await using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
            await using (stoppingToken.Register(() => started.TrySetCanceled(stoppingToken)))
                await started.Task;
            await ceph.ClearLeftNooutAsync(_Interrupted, stoppingToken);
            await cephManage.ClearInterruptedDestroyAsync(_Interrupted, stoppingToken);
            await SweepTemporaryStoragesAsync(stoppingToken);
        }
        await trash.PurgeExpiredAsync(stoppingToken);
        await history.PurgeAsync(stoppingToken);
        using var timer = new PeriodicTimer(_PurgeInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await runner.PurgeAsync(stoppingToken);
            await trash.PurgeExpiredAsync(stoppingToken);
            await history.PurgeAsync(stoppingToken);
            // Again: a restore still running in Proxmox at the start kept its storage.
            await SweepTemporaryStoragesAsync(stoppingToken);
        }
    }

    /// <summary>Temporary PBS storages of the restores that the restart cut: removed, one datacenter at a time.</summary>
    private async Task SweepTemporaryStoragesAsync(CancellationToken ct)
    {
        foreach (var job in _Interrupted.Where(PbsKeylessRestore.MayHaveLeft).DistinctBy(j => j.DatacenterId))
        {
            try
            {
                await keyless.SweepLeftAsync(await inventory.GetDatacenterAsync(job.DatacenterId, ct), job, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Stockage temporaire laissé par le job {Job} interrompu : non retiré", job.Id);
            }
        }
    }

    /// <summary>VMs stopped by a job that the restart cut before it started them again: said in the log, nobody else would know why they are off.</summary>
    private async Task WarnGuestsLeftOffAsync(CancellationToken ct)
    {
        try
        {
            var cut = _Interrupted.ToDictionary(j => j.Id, StringComparer.Ordinal);
            foreach (var stop in await stops.PendingAsync(ct))
            {
                if (stop.JobId is not null && cut.TryGetValue(stop.JobId, out var job))
                    logger.LogWarning("VM {Name} ({VmId}, {Datacenter}) arrêtée par le job {JobId} ({Title}), coupé par le redémarrage : à redémarrer si elle est encore éteinte",
                        stop.Name, stop.VmId, job.DatacenterName, job.Id, job.Title);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never blocking: only a message is lost.
            logger.LogWarning(ex, "VM arrêtées par un job coupé : liste illisible");
        }
    }
}
