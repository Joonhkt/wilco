using System.Globalization;
using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>Design of the CPU and RAM tiles of the VM page: 1 disc alone, 2 disc without a max mark, 3 area under the figure, 4 a ring and five bars.</summary>
public enum UsageTileStyle
{
    Disc = 1,
    DiscNoMark = 2,
    DiscLow = 3,
    Bars = 4
}

/// <summary>Tile style chosen in My account: 1 by default, any number other than 1 to 4 is refused or brought back to 1.</summary>
public static class UsageTileStyles
{
    public const UsageTileStyle Default = UsageTileStyle.Disc;

    /// <summary>The four styles in display order.</summary>
    public static IReadOnlyList<UsageTileStyle> All { get; } = [UsageTileStyle.Disc, UsageTileStyle.DiscNoMark, UsageTileStyle.DiscLow, UsageTileStyle.Bars];

    /// <summary>Style with this number, null if it does not exist.</summary>
    public static UsageTileStyle? Normalize(int? style) => style is { } n && All.Contains((UsageTileStyle)n) ? (UsageTileStyle)n : null;

    /// <summary>Style kept: the chosen one, otherwise the first.</summary>
    public static UsageTileStyle Effective(int? chosen) => Normalize(chosen) ?? Default;
}

/// <summary>Average of the received readings: the value (fraction 0..1) and the duration actually covered, in minutes.</summary>
public readonly record struct UsageAverage(double Value, int Minutes);

/// <summary>A reading of the tile's short history: its value (fraction 0..1) and its time (disc hover).</summary>
public readonly record struct RecentSample(double Value, DateTimeOffset At);

/// <summary>Heights (fractions 0..1 of the 0-100% scale) where the area changes band: warning threshold, critical threshold.</summary>
public readonly record struct UsageBands(double Warning, double Critical);

/// <summary>
///     Pure computations of the CPU and RAM tiles of the VM page: 5 min average, last points, area bands, arc angles
///     and smoothed path. All usage values are fractions 0..1; all SVG numbers are written in InvariantCulture.
/// </summary>
public static class UsageTileMath
{
    /// <summary>Number of points of the short history drawn in the tile.</summary>
    public const int RecentCount = 5;

    /// <summary>Readings plotted in the disc of the VM page: one hover area per actual reading, i.e. about 30 s at 3 s per reading.</summary>
    public const int DiscRecentCount = 10;

    /// <summary>Below this gap (in degrees) between the average and the max, the dashed arc would disappear under the round end: only a radial mark remains.</summary>
    public const double MinPeakGapDegrees = 4;

    private static readonly TimeSpan _Tolerance = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     Average of the readings of the window ending at <paramref name="end" /> (gaps and NaN ignored). The minutes are those of the
    ///     window when the readings cover it (within 30 s), otherwise the duration actually covered (at least 1 min); null without any value.
    /// </summary>
    public static UsageAverage? Average(IReadOnlyList<LivePoint> points, DateTimeOffset end, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(points);
        var from = end - window;
        double sum = 0;
        var count = 0;
        DateTimeOffset? first = null;
        foreach (var point in points)
        {
            if (point.At <= from || point.At > end || point.Value is not { } value || double.IsNaN(value))
                continue;
            sum += value;
            count++;
            first ??= point.At;
        }

        if (count == 0 || first is not { } start)
            return null;
        var covered = end - start;
        var minutes = covered >= window - _Tolerance ? (int)Math.Round(window.TotalMinutes) : Math.Max(1, (int)Math.Round(covered.TotalMinutes));
        return new UsageAverage(sum / count, minutes);
    }

    /// <summary>The last <paramref name="count" /> known values (gaps excluded), from oldest to newest, bounded to 0..1.</summary>
    public static IReadOnlyList<double> Recent(IReadOnlyList<LivePoint> points, int count = RecentCount) =>
        RecentPoints(points, count).Select(s => s.Value).ToList();

