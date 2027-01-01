using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;

namespace Wilco.Api.Services;

/// <summary>Step of a job: an operation (audited by the service that carries it) and what to do after its success.</summary>
/// <param name="Label">Readable label ("web-01 → pve-node-02").</param>
/// <param name="Execute">Starts the operation; returns the UPID of the task to wait for, or null if the operation is immediate.</param>
/// <param name="OnSuccess">After a task finished OK (e.g. note the evacuated VM to bring it back later).</param>
public sealed record JobStep(string Label, Func<CancellationToken, Task<string?>> Execute, Func<CancellationToken, Task>? OnSuccess = null)
{
    /// <summary>
    ///     Step that reports on its progress (progress message or summary, technical output, warning): verification,
    ///     node update… It can also stop on a manual action (<see cref="JobManualActionRequiredException" />).
    /// </summary>
    public JobStep(string label, Func<JobStepContext, CancellationToken, Task<string?>> run, Func<CancellationToken, Task>? onSuccess = null)
        : this(label, static _ => Task.FromResult<string?>(null), onSuccess) => Run = run;

    /// <summary>Execution with context (replaces <see cref="Execute" /> when given).</summary>
    public Func<JobStepContext, CancellationToken, Task<string?>>? Run { get; init; }

    /// <summary>
    ///     Closing step (check, summary): started only when all the other steps of its subtask are finished, whatever
    ///     the parallelism.
    /// </summary>
    public bool Closing { get; init; }

    /// <summary>VM targeted by the step (datacenter and ID), repeated in <see cref="JobStepDto.Guest" />; null if the step does not target a VM.</summary>
    public GuestTarget? Guest { get; init; }

    /// <summary>
    ///     Precondition (empty node before an update or a restart, restart request, return of the node): run alone, once the
    ///     already started steps of its subtask are finished; on failure, the following steps of the subtask are not started.
    /// </summary>
    public bool Guard { get; init; }

    /// <summary>
    ///     Closing always attempted (with <see cref="Closing" />): even after a failed precondition or a job interruption (removal
    ///     of noout, OSD restarted).
    /// </summary>
    public bool Always { get; init; }

    /// <summary>
    ///     Gives back what the job had set (noout removed, HA maintenance left, backups turned on again): like an <see cref="Always" /> closing, it
    ///     still writes when the API key that started the job was revoked in the meantime.
    /// </summary>
    public bool GivesBack { get; init; }

    /// <summary>
    ///     Step tied to the previous one of its subtask: run even after a job interruption if the previous one succeeded (creation of an
    ///     OSD just after its deletion: never one without the other).
    /// </summary>
    public bool WithPrevious { get; init; }

    /// <summary>
    ///     Step whose Proxmox task ends in failure: receives the task message ("exit code 1") and returns a clearer message (cause
    ///     read and classified), or null to keep that of the task.
    /// </summary>
    public Func<string?, CancellationToken, Task<string?>>? Explain { get; init; }

    /// <summary>
    ///     Skipped because its precondition failed, it runs once "Retry the task" made that precondition succeed (start of a restored VM). Only for
    ///     a step that stays right whatever the closings already did; one skipped by a person never runs.
    /// </summary>
    public bool FollowsRetry { get; init; }

    /// <summary>
    ///     Never replayed by "Fixed, try again" (<see cref="IJobRunner.RetryPhaseAsync" />): step that would fail identically
    ///     (computation of the failed steps, returned as is).
    /// </summary>
    public bool NoReplay { get; init; }

    /// <summary>
    ///     Check after a successful task, before the end of the step (does the migrated VM respond?): reports its result through the context
    ///     (<see cref="JobStepContext.ReportAsync" />, or <see cref="JobStepContext.Warn(string)" /> if it does not respond). Read only.
    /// </summary>
    public Func<JobStepContext, CancellationToken, Task>? Verify { get; init; }

    /// <summary>
    ///     Expected duration of the step (Windows installation according to its setting): the estimated end of the job uses it instead of extrapolating the
    ///     duration of the steps already done. Null: extrapolation.
    /// </summary>
    public TimeSpan? ExpectedDuration { get; init; }

