using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of Reports › Backups and of the "No backup for more than" block in the Backups tab of a datacenter:
///     VM coverage, grid of the week's runs, volume written per day, late VMs, largest backups. Templates and the VM
///     of a PBS (same name as a declared PBS server) are never counted.
/// </summary>
public static class BackupsReportRules
{
    /// <summary>Days of the grid.</summary>
    public const int WeekDays = 7;

    /// <summary>Maximum length of the written volume curve.</summary>
    public const int VolumeDays = 30;

    /// <summary>Age of the reference copy for the growth of the largest backups.</summary>
    public const int GrowthDays = 30;

    /// <summary>
    ///     Last verification or last cleanup of a datastore: "last night" (less than 24 h ago, between 20:00 and 08:00, in the
    ///     <paramref name="zone" /> time zone), "today", "yesterday", "3 d ago".
    /// </summary>
    public static string Since(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone) => (now - at).TotalHours switch
    {
        < 24 => TimeZoneInfo.ConvertTime(at, zone).Hour is >= 20 or < 8 ? Text.T("cette nuit") : Text.T("aujourd'hui"),
        < 48 => Text.T("hier"),
        _ => Text.T("il y a {0} j", (int)(now - at).TotalDays)
    };

    /// <summary>VM counted: neither a template nor the VM of a PBS.</summary>
    public static bool Counts(GuestSummary guest, IEnumerable<string> pbsNames)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(pbsNames);
        return !guest.IsTemplate && !pbsNames.Contains(guest.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     VM counted in the coverage: neither a template nor the VM of a PBS, and taken by an active scheduled backup or expected in one
    ///     of them; the rule of its page (<see cref="BackupCoverageRules.ForGuest" />): stopped, test or tagged as not backed up, in none,
    ///     it is gray, without alarm, neither "late" nor "not in any scheduled backup".
    /// </summary>
    public static bool Counts(GuestSummary guest, IReadOnlyList<BackupPlannerJobDto> jobs, IEnumerable<string> pbsNames,
        IReadOnlyList<string>? skippedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var names = pbsNames.ToList();
        return Counts(guest, names) && !IsLabo(guest)
               && BackupCoverageRules.ForGuest(guest, [.. jobs.Where(j => j.DatacenterId == guest.DatacenterId).Select(j => j.Job)], names, skippedPrefixes).State
                   is GuestPlanState.Covered or GuestPlanState.Uncovered;
    }

    /// <summary>Lab VM ("labo" tag, like Health): disposable, its environment goes away with it; never counted in the rates nor reported as late.</summary>
    public static bool IsLabo(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.Tags.Any(t => string.Equals(t, BackupPolicy.LaboTag, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Gray group "Lab, not backed up on purpose": all VMs tagged "labo" (except templates and VMs of a PBS), the last copy of
    ///     each (null: never); sorted by name. They count neither in the rates nor in the late VMs.
    /// </summary>
    public static IReadOnlyList<BackupLaboGuestDto> LaboGuests(IEnumerable<GuestSummary> guests, Func<GuestSummary, DateTimeOffset?> lastBackup, IEnumerable<string> pbsNames)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(lastBackup);
        var names = pbsNames.ToList();
        return
        [
            .. guests.Where(g => Counts(g, names) && IsLabo(g))
                .Select(g => new BackupLaboGuestDto
                {
                    DatacenterId = g.DatacenterId, DatacenterName = g.DatacenterName, VmId = g.VmId, Name = g.Name, LastBackup = lastBackup(g)
                })
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.VmId)
        ];
    }

    /// <summary>Owner and end of the environment of each VM in the "Lab" group, matched by (datacenter, VM number): two datacenters can have the same number.</summary>
    public static IReadOnlyList<BackupLaboGuestDto> WithEnvironments(IReadOnlyList<BackupLaboGuestDto> guests, IEnumerable<LaboEnvironmentDto> environments)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(environments);
        var byVm = environments.SelectMany(e => e.Vms.Select(v => (Key: (e.DatacenterId, v.VmId), Environment: e))).GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => g.First().Environment);
        return [.. guests.Select(g => byVm.TryGetValue((g.DatacenterId, g.VmId), out var env) ? g with { Owner = env.OwnerName, ExpiresAt = env.ExpiresAt } : g)];
    }

