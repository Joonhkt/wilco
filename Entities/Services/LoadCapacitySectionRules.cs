using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Reports › Load and optimization › capacity, sections under the top of the page: pure display core (scales, stacked area as
///     SVG points, bar widths in %, source / period / step tooltip). No capacity rule: everything comes from <see cref="LoadCapacityDto" />.
/// </summary>
public static class LoadCapacitySectionRules
{
    /// <summary>A segment of the bar of a host (VM, other VMs).</summary>
    public sealed record HostSegment(string Label, double Width, string Kind, string Tip);

    /// <summary>The three polygons of the stacked area (SVG points), from bottom to top: other, ci, dev.</summary>
    public sealed record StackedAreas(string Other, string Ci, string Dev, double Top);

    /// <summary>The RAM holds without the biggest node: the missing CPU (Fits false) does not make the RAM bar red.</summary>
    public static bool N1RamFits(LoadN1Dto n1)
    {
        ArgumentNullException.ThrowIfNull(n1);
        return n1.RamMissing is not > 0;
    }

    private static CultureInfo _Invariant => CultureInfo.InvariantCulture;

    /// <summary>Smallest "nice" number (1, 2, 5, 10, 20, 50…) at least equal to the value; 1 without a positive value.</summary>
    public static double NiceMax(double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            return 1;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in (double[])[1, 2, 5, 10])
        {
            if (value <= step * magnitude + 1e-9)
            {
                return step * magnitude;
            }
        }

        return 10 * magnitude;
    }

    /// <summary>
    ///     Tighter scale than <see cref="NiceMax" /> (1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10…): 12 cores give 15 and not 20, the curve keeps its
    ///     height. Without a positive value: 1.
    /// </summary>
    public static double FineMax(double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            return 1;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in (double[])[1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10])
        {
            if (value <= step * magnitude + 1e-9)
            {
                return step * magnitude;
            }
        }

        return 10 * magnitude;
    }

    /// <summary>
    ///     Height (text baseline) of the label of each reference line of a chart, so that none covers another one: above its line, otherwise
    ///     below, otherwise above the highest label already placed. The order of <paramref name="lineYs" /> is the order of placement.
    /// </summary>
    public static IReadOnlyList<double> LabelYs(IReadOnlyList<double> lineYs, double gap = 13)
    {
        var placed = new List<double>();
        foreach (var lineY in lineYs)
        {
            var above = lineY - 4;
            var below = lineY + 11;
            var y = !placed.Any(p => Math.Abs(p - above) < gap) ? above
                : !placed.Any(p => Math.Abs(p - below) < gap) ? below
                : placed.Min() - gap;
            placed.Add(y);
        }

        return placed;
    }

    /// <summary>Zoomed scale of a curve or bar with small values (IOwait, contention): at least twice the threshold, or the biggest point.</summary>
    public static double ZoomMax(double threshold, double? peak) => NiceMax(Math.Max(threshold * 2, (peak ?? 0) * 1.1));

    /// <summary>Share of the value in the scale, bounded to 0..100.</summary>
    public static double Percent(double? value, double max) => value is { } v && max > 0 ? Math.Clamp(v / max * 100, 0, 100) : 0;

    /// <summary>SVG height of a value (0 at the bottom).</summary>
    public static double Y(double value, double max, double top, double bottom) => bottom - Math.Clamp(max > 0 ? value / max : 0, 0, 1) * (bottom - top);

    /// <summary>Highest stacked total of the series (cores).</summary>
    public static double StackTop(IReadOnlyList<LoadSplitPointDto> series) => series.Count == 0 ? 0 : series.Max(p => p.Dev + p.Ci + p.Other);

    /// <summary>Stacked dev / ci / other area: x spread over time between <paramref name="left" /> and <paramref name="right" />, y from <paramref name="bottom" /> to <paramref name="top" />.</summary>
    public static StackedAreas Stack(IReadOnlyList<LoadSplitPointDto> series, double max, double left, double right, double top, double bottom)
    {
        if (series.Count == 0)
        {
            return new StackedAreas("", "", "", 0);
        }

        var from = series[0].Time;
        var span = (series[^1].Time - from).TotalSeconds;
        double X(DateTimeOffset time) => span <= 0 ? left : left + (time - from).TotalSeconds / span * (right - left);
        string Polygon(Func<LoadSplitPointDto, double> upper, Func<LoadSplitPointDto, double> lower)
        {
            var up = series.Select(p => $"{X(p.Time).ToString("0.#", _Invariant)},{Y(upper(p), max, top, bottom).ToString("0.#", _Invariant)}");
            var down = series.Reverse().Select(p => $"{X(p.Time).ToString("0.#", _Invariant)},{Y(lower(p), max, top, bottom).ToString("0.#", _Invariant)}");
            return string.Join(' ', up.Concat(down));
        }

        return new StackedAreas(
            Polygon(p => p.Other, _ => 0),
            Polygon(p => p.Other + p.Ci, p => p.Other),
            Polygon(p => p.Other + p.Ci + p.Dev, p => p.Other + p.Ci),
            StackTop(series));
    }

    /// <summary>Bar of a host: the most demanding VMs then the rest, as % of the capacity of the host (threads, failing that cores, failing that their sum).</summary>
    public static IReadOnlyList<HostSegment> HostSegments(LoadSplitHostDto host)
    {
        var used = host.Top.Aggregate(host.OtherCores, (total, vm) => total + vm.AverageCores);
        var capacity = host.Threads is > 0 ? host.Threads.Value : host.Cores is > 0 ? host.Cores.Value : used;
        if (capacity <= 0)
        {
            return [];
        }

        var segments = host.Top.Select(vm => new HostSegment(vm.Name, Math.Min(100, vm.AverageCores / capacity * 100), vm.Group.ToString().ToLowerInvariant(),
            T("{0} : {1} cœurs en moyenne, groupe {2}", vm.Name, Number(vm.AverageCores), GroupName(vm.Group)))).ToList();
        if (host.OtherCores > 0)
        {
            segments.Add(new HostSegment("", Math.Min(100, host.OtherCores / capacity * 100), "other", T("Autres VM : {0} cœurs en moyenne", Number(host.OtherCores))));
        }

        return segments;
    }

    /// <summary>Name of the VM group.</summary>
    public static string GroupName(LoadVmGroup group) => group switch
    {
        LoadVmGroup.Dev => T("dev"),
        LoadVmGroup.Ci => T("ci"),
        _ => T("autre")
    };

    /// <summary>Highlighted duration of a saturated VM, according to its category: at the cap for bursts, cumulated above the threshold otherwise.</summary>
    public static long SaturatedSeconds(LoadSaturatedVmDto vm) => vm.Category == LoadSaturation.Burst ? vm.CeilingSeconds : vm.BusySeconds;

    /// <summary>Hours from seconds.</summary>
    public static double Hours(long seconds) => seconds / 3600d;

    /// <summary>Readable name of a category of saturated VM.</summary>
    public static string CategoryName(LoadSaturation category) => category switch
    {
        LoadSaturation.Anomaly => T("anomalie probable"),
        LoadSaturation.Undersized => T("sous-dimensionnée"),
        _ => T("plafonnée en rafales")
    };

    /// <summary>Tint of a category (CSS class).</summary>
    public static string CategoryTone(LoadSaturation category) => category switch
    {
        LoadSaturation.Anomaly => "bad",
        LoadSaturation.Undersized => "warn",
        _ => "burst"
    };

    /// <summary>Name of a measurement source.</summary>
    public static string SourceName(LoadSource source) => source switch
    {
        LoadSource.NodeRrd => T("historique des nœuds"),
        LoadSource.GuestRrd => T("historique des VM"),
        LoadSource.Ksm => T("KSM"),
        LoadSource.Ceph => T("Ceph"),
        LoadSource.Hardware => T("matériel"),
        LoadSource.Inventory => T("inventaire"),
        LoadSource.Setting => T("réglage"),
        _ => T("IPMI")
    };

    /// <summary>Tooltip of a measurement: source, period, step and value (Average or Maximum).</summary>
    public static string Trace(LoadTraceDto trace) => Trace(string.Join(", ", trace.Sources.Select(SourceName)), trace.From, trace.To, trace.StepSeconds, trace.Cf);

    /// <summary>Tooltip of a measurement without its own trace: the period and step of the datacenter.</summary>
    public static string Trace(LoadDatacenterDto dc, string source, string cf) => Trace(source, dc.CoveredFrom, dc.CoveredTo, dc.StepSeconds, cf);

    /// <summary>Source, period, step and value; "unknown" for what is missing.</summary>
    public static string Trace(string source, DateTimeOffset? from, DateTimeOffset? to, long? stepSeconds, string cf)
    {
        var unknown = T("inconnu");
        var period = from is null || to is null ? unknown : T("du {0} au {1}", LoadReportDisplay.At(from), LoadReportDisplay.At(to));
        var step = stepSeconds is > 0 ? LoadReportDisplay.Span(stepSeconds.Value) : T("instantané");
        var value = string.IsNullOrEmpty(cf) ? unknown : LoadReportDisplay.CfLabel(cf);
        return T("Source {0} ; période {1} ; pas {2} ; valeur {3}", string.IsNullOrEmpty(source) ? unknown : source, period, step, value);
    }

    /// <summary>Consolidation value of the block (that of the capacity axes), empty without an axis.</summary>
    public static string Cf(LoadCapacityDto capacity) => capacity.Axes.Select(a => a.Trace.Cf).FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? "";

    /// <summary>Number with one decimal, format of the culture.</summary>
    public static string Number(double? value) => LoadReportDisplay.Number(value);

    /// <summary>GiB with one decimal.</summary>
    public static string Gib(double? bytes) => DisplayFormat.Gib(bytes, "—", CultureInfo.CurrentCulture);

    /// <summary>IOwait axis of a host, null if missing.</summary>
    public static LoadFillDto? Iowait(LoadCapacityHostDto host) => host.Axes.FirstOrDefault(a => a.Axis == LoadAxis.Iowait);

    /// <summary>Day of the heat map, from Monday to Sunday (0 = Sunday in the contract).</summary>
    public static IReadOnlyList<int> DayOrder => LoadReportDisplay.DayOrder;
}
