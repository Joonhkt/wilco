using Entities.Models;

namespace Entities.Services;

/// <summary>Point of a trend: date and occupancy (fraction 0..1).</summary>
public sealed record TrendPoint(DateTimeOffset Time, double Value);

/// <summary>
///     Projection of a trend (recent pace): retained slope per day, latest measurement, date and days before the threshold (null: stable,
///     decreasing, or beyond ten years), retained window (days) and the two compared slopes (30 days, long window of <paramref name="LongDays" />).
/// </summary>
public sealed record TrendProjection(double PerDay, double Now, DateTimeOffset? ReachesAt, int? DaysLeft, int WindowDays = 0, double? ShortPerDay = null,
    double? LongPerDay = null, int LongDays = 0);

/// <summary>A day of activity: tasks finished without error and failed.</summary>
public sealed record DayActivity(DateOnly Day, int Succeeded, int Failed);

/// <summary>RAM of a node seen for N+1: used, reserved (what it would take over if another node failed), free.</summary>
public sealed record NodeRamShare(string Node, long Total, long Used, long Reserved)
{
    public long Free => Math.Max(0, Total - Used - Reserved);
}

/// <summary>RAM waterfall of one or more datacenters: total, N+1 reserve, used, free.</summary>
public sealed record RamWaterfall(long Total, long Reserved, long Used, long Free);

/// <summary>Computations of the home dashboard charts (pure core): RAM trend, tasks per day, N+1 reserve, little-used vCPUs.</summary>
public static class DashboardCharts
{
    private const int MaxDays = 3650;
    private const int ShortWindowDays = 30;

    /// <summary>
    ///     Used RAM of the online nodes of a datacenter (fraction); null when no node is seen (operator of a pool, with no right on
    ///     the nodes): the "Lab · RAM 0.0 %" line is no longer shown.
    /// </summary>
    public static double? OnlineRam(IEnumerable<NodeSummary> nodes, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var online = nodes.Where(n => n.DatacenterId == datacenterId && n.Online).ToList();
        var total = online.Sum(n => n.MemTotal);
        return total > 0 ? (double)online.Sum(n => n.MemUsed) / total : null;
    }