    /// <summary>Like <see cref="Recent" />, with the time of each reading (the disc hover gives its age).</summary>
    public static IReadOnlyList<RecentSample> RecentPoints(IReadOnlyList<LivePoint> points, int count = RecentCount)
    {
        ArgumentNullException.ThrowIfNull(points);
        return points.Where(p => p.Value is { } v && double.IsFinite(v)).Select(p => new RecentSample(Math.Clamp(p.Value!.Value, 0, 1), p.At)).TakeLast(count).ToList();
    }

    /// <summary>Floor and ceiling of the number of measures in the disc ("Measures in the disc" setting).</summary>
    public const int DiscMaxCount = 60;

    /// <summary>Number of measures in the disc according to the setting: never below the floor <see cref="DiscRecentCount" />, never above <see cref="DiscMaxCount" />.</summary>
    public static int DiscCount(long setting) => (int)Math.Clamp(setting, DiscRecentCount, DiscMaxCount);

    /// <summary>
    ///     Measures of the live disc: only the measures with a timestamp at least equal to <paramref name="openedAt" />
    ///     (the opening of the component) count, the last <paramref name="count" />; empty list or nothing since opening: empty disc.
    /// </summary>
    public static IReadOnlyList<RecentSample> SinceOpened(IReadOnlyList<RecentSample>? points, DateTimeOffset openedAt, int count) =>
        points is null || count <= 0 ? [] : [.. points.Where(p => p.At >= openedAt).TakeLast(count)];

    /// <summary>
    ///     Adds to what the disc has already seen the received measures newer than the last one kept (a page only passes a few of them
    ///     at each drawing), without those from before the opening, and keeps only the last <paramref name="capacity" />.
    /// </summary>
    public static IReadOnlyList<RecentSample> Accumulate(IReadOnlyList<RecentSample> seen, IReadOnlyList<RecentSample>? incoming, DateTimeOffset openedAt, int capacity)
    {
        ArgumentNullException.ThrowIfNull(seen);
        var merged = new List<RecentSample>(seen);
        foreach (var sample in incoming ?? [])
        {
            if (sample.At >= openedAt && (merged.Count == 0 || sample.At > merged[^1].At))
                merged.Add(sample);
        }

        return merged.Count > capacity ? [.. merged.Skip(merged.Count - capacity)] : merged;
    }

    /// <summary>Age of a reading relative to the most recent one (not the browser clock), in whole seconds, never negative.</summary>
    public static int AgeSeconds(DateTimeOffset at, DateTimeOffset latest) => Math.Max(0, (int)Math.Round((latest - at).TotalSeconds, MidpointRounding.AwayFromZero));

    /// <summary>
    ///     Hover bands, one reading each: centered on its x position, bounded halfway to the neighbor; the first starts at
    ///     <paramref name="left" /> and the last goes up to <paramref name="right" /> (edge of the disc).
    /// </summary>
    public static IReadOnlyList<(double Left, double Right)> HitBands(IReadOnlyList<double> xs, double left, double right)
    {
        ArgumentNullException.ThrowIfNull(xs);
        return xs.Select((x, i) => (i == 0 ? left : (xs[i - 1] + x) / 2, i == xs.Count - 1 ? right : (x + xs[i + 1]) / 2)).ToList();
    }

    /// <summary>Size (width, height) of the two-line hover label (value in bold, age below), 11 px font.</summary>
    public static (double Width, double Height) LabelSize(string value, string age) =>
        (Math.Max(value.Length * 6.6, age.Length * 5.8) + 12, 28);

    /// <summary>
    ///     Top-left corner of the label, centered on <paramref name="px" />, above (<paramref name="above" />) or below the point at
    ///     <paramref name="gap" />, always brought back within the square 0..<paramref name="size" /> (margin <paramref name="margin" />): never cut off.
    /// </summary>
    public static (double X, double Y) LabelOrigin(double px, double py, double width, double height, bool above, double size, double gap = 8, double margin = 2)
    {
        var x = Math.Clamp(px - width / 2, margin, Math.Max(margin, size - margin - width));
        var y = Math.Clamp(above ? py - gap - height : py + gap, margin, Math.Max(margin, size - margin - height));
        return (x, y);
    }

