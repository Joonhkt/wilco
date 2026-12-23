namespace Entities.Services;

/// <summary>One-hour curves of the CPU pressure and IOwait blocks (pure rules): rrddata reading of the nodes, reduced to a few regular steps.</summary>
public static class WallCurves
{
    /// <summary>Step of a displayed curve.</summary>
    public const int Steps = 30;

    /// <summary>Minimum points (one minute each) to say there is a measurement: under ten minutes of collection, "No measurement yet".</summary>
    public const int MinPoints = 10;

    /// <summary>Reduces the points to <see cref="Steps" /> regular steps between <paramref name="from" /> and <paramref name="to" /> (average of each step; null: no point).</summary>
    public static IReadOnlyList<double?> Resample(IEnumerable<(DateTimeOffset Time, double? Value)> points, DateTimeOffset from, DateTimeOffset to)
    {
        var span = (to - from).TotalSeconds;
        var sums = new double[Steps];
        var counts = new int[Steps];
        if (span > 0)
        {
            foreach (var (time, value) in points.Where(p => p.Value is not null && p.Time >= from && p.Time <= to))
            {
                var step = Math.Min(Steps - 1, (int)((time - from).TotalSeconds / span * Steps));
                sums[step] += value!.Value;
                counts[step]++;
            }
        }

        return [.. Enumerable.Range(0, Steps).Select(i => counts[i] == 0 ? (double?)null : sums[i] / counts[i])];
    }

    /// <summary>Step-by-step average of several curves (steps without a measurement are ignored; null if none has one).</summary>
    public static IReadOnlyList<double?> Average(IReadOnlyList<IReadOnlyList<double?>> curves) =>
        [.. Enumerable.Range(0, Steps).Select(i => curves.Select(c => c[i]).Where(v => v is not null).Select(v => v!.Value).ToList() is { Count: > 0 } v
            ? (double?)v.Average() : null)];

    /// <summary>Step-by-step highest value of several curves (Chart, "value kept: the highest").</summary>
    public static IReadOnlyList<double?> Peak(IReadOnlyList<IReadOnlyList<double?>> curves) =>
        [.. Enumerable.Range(0, Steps).Select(i => curves.Select(c => c[i]).Where(v => v is not null).Select(v => v!.Value).ToList() is { Count: > 0 } v
            ? (double?)v.Max() : null)];

    /// <summary>
    ///     Format of the times under a chart: the time up to a 12 h window; beyond that, the day too (over 24 h, both ends fell
    ///     at the same time: "22:32 … 22:32"); the day alone beyond 30 h.
    /// </summary>
    public static string AxisFormat(TimeSpan window) => window.TotalHours > 30 ? "dd/MM" : window.TotalHours > 12 ? "dd/MM HH:mm" : "HH:mm";

    /// <summary>Enough measurements (number of points read) to plot?</summary>
    public static bool Enough(int points) => points >= MinPoints;
}
