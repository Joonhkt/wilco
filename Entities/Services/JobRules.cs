using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Pure cores of the jobs: final state, recovery after an API restart, history retention.</summary>
public static class JobRules
{
    /// <summary>
    ///     "Datacenter" of a job that targets none (report reread): seen by whoever reads the whole infrastructure, and by its launcher.
    /// </summary>
    public const string AllDatacentersId = Entities.Constants.Product.Id;

    /// <summary>Requester (identifier and email) of a job started in the background by the application (planner): displayed "System".</summary>
    public const string SystemRequester = "system";

    /// <summary>Job started in the background by the application, not by a person (from its requester).</summary>
    public static bool IsSystem(string? requestedBy) => requestedBy == SystemRequester;

    /// <summary>
    ///     Email address to notify for a job (the requester is the account identifier); null if it is not an address (local account,
    ///     "system"), because the send would fail at each reminder.
    /// </summary>
    public static string? RequesterMail(string? requestedBy) =>
        requestedBy?.Trim() is { Length: > 0 } mail && IntegrationValidator.Email(mail) is null ? mail : null;

    /// <summary>
    ///     States of a report reread that keep it visible in Tasks even without the "Report reads" filter: the
    ///     failures (error, partial failures, interrupted).
    /// </summary>
    public static readonly IReadOnlyList<JobState> VisibleReadStates = [JobState.Error, JobState.Warning, JobState.Interrupted];

    /// <summary>
    ///     Job history: rereads excluded, unless "Report reads" is checked or the "Report reread" tool is chosen in
    ///     the Tool filter (they are then asked for explicitly).
    /// </summary>
    public static bool HidesReads(bool includeReads, IReadOnlyCollection<string> tools) => !includeReads && !tools.Contains(ToolIds.ReportRead);

    /// <summary>Job without its own datacenter (<see cref="AllDatacentersId" />): no link to a datacenter page.</summary>
    public static bool IsAllDatacenters(JobDto job) => job.DatacenterId == AllDatacentersId;

    /// <summary>
    ///     State of a job with no step running anymore. Interrupted on request: "interrupted", whatever the steps gave.
    ///     Otherwise: OK if everything succeeded, Error if nothing succeeded, Partial failures in between (a Proxmox task finished with
    ///     warnings succeeded, but that does not make the job "OK").
    /// </summary>
    public static JobState FinalState(IReadOnlyCollection<JobStepDto> steps, bool cancelled)
    {
        if (cancelled)
            return JobState.Cancelled;
        if (steps.Any(s => s.State == JobState.Error))
            return steps.Any(s => s.State is JobState.Ok or JobState.Warning) ? JobState.Warning : JobState.Error;
        return steps.Any(s => s.State == JobState.Warning) ? JobState.Warning : JobState.Ok;
    }

