using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Prunes of a PBS datastore that cross each other (two "Prune" in a row, then group deletions, can make
///     a prune fail on "ENOENT"): the running prune of a datastore, and a clear message for this kind of failure.
/// </summary>
public static class PbsPruneRules
{
    /// <summary>Running prune on this datastore ("prunejob" prune job or "prune" pruning of a group), the oldest one; null otherwise.</summary>
    public static TaskDto? RunningPrune(IEnumerable<TaskDto> tasks, string store)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return tasks.Where(t => t.State == TaskState.Running && t.Type is "prunejob" or "prune" && OnStore(t.TargetId, store))
            .MinBy(t => t.StartedAt);
    }

    /// <summary>
    ///     Read still open on this backup (running PBS "reader" task: "Browse files", a restore): PBS
    ///     then refuses to delete it with a raw "Bad Request". worker_id: "store:vm/108/6AEC6E23", or
    ///     "store:ns:vm/108/6AEC6E23" in a namespace (backup time in hexadecimal); null otherwise.
    /// </summary>
    public static TaskDto? OpenReader(IEnumerable<TaskDto> tasks, string store, string? ns, string backupType, string backupId, long backupTime)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var snapshot = string.Create(CultureInfo.InvariantCulture, $"{backupType}/{backupId}/{backupTime:X8}");
        // Exact equality on "store:ns:snapshot": the namespace "a" is neither "ab" nor "x/a".
        var wanted = string.IsNullOrEmpty(ns) ? $"{store}:{snapshot}" : $"{store}:{ns}:{snapshot}";
        return tasks.Where(t => t is { State: TaskState.Running, Type: "reader", TargetId: { } id } && string.Equals(id, wanted, StringComparison.OrdinalIgnoreCase))
            .MaxBy(t => t.StartedAt);
    }

    /// <summary>Minutes to wait before Proxmox closes a read opened at <paramref name="openedAt" /> (at least 1).</summary>
    public static int ReaderWaitMinutes(DateTimeOffset openedAt, DateTimeOffset now, int idleMinutes) =>
        Math.Max(1, (int)Math.Ceiling(idleMinutes - (now - openedAt).TotalMinutes));

    /// <summary>Readable cause of a failed prune: "ENOENT" means a file disappeared while it was running; null otherwise.</summary>
    public static string? Explain(string? type, string? reason) =>
        type is "prunejob" or "prune" && reason?.Contains("ENOENT", StringComparison.Ordinal) == true ? Messages.PbsOps_PruneVanished : null;

    // worker_id: "backups", "backups:s-1a2b…" (job), "backups:ns:vm/100" (group).
    private static bool OnStore(string? workerId, string store) =>
        workerId is not null && (workerId == store || workerId.StartsWith(store + ":", StringComparison.Ordinal));
}