    /// <summary>Maximum duration specific to the step (wait longer than "jobs.etape.duree-max"); null: that setting.</summary>
    public TimeSpan? MaxDuration { get; init; }

    /// <summary>
    ///     Action on a VM performed by the step (migration, start…): an API token without arming starts the job if a current grant covers
    ///     the action of each step (<see cref="ITokenArmingGrants.CoversAsync" />). Null: no grant is enough.
    /// </summary>
    public TokenArmingWrite? TokenWrite { get; init; }

    /// <summary>
    ///     Step that moves a VM or a disk: "Skip" leaves it where it is (<see cref="JobPassRules" />), waiting for its turn or
    ///     running. Null: the step cannot be skipped.
    /// </summary>
    public JobStepPass? Pass { get; init; }

    /// <summary>
    ///     Manual step: the job waits for a person allowed to do it to do it ("Done") or skip it; <paramref name="onDone" />
    ///     runs after "Done" (verification).
    /// </summary>
    public static JobStep ManualAction(string label, JobManualAction action, Func<CancellationToken, Task>? onDone = null) =>
        new(label, (_, _) => throw new JobManualActionRequiredException(action), onDone);
}

/// <summary>Where what "Skip" left remains: the VM or the disk, and the node or storage where it is.</summary>
/// <param name="Subject">VM ("web-01") or disk ("scsi0 of web-01").</param>
/// <param name="Where">Node (VM) or storage (disk).</param>
public sealed record JobPassPlace(string Subject, string Where);

/// <summary>What the person skipping the step provides to the stop: who, the current step, and the audit of each write made for them.</summary>
/// <param name="By">Person skipping (their arming is authoritative for the writes).</param>
/// <param name="Step">Step context (waits, progress).</param>
/// <param name="AuditAsync">Writes an audit line of the job (text already composed, success or failure).</param>
public sealed record JobPassContext(AppUser By, JobStepContext Step, Func<AuditDetail, bool, Task> AuditAsync);

/// <summary>How "Skip" acts on a step that moves a VM or a disk.</summary>
/// <param name="Kind">VM or disk.</param>
/// <param name="Where">Reads where what the step was to move remains (step not started: read only).</param>
public sealed record JobStepPass(JobPassKind Kind, Func<CancellationToken, Task<JobPassPlace>> Where)
{
    /// <summary>Stops the running Proxmox task (UPID), under the arming veto and audited; refused by Proxmox: the step continues, nothing is
    /// skipped.</summary>
    public Func<string, JobPassContext, CancellationToken, Task>? Stop { get; init; }

    /// <summary>After the stop: waits for the VM (or the disk) to settle without a lock and returns where it is; the reverse HA request if HA held
    /// it.</summary>
    public Func<JobPassContext, CancellationToken, Task<JobPassPlace>>? Settle { get; init; }

    /// <summary>After the stop: does the log of the stopped task (UPID) say that Proxmox cleaned up the target (<see
    /// cref="JobPassRules.CleanupSignalled" />)?</summary>
    public Func<string, CancellationToken, Task<bool>>? Cleaned { get; init; }
}

/// <summary>Manual action requested by a step: instruction, CLI equivalent, output that caused it.</summary>
public sealed record JobManualAction(string Instruction, string? Command = null, string? Context = null, bool CanSkip = true)
{
    /// <summary>
    ///     Observation of the action done, re-read on the cluster at the interval "maintenance.attente.intervalle" during the wait (HA maintenance
    ///     seen on the node's HA agent): true, the step succeeds on its own ("observed by the application"); a failed reading counts as
    ///     "not yet". "Done" and "Skip" remain possible.
    /// </summary>
    public Func<CancellationToken, Task<bool>>? Detect { get; init; }

    /// <summary>Reserved choices (choice id → set of roles of <c>UserRoles</c>): refused to whoever lacks them, the question remains asked.</summary>
    public IReadOnlyDictionary<string, string>? ChoiceRoles { get; init; }

    /// <summary>"Done" re-reads the observation and is refused as long as nothing is observed (destructive action: deletion, OSD creation).</summary>
    public bool DoneMustBeSeen { get; init; }

