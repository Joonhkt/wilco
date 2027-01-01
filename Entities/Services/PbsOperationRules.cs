using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Operations on the groups and snapshots of a PBS datastore: what must be retyped, what prevents an operation on a
///     group, the job labels. Shared by the window (before) and the API (which checks again).
/// </summary>
public static class PbsOperationRules
{
    /// <summary>"vm/101".</summary>
    public static string Label(string backupType, string backupId) => $"{backupType}/{backupId}";

    public static string Label(PbsGroupRef group) => Label(group.BackupType, group.BackupId);

    /// <summary>To retype in order to delete: the group ("vm/101") if it is alone, otherwise the number of groups.</summary>
    public static string Expected(IReadOnlyList<PbsGroupRef> groups) =>
        groups.Count == 1 ? Label(groups[0]) : groups.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    ///     What prevents the operation on this group, null otherwise: deleting a group with protected backups (PBS would refuse), giving the
    ///     expected owner to a group that has no inconsistent owner (nothing to fix) or that may be another VM's.
    /// </summary>
    public static string? Refusal(PbsGroupAction action, PbsGroupDto group) => action switch
    {
        PbsGroupAction.Delete when group.ProtectedCount > 0 =>
            string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Delete_Protected, Label(group.BackupType, group.BackupId), group.ProtectedCount),
        PbsGroupAction.ChangeOwner when group.OwnerAlert is null =>
            string.Format(CultureInfo.CurrentCulture, Messages.PbsOps_OwnerAlreadyRight, Label(group.BackupType, group.BackupId)),
        PbsGroupAction.ChangeOwner when group.OwnerAlert.Contested is { } contested => contested,
        PbsGroupAction.Unprotect when group.ProtectedCount == 0 && group.SnapshotsRead =>
            string.Format(CultureInfo.CurrentCulture, Messages.PbsOps_NothingProtected, Label(group.BackupType, group.BackupId)),
        _ => null
    };

    /// <summary>Groups that keep at least one protected backup: those that "Delete" leaves out, and that "Unprotect" releases.</summary>
    public static IReadOnlyList<PbsGroupDto> ProtectedGroups(IEnumerable<PbsGroupDto> groups) => [.. groups.Where(g => g.ProtectedCount > 0)];

    /// <summary>Name of the operation, in the title of the job and of the window ("Verify 3 groups", "Delete vm/101").</summary>
    public static string Title(PbsGroupAction action, IReadOnlyList<PbsGroupRef> groups)
    {
        var what = groups.Count == 1 ? Label(groups[0]) : string.Format(CultureInfo.CurrentCulture, Messages.PbsOps_Groups, groups.Count);
        return string.Format(CultureInfo.CurrentCulture, Verb(action), what);
    }

    /// <summary>Label of a job step, for a group.</summary>
    public static string Step(PbsGroupAction action, PbsGroupRef group) => string.Format(CultureInfo.CurrentCulture, Verb(action), Label(group));

    private static string Verb(PbsGroupAction action) => action switch
    {
        PbsGroupAction.Delete => Messages.PbsOps_Delete,
        PbsGroupAction.Verify => Messages.PbsOps_Verify,
        PbsGroupAction.ChangeOwner => Messages.PbsOps_ChangeOwner,
        PbsGroupAction.Protect => Messages.PbsOps_Protect,
        PbsGroupAction.Prune => Messages.PbsOps_Prune,
        _ => Messages.PbsOps_Unprotect
    };

    /// <summary>
    ///     Retention that applies to the group: the active prune job of the datastore at the closest namespace (its own, otherwise a parent,
    ///     otherwise the root) and deep enough to reach it; null if there is none (nothing to apply: refusal).
    /// </summary>
    public static PbsRetention? RetentionFor(IEnumerable<PbsRetention> jobs, string store, string? ns)
    {
        var path = (ns ?? "").Trim('/');
        return jobs.Where(j => Covers(j.Store, j.Ns, j.MaxDepth, j.Disabled, j.KeepsSomething, store, path))
            .OrderByDescending(j => j.Ns.Length)
            .FirstOrDefault();
    }

    /// <summary>An active prune job, with a "keep" rule, of the datastore, at this namespace or above, deep enough to reach it.</summary>
    private static bool Covers(string? jobStore, string? jobNs, int? maxDepth, bool disabled, bool keepsSomething, string store, string path)
    {
        var ns = (jobNs ?? "").Trim('/');
        return jobStore == store && !disabled && keepsSomething
               && (ns.Length == 0 || path == ns || path.StartsWith(ns + "/", StringComparison.Ordinal))
               && (maxDepth is not { } depth || PbsContentRules.Depth(path) - PbsContentRules.Depth(ns) <= depth);
    }

    /// <summary>
    ///     "Prune" of groups: a group that no prune job covers is left out in the window, like a protected group
    ///     on deletion, instead of getting the whole batch refused; same rule as the API (<see cref="RetentionFor" />: active job, depth,
    ///     "keep" rule); null: covered, or jobs unreadable (the API decides).
    /// </summary>
    public static string? PruneRefusal(PbsGroupDto group, string store, IReadOnlyList<PbsJobDto>? jobs)
    {
        if (jobs is null)
            return null;
        var path = group.Namespace.Trim('/');
        var covered = jobs.Any(j => j.Type == "prune" && Covers(j.Store, j.Namespace, j.MaxDepth, j.Disabled, j.KeepsSomething, store, path));
        return covered
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.PbsOps_NoRetention, Label(group.BackupType, group.BackupId),
                path.Length == 0 ? store : $"{store}/{path}");
    }

    /// <summary>Prune jobs that "Prune" launches on this datastore: its active jobs, never a job disabled in PBS.</summary>
    public static IReadOnlyList<string> PruneJobs(IEnumerable<PbsJobDto> jobs, string store) =>
        [.. jobs.Where(j => j is { Type: "prune", Disabled: false } && j.Store == store).Select(j => j.Id)];

    /// <summary>keep-* parameters of the pruning of a group (POST admin/datastore/{store}/prune), only those of the job.</summary>
    public static IReadOnlyDictionary<string, string?> KeepQuery(PbsRetention retention) =>
        new Dictionary<string, string?>
            {
                ["keep-last"] = Text(retention.KeepLast), ["keep-hourly"] = Text(retention.KeepHourly), ["keep-daily"] = Text(retention.KeepDaily),
                ["keep-weekly"] = Text(retention.KeepWeekly), ["keep-monthly"] = Text(retention.KeepMonthly), ["keep-yearly"] = Text(retention.KeepYearly)
            }
            .Where(p => p.Value is not null)
            .ToDictionary(p => p.Key, p => p.Value);

    private static string? Text(int? keep) => keep is > 0 ? keep.Value.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>
    ///     Cumulated size of the backups of the groups (before deduplication: the space actually freed is only known after the GC), null if
    ///     none is read.
    /// </summary>
    public static long? TotalSize(IEnumerable<PbsGroupDto> groups)
    {
        var sizes = groups.Select(g => g.TotalSize ?? g.LastSize).OfType<long>().ToList();
        return sizes.Count == 0 ? null : sizes.Sum();
    }

    /// <summary>Snapshot in PBS format ("vm/101/2026-10-16T12:30:05Z"), for the log.</summary>
    public static string SnapshotLabel(string backupType, string backupId, DateTimeOffset time) =>
        $"{Label(backupType, backupId)}/{time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}";
}