    /// <summary>
    ///     Is the loaded task list cut at the cap of the Tasks page: at least <paramref name="minimum" /> finished tasks (the cap
    ///     does not go below) and the oldest one dates from after the first day of the count (<paramref name="firstDay" />): the old days
    ///     of a per-day count may then be empty or partial.
    /// </summary>
    public static bool TasksCapped(IEnumerable<TaskDto> tasks, DateOnly firstDay, TimeZoneInfo zone, int minimum)
    {
        var finished = tasks.Where(t => t.IsFinished).ToList();
        return finished.Count >= minimum && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(finished.Min(t => t.StartedAt), zone).DateTime) > firstDay;
    }

    /// <summary>RAM of several nodes, point by point: sum of used RAM over sum of total RAM of the nodes that have a value.</summary>
    public static IReadOnlyList<TrendPoint> RamSeries(IEnumerable<IReadOnlyList<NodeRrdPointDto>> nodes) =>
        nodes.SelectMany(n => n)
            .Where(p => p is { MemUsed: not null, MemTotal: > 0 })
            .GroupBy(p => p.Time)
            .Select(g => new TrendPoint(g.Key, g.Sum(p => p.MemUsed!.Value) / g.Sum(p => p.MemTotal!.Value)))
            .OrderBy(p => p.Time)
            .ToList();

    /// <summary>
    ///     Recent pace of a series, extended up to the threshold: least squares line over the maxima of each day, computed over the
    ///     last 30 days and over the last <paramref name="recentDays" />; the steeper of the two is retained (pessimistic: old quiet
    ///     months do not dilute a recent rise). The projection starts from the latest measurement. Null below three points or below
    ///     <paramref name="minDays" /> days of history.
    /// </summary>
    public static TrendProjection? Project(IReadOnlyList<TrendPoint> points, double threshold, DateTimeOffset now, int minDays = 0, int recentDays = 90)
    {
        if (points.Count < 3 || HistoryDays(points) < minDays)
            return null;
        var peaks = DailyMaxima(points);
        var shortDays = Math.Min(ShortWindowDays, recentDays);
        var longDays = Math.Max(ShortWindowDays, recentDays);
        var shortSlope = WindowSlope(peaks, now.AddDays(-shortDays));
        var longSlope = WindowSlope(peaks, now.AddDays(-longDays));
        var slope = shortSlope is null ? longSlope : longSlope is null ? shortSlope : Math.Max(shortSlope.Value, longSlope.Value);
        var usedDays = slope is null ? 0 : shortSlope is not null && (longSlope is null || shortSlope.Value >= longSlope.Value) ? shortDays : longDays;
        if (slope is null)
        {
            // No window has three days of measurements (old series): the whole series.
            slope = WindowSlope(peaks, DateTimeOffset.MinValue);
            if (slope is null)
                return null;
            usedDays = (int)Math.Ceiling(HistoryDays(points));
        }

        var last = points[^1].Value;
        if (last >= threshold)
            return new TrendProjection(slope.Value, last, now, 0, usedDays, shortSlope, longSlope, longDays);
        if (slope <= 0)
            return new TrendProjection(slope.Value, last, null, null, usedDays, shortSlope, longSlope, longDays);
        var days = (threshold - last) / slope.Value;
        return days > MaxDays
            ? new TrendProjection(slope.Value, last, null, null, usedDays, shortSlope, longSlope, longDays)
            : new TrendProjection(slope.Value, last, now.AddDays(days), (int)Math.Ceiling(days - 1e-6), usedDays, shortSlope, longSlope, longDays);
    }

    /// <summary>The highest point of each day (UTC), in order.</summary>
    private static List<TrendPoint> DailyMaxima(IReadOnlyList<TrendPoint> points) =>
        points.GroupBy(p => DateOnly.FromDateTime(p.Time.UtcDateTime))
            .OrderBy(g => g.Key)
            .Select(g => g.MaxBy(p => p.Value)!)
            .ToList();

    /// <summary>Least squares slope per day over the maxima after <paramref name="since" />; null below three days.</summary>
    private static double? WindowSlope(List<TrendPoint> peaks, DateTimeOffset since)
    {
        var window = peaks.Where(p => p.Time >= since).ToList();
        if (window.Count < 3)
            return null;
        var xs = window.Select(p => (p.Time - window[0].Time).TotalDays).ToList();
        var meanX = xs.Average();
        var meanY = window.Average(p => p.Value);
        var sxx = xs.Sum(x => (x - meanX) * (x - meanX));
        return sxx <= 0 ? null : xs.Select((x, i) => (x - meanX) * (window[i].Value - meanY)).Sum() / sxx;
    }

    /// <summary>Days covered by a series (from the first to the last point).</summary>
    public static double HistoryDays(IReadOnlyList<TrendPoint> points) => points.Count < 2 ? 0 : (points[^1].Time - points[0].Time).TotalDays;

    /// <summary>Tasks finished over the last <paramref name="days" /> days (today included), per local day; a day without a task counts zero.</summary>
    public static IReadOnlyList<DayActivity> TasksByDay(IEnumerable<TaskDto> tasks, DateTimeOffset now, TimeZoneInfo zone, int days)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = today.AddDays(1 - days);
        var byDay = tasks.Where(t => t.IsFinished)
            .GroupBy(t => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t.StartedAt, zone).DateTime))
            .Where(g => g.Key >= first && g.Key <= today)
            .ToDictionary(g => g.Key, g => (Ok: g.Count(t => t.State != TaskState.Error), Failed: g.Count(t => t.State == TaskState.Error)));
        return Enumerable.Range(0, days).Select(i => first.AddDays(i))
            .Select(d => byDay.TryGetValue(d, out var c) ? new DayActivity(d, c.Ok, c.Failed) : new DayActivity(d, 0, 0))
            .ToList();
    }

    /// <summary>
    ///     RAM of each online node: used, and reserved for N+1 — its share of the RAM used by the VMs of the biggest other node if it
    ///     failed, spread over the remaining nodes, within the limit of its free RAM.
    /// </summary>
    public static IReadOnlyList<NodeRamShare> RamShares(IReadOnlyList<NodeCapacityDto> nodes)
    {
        var online = nodes.Where(n => n is { Online: true, MemTotal: > 0 }).ToList();
        return online.Select(n =>
        {
            var worst = online.Where(o => o.Node != n.Node).Select(o => o.LossUsedMem).DefaultIfEmpty(0).Max();
            var share = online.Count > 1 ? worst / (online.Count - 1) : 0;
            return new NodeRamShare(n.Node, n.MemTotal, n.MemUsed, Math.Min(share, Math.Max(0, n.MemTotal - n.MemUsed)));
        }).ToList();
    }

    /// <summary>RAM waterfall: sum of the nodes.</summary>
    public static RamWaterfall Waterfall(IEnumerable<NodeRamShare> shares)
    {
        var list = shares.ToList();
        return new RamWaterfall(list.Sum(s => s.Total), list.Sum(s => s.Reserved), list.Sum(s => s.Used), list.Sum(s => s.Free));
    }

    /// <summary>Running VMs with at least 2 vCPUs whose peak CPU (otherwise the current one) stays below <paramref name="idle" /> (fraction).</summary>
    public static bool IdleVcpu(GuestSummary guest, double idle) =>
        guest is { IsRunning: true, IsTemplate: false, CpuCores: >= 2 } && (guest.CpuPeak ?? guest.CpuUsage) < idle;

    /// <summary>
    ///     CPU of a node (fraction) over the <paramref name="hours" /> hours ending at <paramref name="now" />, in order: the average
    ///     of each quarter hour (Proxmox gives one measurement per minute), dated with its last measurement.
    /// </summary>
    public static IReadOnlyList<TrendPoint> CpuSeries(IEnumerable<NodeRrdPointDto> points, DateTimeOffset now, int hours = 24)
    {
        var start = now.AddHours(-hours);
        return points.Where(p => p.Cpu is not null && p.Time > start && p.Time <= now)
            .GroupBy(p => (long)((p.Time - start).TotalMinutes / 15))
            .OrderBy(g => g.Key)
            .Select(g => new TrendPoint(g.Max(p => p.Time), Math.Clamp(g.Average(p => p.Cpu!.Value), 0, 1)))
            .ToList();
    }

    /// <summary>
    ///     RAM of a node hour by hour over the <paramref name="hours" /> hours ending at <paramref name="now" />: the maximum of
    ///     each hour (fraction), oldest to most recent; null for an hour without measurement.
    /// </summary>
    public static IReadOnlyList<double?> HourlyRam(IEnumerable<NodeRrdPointDto> points, DateTimeOffset now, int hours = 24)
    {
        var start = now.AddHours(-hours);
        var cells = new double?[hours];
        foreach (var p in points.Where(p => p is { MemUsed: not null, MemTotal: > 0 } && p.Time > start && p.Time <= now))
        {
            var index = Math.Min(hours - 1, (int)((p.Time - start).TotalHours));
            var value = Math.Clamp(p.MemUsed!.Value / p.MemTotal!.Value, 0, 1);
            cells[index] = Math.Max(cells[index] ?? 0, value);
        }

        return cells;
    }

    /// <summary>
    ///     Who takes the RAM: the <paramref name="top" /> running VMs with the most (allocated RAM), then the others grouped (last
    ///     item, without number), from biggest to smallest.
    /// </summary>
    public static IReadOnlyList<RamHolder> RamHolders(IEnumerable<GuestSummary> guests, int top)
    {
        var running = guests.Where(g => g is { IsRunning: true, IsTemplate: false, MemTotal: > 0 })
            .OrderByDescending(g => g.MemTotal).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
        var holders = running.Take(top).Select(g => new RamHolder(g.Name, g.DatacenterId, g.VmId, g.MemTotal, 1)).ToList();
        var rest = running.Skip(top).ToList();
        if (rest.Count > 0)
            holders.Add(new RamHolder("", null, null, rest.Sum(g => g.MemTotal), rest.Count));
        return holders.OrderByDescending(h => h.Bytes).ToList();
    }

    /// <summary>
    ///     "Squarified" treemap (Bruls, Huizing, van Wijk): one rectangle per value, in the given order (biggest to smallest),
    ///     as 0..1 fractions of an area with proportions <paramref name="aspect" /> (width / height). A zero value has no rectangle.
    /// </summary>
    public static IReadOnlyList<TreemapTile> Treemap(IReadOnlyList<long> values, double aspect)
    {
        var total = values.Where(v => v > 0).Sum();
        if (total <= 0 || aspect <= 0)
            return [];
        // Area of surface 1: width aspect × height 1, brought back to fractions at the end.
        var areas = values.Select((v, i) => (Index: i, Area: v > 0 ? aspect * v / total : 0)).Where(a => a.Area > 0).ToList();
        var tiles = new List<TreemapTile>();
        double x = 0, y = 0, w = aspect, h = 1;
        var row = new List<(int Index, double Area)>();
        foreach (var item in areas)
        {
            var side = Math.Min(w, h);
            if (row.Count == 0 || Worst([.. row, item], side) <= Worst(row, side))
            {
                row.Add(item);
                continue;
            }

            Lay(row);
            row = [item];
        }

        if (row.Count > 0)
            Lay(row);
        return tiles.OrderBy(t => t.Index).ToList();

        void Lay(List<(int Index, double Area)> items)
        {
            var sum = items.Sum(i => i.Area);
            if (w >= h)
            {
                var column = sum / h;
                var top = y;
                foreach (var (index, area) in items)
                {
                    tiles.Add(new TreemapTile(index, x / aspect, top, column / aspect, area / column));
                    top += area / column;
                }

                x += column;
                w -= column;
            }
            else
            {
                var line = sum / w;
                var left = x;
                foreach (var (index, area) in items)
                {
                    tiles.Add(new TreemapTile(index, left / aspect, y, area / line / aspect, line));
                    left += area / line;
                }

                y += line;
                h -= line;
            }
        }
    }

    // Worst width / height ratio of a row laid along one side.
    private static double Worst(IReadOnlyList<(int Index, double Area)> row, double side)
    {
        var sum = row.Sum(r => r.Area);
        var max = row.Max(r => r.Area);
        var min = row.Min(r => r.Area);
        return Math.Max(side * side * max / (sum * sum), sum * sum / (side * side * min));
    }
}

/// <summary>VM that takes RAM (allocated RAM, bytes); <see cref="Count" /> &gt; 1 and without number: the other VMs grouped.</summary>
public sealed record RamHolder(string Name, string? DatacenterId, int? VmId, long Bytes, int Count)
{
    public bool IsRest => VmId is null;
}

/// <summary>Rectangle of a treemap: rank of the value, position and size as 0..1 fractions of the area.</summary>
public sealed record TreemapTile(int Index, double X, double Y, double Width, double Height);
