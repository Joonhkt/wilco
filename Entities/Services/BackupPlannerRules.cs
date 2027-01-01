using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>vzdump task read on a node, reduced to what allows tying it to a scheduled backup.</summary>
/// <param name="Node">Node that ran it.</param>
/// <param name="Upid">Proxmox identifier.</param>
/// <param name="Start">Start.</param>
/// <param name="End">End (null: in progress).</param>
/// <param name="Status">Proxmox status ("OK", "WARNINGS: 1", "job errors"; empty: in progress).</param>
/// <param name="Command">First line of the log ("starting new backup job: vzdump …"), if it was read.</param>
public sealed record VzdumpTask(string Node, string Upid, DateTimeOffset Start, DateTimeOffset? End, string? Status, string? Command = null);

/// <summary>What a vzdump task backs up, read from its first line: storage, all VMs, a pool or a list.</summary>
public sealed record VzdumpSelection(string? Storage, bool All, string? Pool, IReadOnlyList<int> VmIds);

/// <summary>Calendar block: a planned run of a backup, placed on its row (a "night") and its sub-row.</summary>
/// <param name="DatacenterId">Datacenter of the backup.</param>
/// <param name="JobId">Proxmox identifier of the backup.</param>
/// <param name="Day">Row: 0 = Monday … 6 = Sunday (the night that starts on that day).</param>
/// <param name="Start">Start, in minutes from the beginning of the row.</param>
/// <param name="Minutes">Estimated duration, or that of an unknown block.</param>
/// <param name="Known">False: first time, unknown duration (gray block).</param>
/// <param name="TargetKey">Destination: two blocks going to it at the same time overlap.</param>
/// <param name="Node">Node the backup is limited to (null: all): vzdump runs only one at a time per node.</param>
public sealed record PlannerBlock(string DatacenterId, string JobId, int Day, int Start, int Minutes, bool Known, string? TargetKey, string? Node = null)
{
    public int End => Start + Minutes;

    /// <summary>Sub-row (0, 1…): two backups at the same time are never on top of each other.</summary>
    public int Lane { get; init; }

    /// <summary>Same destination or same node as another block at the same time, following night included (orange).</summary>
    public bool Overlap { get; init; }
}

/// <summary>Displayed range of the calendar, in minutes from the start of a row, and its tick marks.</summary>
public sealed record PlannerWindow(int From, int To, IReadOnlyList<int> Ticks)
{
    public int Span => Math.Max(1, To - From);

    /// <summary>Position in % (0 to 100) of a minute of the row within the range.</summary>
    public double Percent(int minute) => Math.Clamp((minute - From) * 100.0 / Span, 0, 100);
}

/// <summary>Estimated durations of a backup, in minutes (null: no successful run).</summary>
/// <param name="Mean">Average of the latest successful runs.</param>
/// <param name="Longest">The longest of the latest successful runs.</param>
public sealed record PlannerEstimate(int? Mean, int? Longest);

/// <summary>
///     Backup scheduler (pure core, tested): readable name of a backup, tying vzdump tasks to runs (planned time,
///     otherwise what the first line of the log says), runs not started, estimated durations, blocks of the weekly calendar (sub-rows without
///     stacking, overlaps towards the same destination or on the same node), new schedule after a drag, volume written.
/// </summary>
public static partial class BackupPlannerRules
{
    private const int Day = 24 * 60;
    private const int Week = 7 * Day;

    /// <summary>
    ///     Readable name, the same everywhere (row, switch, Run, Delete, toasts, calendar): the name chosen at
    ///     creation ("Name" in the window), otherwise the comment (first line), otherwise what it backs up and to which storage ("pool
    ///     Archive → pbs-demo", "VM 104 → nas", "3 VMs → nas", "all VMs → nas").
    /// </summary>
    public static string Name(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Identifier chosen at creation; the one Proxmox generates ("backup-1a2b3c4d-5e6f") says nothing.
        if (!GeneratedJobId().IsMatch(job.Id))
            return job.Id;
        var comment = (job.Comment ?? "").Split('\n')[0].Trim();
        if (comment.Length > 0)
            return comment;
        var what = job.Selection switch
        {
            BackupSelection.All => job.Excluded.Count > 0 ? F(Messages.Planner_AllExcept, job.Excluded.Count) : Messages.Planner_All,
            BackupSelection.Pool when !string.IsNullOrWhiteSpace(job.Pool) => F(Messages.Planner_Pool, job.Pool),
            _ => job.VmIds.Count == 1 ? F(Messages.Planner_OneGuest, job.VmIds[0]) : F(Messages.Planner_Guests, job.VmIds.Count)
        };
        return string.IsNullOrWhiteSpace(job.Storage) ? what : $"{what} → {job.Storage}";
    }

