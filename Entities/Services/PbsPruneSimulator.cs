using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     A backup of a group, as pruning sees it: group, time (Unix seconds), size, protection, and finished or not (without
///     a manifest, PBS lists it without size: backup in progress or interrupted).
/// </summary>
public sealed record PbsPruneSnapshot(string Namespace, string BackupType, string BackupId, long Time, long Size, bool Protected, bool Finished = true,
    string? Comment = null);

/// <summary>
///     Pure core of the "Prune" simulation: what the active prune jobs of a datastore would remove, group by group, with
///     the PBS algorithm (keep-last, then hour, day, ISO week, month, year; the most recent of each period is kept, a
///     protected backup is never removed, no "keep" rule: everything is kept; an unfinished one enters no period: the most
///     recent is kept if no finished one is more recent, the others removed), and the estimated space recovered after cleanup.
/// </summary>
public static class PbsPruneSimulator
{
    /// <summary>
    ///     Simulation on a datastore: each active job applies to the groups of the namespaces it covers (namespace, depth), in
    ///     order, to what the previous jobs left ("Prune" launches them one after the other). Estimated space: removed size divided by the deduplication of the datastore (1 if unknown).
    /// </summary>
    public static PbsPruneSimulationDto Simulate(IEnumerable<PbsPruneSnapshot> snapshots, IReadOnlyList<PbsRetention> jobs, string store,
        double? dedupFactor, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(jobs);
        var active = jobs.Where(j => j.Store == store && !j.Disabled && j.KeepsSomething).ToList();
        var removed = new HashSet<PbsPruneSnapshot>();
        var groups = new List<PbsPruneGroupDto>();
        foreach (var group in snapshots.GroupBy(s => (s.Namespace, s.BackupType, s.BackupId)))
        {
            var list = group.OrderByDescending(s => s.Time).ToList();
            var mine = new HashSet<PbsPruneSnapshot>();
            foreach (var job in active.Where(j => Covers(j, group.Key.Namespace)))
                mine.UnionWith(Removed([.. list.Where(s => !mine.Contains(s))], job, zone));
            if (mine.Count == 0)
                continue;
            removed.UnionWith(mine);
            // "Show the list": what pruning removes from this group, and its protected ones, kept.
            groups.Add(new PbsPruneGroupDto
            {
                Namespace = group.Key.Namespace, BackupType = group.Key.BackupType, BackupId = group.Key.BackupId,
                Name = list.Select(s => s.Comment).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim(),
                Removed = [.. mine.Select(s => s.Time).OrderByDescending(t => t)], RemovedSize = mine.Sum(s => s.Size),
                ProtectedKept = list.Count(s => s.Protected)
            });
        }

        var size = removed.Sum(s => s.Size);
        var factor = dedupFactor is > 1 ? dedupFactor.Value : 1;
        return new PbsPruneSimulationDto
        {
            Retentions = active, RemovedCount = removed.Count, GroupCount = groups.Count, RemovedSize = size, EstimatedFreed = (long)(size / factor),
            Groups = [.. groups.OrderBy(g => g.Namespace, StringComparer.Ordinal).ThenBy(g => g.BackupType, StringComparer.Ordinal).ThenBy(g => g.BackupId.Length)
                .ThenBy(g => g.BackupId, StringComparer.Ordinal)]
        };
    }

    /// <summary>Backups of a group that retention removes (PBS algorithm, compute_prune_info).</summary>
    public static IReadOnlyList<PbsPruneSnapshot> Removed(IReadOnlyList<PbsPruneSnapshot> group, PbsRetention retention, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(zone);
        if (!retention.KeepsSomething)
            return [];
        var list = group.OrderByDescending(s => s.Time).ToList();
        var marks = new Dictionary<PbsPruneSnapshot, bool>();
        // PBS (remove_incomplete_snapshots): the most recent one, if unfinished, is kept outside the periods; the other unfinished ones
        // are removed (unless protected); only the finished ones enter the "keep" rules.
        var partial = list is [{ Finished: false } newest, ..] ? newest : null;
        var unfinished = list.Where(s => s is { Finished: false, Protected: false } && s != partial).ToList();
        list = [.. list.Where(s => s.Finished)];
        Mark(list, marks, retention.KeepLast, s => s.Time.ToString(CultureInfo.InvariantCulture));
        Mark(list, marks, retention.KeepHourly, s => Local(s, zone).ToString("yyyy-MM-dd HH", CultureInfo.InvariantCulture));
        Mark(list, marks, retention.KeepDaily, s => Local(s, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Mark(list, marks, retention.KeepWeekly, s => Week(Local(s, zone)));
        Mark(list, marks, retention.KeepMonthly, s => Local(s, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture));
        Mark(list, marks, retention.KeepYearly, s => Local(s, zone).ToString("yyyy", CultureInfo.InvariantCulture));
        return [.. list.Where(s => !s.Protected && !(marks.TryGetValue(s, out var keep) && keep)), .. unfinished];
    }

    /// <summary>Job that covers this namespace: its own or a parent (the root covers everything), within its depth.</summary>
    public static bool Covers(PbsRetention job, string? ns)
    {
        ArgumentNullException.ThrowIfNull(job);
        var path = (ns ?? "").Trim('/');
        var root = job.Ns.Trim('/');
        if (root.Length > 0 && path != root && !path.StartsWith(root + "/", StringComparison.Ordinal))
            return false;
        return job.MaxDepth is not { } depth || PbsContentRules.Depth(path) - PbsContentRules.Depth(root) <= depth;
    }

    // A PBS selection: the periods already kept by a previous rule count; the most recent of each new period is
    // kept as long as there is room left, the others of the same period are removed; a protected one is never marked.
    private static void Mark(List<PbsPruneSnapshot> list, Dictionary<PbsPruneSnapshot, bool> marks, int? keep, Func<PbsPruneSnapshot, string> period)
    {
        if (keep is not > 0)
            return;
        var already = list.Where(s => marks.TryGetValue(s, out var k) && k).Select(period).ToHashSet(StringComparer.Ordinal);
        var included = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in list)
        {
            if (marks.ContainsKey(s) || s.Protected)
                continue;
            var id = period(s);
            if (already.Contains(id))
                continue;
            if (!included.Contains(id))
            {
                if (included.Count >= keep.Value)
                    break;
                included.Add(id);
                marks[s] = true;
            }
            else
                marks[s] = false;
        }
    }

    private static DateTime Local(PbsPruneSnapshot s, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(s.Time), zone).DateTime;

    private static string Week(DateTime day) =>
        $"{ISOWeek.GetYear(day).ToString(CultureInfo.InvariantCulture)}-{ISOWeek.GetWeekOfYear(day).ToString("00", CultureInfo.InvariantCulture)}";
}
