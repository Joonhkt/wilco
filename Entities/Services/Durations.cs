using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     The only way to write a duration on screen (pure core, tested): "30 s", "45 min", "1h05", "2j 3h04" (a single unit
///     under a minute and under an hour, two-digit minutes stuck to the hour); round values: "2h", "1j", "2j 3h".
/// </summary>
public static class Durations
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>"30 s", "45 min", "1h05", "2h", "2j 3h04", "1j"; negative: "0 s" (seconds dropped from a minute up).</summary>
    public static string Format(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;
        if (span.TotalMinutes < 1)
            return string.Format(_Culture, Messages.Plan_Duration_Seconds, span.Seconds);
        if (span.TotalHours < 1)
            return string.Format(_Culture, Messages.Plan_Duration_Minutes, (int)span.TotalMinutes);
        var days = (int)span.TotalDays;
        var hours = span.Hours;
        var minutes = span.Minutes;
        if (days < 1)
            return string.Format(_Culture, minutes == 0 ? Messages.Duration_Hours : Messages.Duration_HoursMinutes, (int)span.TotalHours, minutes);
        if (minutes != 0)
            return string.Format(_Culture, Messages.Duration_DaysHoursMinutes, days, hours, minutes);
        return hours == 0
            ? string.Format(_Culture, Messages.Duration_Days, days)
            : string.Format(_Culture, Messages.Duration_DaysHours, days, hours);
    }

    /// <summary>Same from seconds.</summary>
    public static string Format(long seconds) => Format(TimeSpan.FromSeconds(Math.Max(0, seconds)));
}
