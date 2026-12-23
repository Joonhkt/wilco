using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Backup started from the application: the "backup" task that the PBS opens for the VM carries the storage user, not the application's
///     one. Tied to the vzdump task of the same VM that gave rise to it (same author), it is no longer listed among the tasks started
///     outside the application.
/// </summary>
public static class BackupLaunchRules
{
    /// <summary>Tolerated clock difference between the Proxmox node and the PBS server.</summary>
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    /// <summary>The tasks, with the PBS ones tied to the application backup that started them (author carried over; application token otherwise).</summary>
    public static IReadOnlyList<TaskDto> Link(IReadOnlyList<TaskDto> tasks)
    {
        var launches = tasks.Where(t => t.EndpointKind == EndpointKind.Pve && t.Type == "vzdump" && t.TargetId is { Length: > 0 }
                                        && (t.ByApplication || t.RequestedBy is { Length: > 0 })).ToList();
        if (launches.Count == 0)
            return tasks;
        return
        [
            .. tasks.Select(t =>
            {
                if (t.EndpointKind != EndpointKind.Pbs || t.Type != "backup" || t.RequestedBy is not null || t.ByApplication || GuestId(t.TargetId) is not { } id)
                    return t;
                var launch = launches.Where(l => l.TargetId == id && Overlaps(l, t)).OrderByDescending(l => l.StartedAt).FirstOrDefault();
                return launch is null
                    ? t
                    : t with
                    {
                        RequestedBy = launch.RequestedBy, RequestedById = launch.RequestedById, OperationNumber = t.OperationNumber ?? launch.OperationNumber,
                        ByApplication = launch.RequestedBy is null
                    };
            })
        ];
    }

    /// <summary>VM number of a PBS target "store:vm/109" or "ct/109"; null for another target (host, group of another form).</summary>
    private static string? GuestId(string? target)
    {
        var last = target?.Split(':').Last() ?? "";
        var parts = last.Split('/');
        return parts is [("vm" or "ct"), { Length: > 0 } id] && id.All(char.IsAsciiDigit) ? id : null;
    }

    /// <summary>The PBS backup started during the vzdump task (within the clock difference).</summary>
    private static bool Overlaps(TaskDto launch, TaskDto pbs) =>
        pbs.StartedAt >= launch.StartedAt - Skew && (launch.EndedAt is not { } end || pbs.StartedAt <= end + Skew);
}