    /// <summary>
    ///     "Done" is refused with this reason as long as there is one (work followed by wilco and still running); null: accepted. Unlike
    ///     <see cref="Detect" />, its end never answers instead of the person, who must read how it ended.
    /// </summary>
    public Func<string?>? NotYet { get; init; }

    /// <summary>Green light before a "by hand" subtask (<see cref="JobPhase.Gate" />): the button says "Start the step".</summary>
    public bool Gate { get; init; }

    /// <summary>Multiple-choice question (<see cref="JobStepContext.AskAsync" />): one button per choice, instead of "Done" and "Skip".</summary>
    public IReadOnlyList<JobManualChoiceDto> Choices { get; init; } = [];

    /// <summary>
    ///     Multiple-choice question: retained without an answer at the end of the maximum wait ("jobs.attente.duree-max"), audited, instead of
    ///     interrupting the
    ///     job ("then leave HA"); null: the job is interrupted, as before.
    /// </summary>
    public string? DefaultChoice { get; init; }

    /// <summary>Wait before the default choice (question of a maintenance: "maintenance.question.attente"); null: the maximum wait for questions.</summary>
    public TimeSpan? DefaultAfter { get; init; }

    /// <summary>Called when nobody answered and <see cref="DefaultChoice" /> is retained: the step knows it (the following VMs do not wait
    /// again).</summary>
    public Action? OnDefaulted { get; init; }
}

/// <summary>
///     Thrown by a step that cannot go further on its own (unexpected question from a command, operation without an API endpoint): the
///     job goes "pending" on this step until "Done" or "Skip".
/// </summary>
public sealed class JobManualActionRequiredException(JobManualAction action) : Exception(action.Instruction)
{
    public JobManualAction Action { get; } = action;
}

/// <summary>
///     Thrown by a step that decides not to act ("Do not touch this node"): the step ends "not started" with this message; a
///     precondition skipped this way stops its subtask like a failed precondition, with no failure and no decision to make.
/// </summary>
public sealed class JobStepSkippedException(string message) : Exception(message);

/// <summary>
///     Subtask of a job: its steps are computed when it starts (they depend on the state left by the previous ones: VMs still
///     on the node, restart required…).
/// </summary>
/// <param name="Label">Label ("Evacuate").</param>
/// <param name="Plan">Computes the steps; an error makes the subtask fail with its reason.</param>
/// <param name="Parallelism">Steps run at the same time (capped by the setting "déplacements en parallèle, maximum").</param>
/// <param name="Blocking">A failed step stops the rest of the job (except an admin's "continue anyway").</param>
/// <param name="Description">What the subtask does, in one sentence.</param>
public sealed record JobPhase(string Label, Func<CancellationToken, Task<IReadOnlyList<JobStep>>> Plan, int Parallelism = 1, bool Blocking = true,
    string? Description = null)
{
    /// <summary>
    ///     Green light expected before the subtask ("by hand" step): a manual action first, then its steps computed only once
    ///     the green light is given (on the state at that moment). Null: it chains on its own.
    /// </summary>
    public JobManualAction? Gate { get; init; }

    /// <summary>Displayed group (<see cref="JobPhaseDto.Group" />): the server of a cluster maintenance; null: without a group.</summary>
    public string? Group { get; init; }

    /// <summary>Subtask that moves VMs (<see cref="JobPhaseDto.GuestMoves" />): planned VMs, 0 if unknown; null: no move.</summary>
    public int? GuestMoves { get; init; }

    /// <summary>
    ///     Re-read at its turn, before the green light and the computation of the steps: true, the subtask is skipped without starting anything
    ///     (action useless on this
    ///     server, server already up to date, server checks failed). Null: never skipped.
    /// </summary>
    public Func<JobDto, bool>? SkipIf { get; init; }

    /// <summary>Subtask with steps known in advance.</summary>
    public static JobPhase Of(string label, IReadOnlyList<JobStep> steps, int parallelism = 1, bool blocking = true, string? description = null) =>
        new(label, _ => Task.FromResult(steps), parallelism, blocking, description) { Known = steps };

    /// <summary>Steps known in advance (<see cref="Of" />); null: computed when the subtask starts.</summary>
    public IReadOnlyList<JobStep>? Known { get; private init; }
}