    /// <summary>Name of a scheduled backup in the log: as in <see cref="Name" />, but a generated identifier stays when there is no comment.</summary>
    public static string LogName(string id, string? comment) =>
        GeneratedJobId().IsMatch(id) && (comment ?? "").Split('\n')[0].Trim() is { Length: > 0 } line ? line : id;

    /// <summary>
    ///     Title of a scheduled backup row (<c>BackupJobRow</c>): the name chosen at creation, with the comment (first line)
    ///     in small print below; an identifier generated by Proxmox keeps the readable name (<see cref="Name" />) as title, without a note.
    /// </summary>
    public static (string Title, string? Note) RowTitle(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (GeneratedJobId().IsMatch(job.Id))
            return (Name(job), null);
        var comment = (job.Comment ?? "").Split('\n')[0].Trim();
        return (Name(job), comment.Length > 0 ? comment : null);
    }

    /// <summary>
    ///     Planned runs of a schedule within [<paramref name="from" />, <paramref name="to" />[; beyond <paramref name="max" />, the most
    ///     recent ones are kept (a schedule every 5 minutes does not lose its latest runs).
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> Occurrences(string? schedule, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone, int max)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var found = new Queue<DateTimeOffset>();
        var days = Math.Max(1, (int)Math.Ceiling((to - from).TotalDays) + 1);
        var cursor = from.AddTicks(-1);
        while (ProxmoxCalendar.Next(schedule, cursor, zone, days) is { } next && next < to)
        {
            found.Enqueue(next);
            if (found.Count > Math.Max(1, max))
                found.Dequeue();
            cursor = next;
        }

