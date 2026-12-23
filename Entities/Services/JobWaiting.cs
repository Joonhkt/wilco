using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>What a job is waiting for, on one line: Bootstrap icon and sentence (My tasks banner, Jobs tab of the Tasks page).</summary>
public sealed record JobWaitingLine(string Icon, string Text);

/// <summary>
///     Wait of a job (pure core, shared by My tasks and the Jobs tab): a manual action, a decision after a failure, or the end
///     of a step wait (VM locked, Ceph to be restored, restore queue: "rank 2 of 3").
/// </summary>
public static class JobWaiting
{
    /// <summary>Ongoing wait of a step (VM locked, restore queue…): in yellow, reason and measurement; null otherwise or job finished.</summary>
    public static JobWatchDto? Watch(JobDto? job) =>
        job is { IsFinished: false } ? job.Steps.FirstOrDefault(s => s is { State: JobState.Running, Watch: not null })?.Watch : null;

    /// <summary>What the job is waiting for; null if it is waiting for nothing.</summary>
    public static JobWaitingLine? Of(JobDto? job)
    {
        if (job is null)
            return null;
        if (JobPhases.WaitingStep(job) is { } manual)
            return new JobWaitingLine("bi-person-raised-hand", Text.T("Action attendue : {0}", manual.Label));
        if (JobPhases.AwaitingDecision(job) is { } decision)
            return new JobWaitingLine("bi-sign-stop", Text.T("« {0} » en échec : décision attendue", decision.Label));
        return Watch(job) is { } watch ? new JobWaitingLine("bi-hourglass-split", Text.T("En attente : {0}, {1}", watch.Reason, watch.Measure)) : null;
    }
}
