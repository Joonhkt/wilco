using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>Point of a live curve; without a value: a hole (datacenter unreachable, object absent from the reading).</summary>
public readonly record struct LivePoint(DateTimeOffset At, double? Value);

/// <summary>
///     SVG drawing of a curve (pure core): the line, the area under the line (closed at the bottom of the frame) and the abscissa of each point in %
///     of the width, for the hover tooltip.
/// </summary>
public sealed record LiveTrace(string Line, string Area, IReadOnlyList<double> Xs)
{
    public static LiveTrace Empty { get; } = new("", "", []);
}

/// <summary>
///     Live curves: series derived from the readings (node, VM, Ceph, cluster), round scale and SVG drawing. Coordinates in
///     InvariantCulture: a decimal comma would break the SVG.
/// </summary>
public static class LivePlot
{
    private static readonly double[] _Steps = [1, 2, 2.5, 4, 5, 10];

    /// <summary>
    ///     Top of the scale: the given cap (1 for a fraction), otherwise the biggest value rounded up to a round value
    ///     (1, 2, 2.5, 4, 5 × 10ⁿ); 1 without a positive value.
    /// </summary>
    public static double Top(IEnumerable<double?> values, double? ceiling = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (ceiling is > 0)
            return ceiling.Value;
        var max = values.OfType<double>().Where(double.IsFinite).DefaultIfEmpty(0).Max();
        return max > 0 ? Nice(max) : 1;
    }

    /// <summary>Round value just above: 0.7 → 1; 180 → 200; 2,100 → 2,500; 3,100 → 4,000.</summary>
    public static double Nice(double value)
    {
        if (value <= 0 || !double.IsFinite(value))
            return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in _Steps)
        {
            // Floating-point tolerance: 250 stays 250, not 400.
            if (value <= step * power * (1 + 1e-9))
                return step * power;
        }

