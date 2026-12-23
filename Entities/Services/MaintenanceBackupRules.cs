using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Backups and maintenance of a node (pure core, tested). vzdump backs up the local VMs of each node: a backup limited
///     to the node is paused at "Prepare" (a VM being backed up is locked and does not migrate) then resumed at "Check";
///     a backup of the whole cluster is not cut (the other nodes depend on it), it is only announced.
/// </summary>
public static class MaintenanceBackupRules
{
    /// <summary>
    ///     Backups that will run during the maintenance: active, limited to this node or to none, which back up at least one of the
    ///     <paramref name="guests" /> (the node VMs, number and pool), with a run between <paramref name="now" /> and
    ///     <paramref name="now" /> + <paramref name="horizon" />.
    /// </summary>
    public static IReadOnlyList<BackupJobDto> Soon(IEnumerable<BackupJobDto> jobs, IReadOnlyCollection<(int VmId, string? Pool)> guests, string node,
        DateTimeOffset now, TimeSpan horizon, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(guests);
        return
        [
            .. jobs.Where(j => j.Enabled && (string.IsNullOrEmpty(j.Node) || j.Node == node) && Touches(j, guests)
                               && BackupPlannerRules.Occurrences(j.Schedule, now, now + horizon, zone, 1).Count > 0)
        ];
    }

    /// <summary>Active backups, limited to this node or to none, which take at least one of these VMs, whatever their time.</summary>
    public static IReadOnlyList<BackupJobDto> Touching(IEnumerable<BackupJobDto> jobs, IReadOnlyCollection<(int VmId, string? Pool)> guests, string node)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return [.. jobs.Where(j => j.Enabled && (string.IsNullOrEmpty(j.Node) || j.Node == node) && Touches(j, guests))];
    }

    /// <summary>
    ///     Scheduling at <paramref name="at" />: backups that run during the maintenance (from the chosen time to
    ///     + <paramref name="window" />), with their first run, and the first following full hour with none (over 24 h; null: none).
    /// </summary>
    public static (IReadOnlyList<(BackupJobDto Job, DateTimeOffset At)> Overlaps, DateTimeOffset? Free) ScheduleOverlap(IReadOnlyCollection<BackupJobDto> jobs,
        DateTimeOffset at, TimeSpan window, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var overlaps = Overlaps(jobs, at, window, zone);
        if (overlaps.Count == 0)
            return (overlaps, null);
        var next = at.AddMinutes(-at.Minute).AddSeconds(-at.Second);
        for (var hour = 1; hour <= 24; hour++)
            if (Overlaps(jobs, next.AddHours(hour), window, zone).Count == 0)
                return (overlaps, next.AddHours(hour));
        return (overlaps, null);
    }

    private static List<(BackupJobDto Job, DateTimeOffset At)> Overlaps(IEnumerable<BackupJobDto> jobs, DateTimeOffset at, TimeSpan window, TimeZoneInfo zone) =>
    [
        .. jobs.Select(j => (Job: j, Next: BackupPlannerRules.Occurrences(j.Schedule, at, at + window, zone, 1)))
            .Where(x => x.Next.Count > 0).Select(x => (x.Job, x.Next[0]))
    ];

    /// <summary>Does the backup take at least one of these VMs?</summary>
    public static bool Touches(BackupJobDto job, IReadOnlyCollection<(int VmId, string? Pool)> guests)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(guests);
        return job.Selection switch
        {
            BackupSelection.All => guests.Any(g => !job.Excluded.Contains(g.VmId)),
            BackupSelection.VmIds => guests.Any(g => job.VmIds.Contains(g.VmId)),
            BackupSelection.Pool => guests.Any(g => g.Pool is not null && g.Pool == job.Pool),
            _ => false
        };
    }

    /// <summary>
    ///     "Not started" run to discard: its backup was paused for a maintenance at that time (<paramref name="pauses" />:
    ///     backup, start, end or null if not yet resumed).
    /// </summary>
    public static bool Paused(string jobId, DateTimeOffset at, IEnumerable<(string JobId, DateTimeOffset From, DateTimeOffset? To)> pauses)
    {
        ArgumentNullException.ThrowIfNull(pauses);
        return pauses.Any(p => p.JobId == jobId && at >= p.From && (p.To is not { } to || at <= to));
    }
}