    /// <summary>
    ///     Time of the 24 h max for the ring label: "at 14:20" if it was today, "yesterday at 23:05" if it was yesterday, otherwise
    ///     "30/10 at 23:05" (days in local time, compared to <paramref name="now" />).
    /// </summary>
    public static string PeakWhen(DateTimeOffset at, DateTimeOffset now)
    {
        var days = (now.ToLocalTime().Date - at.ToLocalTime().Date).Days;
        return days switch
        {
            <= 0 => Entities.Localization.Text.T("à {0}", DisplayFormat.Time(at)),
            1 => Entities.Localization.Text.T("hier à {0}", DisplayFormat.Time(at)),
            _ => DisplayFormat.DayAt(at)
        };
    }

    /// <summary>Size (width, height) of the 24 h max label: three lines (title, value in bold, time), two without a known time; 11 px font.</summary>
    public static (double Width, double Height) PeakLabelSize(string title, string value, string when) =>
        (Math.Max(value.Length * 6.6, Math.Max(title.Length, when.Length) * 5.8) + 12, when.Length > 0 ? 40 : 28);

    /// <summary>Heights of the area bands: the page thresholds (in %), critical never below warning, all brought within 0..1.</summary>
    public static UsageBands Bands(double warningPercent, double criticalPercent)
    {
        var warning = Math.Clamp(warningPercent / 100, 0, 1);
        return new UsageBands(warning, Math.Clamp(criticalPercent / 100, warning, 1));
    }

    /// <summary>State color of a value: "ok", "warn" or "crit" (same thresholds as the rest of the page).</summary>
    public static string Tone(double fraction, double warningPercent, double criticalPercent) =>
        GuestSheetRules.Usage(fraction, warningPercent, criticalPercent) switch
        {
            HealthSeverity.Critical => "crit",
            HealthSeverity.Warning => "warn",
            _ => "ok"
        };

    /// <summary>Angle in degrees of a fraction on the circle, 0 at the top, clockwise (0 → 0°, 0.5 → 180°).</summary>
    public static double Degrees(double fraction) => Math.Clamp(fraction, 0, 1) * 360;

    /// <summary>The 24 h max is far enough from the average to have its dashed arc (otherwise: just a small radial mark).</summary>
    public static bool PeakHasArc(double average, double peak) => Degrees(peak) - Degrees(average) >= MinPeakGapDegrees;

    /// <summary>Point of the circle (center <paramref name="cx" />, radius <paramref name="r" />) at this fraction; the center is the same in x and y.</summary>
    public static (double X, double Y) Polar(double cx, double r, double fraction)
    {
        var angle = (Degrees(fraction) - 90) * Math.PI / 180;
        return (cx + r * Math.Cos(angle), cx + r * Math.Sin(angle));
    }

    /// <summary>SVG arc from <paramref name="from" /> to <paramref name="to" /> (fractions, clockwise); a full circle is cut just before the end so it stays drawable.</summary>
    public static string ArcPath(double cx, double r, double from, double to)
    {
        from = Math.Clamp(from, 0, 1);
        to = Math.Clamp(Math.Max(to, from), 0, 0.9999);
        var (x1, y1) = Polar(cx, r, from);
        var (x2, y2) = Polar(cx, r, to);
        var large = to - from > 0.5 ? 1 : 0;
        return string.Create(CultureInfo.InvariantCulture, $"M{N(x1)},{N(y1)} A{N(r)},{N(r)} 0 {large} 1 {N(x2)},{N(y2)}");
    }

    /// <summary>Radial mark crossing the ring at this fraction (max marker), protruding by <paramref name="extra" /> on each side.</summary>
    public static (double X1, double Y1, double X2, double Y2) Tick(double cx, double r, double strokeWidth, double fraction, double extra = 1.8)
    {
        var (x1, y1) = Polar(cx, r - strokeWidth / 2 - extra, fraction);
        var (x2, y2) = Polar(cx, r + strokeWidth / 2 + extra, fraction);
        return (x1, y1, x2, y2);
    }

