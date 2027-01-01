using System.Text.Json.Serialization;
using Entities.Localization;
using Entities.Services;

namespace Entities.Models;

/// <summary>State of a job (tool) or of one of its steps.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobState>))]
public enum JobState
{
    Pending,
    Running,
    Ok,

    /// <summary>Finished, with at least one failed step.</summary>
    Warning,

    /// <summary>Failed step; for a job: no step succeeded.</summary>
    Error,

    /// <summary>Interrupted on request: the running steps finished, the following ones were not started.</summary>
    Cancelled,

    /// <summary>Step not started (job interrupted, or nothing to do).</summary>
    Skipped,

    /// <summary>
    ///     Job still running when the API stopped (read again at restart): its running steps are marked failed, the following ones not
    ///     started.
    /// </summary>
    Interrupted,

    /// <summary>
    ///     Waiting for a person: manual action to do (step), or how to proceed to be decided after a blocking subtask failed
    ///     (subtask, job). A waiting job is not finished.
    /// </summary>
    Waiting
}

/// <summary>Outcome of a manual action: done by the person ("Done"), or deliberately skipped ("Skip").</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobManualResolution>))]
public enum JobManualResolution
{
    Done,
    Skipped,

    /// <summary>Observed by the application (state read again on the cluster), without "Done": never an answer from a person.</summary>
    Detected
}

/// <summary>
///     Job of a tool (equivalent of an operations script): a sequence of steps, each one an audited
///     operation, a few at a time, each Proxmox task awaited before the next.
/// </summary>
public sealed record JobDto
{
    public required string Id { get; init; }
    public required string Tool { get; init; }
    public required string Title { get => ResourceTexts.Pick(field, TitleTexts); init; }
    public required string DatacenterId { get; init; }

    /// <summary>
    ///     Title in each language ("fr", "en"), written at creation: <see cref="Title" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? TitleTexts { get; init; }
    public required string DatacenterName { get; init; }
    public required string RequestedBy { get; init; }

    /// <summary>Identifier of the person who started it: they receive its progress even without the Infrastructure area.</summary>
    public string? RequestedById { get; init; }

    /// <summary>Correlation ID of the request that started it: the same as that of each of its operations in the audit.</summary>
    public string? CorrelationId { get; init; }

    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public JobState State { get; init; } = JobState.Running;
    public int Parallelism { get; init; } = 1;

    /// <summary>
    ///     Interruption requested ("Interrupt" button, confirmed) on a job still running: no more steps start, the running ones
    ///     go to completion. In memory during the job, the page shows it without waiting for the steps to end.
    /// </summary>
    public bool CancelRequested { get; init; }

    public IReadOnlyList<JobStepDto> Steps { get; init; } = [];

    /// <summary>
    ///     Address (relative path) of the page that started the job: the tool with its parameters, the lab environment page…; "Back to
    ///     origin" link of the operation page. Null: unknown (job older than this information).
    /// </summary>
    public string? Origin { get; init; }

    /// <summary>Operation number ("23871.26A-39"), given at launch; null for a job older than operation numbers.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Person who resumed the job (interrupted maintenance), null otherwise: the requester remains the one who started it.</summary>
    public string? ResumedBy { get; init; }

    /// <summary>
    ///     End of the authorization held by this running job (job arming), null without authorization: its person answers it without
    ///     arming again (<see cref="Services.JobArmingRules.AnswersWithoutArming" />). Kept with the job: it decides whether a resume after a
    ///     restart asks to arm (<see cref="Services.JobArmingRules.ResumeKeepsArming" />).
    /// </summary>
    public DateTimeOffset? ArmedUntil { get; init; }

    public DateTimeOffset? ResumedAt { get; init; }

    /// <summary>
    ///     What is needed to resume the job after an interruption, even after a restart (node maintenance: node and request, in JSON);
    ///     null for a job that cannot be resumed. API side only (up to 8 KB): never sent, the interface reads <see cref="Resumable" />.
    /// </summary>
    [JsonIgnore]
    public string? ResumeData { get; init; }

