namespace Entities.Services;

/// <summary>Stop of a gradient of the day: position (0 to 100%) and share of daylight (0: night, 1: day).</summary>
public sealed record LaboDayStop(double Percent, double Day);

/// <summary>
///     "A day" band of the lab settings (0:00 to 24:00): night from the evening shutdown until the return to the clean state (VMs
///     powered off), then gradual return to day over <see cref="FadeHours" /> hours, the morning when everyone powers their VMs on again. The fade is a
///     drawing: no setting says when the VMs are powered on again.
/// </summary>
public static class LaboDay
{
    public const int FadeHours = 5;

    /// <summary>Position of an hour on the band, as a percentage.</summary>
    public static double Percent(int hour) => Math.Round(Math.Clamp(hour, 0, 24) * 100 / 24.0, 2);

    /// <summary>Stops of the gradient, from 0 to 100%, with two stops at the same position where night falls all at once.</summary>
    public static IReadOnlyList<LaboDayStop> Stops(int shutdownHour, int resetHour)
    {
        var shutdown = ((shutdownHour % 24) + 24) % 24;
        var reset = ((resetHour % 24) + 24) % 24;
        var night = (reset - shutdown + 24) % 24;
        var points = new SortedSet<double> { 0, 24, shutdown, (shutdown + night) % 24, (shutdown + night + FadeHours) % 24 };

        var stops = new List<LaboDayStop>();
        foreach (var hour in points)
        {
            // Just before and just after the time (hours elapsed since the shutdown, in ]0; 24]): two stops if the share changes.
            var before = hour == 0 ? null : (double?)DayAt(Since(hour, shutdown, true), night);
            var after = hour >= 24 ? null : (double?)DayAt(Since(hour, shutdown, false), night);
            if (before is { } b)
                stops.Add(new LaboDayStop(Math.Round(hour * 100 / 24, 2), b));
            if (after is { } a && (before is null || Math.Abs(a - before.Value) > 1e-9))
                stops.Add(new LaboDayStop(Math.Round(hour * 100 / 24, 2), a));
        }

        return stops;
    }

    /// <summary>Hours elapsed since the shutdown: at the shutdown time, 24 just before (end of the day) and 0 just after.</summary>
    private static double Since(double hour, int shutdown, bool before)
    {
        var since = (hour - shutdown + 24) % 24;
        return before && since == 0 ? 24 : since;
    }

    /// <summary>Share of daylight <paramref name="since" /> hours after the shutdown.</summary>
    private static double DayAt(double since, int night)
    {
        if (since < night)
            return 0;
        var fade = (since - night) / FadeHours;
        return Math.Round(Math.Clamp(fade, 0, 1), 3);
    }
}
