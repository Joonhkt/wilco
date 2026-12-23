using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A history reading (Proxmox RRD): instant (Unix seconds), quantity used and capacity at the same instant.</summary>
/// <param name="Time">Instant of the reading, in Unix seconds (30 min step for the "day" period).</param>
/// <param name="Used">Used (busy cores, bytes…), null if the reading is empty.</param>
/// <param name="Total">Capacity at the same instant (cores, bytes…), null if unknown.</param>
public sealed record UsageSample(long Time, double? Used, double? Total);

/// <summary>Maximum of a series: the fraction (0..1), and the used amount and capacity at that instant.</summary>
public sealed record UsagePeakPoint(long Time, double Fraction, double Used, double Total);

/// <summary>Arc of a ring, in percent of its circumference: start, length, dash pattern (stroke-dasharray) and offset.</summary>
public sealed record PeakArc(double Start, double Length, string DashArray, string DashOffset);

/// <summary>
///     Pure core of the "max 24 h" of the whole application (VM page, dashboard, datacenters, nodes, storages, lab, clients…): maximum
///     of a series, maximum of a TOTAL computed on the aggregated series (point-by-point sum, never the sum of the maxima, which do not
///     occur at the same instant), maximum shown (never below the current value, nothing if it is zero), label, and dashed arc of the rings.
/// </summary>
public static class UsagePeak
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Maximum of a series (gaps and NaN ignored), null without any value.</summary>
    public static double? Max(IEnumerable<double?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        double? peak = null;
        foreach (var value in values)
        {
            if (value is { } v && !double.IsNaN(v) && (peak is null || v > peak))
                peak = v;
        }

        return peak;
    }

    /// <summary>Start of the period of the maxima ("hours of the maxima" setting, 24 h by default), at least 1 h: VM page, client status, MCP.</summary>
    public static DateTimeOffset Since(DateTimeOffset now, int hours) => now.AddHours(-Math.Max(1, hours));

    /// <summary>
    ///     CPU and RAM peaks (fractions 0..1) of a VM over its rrddata readings after <paramref name="since" /> (<see cref="Since" />); RAM
    ///     null without a known capacity.
    /// </summary>
    public static (double? Cpu, double? Memory) OfGuest(IEnumerable<RrdPoint> points, long memTotal, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(points);
        var kept = points.Where(p => p.Time >= since).ToList();
        return (Max(kept.Select(p => p.Cpu)), memTotal > 0 ? Max(kept.Select(p => p.MemUsed / memTotal)) : null);
    }

    /// <summary>Time of the highest reading of a value since <paramref name="since" /> (the first one in case of a tie); null without a reading.</summary>
    public static DateTimeOffset? TimeOfMax(IEnumerable<RrdPoint> points, DateTimeOffset since, Func<RrdPoint, double?> value)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(value);
        DateTimeOffset? at = null;
        double? best = null;
        foreach (var point in points.Where(p => p.Time >= since))
        {
            if (value(point) is { } v && !double.IsNaN(v) && (best is null || v > best))
            {
                best = v;
                at = point.Time;
            }
        }

        return at;
    }

    /// <summary>
    ///     Maximum shown next to the current value: never below the current value (readings from before a start say 0%), and nothing when it
    ///     is zero (VM stopped for more than 24 h: no "max 24 h · 0%").
    /// </summary>
    public static double? Shown(double? peak, double? current)
    {
        var shown = current is { } now && !double.IsNaN(now) && (peak is null || now > peak) ? now : peak;
        return shown is > 0.005 ? Math.Min(shown.Value, 1) : null;
    }

    /// <summary>Like <see cref="Shown" />, but nothing as long as no maximum has been read (API restarted, no history): the current value is not a maximum.</summary>
    public static double? ShownRead(double? peak, double? current) => peak is null ? null : Shown(peak, current);

    /// <summary>
    ///     Level of a load drawn in blue while it is below the first threshold (rings, datacenter cards, cluster map):
    ///     <c>usage-progress</c>, then <c>usage-warning</c> at 70% and <c>usage-critical</c> at 90% (DisplayFormat.UsageLevel).
    /// </summary>
    public static string BlueLevel(double fraction) =>
        DisplayFormat.UsageLevel(fraction) is var level && level == "usage-ok" ? "usage-progress" : level;

    /// <summary>Label hung under the mark: right-aligned near the edge (beyond 80%), otherwise centered under the mark.</summary>
    public static bool LabelAtEnd(double peak) => peak >= 0.8;

    /// <summary>Label left-aligned near the edge (below 20%): centered under the mark, it would overflow the tile ("max 24 h · 2%").</summary>
    public static bool LabelAtStart(double peak) => peak < 0.2;

    /// <summary>Label of the maximum: "max 24 h · 61%".</summary>
    public static string Label(int hours, double peak) =>
        string.Format(_Culture, Messages.Ui_Peak_Label, hours, GuestSheetRules.WholePercent(peak));

    /// <summary>Hover of a bar: "Current 23% · max 24 h 61%" ("—" when the current value is unknown).</summary>
    public static string Title(int hours, double? current, double peak) =>
        string.Format(_Culture, Messages.Ui_Peak_Title, current is { } now ? GuestSheetRules.WholePercent(now) : "—", hours,
            GuestSheetRules.WholePercent(peak));

    /// <summary>
    ///     Addition to an already written hover text ("CPU 23% · 64 threads"): "· max 24 h 61%", or nothing without a maximum to show (not read
    ///     yet, or not above the current value).
    /// </summary>
    public static string Suffix(int hours, double? peak, double current) =>
        Beyond(peak, current) is { } shown ? string.Format(_Culture, Messages.Ui_Peak_Suffix, hours, GuestSheetRules.WholePercent(shown)) : "";

    /// <summary>
    ///     Maximum to write in figures next to the current value: only if it is read and differs from it once rounded (no "65% · max
    ///     24 h 65%"), null otherwise.
    /// </summary>
    public static double? Beyond(double? peak, double current) =>
        peak is not null && Shown(peak, current) is { } shown && GuestSheetRules.WholePercent(shown) != GuestSheetRules.WholePercent(current)
            ? shown
            : null;

    /// <summary>Maximum of a series of a single element (a node, a VM, a storage) since <paramref name="since" />: used / capacity.</summary>
    public static UsagePeakPoint? Peak(IEnumerable<UsageSample> samples, long since) => Aggregate([samples.ToList()], since);

    /// <summary>
    ///     Maximum of a TOTAL (datacenter, cluster, all datacenters, a client's VMs…): at each instant known by ALL the series
    ///     (an element without a reading at that instant would distort the total), sum of used over sum of capacities, plus a constant share
    ///     (<paramref name="constant" />, for example the raw Ceph capacity, without history); then the highest of these fractions.
    ///     Null without any common instant.
    /// </summary>
    public static UsagePeakPoint? Aggregate(IReadOnlyList<IReadOnlyList<UsageSample>> series, long since, (double Used, double Total)? constant = null)
    {
        ArgumentNullException.ThrowIfNull(series);
        if (series.Count == 0)
            return null;

        var known = series.Select(s => s.Where(p => p.Time >= since && p.Used is { } u && !double.IsNaN(u) && p.Total is > 0)
                .GroupBy(p => p.Time).ToDictionary(g => g.Key, g => g.First()))
            .ToList();
        var times = known.Select(k => k.Keys.ToHashSet()).Aggregate((a, b) =>
        {
            a.IntersectWith(b);
            return a;
        });

        UsagePeakPoint? best = null;
        foreach (var time in times.Order())
        {
            var used = known.Sum(k => k[time].Used!.Value) + (constant?.Used ?? 0);
            var total = known.Sum(k => k[time].Total!.Value) + (constant?.Total ?? 0);
            if (total <= 0)
                continue;
            var fraction = Math.Clamp(used / total, 0, 1);
            if (best is null || fraction > best.Fraction)
                best = new UsagePeakPoint(time, fraction, used, total);
        }

        return best;
    }

    /// <summary>
    ///     Dashed arc of a ring between the current value and the maximum (circumference 100): "dash gap" pattern repeated over the length,
    ///     then a blank that covers the rest of the circle; the offset places its start at the end of the fill. Null if the maximum is not above.
    /// </summary>
    public static PeakArc? Arc(double current, double peak, double dash = 1.2, double gap = 1.3)
    {
        var from = Math.Clamp(current, 0, 1) * 100;
        var to = Math.Clamp(peak, 0, 1) * 100;
        if (to - from < 0.5 || dash <= 0 || gap < 0)
            return null;

        var length = to - from;
        var parts = new List<string>();
        var drawn = 0.0;
        while (drawn < length)
        {
            var piece = Math.Min(dash, length - drawn);
            parts.Add(Number(piece));
            drawn += piece;
            var space = Math.Min(gap, length - drawn);
            parts.Add(Number(space));
            drawn += space;
        }

        if (parts.Count % 2 == 1)
            parts.Add("0");
        parts[^1] = Number(double.Parse(parts[^1], CultureInfo.InvariantCulture) + (100 - length));
        return new PeakArc(from, length, string.Join(' ', parts), Number(-from));
    }

    private static string Number(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