        return [.. found];
    }

    /// <summary>
    ///     What a task backs up, from its first line ("INFO: starting new backup job: vzdump 211 212 --mode snapshot --storage
    ///     pbs-demo"); null if the line is not one of these.
    /// </summary>
    public static VzdumpSelection? Selection(string? command)
    {
        if (command is null || StartingJob().Match(command) is not { Success: true } match)
            return null;
        var tokens = match.Groups["args"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? storage = null, pool = null;
        var all = false;
        var ids = new List<int>();
        for (var i = 0; i < tokens.Length; i++)
        {
            var value = i + 1 < tokens.Length ? tokens[i + 1] : "";
            switch (tokens[i])
            {
                case "--storage":
                    storage = value;
                    i++;
                    break;
                case "--pool":
                    pool = value;
                    i++;
                    break;
                case "--all":
                    all = value != "0";
                    i++;
                    break;
                default:
                    if (!tokens[i].StartsWith("--", StringComparison.Ordinal)
                        && int.TryParse(tokens[i], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && i == ids.Count)
                        ids.Add(id);
                    break;
            }
        }

        return new VzdumpSelection(storage, all, pool, ids);
    }

    /// <summary>True if the task read does what the backup does: same storage, and all VMs, the same pool or the same VMs.</summary>
    public static bool Matches(BackupJobDto job, VzdumpSelection selection)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(selection);
        if (!string.Equals(job.Storage, selection.Storage, StringComparison.Ordinal))
            return false;
        return job.Selection switch
        {
            BackupSelection.All => selection.All,
            BackupSelection.Pool => !selection.All && string.Equals(job.Pool, selection.Pool, StringComparison.Ordinal),
            _ => !selection.All && selection.Pool is null && job.VmIds.Order().SequenceEqual(selection.VmIds.Order())
        };
    }

    /// <summary>
    ///     Runs of a datacenter's backups, most recent first. A vzdump task started at most <paramref name="tolerance" />
    ///     after a planned run (<paramref name="planned" />, per backup) is tied to it; with several candidates (same minute) or
    ///     no matching time (schedule changed since), its first line (<see cref="VzdumpTask.Command" />) decides. The tasks of the same
    ///     run (one per node) are grouped; a task that belongs to nobody is a manual backup, "unscheduled" (ambiguous: left out).
    /// </summary>
    /// <remarks>
    ///     A backup created by wilco (<paramref name="created" />, read from the audit log) has no run started before its
    ///     creation: the manual backup and the runs of a former backup with the same VMs stay out of its history.
    /// </remarks>
    public static IReadOnlyList<BackupRunDto> Runs(string datacenterId, IReadOnlyList<BackupJobDto> jobs,
        IReadOnlyDictionary<string, IReadOnlyList<DateTimeOffset>> planned, IEnumerable<VzdumpTask> tasks, TimeSpan tolerance,
        IReadOnlyDictionary<string, DateTimeOffset>? created = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(tasks);
        var groups = new Dictionary<(string Job, DateTimeOffset At), List<VzdumpTask>>();
        var manual = new List<VzdumpTask>();
        foreach (var task in tasks.OrderBy(t => t.Start))
        {
            var selection = Selection(task.Command);
            var existing = created is null ? jobs : jobs.Where(j => !created.TryGetValue(j.Id, out var at) || task.Start >= at).ToList();
            var byTime = existing
                .SelectMany(j => (planned.GetValueOrDefault(j.Id) ?? []).Where(p => task.Start >= p && task.Start - p <= tolerance).Select(p => (Job: j, At: p)))
                .ToList();
            if (selection is not null && byTime.Count > 1)
                byTime = byTime.Where(c => Matches(c.Job, selection)).ToList();
            if (byTime.Count == 1)
            {
                Add((byTime[0].Job.Id, byTime[0].At), task);
                continue;
            }

            if (byTime.Count > 1)
                continue;
            var byCommand = selection is null ? [] : existing.Where(j => Matches(j, selection)).ToList();
            if (byCommand.Count != 1)
            {
                if (byCommand.Count == 0)
                    manual.Add(task);
                continue;
            }

            // Schedule changed since: the run is identified by its start, the tasks of the other nodes join it.
            var job = byCommand[0].Id;
            var anchor = groups.Keys.Where(k => k.Job == job && (task.Start - k.At).Duration() <= tolerance).Select(k => (DateTimeOffset?)k.At).FirstOrDefault();
            Add((job, anchor ?? task.Start), task);
        }

        return groups.Select(g => Run(datacenterId, g.Key.Job, g.Key.At, g.Value))
            .Concat(manual.Select(t => Run(datacenterId, "", t.Start, [t]) with { Manual = true, VmId = UpidGuest(t.Upid) }))
            .OrderByDescending(r => r.Start)
            .ToList();

        void Add((string Job, DateTimeOffset At) key, VzdumpTask task)
        {
            if (!groups.TryGetValue(key, out var list))
                groups[key] = list = [];
            list.Add(task);
        }
    }

    private static BackupRunDto Run(string datacenterId, string jobId, DateTimeOffset at, IReadOnlyList<VzdumpTask> tasks)
    {
        var ordered = tasks.OrderBy(t => t.Start).ToList();
        // A "WARNINGS: n" status is a successful run with a reservation, not a failure.
        var failed = ordered.FirstOrDefault(t => !string.IsNullOrEmpty(t.Status) && !string.Equals(t.Status, "OK", StringComparison.Ordinal) && !IsWarningStatus(t.Status));
        var warned = failed is null ? ordered.FirstOrDefault(t => IsWarningStatus(t.Status)) : null;
        var running = ordered.Any(t => t.End is null || string.IsNullOrEmpty(t.Status));
        return new BackupRunDto
        {
            DatacenterId = datacenterId,
            JobId = jobId,
            ScheduledAt = at,
            Start = ordered[0].Start,
            End = running ? null : ordered.Max(t => t.End),
            Ok = failed is null && warned is null,
            Warning = warned is not null,
            Status = (failed ?? warned)?.Status,
            Tasks = [.. ordered.Select(t => new BackupRunTaskDto(t.Node, t.Upid, t.Start))],
            Upid = (failed ?? warned ?? ordered[0]).Upid,
            Node = (failed ?? warned ?? ordered[0]).Node
        };
    }

    /// <summary>Proxmox status of a vzdump task finished with warnings ("WARNINGS: 1"): backup done, with a reservation.</summary>
    public static bool IsWarningStatus(string? status) => status?.StartsWith("WARNINGS", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Run counted as "failed": finished, not with a warning; a run that did not start is one.</summary>
    public static bool IsFailure(BackupRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return !run.Ok && !run.Warning;
    }

    /// <summary>
    ///     Creation time of each backup created by wilco, from the audit log (successful BackupJob action under the backup's name,
    ///     detail "Créé : …" in French or its English form); the latest creation counts (name reused after a deletion). A backup
    ///     created outside wilco has no time: all its runs remain possible.
    /// </summary>
    public static IReadOnlyDictionary<string, DateTimeOffset> Created(IEnumerable<BackupJobDto> jobs, IEnumerable<(string? Name, DateTimeOffset At, string? Details)> audit)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(audit);
        var prefixes = _AuditCultures
            .Select(c => Messages.ResourceManager.GetString(nameof(Messages.ClusterConfig_Audit_Created), CultureInfo.GetCultureInfo(c)) ?? "")
            .Select(f => f.Split("{0}")[0]).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var creations = audit.Where(a => a.Details is { } d && prefixes.Any(p => d.StartsWith(p, StringComparison.Ordinal)) && a.Name is not null)
            .GroupBy(a => a.Name!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Max(a => a.At), StringComparer.Ordinal);
        var found = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var job in jobs)
        {
            if (creations.TryGetValue(AuditName(job), out var at))
                found[job.Id] = at;
        }

        return found;
    }

    private static readonly string[] _AuditCultures = ["fr", "en"];

    /// <summary>Name of a backup in the audit log (like <c>ClusterConfigService.JobName</c>): its comment (1st line), otherwise its identifier.</summary>
    public static string AuditName(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return (job.Comment ?? "").Split('\n')[0].Trim() is { Length: > 0 } name ? name : job.Id;
    }

    /// <summary>Runs of a backup (all if <paramref name="job" /> is null): the history counter is read from these.</summary>
    public static IReadOnlyList<BackupRunDto> OfJob(IEnumerable<BackupRunDto> runs, (string DatacenterId, string JobId)? job)
    {
        ArgumentNullException.ThrowIfNull(runs);
        return [.. runs.Where(r => job is not { } j || (r.DatacenterId == j.DatacenterId && r.JobId == j.JobId))];
    }

    /// <summary>VM number of a UPID ("UPID:pve1:…:vzdump:104:root@pam:" → 104); null for a task covering several VMs.</summary>
    public static int? UpidGuest(string upid)
    {
        var parts = (upid ?? "").Split(':');
        return parts.Length > 6 && int.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>
    ///     Planned runs that did not take place ("not started"): after the first run of the active backup that started at a planned time
    ///     (a task tied only by its command, manual backup or former schedule, does not prove that the backup existed), before
    ///     <paramref name="now" /> minus <paramref name="tolerance" />, with no run of this backup within half the gap to
    ///     its neighbors (12 h at most: a backup shifted by one hour is not "not started").
    /// </summary>
    public static IReadOnlyList<BackupRunDto> Missed(string datacenterId, IEnumerable<BackupJobDto> jobs,
        IReadOnlyDictionary<string, IReadOnlyList<DateTimeOffset>> planned, IReadOnlyList<BackupRunDto> runs, DateTimeOffset now, TimeSpan tolerance)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(runs);
        var missed = new List<BackupRunDto>();
        foreach (var job in jobs.Where(j => j.Enabled))
        {
            var own = runs.Where(r => r.JobId == job.Id && !r.Manual).Select(r => r.Start).ToList();
            var times = planned.GetValueOrDefault(job.Id) ?? [];
            var onSlot = own.Where(s => times.Any(p => s >= p && s - p <= tolerance)).ToList();
            if (onSlot.Count == 0)
                continue;
            var first = onSlot.Min();
            for (var i = 0; i < times.Count; i++)
            {
                var at = times[i];
                if (at < first.Add(-tolerance) || at > now - tolerance)
                    continue;
                var gap = TimeSpan.FromHours(12);
                if (i > 0 && (at - times[i - 1]) / 2 < gap)
                    gap = (at - times[i - 1]) / 2;
                if (i + 1 < times.Count && (times[i + 1] - at) / 2 < gap)
                    gap = (times[i + 1] - at) / 2;
                if (own.All(s => (s - at).Duration() > gap))
                    missed.Add(new BackupRunDto { DatacenterId = datacenterId, JobId = job.Id, ScheduledAt = at, Start = at, End = at, Ok = false, Missed = true });
            }
        }

        return missed;
    }

    /// <summary>
    ///     Estimated durations (minutes, at least 1): average and longest of the last <paramref name="count" /> successful runs (a failure
    ///     stops too early to tell the duration). The very first known run, if successful, is the full backup: left out if there are
    ///     others and if a run was planned earlier in the history (otherwise, the backup is much older).
    /// </summary>
    public static PlannerEstimate Estimate(IEnumerable<BackupRunDto> runs, IReadOnlyList<DateTimeOffset> plannedInHistory, int count)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(plannedInHistory);
        var all = runs.Where(r => r is { Manual: false, Missed: false }).OrderBy(r => r.ScheduledAt).ToList();
        var done = all.Where(r => r is { End: not null, Ok: true }).ToList();
        if (done.Count == 0)
            return new PlannerEstimate(null, null);
        if (done.Count > 1 && ReferenceEquals(all[0], done[0]) && plannedInHistory.Any(p => p < done[0].ScheduledAt))
            done.RemoveAt(0);
        var last = done.TakeLast(Math.Max(1, count)).Select(r => (r.End!.Value - r.Start).TotalMinutes).ToList();
        return new PlannerEstimate(Round(last.Average()), Round(last.Max()));

        static int Round(double minutes) => Math.Max(1, (int)Math.Round(minutes, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    ///     Calendar blocks of a typical week, without sub-rows (<see cref="Layout" /> places them): each planned run of the week that
    ///     starts on Monday <paramref name="monday" /> (at <paramref name="dayStartHour" />, local time), on the row of its night, with its average
    ///     duration or the longest one (<paramref name="longest" />), otherwise <paramref name="unknownMinutes" /> in gray. Disabled backups
    ///     left out; at most <paramref name="max" /> runs per backup.
    /// </summary>
    public static IReadOnlyList<PlannerBlock> Blocks(IEnumerable<BackupPlannerJobDto> jobs, DateOnly monday, int dayStartHour, int unknownMinutes,
        TimeZoneInfo zone, bool longest = false, int max = 7 * 24 * 4)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(zone);
        var origin = monday.ToDateTime(new TimeOnly(Math.Clamp(dayStartHour, 0, 23), 0));
        var end = origin.AddDays(7);
        var from = new DateTimeOffset(origin, zone.GetUtcOffset(origin));
        var to = new DateTimeOffset(end, zone.GetUtcOffset(end));
        var blocks = new List<PlannerBlock>();
        foreach (var job in jobs.Where(j => j.Job.Enabled))
        {
            var minutes = longest ? job.LongestMinutes ?? job.EstimatedMinutes : job.EstimatedMinutes;
            foreach (var at in Occurrences(job.Job.Schedule, from, to, zone, max))
            {
                var offset = (int)Math.Round((TimeZoneInfo.ConvertTime(at, zone).DateTime - origin).TotalMinutes);
                var day = Math.Clamp(offset / Day, 0, 6);
                blocks.Add(new PlannerBlock(job.DatacenterId, job.Job.Id, day, offset - (day * Day), minutes ?? Math.Max(1, unknownMinutes), minutes is not null,
                    job.TargetKey, string.IsNullOrWhiteSpace(job.Job.Node) ? null : job.Job.Node));
            }
        }

        return blocks;
    }

    /// <summary>
    ///     Sub-rows, row by row (the lowest free one, in start order; a block counts for at least <paramref name="minMinutes" />,
    ///     its minimum width on screen) and overlaps (<see cref="Conflict" />, following night included). To be redone after a filter.
    /// </summary>
    public static IReadOnlyList<PlannerBlock> Layout(IEnumerable<PlannerBlock> blocks, int minMinutes = 0)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var list = blocks.ToList();
        var placed = new List<PlannerBlock>();
        foreach (var day in list.GroupBy(b => b.Day).OrderBy(g => g.Key))
        {
            var laneEnds = new List<int>();
            foreach (var block in day.OrderBy(b => b.Start).ThenBy(b => b.DatacenterId, StringComparer.Ordinal).ThenBy(b => b.JobId, StringComparer.Ordinal))
            {
                var lane = laneEnds.FindIndex(e => e <= block.Start);
                if (lane < 0)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(0);
                }

                laneEnds[lane] = block.Start + Math.Max(block.Minutes, minMinutes);
                placed.Add(block with { Lane = lane });
            }
        }

        return placed.Select(b => b with { Overlap = placed.Any(o => !ReferenceEquals(o, b) && Conflict(b, o) is not null) }).ToList();
    }

    /// <summary>
    ///     Why two runs get in each other's way, over the week (a block that runs into the following night counts): same destination ("target:…"),
    ///     or same datacenter and a node in common, since vzdump runs only one at a time per node ("node:…"); null if they do not cross.
    /// </summary>
    public static string? Conflict(PlannerBlock a, PlannerBlock b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.DatacenterId == b.DatacenterId && a.JobId == b.JobId)
            return null;
        var (aStart, bStart) = ((a.Day * Day) + a.Start, (b.Day * Day) + b.Start);
        var crosses = new[] { -Week, 0, Week }.Any(shift => aStart < bStart + shift + b.Minutes && bStart + shift < aStart + a.Minutes);
        if (!crosses)
            return null;
        if (a.TargetKey is not null && a.TargetKey == b.TargetKey)
            return $"target:{a.TargetKey}";
        return a.DatacenterId == b.DatacenterId && (a.Node is null || b.Node is null || a.Node == b.Node) ? $"node:{a.DatacenterId}" : null;
    }

    /// <summary>Pairs of backups that get in each other's way, by reason (<see cref="Conflict" />), a pair counted once over the week.</summary>
    public static IReadOnlyList<(string Key, int Pairs)> Overlaps(IReadOnlyList<PlannerBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var pairs = new HashSet<(string Key, string A, string B)>();
        for (var i = 0; i < blocks.Count; i++)
        for (var j = i + 1; j < blocks.Count; j++)
        {
            if (Conflict(blocks[i], blocks[j]) is not { } key)
                continue;
            var ka = $"{blocks[i].DatacenterId}/{blocks[i].JobId}";
            var kb = $"{blocks[j].DatacenterId}/{blocks[j].JobId}";
            pairs.Add(string.CompareOrdinal(ka, kb) < 0 ? (key, ka, kb) : (key, kb, ka));
        }

        return pairs.GroupBy(p => p.Key).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     Displayed range: from the first start to the last end, to the nearest even hour, at least <paramref name="minHours" /> hours;
    ///     tick marks every 2 h (4 h beyond 14 h). Without blocks: from 20:00 to 08:00 for a row that starts at noon.
    /// </summary>
    public static PlannerWindow Window(IReadOnlyCollection<PlannerBlock> blocks, int dayStartHour, int minHours = 4)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        return SpanWindow([.. blocks.Select(b => (b.Start, b.End))], dayStartHour, minHours);
    }

    /// <summary>Displayed range from runs given as row (start, end): used by the shared calendar (<see cref="PlanningAgendaRules" />).</summary>
    public static PlannerWindow SpanWindow(IReadOnlyCollection<(int Start, int End)> spans, int dayStartHour, int minHours = 4)
    {
        ArgumentNullException.ThrowIfNull(spans);
        int from, to;
        if (spans.Count == 0)
        {
            from = Mod((20 - dayStartHour) * 60, Day);
            to = Math.Min(Day, from + (12 * 60));
        }
        else
        {
            from = spans.Min(b => b.Start) / 120 * 120;
            to = Math.Min(Day, (spans.Max(b => b.End) + 119) / 120 * 120);
        }

        if (to - from < minHours * 60)
        {
            to = Math.Min(Day, from + (minHours * 60));
            from = Math.Max(0, to - (minHours * 60));
        }

        return new PlannerWindow(from, to, Ticks(from, to));
    }

    /// <summary>
    ///     Range chosen by the person (calendar): from <paramref name="fromHour" /> to <paramref name="toHour" /> (clock hours,
    ///     0 to 23) on a row that starts at <paramref name="dayStartHour" />; an end beyond the start of the row is brought back to the end of the
    ///     row; two equal hours: the whole row (24 h).
    /// </summary>
    public static PlannerWindow HoursWindow(int fromHour, int toHour, int dayStartHour)
    {
        var from = Mod((fromHour - dayStartHour) * 60, Day);
        var to = Mod((toHour - dayStartHour) * 60, Day);
        if (to == from)
            (from, to) = (0, Day);
        else if (to < from)
            to = Day;
        return new PlannerWindow(from, to, Ticks(from, to));
    }

    /// <summary>Range saved for the person ("18-8"); null: unreadable or empty (the hours of the backups).</summary>
    public static (int From, int To)? ParseHours(string? value)
    {
        var parts = (value ?? "").Split('-');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from) && from is >= 0 and <= 23
                                 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var to) && to is >= 0 and <= 23
            ? (from, to)
            : null;
    }

    /// <summary>Range to save for the person: "18-8".</summary>
    public static string HoursKey(int fromHour, int toHour) => string.Create(CultureInfo.InvariantCulture, $"{fromHour}-{toHour}");

    /// <summary>Clock hour (0 to 23) of a row minute, the row starting at <paramref name="dayStartHour" />.</summary>
    public static int HourOf(int minute, int dayStartHour) => Mod(minute + (dayStartHour * 60), Day) / 60;

    /// <summary>Tick marks every 2 h (4 h beyond 14 h).</summary>
    private static List<int> Ticks(int from, int to)
    {
        var step = to - from > 14 * 60 ? 240 : 120;
        var ticks = new List<int>();
        for (var t = from; t <= to; t += step)
            ticks.Add(t);
        return ticks;
    }

    /// <summary>Time of a row minute ("22:00"), the row starting at <paramref name="dayStartHour" />.</summary>
    public static string Clock(int minute, int dayStartHour)
    {
        var m = Mod(minute + (dayStartHour * 60), Day);
        return string.Create(CultureInfo.InvariantCulture, $"{m / 60:00}:{m % 60:00}");
    }

    /// <summary>
    ///     Average end of a backup: average end time of its finished runs, counted from the start of the row that
    ///     starts at <paramref name="dayStartHour" /> (so an end at 01:00 comes after an end at 23:00); <see cref="EndStats.Late" /> if its last
    ///     <paramref name="lateRuns" /> runs (setting planificateur.passages-tardifs) all ended after <paramref name="deadlineHour" />.
    ///     Null without a finished run.
    /// </summary>
    public static EndStats? AverageEnd(IEnumerable<BackupRunDto> runs, int dayStartHour, int deadlineHour, int lateRuns, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(zone);
        var done = runs.Where(r => !r.Manual && !r.Missed && r.End is not null).OrderByDescending(r => r.Start).ToList();
        if (done.Count == 0)
            return null;
        int Offset(DateTimeOffset at)
        {
            var local = TimeZoneInfo.ConvertTime(at, zone);
            return Mod((local.Hour * 60) + local.Minute - (dayStartHour * 60), Day);
        }

        var limit = Mod((deadlineHour * 60) - (dayStartHour * 60), Day);
        var average = (int)Math.Round(done.Average(r => Offset(r.End!.Value)));
        var late = done.Count >= lateRuns && done.Take(lateRuns).All(r => Offset(r.End!.Value) > limit);
        return new EndStats(Clock(average, dayStartHour), late, done[0]);
    }

    /// <summary>Average end of a backup: time ("05:40"), whether it overruns, and its most recent run (the one a click opens).</summary>
    public sealed record EndStats(string Average, bool Late, BackupRunDto Latest);

    /// <summary>Readable duration: "&lt; 1 min", "18 min", "1 h 05", "2 h".</summary>
    public static string Duration(int minutes) => minutes < 1 ? "< 1 min" : Durations.Format(TimeSpan.FromMinutes(minutes));

    /// <summary>
    ///     Schedule after a drag: same days, new time (<paramref name="newStart" />, minutes from the start of the row that starts
    ///     at <paramref name="dayStartHour" />). A block that crosses midnight changes day ("mon 21:00" dragged to 01:00 → "tue 01:00").
    ///     Null if the schedule is not a simple "[days] HH:MM" (richer calendar: to be edited in the backup window);
    ///     "*-*-*", seconds ("00:30:00") and uppercase, which Proxmox accepts, no longer prevent it (00:30 could not be moved).
    /// </summary>
    public static string? Shift(string? schedule, int newStart, int dayStartHour)
    {
        var text = ProxmoxCalendar.Short(schedule) switch { "daily" => "00:00", "weekly" => "mon 00:00", var s => s };
        var match = SimpleSchedule().Match(text);
        if (!match.Success)
            return null;
        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        if (hour > 23 || minute > 59)
            return null;
        var clock = Clock(newStart, dayStartHour);
        var days = match.Groups["days"].Value;
        if (days.Length == 0)
            return clock;
        // Day of the row: before the start time of the row, it is already the next day.
        var start = dayStartHour * 60;
        var wasNextDay = (hour * 60) + minute < start;
        var isNextDay = Mod(newStart + start, Day) < start;
        var delta = (isNextDay ? 1 : 0) - (wasNextDay ? 1 : 0);
        if (delta == 0)
            return $"{days} {clock}";
        var shifted = DayToken().Replace(days, m => _Days[Mod(Array.IndexOf(_Days, m.Value) + delta, 7)]);
        return $"{shifted} {clock}";
    }

    /// <summary>Name of the guest at the time of the run ("INFO: VM Name: x" or "CT Name: x" in the vzdump log); null if the log does not say.</summary>
    public static string? GuestName(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (var line in lines)
            if (GuestNameLine().Match(line) is { Success: true } found)
                return found.Groups[1].Value.Trim();
        return null;
    }

    [GeneratedRegex(@"\b(?:VM|CT) Name:\s*(\S.*)$")]
    private static partial Regex GuestNameLine();

    /// <summary>
    ///     Volume written according to the vzdump log (bytes), VM by VM: size of the archive (file storage); to PBS, in fast mode
    ///     (dirty-bitmap) the data transferred, otherwise transferred minus reused; what the pxar archive had to send (LXC).
    ///     Null if the log says nothing about it.
    /// </summary>
    public static long? Written(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        long total = 0, reused = 0;
        long? archive = null, sent = null;
        var found = false;
        var bitmap = false;
        foreach (var line in lines)
        {
            if (line.Contains("Starting Backup of VM", StringComparison.Ordinal))
            {
                Flush();
                (reused, bitmap) = (0, false);
            }
            else if (line.Contains("fast incremental mode (dirty-bitmap)", StringComparison.Ordinal))
                bitmap = true;
            else if (ArchiveSize().Match(line) is { Success: true } size)
                archive = (archive ?? 0) + Size(size);
            else if (Reused().Match(line) is { Success: true } incremental)
                reused = Size(incremental);
            else if (Transferred().Match(line) is { Success: true } transferred)
                (sent, reused) = ((sent ?? 0) + (bitmap ? Size(transferred) : Math.Max(0, Size(transferred) - reused)), 0);
            else if (HadToBackup().Match(line) is { Success: true } pxar)
                sent = (sent ?? 0) + Size(pxar);
        }

        Flush();
        return found ? total : null;

        // To a file storage, "transferred" is what was read (3 GB); only the archive (280 MB) is written.
        void Flush()
        {
            if ((archive ?? sent) is { } written)
                (total, found) = (total + written, true);
            (archive, sent) = (null, null);
        }
    }

    /// <summary>Reason for a failure when no VM is named: the first "ERROR:" line of the log, without the prefix; null otherwise.</summary>
    public static string? FirstError(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var line = lines.FirstOrDefault(l => l.Contains("ERROR:", StringComparison.Ordinal));
        return line is null ? null : line[(line.IndexOf("ERROR:", StringComparison.Ordinal) + 6)..].Trim();
    }

    private static long Size(Match match)
    {
        var value = double.Parse(match.Groups["v"].Value, CultureInfo.InvariantCulture);
        return (long)(value * ByteUnits.Binary(match.Groups["u"].Value[0]));
    }

    private const string SizePattern = @"(?<v>\d+(?:\.\d+)?)\s*(?<u>[KMGT]i?B|B|bytes)";

    [GeneratedRegex(@"^backup-[0-9a-f]{8}-[0-9a-f]{4}$")]
    private static partial Regex GeneratedJobId();

    [GeneratedRegex(@"archive file size:\s*" + SizePattern, RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveSize();

    [GeneratedRegex(@"done incrementally, reused\s*" + SizePattern, RegexOptions.IgnoreCase)]
    private static partial Regex Reused();

    [GeneratedRegex(@"\btransferred\s*" + SizePattern + @"\s+in\b", RegexOptions.IgnoreCase)]
    private static partial Regex Transferred();

    [GeneratedRegex(@"had to backup\s*" + SizePattern + @"\s+of\b", RegexOptions.IgnoreCase)]
    private static partial Regex HadToBackup();

    [GeneratedRegex(@"starting new backup job: vzdump\s+(?<args>.*)$")]
    private static partial Regex StartingJob();

    private static readonly string[] _Days = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    private static int Mod(int value, int modulo) => ((value % modulo) + modulo) % modulo;

    [GeneratedRegex(@"^(?:(?<days>(?:sun|mon|tue|wed|thu|fri|sat)(?:(?:\.\.|,)(?:sun|mon|tue|wed|thu|fri|sat))*)\s+)?(?:\*-\*(?:-\*)?\s+)?(?<hour>\d{1,2}):(?<minute>\d{2})(?::00)?$")]
    private static partial Regex SimpleSchedule();

    [GeneratedRegex("sun|mon|tue|wed|thu|fri|sat")]
    private static partial Regex DayToken();
}
