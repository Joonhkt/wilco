using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Live average (pure core): what fills the bar of the CPU and RAM tiles when their live curve is displayed, with the
///     label "avg. 5 min · max 87%" and the tooltip of the curve. The readings are those already received since the page was opened.
/// </summary>
public static class LiveAverage
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>
    ///     Average of the values of the sliding window that ends at <paramref name="end" /> (holes and NaN ignored); with less than
    ///     <paramref name="window" /> of readings, the average of those we have; null without any value (VM stopped, no reading yet).
    /// </summary>
    public static double? Over(IReadOnlyList<LivePoint> points, DateTimeOffset end, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(points);
        var from = end - window;
        double sum = 0;
        var count = 0;
        foreach (var point in points)
        {
            if (point.At <= from || point.At > end || point.Value is not { } value || double.IsNaN(value))
                continue;
            sum += value;
            count++;
        }

        return count == 0 ? null : sum / count;
    }

    /// <summary>Duration of the average (setting), at least 1 min and at most the 5 min kept by the live view.</summary>
    public static int Minutes(long setting) => (int)Math.Clamp(setting, 1, 5);

    /// <summary>Short label under the bar: "avg. 5 min · max 87%", or "avg. 5 min" without a maximum to show.</summary>
    public static string Caption(int minutes, double? peak, int? hours = null, DateTimeOffset? at = null) =>
        peak is not { } shown
            ? string.Format(_Culture, Messages.Ui_Live_CaptionAverage, minutes)
            : hours is not { } period
                ? string.Format(_Culture, Messages.Ui_Live_Caption, minutes, GuestSheetRules.WholePercent(shown))
                : string.Format(_Culture, Messages.Ui_Live_CaptionPeriod, minutes, period, GuestSheetRules.WholePercent(shown))
                  + (at is { } time ? "\n" + string.Format(_Culture, Messages.Ui_Live_PeakAt, DisplayFormat.Time(time)) : "");

    /// <summary>Tooltip of the big figure: "Average of the last 5 minutes".</summary>
    public static string ValueHint(int minutes) => string.Format(_Culture, Messages.Ui_Live_ValueHint, minutes);

    /// <summary>Tooltip of the live curve: what it is (a reading every <paramref name="seconds" /> s over the last <paramref name="minutes" /> min, not an average).</summary>
    public static string Hint(int seconds, int minutes) => string.Format(_Culture, Messages.Ui_Live_Hint, seconds, minutes);

    /// <summary>Tooltip of a ring: "Average of the last 5 minutes · 24 h max at 14:05 · curve: reading every 3 s".</summary>
    public static string RingTitle(int minutes, int seconds, int hours, double? peak, DateTimeOffset? at) =>
        string.Join(" · ", new[]
        {
            ValueHint(minutes),
            peak is null ? null : string.Format(_Culture, at is null ? Messages.Ui_Live_RingMax : Messages.Ui_Live_RingMaxAt, hours, at is { } time ? DisplayFormat.Time(time) : ""),
            string.Format(_Culture, Messages.Ui_Live_RingCurve, seconds)
        }.Where(part => part is not null));
}