    /// <summary>What is needed to resume the job is kept (<see cref="ResumeData" />): only this boolean goes to the interface.</summary>
    public bool Resumable
    {
        get => field || ResumeData is not null;
        init;
    }

    /// <summary>
    ///     Reason why "Resume" is refused for this job (<see cref="Services.MaintenanceResume.RefusedOld" /> or
    ///     <see cref="Services.MaintenanceResume.RefusedNewer" />), null if it can be resumed. Computed by the API when the job is read.
    /// </summary>
    public string? ResumeRefused { get; init; }

    /// <summary>
    ///     Subtasks, in order (node maintenance: check, prepare, evacuate…), each step carrying the number of its
    ///     own. Empty: job with a single sequence of steps (implicit subtask), shown as a simple list.
    /// </summary>
    public IReadOnlyList<JobPhaseDto> Phases { get; init; } = [];

    /// <summary>
    ///     Steps counted, only once per run: after "Resume", the steps left by the previous run in a redone
    ///     subtask (<see cref="JobStepDto.Resumed" />) no longer count once the subtask has replanned its own (the resumption replaces
    ///     the row: 3/3 does not become 6/6, a failure is not counted twice). They stay in <see cref="Steps" />, as history.
    /// </summary>
    public IEnumerable<JobStepDto> CountedSteps() => Steps.Where(s => !(s.Resumed && Steps.Any(o => o.Phase == s.Phase && o.Index > s.Index && !o.Resumed
        // A successful step is only replaced if the resumption replanned it (same label): a VM already migrated, which the resumed evacuation does
        // not replan, stays counted; an unsuccessful step is replaced as soon as the subtask has replanned its own.
        && (o.Label == s.Label || !(s.State is JobState.Ok or JobState.Warning || s is { State: JobState.Skipped, Passed: true })))));

    /// <summary>Number of steps counted (<see cref="CountedSteps" />): the total in "3 / 3 steps".</summary>
    public int StepTotal => CountedSteps().Count();

    /// <summary>
    ///     Steps over: succeeded, failed or skipped. Once the job is finished, a step never started or cut short is no longer one ("14 / 15" with
    ///     a step not started, never "15 / 15").
    /// </summary>
    public int Done => CountedSteps().Count(s => s.State is JobState.Ok or JobState.Error or JobState.Warning
                                                 || (IsFinished ? s.State == JobState.Skipped && (Services.JobRules.WasPassed(s) || (Phases.Count > 0 && !Services.JobPhases.NeverLaunched(s)))
                                                     : s.State is JobState.Skipped or JobState.Cancelled));
    public int Failed => CountedSteps().Count(s => s.State == JobState.Error);

    /// <summary>Successful steps (OK or with a warning): "8 / 12 succeeded" for an interrupted creation, not "12 / 12".</summary>
    public int Succeeded => CountedSteps().Count(s => s.State is JobState.Ok or JobState.Warning);
    public bool IsFinished => State is not (JobState.Running or JobState.Pending or JobState.Waiting);

    /// <summary>A person must act: manual action pending, or how to proceed to be decided after a blocking subtask failed.</summary>
    public bool IsWaiting => State == JobState.Waiting;
}

/// <summary>
///     Subtask of a job: a label, its steps (known when it starts), its parallelism and its rule on failure. Its state
///     derives from its steps.
/// </summary>
public sealed record JobPhaseDto
{
    public int Index { get; init; }
    public required string Label { get => ResourceTexts.Pick(field, LabelTexts); init; }


    /// <summary>
    ///     Label in each language ("fr", "en"), written at creation: <see cref="Label" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? LabelTexts { get; init; }
    /// <summary>
    ///     Group of the subtask: the server of a cluster maintenance, its actions gathered under its name; null: no group.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>What the subtask does, in one sentence.</summary>
    public string? Description { get => ResourceTexts.Pick(field, DescriptionTexts); init; }