    /// <summary>Brings the point (x, y) back inside the disc of center (cx, cx) and radius <paramref name="radius"/> (the "now" point never overflows); unchanged if already inside.</summary>
    public static (double X, double Y) ClampInDisc(double x, double y, double cx, double radius)
    {
        double dx = x - cx, dy = y - cx, dist = Math.Sqrt(dx * dx + dy * dy);
        return dist <= radius || dist == 0 ? (x, y) : (cx + dx * radius / dist, cx + dy * radius / dist);
    }

    /// <summary>Points of a series (fractions) spread over the width <paramref name="width" />, from <paramref name="left" />, between the top (100%) and the bottom (0%) of the area.</summary>
    public static IReadOnlyList<(double X, double Y)> Spread(IReadOnlyList<double> values, double left, double width, double top, double bottom)
    {
        ArgumentNullException.ThrowIfNull(values);
        var n = values.Count;
        return values.Select((v, i) => (n == 1 ? left + width / 2 : left + i * width / (n - 1), bottom - (bottom - top) * Math.Clamp(v, 0, 1))).ToList();
    }

    /// <summary>Smoothed curve (Catmull-Rom to Bézier) through the points; empty without points, a simple move with no curve for a single one.</summary>
    public static string Smooth(IReadOnlyList<(double X, double Y)> pts)
    {
        ArgumentNullException.ThrowIfNull(pts);
        if (pts.Count == 0)
            return "";
        var d = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"M{N(pts[0].X)},{N(pts[0].Y)}"));
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var p0 = i > 0 ? pts[i - 1] : pts[i];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < pts.Count ? pts[i + 2] : p2;
            var c1 = (X: p1.X + (p2.X - p0.X) / 6, Y: p1.Y + (p2.Y - p0.Y) / 6);
            var c2 = (X: p2.X - (p3.X - p1.X) / 6, Y: p2.Y - (p3.Y - p1.Y) / 6);
            d.Append(CultureInfo.InvariantCulture, $" C{N(c1.X)},{N(c1.Y)} {N(c2.X)},{N(c2.Y)} {N(p2.X)},{N(p2.Y)}");
        }

        return d.ToString();
    }

    /// <summary>Area under the curve, edge to edge of the square (<paramref name="left" /> to <paramref name="right" />) down to <paramref name="bottom" />.</summary>
    public static string AreaPath(IReadOnlyList<(double X, double Y)> pts, double left, double right, double bottom)
    {
        ArgumentNullException.ThrowIfNull(pts);
        if (pts.Count == 0)
            return "";
        var curve = Smooth(pts);
        var tail = curve.Contains(" C", StringComparison.Ordinal) ? curve[curve.IndexOf(" C", StringComparison.Ordinal)..] : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"M{N(left)},{N(pts[0].Y)} L{N(pts[0].X)},{N(pts[0].Y)}{tail} L{N(right)},{N(pts[^1].Y)} L{N(right)},{N(bottom)} L{N(left)},{N(bottom)} Z");
    }

    /// <summary>Displayed value: the number ("37", "12,2") and its unit ("%", "Go"); RAM is always in GB, with one decimal.</summary>
    public static (string Number, string Unit) Display(double fraction, long? totalBytes, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (totalBytes is not > 0)
            return (Math.Round(Math.Clamp(fraction, 0, 1) * 100).ToString("0", culture), "%");
        var gigabytes = Math.Clamp(fraction, 0, 1) * totalBytes.Value / 1024.0 / 1024 / 1024;
        return (gigabytes.ToString("0.0", culture), Entities.Localization.Text.T("Go"));
    }

    /// <summary>Value as a single string ("37 %", "12,2 Go"; in English "37%", "12.2 GB"), with a non-breaking space before the unit.</summary>
    public static string Text(double fraction, long? totalBytes, CultureInfo? culture = null)
    {
        var (number, unit) = Display(fraction, totalBytes, culture);
        return totalBytes is > 0 ? number + "\u00A0" + unit : number + DisplayFormat.PercentSign.Replace(' ', '\u00A0');
    }

    /// <summary>SVG number: decimal point, at most one decimal.</summary>
    public static string N(double value) => Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
}
