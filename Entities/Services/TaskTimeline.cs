using Entities.Models;

namespace Entities.Services;

/// <summary>Time window of the timeline: from <see cref="Start" /> to <see cref="End" /> (a little after now).</summary>
public sealed record TimelineWindow(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Length => End - Start;

    /// <summary>Position of an instant in the window, from 0 (start) to 1 (end), bounded.</summary>
    public double Position(DateTimeOffset at) => Length <= TimeSpan.Zero ? 0 : Math.Clamp((at - Start) / Length, 0, 1);
}

/// <summary>Axis tick: instant and position (0 to 1).</summary>
public sealed record TimelineTick(DateTimeOffset At, double Position);

/// <summary>Bar of a task: position and width (fractions of the window), lane (0 = the first) when tasks overlap.</summary>
public sealed record TimelineBar(TaskDto Task, double Left, double Width, int Lane);

/// <summary>Operation (job) some of whose tasks run on the node: frame from its start to its end (or to now), link to its page.</summary>
public sealed record TimelineJob(string JobId, string Title, double Left, double Width, JobState State);

/// <summary>Timeline row: a node, its bars (over <see cref="Lanes" /> lanes) and the operations that occupy it.</summary>
public sealed record TimelineRow(TaskDto Sample, string Node, IReadOnlyList<TimelineBar> Bars, int Lanes, IReadOnlyList<TimelineJob> Jobs);

/// <summary>Group of rows: a datacenter (or a PBS server) and its nodes.</summary>
public sealed record TimelineGroup(TaskDto Sample, string Name, IReadOnlyList<TimelineRow> Rows);

/// <summary>
///     Task timeline per node (pure core, tested): chosen period (1 h, 6 h, 24 h), window that ends a little after now, ticks
///     aligned on local time, task bars spread over lanes when they overlap (a very short task keeps a
///     visible width), and frame of the operations (jobs) that occupy a node.
/// </summary>
public static class TaskTimeline
{
    /// <summary>Offered periods, from shortest to longest.</summary>
    public static IReadOnlyList<string> Periods { get; } = ["1h", "6h", "24h"];

    public const string DefaultPeriod = "6h";

    /// <summary>Minimum width of a bar (fraction of the window): a one-second task stays visible and clickable.</summary>
    public const double MinBarWidth = 0.006;

    /// <summary>Minimum gap between two bars of the same lane.</summary>
    public const double LaneGap = 0.002;

    // Possible tick steps (minutes); the first one that gives at most MaxTicks ticks.
    private static readonly int[] _TickSteps = [5, 10, 15, 30, 60, 120, 180, 240, 360, 720];
    private const int MaxTicks = 8;

    /// <summary>Known period, otherwise the default one (remembered choice erased or old).</summary>
    public static string Normalize(string? period) => period is not null && Periods.Contains(period, StringComparer.Ordinal) ? period : DefaultPeriod;

    public static TimeSpan Length(string? period) => Normalize(period) switch
    {
        "1h" => TimeSpan.FromHours(1),
        "24h" => TimeSpan.FromHours(24),
        _ => TimeSpan.FromHours(6)
    };

    /// <summary>Window of the period: from "now minus the period" to a twelfth of a period after now (the marker stays readable).</summary>
    public static TimelineWindow Window(string? period, DateTimeOffset now)
    {
        var length = Length(period);
        return new TimelineWindow(now - length, now + length / 12);
    }

    /// <summary>Ticks of the window, at a round step (10 min, 1 h, 4 h…) aligned on midnight in the <paramref name="zone" /> time zone.</summary>
    public static IReadOnlyList<TimelineTick> Ticks(TimelineWindow window, TimeZoneInfo zone)
    {
        var minutes = window.Length.TotalMinutes;
        if (minutes <= 0)
            return [];
        var step = _TickSteps.FirstOrDefault(s => minutes / s <= MaxTicks, _TickSteps[^1]);
        // Each tick is a round time of the local clock (local midnight + k steps), then its own offset: a time change
        // in the window does not shift the following ones. A time that does not exist that day is skipped.
        var ticks = new List<TimelineTick>();
        var midnight = TimeZoneInfo.ConvertTime(window.Start, zone).Date;
        for (var wall = midnight; ; wall = wall.AddMinutes(step))
        {
            if (zone.IsInvalidTime(wall))
                continue;
            var at = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
            if (at > window.End)
                break;
            if (at >= window.Start)
                ticks.Add(new TimelineTick(at, window.Position(at)));
        }

        return ticks;
    }

