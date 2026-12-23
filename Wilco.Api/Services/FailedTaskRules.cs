using Wilco.Api.Proxmox;
using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>Failed tasks of the Health item: the live read (/cluster/tasks) completed by the archive, without duplicates.</summary>
internal static class FailedTaskRules
{
    /// <summary>
    ///     Proxmox tasks that ended in error after <paramref name="since" /> (Unix seconds): those of /cluster/tasks, then those of the archive
    ///     that the live read no longer carries (same UPID: only once). wilco's own tasks ("LOCAL: ") are not among them.
    /// </summary>
    public static List<PveTaskListItem> Failed(IEnumerable<PveTaskListItem> live, IEnumerable<TaskDto> archived, long since)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(archived);
        var failed = live.Where(t => t.EndTime > since && !string.IsNullOrEmpty(t.Status) && TaskStateMapper.From("stopped", t.Status) == TaskState.Error)
            .ToList();
        var known = failed.Where(t => t.Upid is not null).Select(t => t.Upid!).ToHashSet(StringComparer.Ordinal);
        failed.AddRange(archived
            .Where(t => t is { State: TaskState.Error, EndedAt: { } end, IsLocal: false } && end.ToUnixTimeSeconds() > since && known.Add(t.Upid))
            .Select(t => new PveTaskListItem
            {
                Upid = t.Upid, Node = t.Node, Type = t.Type, Id = t.TargetId, User = t.ProxmoxUser, StartTime = t.StartedAt.ToUnixTimeSeconds(),
                EndTime = t.EndedAt!.Value.ToUnixTimeSeconds(), Status = t.ExitStatus ?? "ERROR"
            }));
        return failed;
    }
}