/// <summary>Context of a running step: progress message, technical output, warning.</summary>
public sealed class JobStepContext
{
    private readonly Func<string, Task> _Report;
    private readonly Func<IReadOnlyList<string>, Task> _Output;
    private readonly Func<JobWatchDto?, Task>? _Watch;
    private readonly Func<JobLinkDto?, Task>? _Link;
    private readonly Func<JobManualAction, Task<string>>? _Ask;
    private readonly Func<string, Task>? _Follow;
    private readonly Func<string, Task>? _Rename;
    private readonly Func<bool>? _Passed;
    private readonly Func<CephRecoveryDto?, Task>? _Recovery;
    private readonly Func<string, string, Task>? _Lift;
    private readonly Func<NodeReturnDto?, Task>? _Return;
    private readonly Func<string, Task>? _KeepLog;
    private readonly Func<NodeUpgradeDto?, Task>? _NodeUpgrade;

    internal JobStepContext(string jobId, int stepIndex, Func<string, Task> report, Func<IReadOnlyList<string>, Task> output,
        Func<JobWatchDto?, Task>? watch = null, Func<JobLinkDto?, Task>? link = null, Func<JobManualAction, Task<string>>? ask = null,
        Func<string, Task>? follow = null, Func<string, Task>? rename = null, Func<bool>? passed = null, Func<CephRecoveryDto?, Task>? recovery = null, Func<string, string, Task>? lift = null,
        Func<NodeReturnDto?, Task>? nodeReturn = null, Func<string, Task>? keepLog = null, Func<NodeUpgradeDto?, Task>? nodeUpgrade = null, CancellationToken interrupted = default)
    {
        _NodeUpgrade = nodeUpgrade;
        _KeepLog = keepLog;
        _Lift = lift;
        _Return = nodeReturn;
        _Passed = passed;
        _Recovery = recovery;
        _Ask = ask;
        _Follow = follow;
        _Rename = rename;
        JobId = jobId;
        StepIndex = stepIndex;
        _Report = report;
        _Output = output;
        Interrupted = interrupted;
        _Watch = watch;
        _Link = link;
    }

    public string JobId { get; }
    public int StepIndex { get; }

    /// <summary>
    ///     Job interruption. A step that only waits (return of a node, healthy Ceph, migration carried out by HA) stops on it;
    ///     a step that writes or drives a command (migration, update) ignores it and runs to completion.
    /// </summary>
    public CancellationToken Interrupted { get; }

    /// <summary>
    ///     "Skip" was requested on the current step (marked before stopping its task): the outcome of the followed task no longer counts, the step
    ///     does not start it again (<see cref="ThrowIfPassed" />).
    /// </summary>
    public bool Passed => _Passed?.Invoke() ?? false;

    /// <summary>Step skipped while waiting for its task: it stops there (ending "skipped"), without restart or failure.</summary>
    public void ThrowIfPassed()
    {
        if (Passed)
            throw new OperationCanceledException();
    }

    /// <summary>Last message returned: it stays displayed as the summary if the step succeeds.</summary>
    internal string? LastMessage { get; private set; }

    /// <summary>Warning: the step ends "with warning" (job in "partial failures"), this message beside it.</summary>
    internal string? Warning { get; private set; }

    /// <summary>Step message (progress, then summary of a successful step), broadcast right away.</summary>
    public Task ReportAsync(string message)
    {
        LastMessage = message;
        return _Report(message);
    }

    /// <summary>Adds lines to the technical output of the step (read separately: log of an update…).</summary>
    /// <summary>
    ///     Log of a Proxmox task followed by the step itself (VM shutdown, trials): added to its output, like that of a task
    ///     returned by the step.
    /// </summary>
    public Task KeepTaskLogAsync(string upid) => _KeepLog?.Invoke(upid) ?? Task.CompletedTask;

    public Task AppendOutputAsync(IReadOnlyList<string> lines) => lines.Count == 0 ? Task.CompletedTask : _Output(lines);