        return 10 * power;
    }

    /// <summary>
    ///     Drawing of a series over the window that ends at <paramref name="end" />: abscissa according to the time of the point, ordinate according to
    ///     <paramref name="top" /> (bounded to the frame, 1 px of margin at top and bottom). A point without a value cuts the line; points outside the
    ///     window are discarded.
    /// </summary>
    public static LiveTrace Trace(IReadOnlyList<LivePoint> points, DateTimeOffset end, TimeSpan window, double top, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (window <= TimeSpan.Zero || width <= 0 || height <= 0)
            return LiveTrace.Empty;
        var start = end - window;
        var scale = top > 0 ? top : 1;
        var line = new StringBuilder();
        var area = new StringBuilder();
        var xs = new List<double>();
        var segment = new List<(double X, double Y)>();

        foreach (var point in points)
        {
            if (point.At < start || point.At > end)
                continue;
            var x = (point.At - start) / window * width;
            if (point.Value is not { } value || !double.IsFinite(value))
            {
                Flush(segment, line, area, height);
                continue;
            }

            var y = height - 1 - Math.Clamp(value / scale, 0, 1) * (height - 2);
            segment.Add((x, y));
            xs.Add(Math.Round(x / width * 100, 1));
        }

        Flush(segment, line, area, height);
        return xs.Count == 0 ? LiveTrace.Empty : new LiveTrace(line.ToString(), area.ToString(), xs);
    }

    /// <summary>Points kept by <see cref="Trace" /> (in the window, with a value), in the same order as its abscissas.</summary>
    public static IReadOnlyList<LivePoint> Shown(IReadOnlyList<LivePoint> points, DateTimeOffset end, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(points);
        var start = end - window;
        return [.. points.Where(p => p.At >= start && p.At <= end && p.Value is { } v && double.IsFinite(v))];
    }

    /// <summary>Last known value of the series, null if there is none.</summary>
    public static double? Last(IReadOnlyList<LivePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        for (var i = points.Count - 1; i >= 0; i--)
        {
            if (points[i].Value is { } value)
                return value;
        }

        return null;
    }

    /// <summary>Biggest value of the series, null if there is none.</summary>
    public static double? Max(IReadOnlyList<LivePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        return points.Select(p => p.Value).OfType<double>().DefaultIfEmpty(double.NaN).Max() is var max && double.IsNaN(max) ? null : max;
    }

    // --- Series derived from the readings ---

    /// <summary>Series of a node; an unreachable reading or one without this node gives a hole.</summary>
    public static IReadOnlyList<LivePoint> Node(IEnumerable<LiveSampleDto> samples, string node, Func<LiveMeasures, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable ? s.Nodes.FirstOrDefault(n => n.Node == node)?.Measures is { } m ? pick(m) : null : null))];
    }

    /// <summary>
    ///     Last known value of a node, read from the most recent reading towards the oldest: the same as
    ///     <c>Last(Node(samples, node, pick))</c>, without building the whole series (datacenter map, at each reading).
    /// </summary>
    public static double? NodeLast(IReadOnlyList<LiveSampleDto> samples, string node, Func<LiveMeasures, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        for (var i = samples.Count - 1; i >= 0; i--)
        {
            if (samples[i].Reachable && samples[i].Nodes.FirstOrDefault(n => n.Node == node)?.Measures is { } m && pick(m) is { } value)
                return value;
        }

        return null;
    }

    /// <summary>Series of a VM; an unreachable reading or one without this VM gives a hole.</summary>
    public static IReadOnlyList<LivePoint> Guest(IEnumerable<LiveSampleDto> samples, int vmId, Func<LiveMeasures, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable ? s.Guests.FirstOrDefault(g => g.VmId == vmId)?.Measures is { } m ? pick(m) : null : null))];
    }

    /// <summary>Keys of the interfaces (net0…) or disks (scsi0…) of a VM from the readings, in natural order; empty without a per-element series.</summary>
    public static IReadOnlyList<string> GuestKeys(IEnumerable<LiveSampleDto> samples, int vmId, bool disks)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return GuestLiveRates.Order(samples.Where(s => s.Reachable).SelectMany(s => s.Guests.Where(g => g.VmId == vmId))
            .SelectMany(g => disks ? (g.Disks ?? []).Select(d => d.Key) : (g.Nics ?? []).Select(n => n.Key)).Distinct(StringComparer.Ordinal));
    }

    /// <summary>Series of a network interface of a VM; a reading without it (or unreachable) gives a hole.</summary>
    public static IReadOnlyList<LivePoint> GuestNic(IEnumerable<LiveSampleDto> samples, int vmId, string key, Func<NicRate, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable && s.Guests.FirstOrDefault(g => g.VmId == vmId)?.Nics?.FirstOrDefault(n => n.Key == key) is { } n ? pick(n) : null))];
    }

    /// <summary>Series of a disk of a VM; a reading without it (or unreachable) gives a hole.</summary>
    public static IReadOnlyList<LivePoint> GuestDisk(IEnumerable<LiveSampleDto> samples, int vmId, string key, Func<DiskRate, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable && s.Guests.FirstOrDefault(g => g.VmId == vmId)?.Disks?.FirstOrDefault(d => d.Key == key) is { } d ? pick(d) : null))];
    }

    /// <summary>Series of Ceph; an unreachable reading or one without Ceph gives a hole.</summary>
    public static IReadOnlyList<LivePoint> Ceph(IEnumerable<LiveSampleDto> samples, Func<LiveCephMeasures, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable && s.Ceph is { } c ? pick(c) : null))];
    }

    /// <summary>
    ///     Cluster CPU: average of the CPU of the nodes, weighted by their threads when they are known (<paramref name="threads" />), like
    ///     Proxmox; hole without a read node.
    /// </summary>
    public static IReadOnlyList<LivePoint> ClusterCpu(IEnumerable<LiveSampleDto> samples, IReadOnlyDictionary<string, int>? threads = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable ? WeightedCpu(s.Nodes, threads) : null))];
    }

    /// <summary>Cluster RAM: used over total of the read nodes (fraction); hole without a read node.</summary>
    public static IReadOnlyList<LivePoint> ClusterMemory(IEnumerable<LiveSampleDto> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable ? Memory(s.Nodes) : null))];
    }

    /// <summary>RAM as a fraction (used over total), null without a total.</summary>
    public static double? MemoryRatio(LiveMeasures measures)
    {
        ArgumentNullException.ThrowIfNull(measures);
        return measures is { MemUsed: { } used, MemTotal: > 0 and var total } ? Math.Clamp((double)used / total, 0, 1) : null;
    }

    /// <summary>
    ///     Network throughput of the tile of a running VM: the last live reading (inbound + outbound) when it is not zero; without a live
    ///     reading (the first one has no throughput: two are needed) or at 0, the last point of the history, that of the Activity block (otherwise
    ///     the tile says "0" when Activity says "11 · 3"); the live 0 only without history; null without anything.
    /// </summary>
    public static double? NetworkRate(double? live, IReadOnlyList<double> historyIn, IReadOnlyList<double> historyOut)
    {
        ArgumentNullException.ThrowIfNull(historyIn);
        ArgumentNullException.ThrowIfNull(historyOut);
        if (live is > 0)
            return live;
        var history = historyIn.Count > 0 || historyOut.Count > 0 ? Sum(historyIn.Count > 0 ? historyIn[^1] : null, historyOut.Count > 0 ? historyOut[^1] : null) : null;
        return history is > 0 ? history : live ?? history;
    }

    /// <summary>
    ///     Figures of the Network tile of a running VM: the total and the two throughputs of the legend come from the same reading (the last
    ///     live one, or, at 0 live, the last point of the history like <see cref="NetworkRate" />), and the total is the sum of the two
    ///     throughputs as displayed (whole bytes): "2 B/s" in big no longer sits next to "0 B/s" inbound and "0 B/s" outbound.
    /// </summary>
    public static (double? Total, double? In, double? Out) NetworkFigures(double? liveIn, double? liveOut, IReadOnlyList<double> historyIn, IReadOnlyList<double> historyOut)
    {
        ArgumentNullException.ThrowIfNull(historyIn);
        ArgumentNullException.ThrowIfNull(historyOut);
        var live = Sum(liveIn, liveOut);
        var rate = NetworkRate(live, historyIn, historyOut);
        var (rateIn, rateOut) = live is not > 0 && rate is > 0
            ? (historyIn.Count > 0 ? historyIn[^1] : (double?)null, historyOut.Count > 0 ? historyOut[^1] : (double?)null)
            : (liveIn, liveOut);
        double? Whole(double? value) => value is null ? null : Math.Truncate(Math.Max(0, value.Value));
        return (Sum(Whole(rateIn), Whole(rateOut)), rateIn, rateOut);
    }

    /// <summary>Maximum of one or two series (disk: read and write, network: inbound and outbound): empty points (NaN, infinity) are ignored; null without any point.</summary>
    public static double? Maximum(IReadOnlyList<double> first, IReadOnlyList<double>? second = null)
    {
        ArgumentNullException.ThrowIfNull(first);
        var kept = first.Concat(second ?? []).Where(double.IsFinite).ToList();
        return kept.Count == 0 ? null : kept.Max();
    }

    /// <summary>
    ///     Places the "max …" label of the dashed line of a curve: above the line, on the right; under the line when it is
    ///     too high to hold it; in that case, on the left if the curve passes under the label on the right (high end of curve) and not on the left.
    ///     The maximum being the highest point, the curve never passes above the line: only the "under the line" case can overlap.
    /// </summary>
    /// <param name="first">Main series.</param>
    /// <param name="second">Second series, or null.</param>
    /// <param name="top">Cap of the axis, as for the drawing.</param>
    /// <param name="height">Height of the drawing (the curve keeps 1 unit of margin at top and bottom).</param>
    /// <param name="labelHeight">Height of the label, in the same unit as <paramref name="height" />.</param>
    /// <param name="labelShare">Share of the width taken by the label, at each edge.</param>
    public static (bool Below, bool Left) MaxLabelPlacement(IReadOnlyList<double> first, IReadOnlyList<double>? second, double top, double height = 60, double labelHeight = 12, double labelShare = 0.35)
    {
        ArgumentNullException.ThrowIfNull(first);
        double Y(double value) => height - Math.Clamp(value / top, 0, 1) * (height - 2) - 1;
        if (Maximum(first, second) is not { } peak)
            return (false, false);
        var peakY = Y(peak);
        if (peakY >= labelHeight + 2)
            return (false, false);
        var limit = peakY + labelHeight + 1;
        bool Busy(IReadOnlyList<double>? values, bool rightEdge)
        {
            if (values is not { Count: >= 2 })
                return false;
            for (var i = 0; i < values.Count; i++)
            {
                var x = i / (double)(values.Count - 1);
                if ((rightEdge ? x >= 1 - labelShare : x <= labelShare) && double.IsFinite(values[i]) && Y(values[i]) <= limit)
                    return true;
            }

            return false;
        }

        var rightBusy = Busy(first, true) || Busy(second, true);
        return (true, rightBusy && !(Busy(first, false) || Busy(second, false)));
    }

    /// <summary>
    ///     Values read by the two dotted reference lines of the big curve ("the line must indicate the value"): the top
    ///     of the scale and its half, formatted like the tooltip of the curve. <c>FromTop</c> = position of the line as a fraction of the height.
    /// </summary>
    public static IReadOnlyList<(double FromTop, string Text)> GridLabels(double top, Func<double, string> format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return [(0, format(top)), (0.5, format(top / 2))];
    }

    /// <summary>A line label goes under it when it is too close to the top of the drawing to hold it above.</summary>
    public static bool LabelBelow(double fromTop) => fromTop < 0.15;

    /// <summary>Sum of two throughputs (inbound + outbound, read + write); null if both are missing.</summary>
    public static double? Sum(double? first, double? second) => first is null && second is null ? null : (first ?? 0) + (second ?? 0);

    /// <summary>
    ///     Since when the datacenter has not been answering: the time of the first unreachable reading of the series that ends the history; null if it
    ///     answers (last reading reachable) or without a reading.
    /// </summary>
    public static DateTimeOffset? DownSince(IReadOnlyList<LiveSampleDto> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        DateTimeOffset? since = null;
        for (var i = samples.Count - 1; i >= 0 && !samples[i].Reachable; i--)
            since = samples[i].At;
        return since;
    }

    /// <summary>End of the window of the curves: the time of the outage if the datacenter no longer answers (frozen curve), otherwise the last reading.</summary>
    public static DateTimeOffset End(IReadOnlyList<LiveSampleDto> samples, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return DownSince(samples) ?? (samples.Count > 0 ? samples[^1].At : now);
    }

    /// <summary>Number formatted for SVG (decimal point, two decimals at most).</summary>
    public static string Number(double value) => InvariantNumber.Hundredths(value);

    private static double? WeightedCpu(IReadOnlyList<LiveNodePoint> nodes, IReadOnlyDictionary<string, int>? threads)
    {
        double sum = 0, weight = 0;
        foreach (var node in nodes)
        {
            if (node.Measures.Cpu is not { } cpu)
                continue;
            var w = threads is not null && threads.TryGetValue(node.Node, out var count) && count > 0 ? count : 1;
            sum += cpu * w;
            weight += w;
        }

        return weight > 0 ? sum / weight : null;
    }

    private static double? Memory(IReadOnlyList<LiveNodePoint> nodes)
    {
        long used = 0, total = 0;
        foreach (var node in nodes)
        {
            if (node.Measures is not { MemUsed: { } u, MemTotal: > 0 and var t })
                continue;
            used += u;
            total += t;
        }

        return total > 0 ? (double)used / total : null;
    }

    private static void Flush(List<(double X, double Y)> segment, StringBuilder line, StringBuilder area, double height)
    {
        if (segment.Count == 0)
            return;
        // A single point: a short line, so that it can be seen.
        if (segment.Count == 1)
            segment.Add((segment[0].X + 0.5, segment[0].Y));
        var first = true;
        foreach (var (x, y) in segment)
        {
            line.Append(first ? (line.Length == 0 ? "M" : " M") : " L").Append(Number(x)).Append(',').Append(Number(y));
            first = false;
        }

        area.Append(area.Length == 0 ? "M" : " M").Append(Number(segment[0].X)).Append(',').Append(Number(height));
        foreach (var (x, y) in segment)
            area.Append(" L").Append(Number(x)).Append(',').Append(Number(y));
        area.Append(" L").Append(Number(segment[^1].X)).Append(',').Append(Number(height)).Append(" Z");
        segment.Clear();
    }
}