    /// <summary>
    ///     Description in each language ("fr", "en"), written at creation: <see cref="Description" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? DescriptionTexts { get; init; }
    public JobState State { get; init; } = JobState.Pending;

    /// <summary>Steps run at the same time in this subtask.</summary>
    public int Parallelism { get; init; } = 1;

    /// <summary>Blocking: a failed step stops the rest of the job (except "continue anyway", reserved for admins).</summary>
    public bool Blocking { get; init; } = true;

    /// <summary>Steps computed: those of an upcoming subtask are only known when it starts (they depend on the state at that time).</summary>
    public bool Planned { get; init; }

    /// <summary>
    ///     Subtask that moves VMs (evacuate, bring back, migrate): number of VMs planned at launch (preview), 0 if unknown; it weighs
    ///     one share per VM in the overall bar (<see cref="Services.JobWeights" />). Null: no move.
    /// </summary>
    public int? GuestMoves { get; init; }

    /// <summary>Blocking and failed: the rest awaits a decision (stop, or continue anyway).</summary>
    public bool AwaitingDecision { get; init; }

    /// <summary>Admin who let the job continue despite the failure of this subtask.</summary>
    public string? ContinuedBy { get; init; }

    /// <summary>Summary or reason for a failure ("1 VM left on the node: web-01 (101)").</summary>
    public string? Message { get => ResourceTexts.Pick(field, MessageTexts); init; }


    /// <summary>
    ///     Summary in each language ("fr", "en"), written at creation: <see cref="Message" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? MessageTexts { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
}

public sealed record JobStepDto
{
    public int Index { get; init; }
    public required string Label { get => ResourceTexts.Pick(field, LabelTexts); init; }
    public JobState State { get; init; } = JobState.Pending;

    /// <summary>
    ///     Label in each language ("fr", "en"), written at creation: <see cref="Label" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? LabelTexts { get; init; }
    public string? Upid { get; init; }

    /// <summary>
    ///     Task that writes the progress, when it is not <see cref="Upid" />: the real migration (qmigrate) started by HA after the
    ///     step's hamigrate request. Null otherwise.
    /// </summary>
    public string? ProgressUpid { get; init; }

    public string? Message { get => ResourceTexts.Pick(field, MessageTexts); init; }
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>
    ///     Message in each language ("fr", "en"), written at creation: <see cref="Message" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? MessageTexts { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Subtask of the step (0 for a job without subtasks).</summary>
    public int Phase { get; init; }

    /// <summary>Manual action: instruction, CLI equivalent, outcome (the step is "waiting" until it is resolved).</summary>
    public JobManualActionDto? Manual { get; init; }

    /// <summary>Link useful to the step (hardware console of a node that does not come back…), opened in a new tab; null otherwise.</summary>
    public JobLinkDto? Link { get; init; }

    /// <summary>Technical output kept (log of a node update, of a Semaphore task): read separately, it can be long.</summary>
    public bool HasOutput { get; init; }

    /// <summary>
    ///     VM targeted by the step (datacenter and number), so that a window can follow its VMs without reading the label (Change the CPU); null
    ///     otherwise. In memory only: a job read back from the database no longer has it.
    /// </summary>
    public GuestTarget? Guest { get; init; }

    /// <summary>
    ///     Expected duration of the step in seconds (Windows installation): used for the job's estimated end. Null: extrapolated. In memory
    ///     only, like <see cref="Guest" />.
    /// </summary>
    public int? ExpectedSeconds { get; init; }

    /// <summary>
    ///     Current wait of a step that monitors the cluster state (quorum / Ceph guard of a maintenance): last measurement, trend,
    ///     deteriorations, deadline. Held in memory only, for the duration of the wait (null otherwise, and in the history).
    /// </summary>
    public JobWatchDto? Watch { get; init; }

    /// <summary>
    ///     Ceph settling down, during the "Ceph healthy" step of a maintenance (OSDs back, PGs clean): what is needed to draw its bar and its
    ///     label (<see cref="Entities.Services.CephRecoveryProgress" />). Held in memory for the duration of the wait (null otherwise).
    /// </summary>
    public CephRecoveryDto? Recovery { get; init; }