    /// <summary>
    ///     Operation on a single VM (update of the packages of a VM or a CT) stopped by a failure: the first failed step is
    ///     only followed by steps not started (skipped, never started, cancelled). It is an "Error", never "Partial failures" because a
    ///     preparation (snapshot) succeeded before (a failed CT does not say "Partial failures · 1 not started").
    /// </summary>
    public static bool SingleTargetStopped(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool != ToolIds.GuestPackages || job.Phases.Count > 0)
            return false;
        var after = job.Steps.OrderBy(s => s.Index).SkipWhile(s => s.State != JobState.Error).Skip(1).ToList();
        return job.Steps.Any(s => s.State == JobState.Error) && after.Count > 0
               && after.All(s => s.State is JobState.Skipped or JobState.Pending or JobState.Cancelled);
    }

    /// <summary>"VMs are still running on this node" condition: the warning that quotes it is lifted when the node is empty.</summary>
    public static string NodeNotEmptyKind(string node) => "node-not-empty:" + node;

    /// <summary>"the VM does not answer after its migration" condition: the warning is lifted when a later check sees it running.</summary>
    public static string GuestSilentKind(int vmId) => "guest-silent:" + vmId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    ///     Lifted warning: a step in warning for this condition becomes "OK" with what settled it, so that the job does not end
    ///     "With warnings" because of a fault that no longer exists (the VM left afterwards). The other steps are returned as they are.
    /// </summary>
    public static JobStepDto LiftWarning(JobStepDto step, string kind, string message) =>
        step.State == JobState.Warning && step.WarningKind == kind
            ? step with { State = JobState.Ok, WarningKind = null, Message = string.Format(CultureInfo.CurrentCulture, Messages.Jobs_WarningLifted, message), MessageTexts = null }
            : step;

    /// <summary>
    ///     Reasons of a job finished "With warnings", shown at the top of its page without unfolding the steps: each step in
    ///     warning that says why ("Ceph in HEALTH_WARN"), in order; a same reason is only said once.
    /// </summary>
    public static IReadOnlyList<JobStepDto> Warnings(JobDto job) =>
        !job.IsFinished
            ? []
            : [.. job.Steps.Where(s => s.State == JobState.Warning && !string.IsNullOrWhiteSpace(s.Message)).DistinctBy(s => s.Message)];

    /// <summary>
    ///     Job left "running" (or "pending" on a person) in the database at API startup (the process that was running it
    ///     stopped): interrupted; its steps running or waiting for an action become failed (the Proxmox operation may have succeeded: its
    ///     task says so), the waiting ones will never be started, nor will its subtasks never planned.
    /// </summary>
    public static JobDto Interrupt(JobDto job, DateTimeOffset now)
    {
        var interrupted = job with
        {
            State = JobState.Interrupted,
            EndedAt = job.EndedAt ?? now,
            Steps = job.Steps.Select(s => s.State switch
            {
                // Proxmox task already started: it went on without the application, its outcome is that of the task (not a certain failure).
                JobState.Running or JobState.Waiting => s with
                {
                    State = JobState.Error, Message = s.Upid is null ? Messages.Jobs_StepInterrupted : Messages.Jobs_StepInterruptedTaskLaunched,
                    EndedAt = s.EndedAt ?? now
                },
                JobState.Pending => s with { State = JobState.Skipped },
                _ => s
            }).ToList()
        };
        return interrupted with
        {
            Phases = interrupted.Phases.Select(p =>
            {
                var phase = p.Planned ? p with { AwaitingDecision = false } : p with { State = JobState.Skipped };
                return phase with { State = JobPhases.PhaseState(phase, JobPhases.StepsOf(interrupted, p.Index)), EndedAt = phase.EndedAt ?? (phase.StartedAt is null ? null : interrupted.EndedAt) };
            }).ToList()
        };
    }

    /// <summary>History line of a job: step counts instead of the detail.</summary>
    public static JobSummaryDto Summary(JobDto job) => new()
    {
        Id = job.Id,
        Tool = job.Tool,
        Title = job.Title,
        TitleTexts = job.TitleTexts,
        DatacenterId = job.DatacenterId,
        DatacenterName = job.DatacenterName,
        RequestedBy = job.RequestedBy,
        StartedAt = job.StartedAt,
        EndedAt = job.EndedAt,
        State = job.State,
        StepCount = job.StepTotal,
        DoneCount = job.Done,
        FailedCount = job.Failed,
        SkippedCount = NotLaunched(job),
        PassedCount = Passed(job),
        OnlyPassed = OnlyPassed(job),
        InterruptedCount = InterruptedPhases(job),
        PhaseCount = job.Phases.Count,
        CurrentPhase = JobPhases.Current(job)?.Label,
        CurrentPhaseTexts = JobPhases.Current(job)?.LabelTexts,
        OperationNumber = job.OperationNumber,
        TargetKey = TargetKey(job)
    };

    /// <summary>
    ///     Target of a job: short hash of the step labels of the first subtask (in French), which name the targeted VMs, nodes or storages; two
    ///     jobs with the same title on other VMs do not have the same one. Null without a step (the title is then compared).
    /// </summary>
    public static string? TargetKey(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Maintenance: the target is the node, told by the title; the steps of its checks change from one pass to another (Ceph, console,
        // Windows Update, running VMs…), their hash only found the pass in the same state, often a very old one.
        if (job.Tool == ToolIds.Maintenance)
            return null;
        // First subtask only: the following ones are planned along the way, a running job does not have any yet.
        var first = job.Steps.Count == 0 ? 0 : job.Steps.Min(s => s.Phase);
        var labels = job.Steps
            .Where(s => s.Phase == first)
            .Select(s => s.LabelTexts is { } texts && texts.TryGetValue("fr", out var fr) ? fr : s.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (labels.Count == 0)
            return null;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', labels).ToLowerInvariant()));
        return Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>Text to search in the history to find the jobs with the same target as <paramref name="job" />: a step, failing that the title.</summary>
    public static string PreviousSearch(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Maintenance: the first step is a check that is not in all the passes; the title names the node.
        return job.Tool == ToolIds.Maintenance ? job.Title : job.Steps.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Label))?.Label ?? job.Title;
    }

    /// <summary>Address of the page of an operation (job): stable, shareable.</summary>
    public static string PagePath(string jobId) => "/jobs/" + Uri.EscapeDataString(jobId);

    /// <summary>
    ///     Origin accepted for a job: a relative path of the application ("/tools?…"), without a scheme or host ("//host" refused) or
    ///     control character, 500 characters at most; otherwise null (the "Back to the origin" link is then not offered).
    /// </summary>
    public static string? SafeOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
            return null;
        var value = origin.Trim();
        if (value.Length > MaxOriginLength || value[0] != '/' || value.StartsWith("//", StringComparison.Ordinal) || value.StartsWith("/\\", StringComparison.Ordinal)
            || value.Any(char.IsControl))
            return null;
        return value;
    }

    /// <summary>Maximum length of the origin address of a job.</summary>
    public const int MaxOriginLength = 500;

    /// <summary>
    ///     Start of the kept period: the jobs started before are purged. Zero or negative retention: never purged (null); beyond
    ///     a century, a century (a date before year 1 does not exist).
    /// </summary>
    public static DateTimeOffset? RetentionCutoff(DateTimeOffset now, int retentionDays) =>
        retentionDays <= 0 ? null : now.AddDays(-Math.Min(retentionDays, MaxRetentionDays));

    /// <summary>Maximum retention taken into account, in days.</summary>
    public const int MaxRetentionDays = 36_500;

    /// <summary>Job to purge: finished, and started before the start of the kept period. A running job is never purged.</summary>
    public static bool IsExpired(JobDto job, DateTimeOffset cutoff) => job.IsFinished && job.StartedAt < cutoff;

    /// <summary>
    ///     What the tile of a finished job says when not all its steps are done: "1 failed · 2 not started" (rather than
    ///     "3/3 steps done" with 2 steps not started); null when there is neither a failure nor a step not started (the tile keeps "steps done").
    /// </summary>
    public static string? StepsOutcome(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return StepsOutcome(job.IsFinished, job.Failed, NotLaunched(job), Passed(job), InterruptedPhases(job));
    }

    /// <summary>
    ///     "Not started" steps of a job: never started, or cancelled before they ran (<see cref="CutShort" />). After a resume, those it left behind (<see cref="JobStepDto.Resumed" />) no
    ///     longer count once their subtask is redone (more recent steps in the same subtask): only the steps never redone remain.
    ///     The subtasks never planned of a finished job each count as one.
    /// </summary>
    public static int NotLaunched(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // A finished job made of subtasks counts in subtasks, like its ring: an interrupted "3/10" says
        // "7 not started", never the 8 steps they carried (a single counter).
        // After a resume, the count by steps below (redone subtasks) remains the rule.
        if (job.IsFinished && job.Phases.Count > 0 && job.ResumedAt is null)
            return Math.Max(0, job.Phases.Count - JobPhases.DoneCount(job) - InterruptedPhases(job) - job.Phases.Count(p => PassedPhase(JobPhases.StepsOf(job, p.Index))));
        // Maintenance: a subtask never planned (job finished before it) has no step yet, it counts anyway: one "not started".
        var neverPlanned = job.IsFinished ? job.Phases.Where(p => p is { Planned: false, State: JobState.Skipped }).Select(p => p.Index).ToHashSet() : [];
        // Subtask set back to be planned by "Resume" then never planned again (job stopped before it): it counts
        // once, for the last pass; the steps that the previous pass had left there are not added ("5 not started" for 4).
        // After "Resume", a subtask carried through to its end has no more "not started" step (the check
        // left waiting by the previous pass, in a subtask that the resume did not redo): "3/3" without "1 not started".
        var finishedPhases = job.ResumedAt is not null && job.IsFinished
            ? job.Phases.Where(p => p.Planned && JobResume.PhaseDone(p, JobPhases.StepsOf(job, p.Index))).Select(p => p.Index).ToHashSet()
            : [];
        return neverPlanned.Count + job.CountedSteps().Count(s => s.State is JobState.Skipped or JobState.Cancelled && !WasPassed(s) && !CutShort(s)
                                                                  && !(s.Resumed && neverPlanned.Contains(s.Phase))
                                                                  && !finishedPhases.Contains(s.Phase));
    }

    /// <summary>Subtask that a person skipped, with nothing left to start: its steps are counted "skipped" (<see cref="Passed" />), it is not "not started" too.</summary>
    private static bool PassedPhase(IReadOnlyList<JobStepDto> steps) =>
        steps.Any(WasPassed) && steps.All(s => s.State == JobState.Skipped && !JobPhases.NeverLaunched(s));

    /// <summary>
    ///     Subtasks of a finished job that "Stop" cut (successful but not all the way, <see cref="JobResume.CutShownDone" />): "2/3 · 1 interrupted",
    ///     never counted as finished nor as "not started", like a subtask or a step that was running when it was cut (<see cref="CutShort" />).
    ///     0 for a running job.
    /// </summary>
    public static int InterruptedPhases(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!job.IsFinished)
            return 0;
        return job.Phases.Count == 0
            ? job.CountedSteps().Count(CutShort)
            : job.Phases.Count(p => JobPhases.StepsOf(job, p.Index) is var steps && JobPhases.PhaseState(p, steps) is var state
                                    && (JobResume.CutShownDone(state, steps) || state == JobState.Cancelled && steps.Any(CutShort)));
    }

    /// <summary>Step cut while it was running (a wait, a manual action): it did start. The go-ahead of a step by hand is not one.</summary>
    public static bool CutShort(JobStepDto step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step is { State: JobState.Cancelled, StartedAt: not null } && step.Manual is not { Gate: true };
    }

    /// <summary>Step skipped by a person: "Skip" on a VM or a disk, or on a manual action.</summary>
    public static bool WasPassed(JobStepDto step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step is { State: JobState.Skipped } && (step.Passed || step.Manual is { Resolution: JobManualResolution.Skipped });
    }

    /// <summary>Steps skipped by a person ("Skip"): counted as "skipped", not "not started".</summary>
    public static int Passed(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.CountedSteps().Count(WasPassed);
    }

    /// <summary>
    ///     Job ended without a failure where no step succeeded and a person skipped at least one: "Skipped", never "Succeeded". Its state stays
    ///     <see cref="JobState.Ok" />: a skipped step is not a failure for what follows (schedule, notification, resume).
    /// </summary>
    public static bool OnlyPassed(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.State == JobState.Ok && job.Succeeded == 0 && Passed(job) > 0;
    }

    /// <summary>Same sentence for a line of the job list (never "3 / 3 · 1 failure" when the window says "1 failed · 2 not started").</summary>
    public static string? StepsOutcome(JobSummaryDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return StepsOutcome(job.IsFinished, job.FailedCount, job.SkippedCount, job.PassedCount, job.InterruptedCount);
    }

    private static string? StepsOutcome(bool finished, int failed, int skipped, int passed, int interrupted)
    {
        if (!finished)
            return null;
        var parts = new List<string>();
        if (failed > 0)
            parts.Add($"{failed.ToString(CultureInfo.CurrentCulture)} {Entities.Localization.Text.T("en échec")}");
        if (interrupted > 0)
            parts.Add(Words.N(interrupted, Entities.Localization.Text.T("interrompue"), Entities.Localization.Text.T("interrompues")));
        if (skipped > 0)
            parts.Add(Words.N(skipped, Entities.Localization.Text.T("non lancée"), Entities.Localization.Text.T("non lancées")));
        if (passed > 0)
            parts.Add(Words.N(passed, Entities.Localization.Text.T("passée"), Entities.Localization.Text.T("passées")));
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    ///     The title of a maintenance operation ("Maintenance of pve1: …", "Drain pve1", "Bring the VMs back to pve1") names this node
    ///     in full: "pve1" does not match "pve10" nor "pve1-bis".
    /// </summary>
    public static bool NamesNode(string? title, string node)
    {
        if (string.IsNullOrEmpty(title) || string.IsNullOrWhiteSpace(node))
            return false;
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.';
        for (var at = title.IndexOf(node, StringComparison.OrdinalIgnoreCase); at >= 0; at = title.IndexOf(node, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + node.Length;
            // A period at the end of a sentence ("pve1.") does not extend the name.
            var endsName = end >= title.Length || !Part(title[end]) || (title[end] == '.' && (end + 1 >= title.Length || !Part(title[end + 1])));
            if ((at == 0 || !Part(title[at - 1])) && endsName)
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Last finished pass of the same operation (same tool, datacenter and <b>target</b>) started before <paramref name="job" />;
    ///     null if there is none. The target is <see cref="TargetKey" />; without it (job without a step), the title. A schedule is also
    ///     recognized by its name: another one may do the same thing on the same VMs. <paramref name="history" />:
    ///     the history, in any order.
    /// </summary>
    public static JobSummaryDto? PreviousRun(JobDto job, IEnumerable<JobSummaryDto> history)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(history);
        var key = TargetKey(job);
        return history
            .Where(h => h.Id != job.Id && h.IsFinished && h.StartedAt < job.StartedAt && h.Tool == job.Tool && h.DatacenterId == job.DatacenterId
                        && (job.Tool != ToolIds.ActionPlanner || string.Equals(h.Title, job.Title, StringComparison.OrdinalIgnoreCase))
                        && (key is not null && h.TargetKey is not null
                            ? key == h.TargetKey
                            : key is null && h.TargetKey is null && string.Equals(h.Title, job.Title, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(h => h.StartedAt)
            .FirstOrDefault();
    }

    /// <summary>
    ///     Duration of a job or of a step, up to <paramref name="now" /> if it is still running: "42 s", "3 min 05 s", "2 h 07 min";
    ///     "—" if it has not started.
    /// </summary>
    public static string Elapsed(DateTimeOffset? started, DateTimeOffset? ended, DateTimeOffset now)
    {
        if (started is not { } start)
            return "—";
        return Durations.Format((ended ?? now) - start);
    }

    /// <summary>
    ///     Task whose log gives the progress of the step: the real migration started by HA (<see cref="JobStepDto.ProgressUpid" />)
    ///     when the step only requested it (hamigrate), otherwise its own task; null if the step has not started a task.
    /// </summary>
    public static TaskDto? StepProgressTask(JobDto job, JobStepDto step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return string.IsNullOrWhiteSpace(step.ProgressUpid) ? StepTask(job, step) : StepTask(job, step with { Upid = step.ProgressUpid });
    }

    /// <summary>
    ///     Proxmox task of a step, to open its log and lead to its target: node, type, target and user read in the UPID
    ///     ("UPID:{node}:{pid}:{pstart}:{start}:{type}:{target}:{user}:", one more field before the start for a PBS); null if
    ///     the step has not started a task.
    /// </summary>
    public static TaskDto? StepTask(JobDto job, JobStepDto step)
    {
        if (string.IsNullOrWhiteSpace(step.Upid))
            return null;
        var parts = step.Upid.Split(':');
        var proxmox = parts.Length > 2 && parts[0] == "UPID";
        // PVE: 8 fields then the final ":"; PBS: one more task identifier before the start.
        var typeAt = !proxmox ? -1 : parts.Length >= 10 ? 6 : parts.Length >= 9 ? 5 : -1;
        return new TaskDto
        {
            Upid = step.Upid,
            DatacenterId = job.DatacenterId,
            DatacenterName = job.DatacenterName,
            Node = proxmox ? parts[1] : "",
            Type = typeAt > 0 ? parts[typeAt] : "",
            TargetId = typeAt > 0 && parts[typeAt + 1].Length > 0 ? parts[typeAt + 1] : null,
            ProxmoxUser = typeAt > 0 ? parts[typeAt + 2] : "",
            Description = step.Label,
            RequestedBy = job.RequestedBy,
            StartedAt = step.StartedAt ?? job.StartedAt,
            EndedAt = step.EndedAt,
            State = step.State switch
            {
                JobState.Pending or JobState.Running => TaskState.Running,
                JobState.Ok => TaskState.Ok,
                JobState.Warning => TaskState.Warning,
                _ => TaskState.Error
            },
            ExitStatus = step.Message
        };
    }

    /// <summary>
    ///     Title of the "Maintenance finished or paused" notification of a job: waiting for a decision, or finished (final state); null
    ///     for another tool or a job that is still running.
    /// </summary>
    public static string? MaintenanceNotice(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool != ToolIds.Maintenance)
            return null;
        var text = job.State switch
        {
            JobState.Waiting => Messages.Notif_Maintenance_Waiting,
            JobState.Ok when OnlyPassed(job) => Messages.Notif_Maintenance_Passed,
            JobState.Ok => Messages.Notif_Maintenance_Ok,
            JobState.Warning => Messages.Notif_Maintenance_Warning,
            JobState.Error => Messages.Notif_Maintenance_Error,
            JobState.Cancelled or JobState.Interrupted => Messages.Notif_Maintenance_Stopped,
            _ => null
        };
        return text is null ? null : string.Format(CultureInfo.CurrentCulture, text, job.Title);
    }
}
