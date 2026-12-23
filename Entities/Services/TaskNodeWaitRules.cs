using Entities.Models;

namespace Entities.Services;

/// <summary>Failed reading of the status of a tracked task, according to the returned error.</summary>
public enum TaskReadFailure
{
    /// <summary>Node (or datacenter) not answering: timeout, connection refused, node powered off (Proxmox 595 / 596).</summary>
    NodeUnreachable,

    /// <summary>The node answers, but does not know the task ("no such task").</summary>
    TaskMissing,

    /// <summary>Any other error (unexpected response, permissions).</summary>
    Other
}

/// <summary>What happens to the tracking of a task after a failed reading.</summary>
public enum TaskFollowUpAction
{
    /// <summary>Read again on the next round, without showing anything (isolated failure).</summary>
    KeepTrying,

    /// <summary>Waiting for the node, in yellow on the job step, until it returns or the deadline.</summary>
    WaitNode,

    /// <summary>Deadline passed (or too many failures): failed, outcome unknown, can be retried.</summary>
    Lost,

    /// <summary>Task not found on a node that answers: failed, outcome unknown, can be retried.</summary>
    Missing
}

/// <summary>
///     Task whose node goes down during the tracking: the tracking waits for its return, in yellow, at most "Waiting operation:
///     maximum duration", then reads the task again by its UPID; beyond that, or if the task is not found, the step ends as failed and offers
///     "Retry the task".
/// </summary>
public static class TaskNodeWaitRules
{
    /// <summary>Reading error: silent node, task not found, or something else.</summary>
    /// <param name="unreachable">Proxmox not reached (timeout, connection refused, TLS): "proxmox injoignable" code of the application.</param>
    /// <param name="proxmoxStatus">HTTP code returned by Proxmox (null if it was not reached).</param>
    /// <param name="message">Error message.</param>
    /// <param name="details">Technical details (response body).</param>
    public static TaskReadFailure Classify(bool unreachable, int? proxmoxStatus, string? message, string? details)
    {
        if (Says(message, "no such task") || Says(details, "no such task"))
            return TaskReadFailure.TaskMissing;
        // 595 / 596: the entry node did not reach the task's node (powered off, rebooting, network down).
        if (unreachable || proxmoxStatus is 595 or 596 or 502 or 503 or 504)
            return TaskReadFailure.NodeUnreachable;
        return TaskReadFailure.Other;
    }

    /// <summary>What happens to the tracking after a failed reading.</summary>
    /// <param name="failure">Nature of the failure.</param>
    /// <param name="failures">Failures in a row, this one included.</param>
    /// <param name="maxFailures">"taches.suivi.echecs" threshold (errors other than a silent node).</param>
    /// <param name="waitingSince">Start of the wait for the node (first failure in a row).</param>
    /// <param name="now">Now.</param>
    /// <param name="maxWait">"Waiting operation: maximum duration".</param>
    public static TaskFollowUpAction Decide(TaskReadFailure failure, int failures, int maxFailures, DateTimeOffset waitingSince, DateTimeOffset now,
        TimeSpan maxWait) => failure switch
    {
        TaskReadFailure.TaskMissing => TaskFollowUpAction.Missing,
        TaskReadFailure.NodeUnreachable => now - waitingSince >= maxWait ? TaskFollowUpAction.Lost : TaskFollowUpAction.WaitNode,
        _ => failures < maxFailures ? TaskFollowUpAction.KeepTrying : TaskFollowUpAction.Lost
    };

    /// <summary>Task read again when its node returns and cut off by its shutdown ("unexpected status": its process died with it).</summary>
    public static bool DiedWithNode(TaskState state, string? exitStatus) => state == TaskState.Error && Says(exitStatus, "unexpected status");

    /// <summary>"Retry the task": step with the lost task, job finished or suspended on the subtask of this step.</summary>
    public static bool CanRetry(JobDto job, JobStepDto step) =>
        step is { CanRetry: true, State: JobState.Error }
        && (job.IsFinished || job.Phases.Any(p => p.Index == step.Phase && p.AwaitingDecision));

    private static bool Says(string? text, string what) => text?.Contains(what, StringComparison.OrdinalIgnoreCase) == true;
}