    /// <summary>
    ///     Progress of a node's package update ("Update" step through the console) read from the apt and dpkg output: packages
    ///     done out of the total, phase, current package (<see cref="Entities.Services.NodeUpgradeProgress" />). Held in memory for the
    ///     duration of the step (null otherwise).
    /// </summary>
    public NodeUpgradeDto? Upgrade { get; init; }

    /// <summary>
    ///     Return of a node from maintenance (ping, SSH, Proxmox services): checks of the step with the time of each, and advice when the node
    ///     stays stuck (shell, IPMI, power and cables). Kept at the end of the step (the advice stays useful after a timeout); null otherwise.
    /// </summary>
    public NodeReturnDto? Return { get; init; }

    /// <summary>
    ///     Task lost with its node (<see cref="TaskDto.Lost" />): "Retry the task" retries this step alone. Held in memory as long as
    ///     the job stays there (false in the history).
    /// </summary>
    public bool CanRetry { get; init; }

    /// <summary>
    ///     Condition that caused the step's warning (<see cref="Services.JobRules.NodeNotEmptyKind" />): a later step that sees it resolved
    ///     lifts the warning (<see cref="Services.JobRules.LiftWarning" />). Held in memory while the job runs; null: permanent warning.
    /// </summary>
    public string? WarningKind { get; init; }

    /// <summary>
    ///     Step of a subtask redone by a resumption (<see cref="Entities.Services.JobResume.Prepare" />: all the steps of these
    ///     subtasks, successful or not): its subtask starts again, the step stays in the history. It no longer counts (neither as "not started",
    ///     nor in the totals, <see cref="JobDto.CountedSteps" />) once its subtask has been redone (<see cref="Entities.Services.JobRules.NotLaunched" />).
    /// </summary>
    public bool Resumed { get; init; }

    /// <summary>
    ///     The step moves a VM or a disk: "Skip" leaves it where it is, whether waiting for its turn or in progress
    ///     (<see cref="Entities.Services.JobPassRules.Decide" />).
    /// </summary>
    public bool CanPass { get; init; }

    /// <summary>
    ///     Step skipped by a person ("Skip", while waiting for its turn or being copied): it ends "not started" but does not count as
    ///     such (<see cref="Entities.Services.JobRules.NotLaunched" />), it counts as "skipped" (<see cref="Entities.Services.JobRules.Passed" />).
    /// </summary>
    public bool Passed { get; init; }
}

/// <summary>Check of a node's return (sub-row of its step), in order: ping, SSH, Proxmox services.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeReturnCheck>))]
public enum NodeReturnCheck
{
    /// <summary>Reply to the ICMP ping.</summary>
    Ping,

    /// <summary>TCP reply (SSH port, accepted or refused) instead of the ping, ICMP being impossible from this server.</summary>
    PingTcp,

    /// <summary>SSH port open and "SSH-" banner received.</summary>
    SshBanner,

    /// <summary>Connection with the maintenance key, stored host key verified.</summary>
    SshKey,

    /// <summary>pveproxy (port 8006) answers.</summary>
    ProxmoxApi,

    /// <summary>Node "online" in the cluster state, restarted (uptime shorter than before).</summary>
    ClusterOnline,

    /// <summary>Cluster en quorum (pve-cluster, corosync).</summary>
    Quorum
}

/// <summary>Advice for a stuck node return: what to look at, depending on the last check passed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeReturnHint>))]
public enum NodeReturnHint
{
    None,

    /// <summary>No ping: power and network cables (power state and "Power on" through the IPMI if there is a card).</summary>
    PowerAndCables,

    /// <summary>Ping without SSH: open the node's IPMI.</summary>
    Ipmi,

    /// <summary>SSH without Proxmox: open the node's shell.</summary>
    Shell
}

/// <summary>Check and time when it was passed (null: not yet).</summary>
public sealed record NodeReturnCheckDto(NodeReturnCheck Check, DateTimeOffset? ReachedAt);