    /// <summary>
    ///     Who answered the last question of the step (<see cref="AskAsync" />): not always the job starter (scheduled maintenance,
    ///     owner absent); null without an answer from a person (default choice retained, no question).
    /// </summary>
    public AppUser? AnsweredBy { get; set; }

    /// <summary>The step succeeds, but needs a look: it ends "with warning" and this message.</summary>
    public void Warn(string message) => Warning = message;

    /// <summary>End of a step that moves a disk: the move warning (source kept…) passes to the step, its task is returned.</summary>
    public string? Moved(OperationResult moved)
    {
        if (moved.Warning is { } warning)
            Warn(warning);
        return moved.Upid;
    }

    /// <summary>
    ///     Warning due to a condition that may be resolved later in the same job (<see cref="JobRules.NodeNotEmptyKind" />): a following
    ///     step lifts it with <see cref="LiftWarningsAsync" />.
    /// </summary>
    public void Warn(string message, string kind)
    {
        Warning = message;
        WarningKind = kind;
    }

    /// <summary>Condition of the step warning (null: permanent).</summary>
    internal string? WarningKind { get; private set; }

    /// <summary>Lifts the warnings of the steps of this job raised for this condition, now resolved (<paramref name="message" />: what resolved
    /// it).</summary>
    public Task LiftWarningsAsync(string kind, string message) => _Lift?.Invoke(kind, message) ?? Task.CompletedTask;

    /// <summary>Current wait (last measure, trend, deadline), broadcast right away; null: no more waiting. Cleared at the end of the step.</summary>
    public Task WatchAsync(JobWatchDto? watch) => _Watch?.Invoke(watch) ?? Task.CompletedTask;

    /// <summary>Ceph calming down (OSDs back, PGs clean), broadcast right away for the step bar; null: no more bar. Cleared at the end of the
    /// step.</summary>
    public Task RecoveryAsync(CephRecoveryDto? recovery) => _Recovery?.Invoke(recovery) ?? Task.CompletedTask;

    /// <summary>Package update read from the apt output (packages done, phase, current package), broadcast right away for the step bar; null: no
    /// more bar. Cleared at the end of the step.</summary>
    public Task NodeUpgradeAsync(NodeUpgradeDto? update) => _NodeUpgrade?.Invoke(update) ?? Task.CompletedTask;

    /// <summary>Return of a node (checks passed, advice), broadcast right away and kept at the end of the step.</summary>
    public Task NodeReturnAsync(NodeReturnDto? nodeReturn) => _Return?.Invoke(nodeReturn) ?? Task.CompletedTask;

    /// <summary>
    ///     Asks a multiple-choice question without leaving the step: it goes "pending" with its buttons (<see cref="JobManualAction.Choices" />), the
    ///     requester is notified, then returns the id of the person's choice; the step then continues according to the answer. Without a runner (test):
    ///     the first choice.
    /// </summary>
    public Task<string> AskAsync(JobManualAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!JobQuestionRules.HasAnswers(action.Choices))
            throw new ArgumentException("A job question needs at least one choice.", nameof(action));
        return _Ask?.Invoke(action) ?? Task.FromResult(action.Choices[0].Id);
    }

    /// <summary>Link useful to the step (hardware console of a node…), broadcast right away and kept at the end of the step.</summary>
    public Task LinkAsync(JobLinkDto? link) => _Link?.Invoke(link) ?? Task.CompletedTask;

    /// <summary>
    ///     Proxmox task that the step itself follows to its end (migration restarted after a failure): stored under the job, with its progress
    ///     bar on the step, like a task returned by the step.
    /// </summary>
    public Task FollowAsync(string upid) => _Follow?.Invoke(upid) ?? Task.CompletedTask;

    /// <summary>
    ///     The step title does not change: a rename is said in its follow-up ("Migrate the VMs (retry)" in the "pve1 empty?" guard,
    ///     where a VM gone elsewhere does not rename the guard).
    /// </summary>
    public bool KeepsLabel { get; set; }

    /// <summary>New label of the step (VM gone to another node than planned: the real target in the title).</summary>
    public Task RenameAsync(string label) => KeepsLabel ? ReportAsync(label) : _Rename?.Invoke(label) ?? Task.CompletedTask;
}