    /// <summary>
    ///     Bars of the tasks visible in the window, in lanes: each task takes the first lane free at its start (a running
    ///     task runs until <paramref name="now" />).
    /// </summary>
    public static (IReadOnlyList<TimelineBar> Bars, int Lanes) Layout(IEnumerable<TaskDto> tasks, TimelineWindow window, DateTimeOffset now)
    {
        var placed = new List<TimelineBar>();
        var laneEnds = new List<double>();
        var visible = tasks
            .Select(t => (Task: t, End: t.IsFinished ? t.EndedAt ?? t.StartedAt : now))
            .Where(t => t.Task.StartedAt <= window.End && t.End >= window.Start)
            .Select(t =>
            {
                var left = window.Position(t.Task.StartedAt);
                var width = Math.Max(window.Position(t.End) - left, MinBarWidth);
                return (t.Task, Left: Math.Min(left, 1 - width), Width: width);
            })
            .OrderBy(b => b.Left).ThenBy(b => b.Task.StartedAt).ThenBy(b => b.Task.Upid, StringComparer.Ordinal);
        foreach (var (task, left, width) in visible)
        {
            var lane = laneEnds.FindIndex(end => end + LaneGap <= left);
            if (lane < 0)
            {
                lane = laneEnds.Count;
                laneEnds.Add(0);
            }

            laneEnds[lane] = left + width;
            placed.Add(new TimelineBar(task, left, width, lane));
        }

        return (placed, Math.Max(1, laneEnds.Count));
    }

    /// <summary>
    ///     Operations (jobs) that have tasks among <paramref name="tasks" />: from their start to their end, or to now if they are still
    ///     running (the known job wins; otherwise its tasks give the start, the end and the title). Outside the window: nothing.
    /// </summary>
    public static IReadOnlyList<TimelineJob> Jobs(IEnumerable<TaskDto> tasks, IReadOnlyDictionary<string, JobDto> jobs, TimelineWindow window, DateTimeOffset now)
    {
        var spans = new List<TimelineJob>();
        foreach (var group in tasks.Where(t => !string.IsNullOrEmpty(t.JobId)).GroupBy(t => t.JobId!, StringComparer.Ordinal))
        {
            jobs.TryGetValue(group.Key, out var job);
            var start = job?.StartedAt ?? group.Min(t => t.StartedAt);
            var end = job is not null
                ? job.IsFinished ? job.EndedAt ?? now : now
                : group.Any(t => !t.IsFinished) ? now : group.Max(t => t.EndedAt ?? t.StartedAt);
            if (start > window.End || end < window.Start)
                continue;
            var left = window.Position(start);
            var state = job?.State ?? (group.Any(t => !t.IsFinished) ? JobState.Running : JobState.Ok);
            var title = job?.Title ?? group.Select(t => t.JobTitle).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? group.Key;
            spans.Add(new TimelineJob(group.Key, title, left, Math.Max(window.Position(end) - left, MinBarWidth), state));
        }

        return [.. spans.OrderBy(s => s.Left)];
    }

    /// <summary>
    ///     Timeline rows: one group per datacenter (or PBS server, by name), one row per node that has tasks (by name), with its
    ///     bars and operations.
    /// </summary>
    public static IReadOnlyList<TimelineGroup> Groups(IEnumerable<TaskDto> tasks, IReadOnlyDictionary<string, JobDto> jobs, TimelineWindow window, DateTimeOffset now) =>
    [
        .. tasks
            .GroupBy(t => (t.EndpointKind, t.DatacenterId))
            .Select(dc => new TimelineGroup(dc.First(), dc.First().DatacenterName,
            [
                .. dc.GroupBy(t => t.Node, StringComparer.Ordinal)
                    .OrderBy(n => n.Key, StringComparer.CurrentCultureIgnoreCase)
                    .Select(n =>
                    {
                        var (bars, lanes) = Layout(n, window, now);
                        return new TimelineRow(n.First(), n.Key, bars, lanes, Jobs(n, jobs, window, now));
                    })
            ]))
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Sample.DatacenterId, StringComparer.Ordinal)
    ];
}