    /// <summary>Days before the end of a Lab VM's environment (rounded up to the next day: at least 1); null without a known end, zero or negative if it has passed.</summary>
    public static int? LaboDaysLeft(DateTimeOffset? expiresAt, DateTimeOffset now) =>
        expiresAt is { } end ? end <= now ? -(int)Math.Floor((now - end).TotalDays) : (int)Math.Ceiling((end - now).TotalDays) : null;

    /// <summary>
    ///     What the caller sees: the datacenters they can read in full, the PBS datastores if they see all PBS servers; elsewhere, only their VMs
    ///     (<paramref name="readsGuest" />: pool, VM or object group) and their copies; the datacenter's jobs are not
    ///     shown, those that take their VMs count only in the coverage.
    /// </summary>
    public static BackupsReportInput Filter(BackupsReportInput input, Func<string, bool> readsDatacenter, bool readsPbs, Func<GuestSummary, bool>? readsGuest = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(readsDatacenter);
        var whole = input.Datacenters.Where(d => readsDatacenter(d.Id)).ToList();
        var ids = whole.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        var guests = input.Guests.Where(g => ids.Contains(g.DatacenterId) || readsGuest?.Invoke(g) == true).ToList();
        var seen = guests.Select(g => (g.DatacenterId, g.VmId)).ToHashSet();
        var places = guests.Select(g => g.DatacenterId).ToHashSet(StringComparer.Ordinal);
        return input with
        {
            Datacenters = [.. input.Datacenters.Where(d => places.Contains(d.Id) || ids.Contains(d.Id))], Guests = guests,
            Copies = [.. input.Copies.Where(c => seen.Contains((c.DatacenterId, c.VmId)) || ids.Contains(c.DatacenterId))], Jobs = [.. input.Jobs.Where(j => ids.Contains(j.DatacenterId))],
            CoverageJobs = [.. input.Jobs.Where(j => !ids.Contains(j.DatacenterId) && guests.Any(g => g.DatacenterId == j.DatacenterId && BackupCoverageRules.Covers(j.Job, g)))],
            Runs = [.. input.Runs.Where(r => ids.Contains(r.DatacenterId))], Datastores = readsPbs ? input.Datastores : [], PbsJobs = readsPbs ? input.PbsJobs : [],
            UnreadableDatacenters = [.. input.UnreadableDatacenters.Where(ids.Contains)], UnplannedDatacenters = [.. input.UnplannedDatacenters.Where(ids.Contains)],
            UnreadablePbs = readsPbs ? input.UnreadablePbs : []
        };
    }

