namespace Entities.Services;

/// <summary>
///     Day bounds in a time zone (pure core, tested): the offset is that of the targeted date, never that of today. A day of switching to
///     summer or winter time lasts 23 or 25 hours; in some time zones, midnight does not exist that day.
/// </summary>
public static class DayBoundRules
{
    /// <summary>First instant of the day of <paramref name="date" /> (its time is ignored): local midnight, or the first valid hour if midnight is skipped.</summary>
    public static DateTimeOffset StartOfDay(DateTime date, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        // Midnight skipped: the first valid hour of the day, in steps of a quarter hour (30-minute offsets exist).
        for (var step = 0; zone.IsInvalidTime(local) && step < 12; step++)
            local = local.AddMinutes(15);
        // Repeated hour: the first pass, hence the largest offset.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    /// <summary>Exclusive bound of the end of the day of <paramref name="date" />: the start of the next day, with its own offset.</summary>
    public static DateTimeOffset EndExclusive(DateTime date, TimeZoneInfo zone) => StartOfDay(date.Date.AddDays(1), zone);
}