/// <summary>Return of a node as seen by a step: its checks and the current advice.</summary>
public sealed record NodeReturnDto
{
    public required string Node { get; init; }
    public IReadOnlyList<NodeReturnCheckDto> Checks { get; init; } = [];
    public NodeReturnHint Hint { get; init; }
}

/// <summary>Stage of a node's package update, read from the apt and dpkg output.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeUpgradePhase>))]
public enum NodeUpgradePhase
{
    /// <summary>Lists read, update being computed: nothing downloaded or unpacked yet.</summary>
    Preparing,

    /// <summary>Package download ("Get:n").</summary>
    Downloading,

    /// <summary>Unpacking ("Unpacking").</summary>
    Unpacking,

    /// <summary>Configuration ("Setting up").</summary>
    Configuring,

    /// <summary>Triggers ("Processing triggers for").</summary>
    Triggers,

    /// <summary>Kernel, initramfs, boot loader.</summary>
    Kernel
}

/// <summary>
///     Package update of a node as seen by its step: <paramref name="Done" /> packages done out of <paramref name="Total" /> (0: total unknown, the
///     bar is then indeterminate), phase, current package, last line read (only when the total is unknown: "in progress" fallback),
///     fraction from 0 to 1 (null: unknown).
/// </summary>
public sealed record NodeUpgradeDto(int Done, int Total, NodeUpgradePhase Phase, string? Package, string? LastLine, double? Fraction);

/// <summary>Ceph state read while waiting for it to settle down: OSDs in service out of the total, "active+clean" PGs out of the total.</summary>
public sealed record CephRecoveryDto(int OsdUp, int OsdTotal, int PgClean, int PgTotal);

/// <summary>Evolution of a measurement compared with the previous one.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WatchTrend>))]
public enum WatchTrend
{
    /// <summary>First measurement: nothing to compare.</summary>
    First,
    Better,
    Stable,
    Worse
}

/// <summary>
///     Wait of a step that rechecks the cluster state at regular intervals: it continues as long as things improve or stay stable,
///     succeeds as soon as the conditions are good, and asks the question after too many deteriorations or at the deadline.
/// </summary>
public sealed record JobWatchDto
{
    /// <summary>What is missing to continue (message from the check).</summary>
    public required string Reason { get; init; }

    /// <summary>Last measurement, readable (health, OSDs, PGs, objects).</summary>
    public required string Measure { get; init; }

    public WatchTrend Trend { get; init; }

    /// <summary>Deteriorations observed since the start of the wait.</summary>
    public int Worsened { get; init; }

    /// <summary>Number of deteriorations beyond which the step warns and asks the question.</summary>
    public int MaxWorsened { get; init; }

    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset MeasuredAt { get; init; }

    /// <summary>Next check.</summary>
    public DateTimeOffset NextCheckAt { get; init; }

    /// <summary>Beyond this, the step warns and asks the question.</summary>
    public DateTimeOffset Deadline { get; init; }

    /// <summary>VM held by a lock left without a task: "Remove the lock" on the wait card; null otherwise.</summary>
    public JobWatchLockDto? StaleLock { get; init; }
}

/// <summary>Leftover lock that blocks a step: the VM, to remove it from the job page as well as from its own page.</summary>
public sealed record JobWatchLockDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
}

/// <summary>
///     Manual action of a step: what a person must do (outside the application), its command-line equivalent, and the
///     context (output of a command that asks an unexpected question). The job waits for "Done" or "Skip".
/// </summary>
public sealed record JobManualActionDto
{
    public required string Instruction { get; init; }

    /// <summary>Command to run on the node (to copy).</summary>
    public string? Command { get; init; }

    /// <summary>Output that caused the stop (end of the log), to read before acting.</summary>
    public string? Context { get; init; }

    /// <summary>"Skip" is offered (the step ends "not started", the rest continues).</summary>
    public bool CanSkip { get; init; } = true;

