using System.Globalization;
using System.Text;
using Entities.Settings;

namespace Entities.Services;

/// <summary>
///     Load curves of the "Load" block of a node page (pure core, tested): SVG drawings of the curve and of its area, rounded top of
///     scale, peak of the period, step of the points. Coordinates in invariant culture (the French comma would break the drawing).
/// </summary>
public static class LoadChart
{
    /// <summary>
    ///     Duration of a period of the charts (rrddata timeframe). Proxmox returns 70 points, that is a bit more than the period (35 h for
    ///     "day"): the curves are cut at this duration, counted from the last point.
    /// </summary>
    public static TimeSpan Window(string timeframe) => timeframe switch
    {
        "hour" => TimeSpan.FromHours(1),
        "week" => TimeSpan.FromDays(7),
        "month" => TimeSpan.FromDays(30),
        "year" => TimeSpan.FromDays(365),
        _ => TimeSpan.FromDays(1)
    };

    /// <summary>
    ///     Points of a curve brought back to its period (PBS usage over 30 days): without the empty points at the end (the current
    ///     slot, not filled yet, comes back without a value), then cut at <paramref name="window" /> counted from the last filled point: the
    ///     curve goes up to the right edge. The empty points at the start are kept: a few days of history stay at their place on the axis,
    ///     not stretched over the whole period. No filled point: no point.
    /// </summary>
    public static IReadOnlyList<T> Trim<T>(IReadOnlyList<T> points, Func<T, DateTimeOffset> time, Func<T, bool> hasValue, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(hasValue);
        var last = -1;
        for (var i = points.Count - 1; i >= 0 && last < 0; i--)
        {
            if (hasValue(points[i]))
                last = i;
        }

        if (last < 0)
            return [];
        var since = time(points[last]) - window;
        var first = 0;
        while (first < last && time(points[first]) < since)
            first++;
        return [.. points.Skip(first).Take(last - first + 1)];
    }

    /// <summary>
    ///     Ticks of a curve placed point by point: the date of the first point, that of the middle point ("15/10"), then
    ///     <paramref name="lastLabel" />; the axis says the true dates, even with a history shorter than the period.
    /// </summary>
    public static string[] DateTicks(IReadOnlyList<DateTimeOffset> times, string lastLabel)
    {
        ArgumentNullException.ThrowIfNull(times);
        static string Day(DateTimeOffset at) => at.ToLocalTime().ToString("dd/MM", CultureInfo.InvariantCulture);
        return times.Count < 2 ? ["", "", lastLabel] : [Day(times[0]), Day(times[(times.Count - 1) / 2]), lastLabel];
    }

