using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Who launched the tasks that wilco no longer follows (restart of the API), read again in the audit: the same answer on every page.</summary>
internal static class TaskLaunches
{
    /// <summary>
    ///     Tasks without a known requester: the person who launched them (not "wilco@pve"), their number, their target and, for a power action, their
    ///     label. Two datacenters may return the same UPID: the task is known by its datacenter too. Audit unreadable: the tasks as they are.
    /// </summary>
    public static async Task<IReadOnlyList<TaskDto>> ReadAsync(IAuditRepository auditLog, IReadOnlyList<TaskDto> tasks, ILogger logger, CancellationToken ct)
    {
        var missing = tasks.Where(t => t.RequestedBy is null).Select(t => t.Upid).ToList();
        if (missing.Count == 0)
            return tasks;
        try
        {
            var launches = await auditLog.FindLaunchesByUpidsAsync(missing, ct);
            tasks =
            [
                .. tasks.Select(t => t.RequestedBy is null && launches.TryGetValue(t.Upid, out var e) && (e.DatacenterId is null || e.DatacenterId == t.DatacenterId)
                    ? TaskDisplay.Launched(t, e)
                    : t)
            ];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Auteurs des tâches non relus dans l'audit");
        }

        return TaskDisplay.WithRebootStarts(tasks);
    }
}
