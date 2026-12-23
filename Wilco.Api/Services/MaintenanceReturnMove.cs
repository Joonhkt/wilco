using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Return of a VM started in the middle of a step ("Bring back anyway", return "as before", VM that did not fit): the migration is
///     followed to its end, and the VM is only noted as "returned" if its task did not fail.
/// </summary>
internal static class MaintenanceReturnMove
{
    /// <summary>Starts the migration step and follows its task; returns the failed task (the return note stays open), otherwise <c>null</c>
    /// (returned).</summary>
    public static async Task<TaskDto?> RunAsync(JobStep step, ITaskTracker tracker, JobStepContext context, CancellationToken ct)
    {
        var upid = await step.Run!(context, ct);
        var task = upid is null ? null : await tracker.WaitAsync(upid, ct);
        if (!GuestMoveRules.RetryMoved(task?.State))
            return task;
        if (step.OnSuccess is not null)
            await step.OnSuccess(ct);
        return null;
    }
}
