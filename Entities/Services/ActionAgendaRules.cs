using Entities.Models;

namespace Entities.Services;

/// <summary>A run of a schedule in the agenda: its key, its datacenter, its time, its duration and what it affects (<see cref="ActionAgendaRules.Targets" />).</summary>
public sealed record ActionAgendaBlock(string Key, string DatacenterId, DateTimeOffset Start, int Minutes, IReadOnlySet<string> Targets)
{
    public DateTimeOffset End => Start.AddMinutes(Math.Max(1, Minutes));
}

/// <summary>A scheduled backup cross-checked with the action agenda: its datacenter, the job and its estimated duration (minutes).</summary>
public sealed record ActionAgendaBackup(string DatacenterId, BackupJobDto Job, int Minutes);

/// <summary>Overlaps of the week: the runs (index) in orange, the pairs between schedules and those with a backup.</summary>
public sealed record ActionAgendaOverlaps(IReadOnlySet<int> Blocks, int TargetPairs, int BackupPairs);

/// <summary>
///     Agenda of the action scheduler, like the one for backups (pure core, tested): dragging a block shifts the schedule
///     (once: this run; repeated: all its runs), duration of a block from the latest runs, overlaps on the same node or
///     the same VM, and with a backup of the same VMs or nodes.
/// </summary>
public static class ActionAgendaRules
{
    private const int Day = 24 * 60;

    /// <summary>The whole target of the datacenter (cluster, datacenter): affects each VM and each node.</summary>
    private const string Whole = "dc";

    /// <summary>
    ///     Schedule time after a drag from <paramref name="fromMinute" /> to <paramref name="toMinute" /> (minutes since the start of the row).
    ///     Once: the date-time shifted by as much (local time of <paramref name="zone" />); repeated: new time, and the days (week)
    ///     or the day of the month shifted if the block goes past midnight. Null if nothing moves or if the schedule time is incomplete.
    /// </summary>
    public static ActionScheduleWhen? Move(ActionScheduleWhen when, int fromMinute, int toMinute, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(when);
        ArgumentNullException.ThrowIfNull(zone);
        var delta = toMinute - fromMinute;
        if (delta == 0)
            return null;
        if (when.Repeat == ActionRepeat.Once)
        {
            if (when.RunAt is not { } at)
                return null;
            var local = TimeZoneInfo.ConvertTime(at, zone).DateTime.AddMinutes(delta);
            return when with { RunAt = new DateTimeOffset(local, zone.GetUtcOffset(local)) };
        }

        if (when.Time is not { } time)
            return null;
        var total = (time.Hour * 60) + time.Minute + delta;
        var days = (int)Math.Floor(total / (double)Day);
        var clock = new TimeOnly(Mod(total, Day) / 60, Mod(total, Day) % 60);
        return when.Repeat switch
        {
            ActionRepeat.Weekly => when with { Time = clock, Days = [.. when.Days.Select(d => (DayOfWeek)Mod((int)d + days, 7))] },
            ActionRepeat.Monthly => when with { Time = clock, DayOfMonth = when.DayOfMonth is { } dom ? Mod(dom - 1 + days, 31) + 1 : null },
            _ => when with { Time = clock }
        };
    }

    /// <summary>Duration from the latest finished runs (minutes): rounded average and the longest; nothing without a known run.</summary>
    public static (int? Mean, int? Longest) Estimate(IEnumerable<int> minutes)
    {
        ArgumentNullException.ThrowIfNull(minutes);
        var known = minutes.Where(m => m >= 0).ToList();
        return known.Count == 0 ? (null, null) : (Math.Max(1, (int)Math.Round(known.Average(), MidpointRounding.AwayFromZero)), Math.Max(1, known.Max()));
    }

