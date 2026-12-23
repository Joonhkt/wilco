namespace Entities.Services;

/// <summary>
///     Difference in calendar days, common base of "today", "yesterday", "3 days ago" (pure core, tested). Each screen keeps its
///     words (Lab, ISO): only the day rule is shared.
/// </summary>
public static class RelativeTime
{
    /// <summary>
    ///     Calendar days between <paramref name="at" /> and <paramref name="now" /> in the given time zone (that of the server by default):
    ///     0 the same day, 1 the day before, negative in the future.
    /// </summary>
    public static int CalendarDays(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        return (TimeZoneInfo.ConvertTime(now, tz).Date - TimeZoneInfo.ConvertTime(at, tz).Date).Days;
    }
}