    /// <summary>The application rereads the state during the wait: the step validates itself as soon as it sees that it is done.</summary>
    public bool Detects { get; init; }

    /// <summary>Go-ahead before a "by hand" step: the button says "Start the step" instead of "Done".</summary>
    public bool Gate { get; init; }

    /// <summary>
    ///     Multiple-choice question (maintenance VM that cannot leave: move it anyway, shut it down, stop): one button per choice, in
    ///     place of "Done" and "Skip"; the answer carries the identifier of the choice.
    /// </summary>
    public IReadOnlyList<JobManualChoiceDto> Choices { get; init; } = [];

    /// <summary>Identifier of the choice made, once the question is answered.</summary>
    public string? Choice { get; init; }

    public DateTimeOffset? RequestedAt { get; init; }

    /// <summary>Choice applied if there is no answer, and its time: the countdown of the question; null: no default choice.</summary>
    public string? DefaultChoice { get; init; }

    public DateTimeOffset? DefaultAt { get; init; }
    public JobManualResolution? Resolution { get; init; }
    public string? ResolvedBy { get; init; }
    public DateTimeOffset? ResolvedAt { get; init; }
}

/// <summary>A choice of a question asked by a step (<see cref="JobManualActionDto.Choices" />): button with its icon, in danger style if it shuts down or stops.</summary>
/// <param name="Id">Identifier returned to the step.</param>
/// <param name="Label">The verb on the button.</param>
/// <param name="Icon">Bootstrap icon of the button.</param>
/// <param name="Danger">It shuts down or stops: confirmation in red.</param>
/// <param name="Tone">Action color of the button (<see cref="ActionTones" />, the buttons of the VM page); null: red if <paramref name="Danger" />, blue otherwise.</param>
/// <param name="Hint">Its explanation, written under the button.</param>
public sealed record JobManualChoiceDto(string Id, string Label, string Icon, bool Danger = false, ActionTone? Tone = null, string? Hint = null);

/// <summary>Answer to a manual action: "Done" or "Skip", or the choice of a question (<see cref="Choice" />, with "Done").</summary>
public sealed record JobManualRequest
{
    public JobManualResolution Resolution { get; init; } = JobManualResolution.Done;

    /// <summary>Identifier of the choice, for a step that asks a multiple-choice question; null otherwise.</summary>
    public string? Choice { get; init; }
}

/// <summary>Technical output of a step (full log of a node update…).</summary>
public sealed record JobStepOutputDto
{
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>The step is still running: the output grows.</summary>
    public bool Running { get; init; }

    /// <summary>Time of the last screenshot of the server (IPMI), read by GET …/steps/{index}/screen; null: none.</summary>
    public DateTimeOffset? ScreenAt { get; init; }
}

/// <summary>Screenshot of the server (image bytes and their type), read separately from the output.</summary>
public sealed record JobStepScreenDto
{
    public byte[] Image { get; init; } = [];

    public string ContentType { get; init; } = "image/png";
}

/// <summary>Row of the job history: the job without the detail of its steps.</summary>
public sealed record JobSummaryDto
{
    public required string Id { get; init; }
    public required string Tool { get; init; }
    public required string Title { get => ResourceTexts.Pick(field, TitleTexts); init; }
    public required string DatacenterId { get; init; }