    /// <summary>
    ///     Outcome of a scheduled run: the one recorded by the run mail (warnings included), otherwise not started, successful,
    ///     warning ("WARNINGS" status) or failed.
    /// </summary>
    public static ReportRunResult Result(BackupRunDto run, IReadOnlyDictionary<string, ReportRunResult> results)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(results);
        if (results.TryGetValue(BackupMailRules.Key(run), out var stored))
            return stored;
        if (run.Missed)
            return ReportRunResult.Missed;
        if (run.Ok)
            return ReportRunResult.Ok;
        return run.Warning || run.Status?.Contains("WARNINGS", StringComparison.OrdinalIgnoreCase) == true ? ReportRunResult.Warning : ReportRunResult.Failed;
    }

    /// <summary>Link from a report tile to one of its cards ("#bkr-late"); the filtered client ("?client=") is kept.</summary>
    public static string TileLink(string anchor, string? client)
    {
        ArgumentException.ThrowIfNullOrEmpty(anchor);
        return string.IsNullOrEmpty(client) ? $"/reports/backups#{anchor}" : $"/reports/backups?client={Uri.EscapeDataString(client)}#{anchor}";
    }

    /// <summary>Grid cell for an outcome.</summary>
    public static BackupDayState State(ReportRunResult result) => result switch
    {
        ReportRunResult.Ok => BackupDayState.Ok,
        ReportRunResult.Warning => BackupDayState.Warning,
        _ => BackupDayState.Failed
    };

    /// <summary>Last copy of each VM, by datacenter and VMID.</summary>
    public static IReadOnlyDictionary<(string DatacenterId, int VmId), BackupCopyDto> Latest(IEnumerable<BackupCopyDto> copies)
    {
        ArgumentNullException.ThrowIfNull(copies);
        var latest = new Dictionary<(string, int), BackupCopyDto>();
        foreach (var copy in copies)
        {
            if (!latest.TryGetValue((copy.DatacenterId, copy.VmId), out var known) || known.At < copy.At)
                latest[(copy.DatacenterId, copy.VmId)] = copy;
        }

        return latest;
    }

    /// <summary>
    ///     VMs without a backup for more than <paramref name="hours" /> hours (never backed up first, then the oldest), with the
    ///     scheduled backup that takes them and its last failure since the last copy (<paramref name="failedAt" />: null without a failure);
    ///     only the VMs counted (<see cref="Counts(GuestSummary, IReadOnlyList{BackupPlannerJobDto}, IEnumerable{string}, IReadOnlyList{string})" />).
    /// </summary>
    public static IReadOnlyList<BackupLateGuestDto> Late(IEnumerable<GuestSummary> guests, Func<GuestSummary, DateTimeOffset?> lastBackup,
        IReadOnlyList<BackupPlannerJobDto> jobs, Func<GuestSummary, BackupPlannerJobDto?, DateTimeOffset?> failedAt, IEnumerable<string> pbsNames,
        DateTimeOffset now, int hours, IReadOnlyList<string>? skippedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(lastBackup);
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(failedAt);
        var names = pbsNames.ToList();
        var limit = now - TimeSpan.FromHours(Math.Max(1, hours));
        return
        [
            .. guests.Where(g => Counts(g, jobs, names, skippedPrefixes)).Select(g => (Guest: g, Last: lastBackup(g)))
                .Where(x => x.Last is not { } at || at < limit)
                .Select(x =>
                {
                    // Taken by several ("all VMs" every week and a list every night): the one that failed for it first, latest
                    // failure; otherwise the first one. A failure of the nightly one is no longer hidden behind the weekly one.
                    var failed = jobs.Where(j => j.DatacenterId == x.Guest.DatacenterId && BackupCoverageRules.Covers(j.Job, x.Guest))
                        .Select(j => (Job: j, At: failedAt(x.Guest, j))).Where(f => f.At is not null).OrderByDescending(f => f.At).FirstOrDefault();
                    var job = failed.Job ?? Covering(x.Guest, jobs);
                    return new BackupLateGuestDto
                    {
                        DatacenterId = x.Guest.DatacenterId, DatacenterName = x.Guest.DatacenterName, VmId = x.Guest.VmId, Name = x.Guest.Name, Pool = x.Guest.Pool,
                        LastBackup = x.Last, Job = job is null ? null : BackupPlannerRules.Name(job.Job), FailedAt = failed.At ?? failedAt(x.Guest, job)
                    };
                })
                .OrderBy(l => l.LastBackup ?? DateTimeOffset.MinValue).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    /// <summary>First active scheduled backup of its datacenter that takes the VM; null: in none.</summary>
    public static BackupPlannerJobDto? Covering(GuestSummary guest, IEnumerable<BackupPlannerJobDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.FirstOrDefault(j => j.DatacenterId == guest.DatacenterId && BackupCoverageRules.Covers(j.Job, guest));
    }

    /// <summary>The <see cref="WeekDays" /> days of the grid, oldest first, today (time in <paramref name="zone" />) last.</summary>
    public static IReadOnlyList<DateOnly> Week(DateTimeOffset now, TimeZoneInfo zone) => Days(now, zone, WeekDays);

    /// <summary>The last <paramref name="count" /> days (time in <paramref name="zone" />), oldest first.</summary>
    public static IReadOnlyList<DateOnly> Days(DateTimeOffset now, TimeZoneInfo zone, int count)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var today = Day(now, zone);
        return [.. Enumerable.Range(0, Math.Max(1, count)).Select(i => today.AddDays(i - Math.Max(1, count) + 1))];
    }

    /// <summary>Day of an instant, at the time in <paramref name="zone" />.</summary>
    public static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    /// <summary>
    ///     Growth of a VM over at most <see cref="GrowthDays" /> days: its last copy compared with the one closest to 30 days ago,
    ///     among copies at least 7 days old, otherwise with the oldest one at least one day old (and its date); null without another copy of known
    ///     size.
    /// </summary>
    public static (double Growth, DateTimeOffset Since)? Growth(IReadOnlyList<BackupCopyDto> copies, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(copies);
        var sized = copies.Where(c => c.Size is > 0).ToList();
        if (sized.Count < 2)
            return null;
        var last = sized.MaxBy(c => c.At)!;
        var target = now.AddDays(-GrowthDays);
        var reference = sized.Where(c => c.At <= now.AddDays(-WeekDays) && c != last).MinBy(c => Math.Abs((c.At - target).TotalHours))
                        ?? sized.Where(c => c.At <= last.At.AddDays(-1)).MinBy(c => c.At);
        return reference is null ? null : ((double)(last.Size!.Value - reference.Size!.Value) / reference.Size.Value, reference.At);
    }

    /// <summary>
    ///     The report: the data already filtered by <see cref="Filter" />, at the given threshold and time. The VMs of a datacenter whose
    ///     scheduled backups could not be read are not counted (there is no telling which are taken): the datacenter is reported as not read.
    /// </summary>
    public static BackupsReportDto Build(BackupsReportInput input, DateTimeOffset now, TimeZoneInfo zone, int noBackupHours, int biggest, int volumeDays)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(zone);
        var unplanned = input.UnplannedDatacenters.ToHashSet(StringComparer.Ordinal);
        var guestNames = input.Guests.GroupBy(g => (g.DatacenterId, g.VmId)).ToDictionary(g => g.Key, g => g.First().Name);
        var owned = BackupProtectionRules.Owned(input.Copies, (dc, vm) => guestNames.GetValueOrDefault((dc, vm)));
        var latest = Latest(owned);
        // Protected only by an archive whose owner is proven; an archive on a shared storage without an owner leaves the VM
        // "to check" (neither protected nor late).
        var latestSure = Latest(owned.Where(c => !c.UncertainOwner));
        var latestUncertain = Latest(owned.Where(c => c.UncertainOwner));
        var runs = input.Runs.Where(r => !r.Manual && (r.Missed || r.End is not null)).Select(r => (Run: r, Result: Result(r, input.Results))).ToList();
        var jobs = input.Jobs.Where(j => j.Job.Enabled).ToList();
        var covering = jobs.Concat(input.CoverageJobs.Where(j => j.Job.Enabled)).ToList();
        var guests = input.Guests.Where(g => !unplanned.Contains(g.DatacenterId) && Counts(g, covering, input.PbsNames, input.SkippedPrefixes)).ToList();
        DateTimeOffset? Last(GuestSummary g) => latestSure.TryGetValue((g.DatacenterId, g.VmId), out var c) ? c.At : null;
        var since = now - TimeSpan.FromHours(noBackupHours);
        var toCheck = guests.Where(g => !g.IsTemplate && !(Last(g) >= since) && latestUncertain.TryGetValue((g.DatacenterId, g.VmId), out var u) && u.At >= since)
            .ToList();

        // Last failed (or not started) run of the backup that takes the VM, since its last copy.
        DateTimeOffset? FailedAt(GuestSummary g, BackupPlannerJobDto? job) => job is null
            ? null
            : runs.Where(r => r.Run.DatacenterId == job.DatacenterId && r.Run.JobId == job.Job.Id && r.Result is not ReportRunResult.Ok
                              && r.Run.ScheduledAt > (Last(g) ?? DateTimeOffset.MinValue))
                .Select(r => (DateTimeOffset?)r.Run.ScheduledAt).Max();

        var late = Late([.. guests.Except(toCheck)], Last, covering, FailedAt, input.PbsNames, now, noBackupHours, input.SkippedPrefixes);
        // One rule, one figure: these apply to the report mail and the Reports home page (BackupProtectionRules).
        // Last failure of all the backups that take it (like Late): the count does not depend on the order of the scheduled backups.
        DateTimeOffset? LastFailure(GuestSummary g) =>
            covering.Where(j => j.DatacenterId == g.DatacenterId && BackupCoverageRules.Covers(j.Job, g)).Select(j => FailedAt(g, j)).Max();
        var protection = BackupProtectionRules.Count(guests.Select(g => new BackupProtectionGuest(g.IsTemplate, Last(g), LastFailure(g))), now, noBackupHours);
        var lateCovered = late.Count(l => l.Job is not null);

        var days = Week(now, zone);
        var names = input.Datacenters.ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        // The runs of the tile are those of the days in the grid (calendar days), not of a rolling 168 h window.
        var week = runs.Where(r => Day(r.Run.ScheduledAt, zone) >= days[0] && r.Run.ScheduledAt <= now).ToList();
        var rows = jobs.Select(j =>
            {
                var own = runs.Where(r => r.Run.DatacenterId == j.DatacenterId && r.Run.JobId == j.Job.Id).ToList();
                var cells = days.Select(day =>
                {
                    var worst = own.Where(r => Day(r.Run.ScheduledAt, zone) == day).OrderByDescending(r => Severity(r.Result)).FirstOrDefault();
                    return worst.Run is null
                        ? day == days[^1] && Planned(j.Job, now, zone) is { } planned
                            ? new BackupDayCellDto(BackupDayState.Planned, null, planned)
                            : new BackupDayCellDto(BackupDayState.None)
                        : new BackupDayCellDto(State(worst.Result),
                            AppLinks.BackupRun(worst.Run.DatacenterId, worst.Run.JobId, worst.Run.ScheduledAt, BackupMailRules.FirstUpid(worst.Run)),
                            worst.Run.ScheduledAt);
                }).ToList();
                return new BackupJobWeekDto(j.DatacenterId, names.GetValueOrDefault(j.DatacenterId, j.DatacenterId), j.Job.Id, BackupPlannerRules.Name(j.Job),
                    guests.Count(g => g.DatacenterId == j.DatacenterId && BackupCoverageRules.Covers(j.Job, g)), cells);
            })
            .OrderBy(r => r.DatacenterName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // PBS syncs and verifications: their last run counts as a run (a failed sync no longer leaves "100% successful").
        var pbsWeek = input.PbsJobs.Where(j => Day(j.At, zone) >= days[0] && j.At <= now).ToList();
        rows.AddRange(PbsRows(input.PbsJobs, days, zone));

        // Volume written: what the run logs say they wrote, by start day (manual backups included).
        var span = Math.Clamp(volumeDays, 1, VolumeDays);
        var volumeDaysList = Days(now, zone, span);
        var written = input.Runs.Where(r => r.Bytes is > 0).GroupBy(r => Day(r.Start, zone)).ToDictionary(g => g.Key, g => g.Sum(r => r.Bytes!.Value));
        var volume = volumeDaysList.Select(d => new BackupVolumeDayDto(d, written.GetValueOrDefault(d))).ToList();
        var today = volumeDaysList[^1];
        long Sum(int fromDaysAgo, int toDaysAgo) =>
            written.Where(w => w.Key > today.AddDays(-fromDaysAgo) && w.Key <= today.AddDays(-toDaysAgo)).Sum(w => w.Value);

        var copiesByGuest = input.Copies.GroupBy(c => (c.DatacenterId, c.VmId)).ToDictionary(g => g.Key, g => (IReadOnlyList<BackupCopyDto>)[.. g]);
        // Largest backups: all backed up VMs (except templates and PBS), whether a scheduled backup takes them or not.
        var big = input.Guests.Where(g => Counts(g, input.PbsNames) && latest.TryGetValue((g.DatacenterId, g.VmId), out var c) && c.Size is > 0)
            .Select(g => (Guest: g, Copy: latest[(g.DatacenterId, g.VmId)]))
            .OrderByDescending(x => x.Copy.Size).ThenBy(x => x.Guest.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(Math.Max(0, biggest))
            .Select(x => new BackupBiggestDto
            {
                DatacenterId = x.Guest.DatacenterId, DatacenterName = x.Guest.DatacenterName, VmId = x.Guest.VmId, Name = x.Guest.Name,
                SizeBytes = x.Copy.Size!.Value, Growth = Growth(copiesByGuest[(x.Guest.DatacenterId, x.Guest.VmId)], now) is { } g ? g.Growth : null,
                GrowthSince = Growth(copiesByGuest[(x.Guest.DatacenterId, x.Guest.VmId)], now)?.Since
            })
            .ToList();

        return new BackupsReportDto
        {
            ReadAt = input.ReadAt, NoBackupHours = noBackupHours, Guests = protection.Guests, Protected = protection.Protected,
            Failed = protection.Failed, Late = lateCovered,
            Uncovered = late.Count - lateCovered, RunsOk = week.Count(r => r.Result == ReportRunResult.Ok) + pbsWeek.Count(j => !j.Failed && !j.Warned), RunsTotal = week.Count + pbsWeek.Count, Days = days,
            Jobs = rows, Volume = volume, WrittenWeek = Sum(WeekDays, 0), WrittenPreviousWeek = span >= 2 * WeekDays ? Sum(2 * WeekDays, WeekDays) : null,
            Datastores = [.. input.Datastores.OrderByDescending(Fill).ThenBy(d => d.ServerName, StringComparer.CurrentCultureIgnoreCase)],
            LateGuests = late, Biggest = big, Labo = LaboGuests(input.Guests, Last, input.PbsNames),
            Counted = [.. guests.Select(g => new BackupGuestKeyDto(g.DatacenterId, g.VmId))],
            UncertainOwner = [.. toCheck.Select(g => new BackupUncertainGuestDto(g.DatacenterId, names.GetValueOrDefault(g.DatacenterId, g.DatacenterId), g.VmId,
                g.Name, latestUncertain[(g.DatacenterId, g.VmId)].At))],
            Unreadable = [.. input.UnreadableDatacenters.Concat(input.UnplannedDatacenters.Except(input.UnreadableDatacenters)).Select(id => names.GetValueOrDefault(id, id))
                .Concat(input.UnreadablePbs)]
        };
    }

    /// <summary>
    ///     One "PBS: syncs and verifications" row per PBS server that has some: on the day of each last run, the worst outcome
    ///     (a failure wins, then a run with warnings), leading to the server's page.
    /// </summary>
    public static IReadOnlyList<BackupJobWeekDto> PbsRows(IEnumerable<BackupPbsJobRunDto> jobs, IReadOnlyList<DateOnly> days, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(days);
        return
        [
            .. jobs.GroupBy(j => (j.ServerId, j.ServerName))
                .OrderBy(g => g.Key.ServerName, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new BackupJobWeekDto(g.Key.ServerId, g.Key.ServerName, "pbs-jobs", Messages.BackupsReport_PbsJobsRow, 0,
                    [
                        .. days.Select(day => g.Where(j => Day(j.At, zone) == day).ToList() is { Count: > 0 } runs
                            ? new BackupDayCellDto(runs.Any(r => r.Failed) ? BackupDayState.Failed : runs.Any(r => r.Warned) ? BackupDayState.Warning : BackupDayState.Ok, AppLinks.Pbs(g.Key.ServerId),
                                runs.Max(r => r.At))
                            : new BackupDayCellDto(BackupDayState.None))
                    ], Pbs: true))
        ];
    }

    /// <summary>Next run of the backup today (time in <paramref name="zone" />), not finished yet; null if there is none.</summary>
    public static DateTimeOffset? Planned(BackupJobDto job, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(zone);
        // End of the local day: the start of the following day (23 h or 25 h day, skipped midnight), not midnight plus 24 hours.
        var end = DayBoundRules.EndExclusive(Day(now, zone).ToDateTime(TimeOnly.MinValue), zone);
        return job.Enabled && ProxmoxCalendar.Next(job.Schedule, now, zone, 2) is { } next && next < end ? next : null;
    }

    /// <summary>
    ///     Share of protected VMs (0 to 1); null without any VM counted (none, or datacenters not read): "—", never a green 100% on nothing.
    /// </summary>
    public static double? ProtectedShare(BackupsReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Guests == 0 ? null : (double)report.Protected / report.Guests;
    }

    /// <summary>
    ///     Color of a rate (protected VMs, successful runs): "ok" from <paramref name="okPercent" />, "warn" from
    ///     <paramref name="warningPercent" /> (never above the green one), "bad" below (settings "Backups: rate in green / orange").
    /// </summary>
    public static string ShareLevel(double share, long okPercent, long warningPercent) =>
        share >= okPercent / 100.0 ? "ok" : share >= Math.Min(okPercent, warningPercent) / 100.0 ? "warn" : "bad";

    /// <summary>Growth over 30 days reported in orange: at least <paramref name="warningPercent" /> ("Backups: growth reported").</summary>
    public static bool GrowthFlagged(double? growth, long warningPercent) => growth is { } g && g >= warningPercent / 100.0;

    /// <summary>Share of successful runs over 7 days (0 to 1); null without a run ("—", no green).</summary>
    public static double? RunsShare(BackupsReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.RunsTotal == 0 ? null : (double)report.RunsOk / report.RunsTotal;
    }

    /// <summary>Usage of a datastore, from 0 to 1.</summary>
    public static double Fill(BackupDatastoreDto store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Total > 0 ? Math.Clamp((double)store.Used / store.Total, 0, 1) : 0;
    }

    /// <summary>Days before a datastore is full (PBS estimate); null: no estimate, or date already past (stable or falling usage).</summary>
    public static int? DaysToFull(BackupDatastoreDto store, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.FullAt is { } at && at > now ? (int)Math.Floor((at - now).TotalDays) : null;
    }

    /// <summary>The worst run of the day wins: failed, then not started, warning, successful.</summary>
    private static int Severity(ReportRunResult result) => result switch
    {
        ReportRunResult.Failed => 3,
        ReportRunResult.Missed => 2,
        ReportRunResult.Warning => 1,
        _ => 0
    };
}