    /// <summary>Highest value of the period and its rank (null without a value).</summary>
    public static (int Index, double Value)? Peak(IReadOnlyList<double?> values)
    {
        (int Index, double Value)? peak = null;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is { } value && (peak is null || value > peak.Value.Value))
                peak = (i, value);
        }

        return peak;
    }

    /// <summary>Step between two points (the most frequent one: a hole in the history does not distort it), null with fewer than two points.</summary>
    public static TimeSpan? Step(IReadOnlyList<DateTimeOffset> times)
    {
        if (times.Count < 2)
            return null;
        return times.Zip(times.Skip(1), (a, b) => b - a)
            .Where(d => d > TimeSpan.Zero)
            .GroupBy(d => d)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .Select(g => (TimeSpan?)g.Key)
            .FirstOrDefault();
    }

    /// <summary>
    ///     Abscissa of each point according to its time: the period <paramref name="window" /> ends at the last point.
    ///     A history shorter than the period (26 days out of "30 d") starts where it starts instead of being stretched over the whole width,
    ///     and a data hole remains a hole; the axis ("−30 d", middle, "now") then tells the truth.
    /// </summary>
    public static double[] Positions(IReadOnlyList<DateTimeOffset> times, TimeSpan window, double width)
    {
        ArgumentNullException.ThrowIfNull(times);
        if (times.Count == 0)
            return [];
        var end = times[^1];
        return [.. times.Select(t => window <= TimeSpan.Zero ? width : Math.Clamp(1 - (end - t) / window, 0, 1) * width)];
    }

    /// <summary>
    ///     Hover areas of a curve according to the time of its points: at most <paramref name="max" /> areas of consecutive
    ///     points; each keeps the rank of its highest point (the tooltip shows the peak of the area, never a random sample: the peak
    ///     announced under the curve is therefore found in the tooltip of its area). The bands touch halfway between two areas, without a gap;
    ///     the first one starts at the first point (the empty space of a short history has no tooltip), the last one ends at the last.
    /// </summary>
    public static IReadOnlyList<ChartHitBand> HitBands(IReadOnlyList<double?> values, IReadOnlyList<double> xs, double width, int max)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(xs);
        var count = values.Count;
        if (count == 0 || xs.Count != count || width <= 0)
            return [];
        var zones = max < 2 || count <= max ? count : max;
        var bands = new List<ChartHitBand>(zones);
        for (var k = 0; k < zones; k++)
        {
            var first = (int)((long)k * count / zones);
            var last = (int)((long)(k + 1) * count / zones) - 1;
            int? peak = null;
            for (var i = first; i <= last; i++)
            {
                if (values[i] is { } value && (peak is null || value > values[peak.Value]!.Value))
                    peak = i;
            }

            var left = k == 0 ? xs[first] : (xs[first - 1] + xs[first]) / 2;
            var right = k == zones - 1 ? xs[last] : (xs[last] + xs[last + 1]) / 2;
            var cursor = right - left <= 0 ? 0 : (xs[peak ?? first] - left) / (right - left) * 100;
            bands.Add(new ChartHitBand(first, last, peak,
                string.Create(CultureInfo.InvariantCulture, $"left:{left / width * 100:0.###}%;width:{(right - left) / width * 100:0.###}%;--cursor:{cursor:0.#}%")));
        }

        return bands;
    }

    /// <summary>
    ///     Drawing of the curve in a <paramref name="width" /> × <paramref name="height" /> frame; a missing point or a hole of more than
    ///     <paramref name="gapSteps" /> steps (<see cref="Gaps" />) cuts the line. Points
    ///     spread evenly, or at their abscissa (<paramref name="xs" />, see <see cref="Positions" />).
    /// </summary>
    public static string Line(IReadOnlyList<double?> values, double top, double width, double height, IReadOnlyList<double>? xs = null, int? gapSteps = null) =>
        string.Join(" ", Segments(values, top, width, height, xs, gapSteps).Select(Path));

    /// <summary>Area under the curve, closed on the axis at each cut.</summary>
    public static string Area(IReadOnlyList<double?> values, double top, double width, double height, IReadOnlyList<double>? xs = null, int? gapSteps = null) =>
        string.Join(" ", Segments(values, top, width, height, xs, gapSteps)
            .Select(points => $"{Path(points)} L{InvariantNumber.Hundredths(points[^1].X)} {InvariantNumber.Hundredths(height)} L{InvariantNumber.Hundredths(points[0].X)} {InvariantNumber.Hundredths(height)} Z"));

    /// <summary>
    ///     Hover areas of a curve of <paramref name="count" /> points: as many as points up to <paramref name="max" />, beyond that
    ///     <paramref name="max" /> points spread evenly (first and last included). One area per point of a one-day curve (1,440 points)
    ///     made more than 20,000 elements per node page, that is 3.6 MB at the first opening; under a pixel, the precision cannot be seen.
    /// </summary>
    public static int[] HitIndexes(int count, int max)
    {
        if (count <= 0)
            return [];
        if (max < 2 || count <= max)
            return [.. Enumerable.Range(0, count)];
        var indexes = new int[max];
        for (var k = 0; k < max; k++)
            indexes[k] = (int)Math.Round(k * (count - 1.0) / (max - 1), MidpointRounding.AwayFromZero);
        return indexes;
    }

    /// <summary>
    ///     Style of the area of the <paramref name="k" />-th point retained by <see cref="HitIndexes" />: band centered on the point, which goes
    ///     halfway to the neighboring retained points (half band at the ends); <c>--cursor</c> places the line on the point within its band.
    /// </summary>
    public static string HitStyle(int[] indexes, int k, int count)
    {
        var step = 100.0 / Math.Max(1, count - 1);
        var here = indexes[k] * step;
        var left = k == 0 ? 0 : (indexes[k - 1] + indexes[k]) / 2.0 * step;
        var right = k == indexes.Length - 1 ? 100 : (indexes[k] + indexes[k + 1]) / 2.0 * step;
        var cursor = right - left <= 0 ? 0 : (here - left) / (right - left) * 100;
        return string.Create(CultureInfo.InvariantCulture, $"left:{left:0.###}%;width:{right - left:0.###}%;--cursor:{cursor:0.#}%");
    }

    /// <summary>Ordinate of a value (frame: the top is <paramref name="top" />, the axis is at the bottom), bounded to the frame.</summary>
    public static double Y(double value, double top, double height) =>
        height - Math.Clamp(top <= 0 ? 0 : value / top, 0, 1) * height;

    /// <summary>Default gap, in curve steps, beyond which the line is cut (<see cref="InterfaceSettings.ChartGapSteps" /> setting).</summary>
    public static int DefaultGapSteps { get; } = int.Parse(InterfaceSettings.ChartGapSteps.Default, CultureInfo.InvariantCulture);

    /// <summary>
    ///     Cuts of a curve placed at its abscissas (<see cref="Positions" />): true at point <c>i</c> when it is farther from the previous
    ///     filled point than <paramref name="gapSteps" /> steps (the most frequent gap between neighboring points;
    ///     <see cref="InterfaceSettings.ChartGapSteps" /> setting, by default <see cref="DefaultGapSteps" />): never a point of
    ///     05:32 linked to that of 23:18 by an 18 h straight line. Without abscissas or with fewer than three points: none.
    /// </summary>
    public static bool[] Gaps(IReadOnlyList<double?> values, IReadOnlyList<double>? xs, int? gapSteps = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var limit = Math.Max(1, gapSteps ?? DefaultGapSteps);
        var gaps = new bool[values.Count];
        if (xs is null || xs.Count < values.Count || values.Count < 3)
            return gaps;
        var pace = xs.Zip(xs.Skip(1), (a, b) => Math.Round(b - a, 6)).Where(d => d > 0)
            .GroupBy(d => d).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (double?)g.Key).FirstOrDefault();
        if (pace is not { } step)
            return gaps;
        double? previous = null;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is null)
                continue;
            gaps[i] = previous is { } before && xs[i] - before > limit * step;
            previous = xs[i];
        }

        return gaps;
    }

    private static List<List<(double X, double Y)>> Segments(IReadOnlyList<double?> values, double top, double width, double height, IReadOnlyList<double>? xs,
        int? gapSteps)
    {
        var segments = new List<List<(double X, double Y)>>();
        List<(double X, double Y)>? current = null;
        var step = values.Count > 1 ? width / (values.Count - 1) : 0;
        var gaps = Gaps(values, xs, gapSteps);
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value)
            {
                current = null;
                continue;
            }

            if (current is null || gaps[i])
                segments.Add(current = []);
            current.Add((xs is not null && i < xs.Count ? xs[i] : i * step, Y(value, top, height)));
        }

        return segments;
    }

    private static string Path(List<(double X, double Y)> points)
    {
        var path = new StringBuilder();
        for (var i = 0; i < points.Count; i++)
            path.Append(i == 0 ? "M" : " L").Append(InvariantNumber.Hundredths(points[i].X)).Append(' ').Append(InvariantNumber.Hundredths(points[i].Y));
        // A single point: a one-pixel line, so that it can be seen.
        if (points.Count == 1)
            path.Append(" L").Append(InvariantNumber.Hundredths(points[0].X + 0.5)).Append(' ').Append(InvariantNumber.Hundredths(points[0].Y));
        return path.ToString();
    }
}

/// <summary>A hover area of a curve: ranks of the points it covers, rank of the highest one (null without a value) and style of the band.</summary>
public sealed record ChartHitBand(int First, int Last, int? Peak, string Style);