    /// <summary>
    ///     Title in each language ("fr", "en"), written at creation: <see cref="Title" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? TitleTexts { get; init; }
    public required string DatacenterName { get; init; }
    public required string RequestedBy { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public JobState State { get; init; }
    public int StepCount { get; init; }

    /// <summary>Operation number, null for a job older than operation numbers.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Target of the job (fingerprint of the step labels, <see cref="Services.JobRules.TargetKey" />), for "Last time"; null without steps.</summary>
    public string? TargetKey { get; init; }

    /// <summary>Finished steps (<see cref="JobDto.Done" />).</summary>
    public int DoneCount { get; init; }

    public int FailedCount { get; init; }

    /// <summary>Steps never started, not in <see cref="DoneCount" /> once the job is finished.</summary>
    public int SkippedCount { get; init; }

    /// <summary>Steps skipped by a person ("Skip", included in <see cref="DoneCount" />, not in <see cref="SkippedCount" />).</summary>
    public int PassedCount { get; init; }

    /// <summary>Finished without a failure, but nothing succeeded: a person skipped what it had to do (<see cref="Services.JobRules.OnlyPassed(JobDto)" />).</summary>
    public bool OnlyPassed { get; init; }

    /// <summary>Subtasks (or steps, without subtasks) cut short by "Interrupt": neither finished nor "not started".</summary>
    public int InterruptedCount { get; init; }

    /// <summary>Subtasks of the job (0: job with a single sequence of steps).</summary>
    public int PhaseCount { get; init; }

    /// <summary>Current (or waiting) subtask, null if the job has none or is finished.</summary>
    public string? CurrentPhase { get => ResourceTexts.Pick(field, CurrentPhaseTexts); init; }


    /// <summary>
    ///     Current subtask in each language ("fr", "en"), written at creation: <see cref="CurrentPhase" /> is read in the person's language.
    ///     Null: older text, or the same in all languages.
    /// </summary>
    public IReadOnlyDictionary<string, string>? CurrentPhaseTexts { get; init; }
    public bool IsFinished => State is not (JobState.Running or JobState.Pending or JobState.Waiting);
}

/// <summary>Filters of the job history, most recent first (page 1).</summary>
public sealed record JobQuery
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    /// <summary>Tool (see <see cref="ToolIds" />, or "labo"). Several: <see cref="Tools" />.</summary>
    public string? Tool { get; init; }

    /// <summary>State. Several: <see cref="States" />.</summary>
    public JobState? State { get; init; }

    /// <summary>Requester: email or identifier, contains (case-insensitive).</summary>
    public string? RequestedBy { get; init; }

    /// <summary>Datacenter. Plusieurs : <see cref="DatacenterIds" />.</summary>
    public string? DatacenterId { get; init; }

    /// <summary>Tools (repeated parameter: tools=evacuate&amp;tools=labo): any of them, in addition to <see cref="Tool" />.</summary>
    public IReadOnlyList<string>? Tools { get; init; }

    /// <summary>States (repeated parameter: states=Error&amp;states=Interrupted): any of them, in addition to <see cref="State" />.</summary>
    public IReadOnlyList<JobState>? States { get; init; }

    /// <summary>Datacenters (repeated parameter): any of them, in addition to <see cref="DatacenterId" />.</summary>
    public IReadOnlyList<string>? DatacenterIds { get; init; }

    /// <summary>Started from this instant on (inclusive).</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Started before this instant (exclusive).</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Text of the title, contains (case-insensitive); an operation number ("26A-42" or complete) searches for that job.</summary>
    public string? Search { get; init; }

    /// <summary>
    ///     Report rereads (tool <see cref="ToolIds.ReportRead" />) included: "Rereads" filter of the Tasks page. Without it, they
    ///     are excluded unless they failed, or if the tool is requested.
    /// </summary>
    public bool IncludeReads { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>Perimeter of the caller, set by the API from their rights (never the one in the request); null: all jobs.</summary>
    public JobScope? Scope { get; init; }
}

/// <summary>Jobs that a restricted person sees: those of the datacenters they can read in full, and those they started.</summary>
public sealed record JobScope
{
    public IReadOnlyList<string> DatacenterIds { get; init; } = [];
    public string? RequestedById { get; init; }
}

/// <summary>Page of the job history.</summary>
public sealed record JobPage
{
    public IReadOnlyList<JobSummaryDto> Items { get; init; } = [];

    /// <summary>Jobs matching the filters, across all pages.</summary>
    public int Total { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = JobQuery.DefaultPageSize;
    public int PageCount => PageSize <= 0 ? 0 : (Total + PageSize - 1) / PageSize;
}

/// <summary>Link of a step: label and address (http or https).</summary>
public sealed record JobLinkDto(string Label, string Url);