    /// <summary>What a schedule affects: "vm:101", "node:pve1", "pbs:id", "docker:id", or the whole datacenter (cluster, datacenter).</summary>
    public static IReadOnlySet<string> Targets(PlanTargetKind kind, IEnumerable<int> vmIds, IEnumerable<string> nodeNames, string? targetId)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(nodeNames);
        return kind switch
        {
            PlanTargetKind.Vm => vmIds.Select(id => $"vm:{id}").ToHashSet(StringComparer.Ordinal),
            PlanTargetKind.Node => nodeNames.Select(n => $"node:{n}").ToHashSet(StringComparer.Ordinal),
            PlanTargetKind.Pbs => new HashSet<string>([$"pbs:{targetId}"], StringComparer.Ordinal),
            PlanTargetKind.Docker => new HashSet<string>([$"docker:{targetId}"], StringComparer.Ordinal),
            _ => new HashSet<string>([Whole], StringComparer.Ordinal)
        };
    }

    /// <summary>
    ///     Overlaps: two different schedules of the same datacenter, at the same time, on the same VM, the same node or the same server
    ///     (cluster and datacenter affect each VM and each node); a schedule during a run of an active backup of the same
    ///     datacenter that covers its VMs (<see cref="MaintenanceBackupRules.Touches" />) or its nodes (backup limited to the node or of all VMs).
    /// </summary>
    public static ActionAgendaOverlaps Overlaps(IReadOnlyList<ActionAgendaBlock> blocks, IReadOnlyList<ActionAgendaBackup> backups, TimeZoneInfo zone, int maxOccurrences = 500)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(backups);
        var marked = new HashSet<int>();
        var targetPairs = 0;
        var backupPairs = 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            var a = blocks[i];
            for (var j = i + 1; j < blocks.Count; j++)
            {
                var b = blocks[j];
                if (a.Key == b.Key || a.DatacenterId != b.DatacenterId || a.Start >= b.End || b.Start >= a.End || !Collide(a.Targets, b.Targets))
                    continue;
                targetPairs++;
                marked.Add(i);
                marked.Add(j);
            }

            foreach (var backup in backups.Where(x => x.Job.Enabled && x.DatacenterId == a.DatacenterId && TouchedBy(x.Job, a.Targets)))
            {
                var length = Math.Max(1, backup.Minutes);
                var runs = BackupPlannerRules.Occurrences(backup.Job.Schedule, a.Start.AddMinutes(-length), a.End, zone, maxOccurrences);
                if (!runs.Any(at => at < a.End && at.AddMinutes(length) > a.Start))
                    continue;
                backupPairs++;
                marked.Add(i);
            }
        }

        return new ActionAgendaOverlaps(marked, targetPairs, backupPairs);
    }

    private static bool Collide(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        static bool Infra(string key) => key.StartsWith("vm:", StringComparison.Ordinal) || key.StartsWith("node:", StringComparison.Ordinal);
        if (a.Contains(Whole))
            return b.Contains(Whole) || b.Any(Infra);
        if (b.Contains(Whole))
            return a.Any(Infra);
        return a.Overlaps(b);
    }

    private static bool TouchedBy(BackupJobDto job, IReadOnlySet<string> targets)
    {
        if (targets.Contains(Whole))
            return true;
        var vms = targets.Where(t => t.StartsWith("vm:", StringComparison.Ordinal))
            .Select(t => int.TryParse(t.AsSpan(3), out var id) ? id : -1).Where(id => id >= 0).Select(id => (id, (string?)null)).ToList();
        if (vms.Count > 0 && MaintenanceBackupRules.Touches(job, vms))
            return true;
        var nodes = targets.Where(t => t.StartsWith("node:", StringComparison.Ordinal)).Select(t => t[5..]).ToList();
        return nodes.Count > 0 && (string.IsNullOrEmpty(job.Node) ? job.Selection == BackupSelection.All : nodes.Contains(job.Node, StringComparer.Ordinal));
    }

    private static int Mod(int value, int modulo) => ((value % modulo) + modulo) % modulo;
}
