using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Period of the "new" and "gone" of Reports › Services: 24 h, 7 days, 30 days, the whole history (<see cref="All" />), or
///     custom (whole days; no longer offered by the interface, but still read and accepted by the API).
/// </summary>
public enum ServicePeriodKind { Day, Week, Month, Custom, All }

/// <summary>Chosen period: its kind and, if custom, its first and last day (inclusive).</summary>
public sealed record ServicePeriod(ServicePeriodKind Kind, DateOnly? From = null, DateOnly? To = null)
{
    /// <summary>Default period: 24 h.</summary>
    public static readonly ServicePeriod Default = new(ServicePeriodKind.Day);
}

/// <summary>
///     Period of the new and gone services: value kept for the person, bounds, and rule
///     shared by the interface and the API (which always revalidates).
/// </summary>
public static class ServicePeriods
{
    /// <summary>Key of the choice kept for the person (interface preferences).</summary>
    public const string Preference = "services.periode";

    private const string RangeSeparator = "..";
    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>Kept value: "24h", "7j", "30j", "tous", or "2026-10-01..2026-10-15" (custom).</summary>
    public static string Format(ServicePeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return period switch
        {
            { Kind: ServicePeriodKind.Week } => "7j",
            { Kind: ServicePeriodKind.Month } => "30j",
            { Kind: ServicePeriodKind.All } => "tous",
            { Kind: ServicePeriodKind.Custom, From: { } from, To: { } to } =>
                from.ToString(DateFormat, CultureInfo.InvariantCulture) + RangeSeparator + to.ToString(DateFormat, CultureInfo.InvariantCulture),
            _ => "24h"
        };
    }

    /// <summary>Kept value read back; unreadable or missing: 24 h.</summary>
    public static ServicePeriod Parse(string? value)
    {
        switch (value?.Trim())
        {
            case "7j":
                return new ServicePeriod(ServicePeriodKind.Week);
            case "30j":
                return new ServicePeriod(ServicePeriodKind.Month);
            case "tous":
                return new ServicePeriod(ServicePeriodKind.All);
            case { } text when text.Split(RangeSeparator) is [var first, var last]
                               && DateOnly.TryParseExact(first, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
                               && DateOnly.TryParseExact(last, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var to):
                return new ServicePeriod(ServicePeriodKind.Custom, from, to);
            default:
                return ServicePeriod.Default;
        }
    }

    /// <summary>
    ///     Bounds: from now minus 24 h, 7 or 30 days until now; custom, from the first day at midnight until the day after the
    ///     last one (time of <paramref name="zone" />); null if one of its dates is missing.
    /// </summary>
    public static (DateTimeOffset From, DateTimeOffset To)? Bounds(ServicePeriod period, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(zone);
        return period switch
        {
            { Kind: ServicePeriodKind.Week } => (now.AddDays(-7), now),
            { Kind: ServicePeriodKind.Month } => (now.AddDays(-30), now),
            // The whole history: the ports seen are never purged, so the start goes back before the first possible reading.
            { Kind: ServicePeriodKind.All } => (DateTimeOffset.UnixEpoch, now),
            // Calendar bounds (DateOnly.MinValue, MaxValue): rejected rather than an exception.
            { Kind: ServicePeriodKind.Custom, From: { } from, To: { } to } when from.Year > 1 && to.Year < 9999 =>
                (Midnight(from, zone), Midnight(to.AddDays(1), zone)),
            { Kind: ServicePeriodKind.Custom } => null,
            _ => (now.AddHours(-24), now)
        };
    }

    /// <summary>
    ///     Accepted period (interface and API): the start before the end (however far back: the history is never purged), the end at most
    ///     tomorrow (last day of a custom period: today); otherwise the reason.
    /// </summary>
    public static string? Validate(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now) =>
        from >= to ? Messages.Jobs_Validation_Period
        : to > now.AddDays(2) ? Messages.Services_Period_OutOfRange
        : null;

    private static DateTimeOffset Midnight(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
