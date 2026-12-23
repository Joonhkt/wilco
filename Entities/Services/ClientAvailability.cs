using Entities.Models;

namespace Entities.Services;

/// <summary>24-hour availability of a probe, kept for one day (last reading of that day).</summary>
public sealed record ClientUptimeDay(int MonitorId, DateOnly Day, double Uptime);

/// <summary>Deleted days of a service for a month (first day of the month): sum and count, for a monthly average.</summary>
public sealed record ClientUptimeMonth(int MonitorId, DateOnly Month, double Sum, int Count);

/// <summary>
///     Daily availability of a client's services (pure core): one bar per day for each current service, from the oldest to
///     today (null: no reading that day), and the percentage for the period (Uptime Kuma's 30-day badge, otherwise the average of the
///     days read). Color of a bar: green above the green threshold, orange above the orange threshold, red below (Settings).
/// </summary>
public static class ClientAvailability
{
    public static IReadOnlyList<ClientServiceAvailabilityDto> Build(IReadOnlyList<ClientServiceDto> services, IEnumerable<ClientUptimeDay> days,
        DateOnly today, int count)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(days);
        var length = Math.Max(1, count);
        var first = today.AddDays(1 - length);
        var byMonitor = days.Where(d => d.Day >= first && d.Day <= today).GroupBy(d => d.MonitorId)
            .ToDictionary(g => g.Key, g => g.GroupBy(d => d.Day).ToDictionary(x => x.Key, x => x.Last().Uptime));
        return
        [
            .. services.Select(service =>
            {
                var known = byMonitor.GetValueOrDefault(service.MonitorId);
                var values = Enumerable.Range(0, length)
                    .Select(i => known is not null && known.TryGetValue(first.AddDays(i), out var value) ? Math.Clamp(value, 0, 1) : (double?)null).ToList();
                // Today not kept yet: the current reading.
                if (values[^1] is null && service.Uptime24h is { } now)
                    values[^1] = Math.Clamp(now, 0, 1);
                var read = values.OfType<double>().ToList();
                return new ClientServiceAvailabilityDto
                {
                    MonitorId = service.MonitorId, Name = service.Name, Family = service.Family, Days = values,
                    Percent = service.Uptime30d ?? (read.Count == 0 ? null : read.Average())
                };
            })
        ];
    }

    /// <summary>First day of the month of a given day.</summary>
    public static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>Days to delete grouped by service and month (sum, count), to add to the monthly averages before the deletion.</summary>
    public static IReadOnlyList<ClientUptimeMonth> Fold(IEnumerable<ClientUptimeDay> purged)
    {
        ArgumentNullException.ThrowIfNull(purged);
        return
        [
            .. purged.GroupBy(d => (d.MonitorId, Month: MonthOf(d.Day)))
                .Select(g => new ClientUptimeMonth(g.Key.MonitorId, g.Key.Month, g.Sum(d => Math.Clamp(d.Uptime, 0, 1)), g.Count()))
        ];
    }

    /// <summary>
    ///     Adds to each service its last <paramref name="count" /> months, up to the current month: average of the deleted days
    ///     (<paramref name="months" />) and of the days still kept (<paramref name="days" />); null without any day read.
    /// </summary>
    public static IReadOnlyList<ClientServiceAvailabilityDto> WithMonths(IReadOnlyList<ClientServiceAvailabilityDto> services,
        IEnumerable<ClientUptimeMonth> months, IEnumerable<ClientUptimeDay> days, DateOnly today, int count)
    {
        ArgumentNullException.ThrowIfNull(services);
        var length = Math.Max(1, count);
        var current = MonthOf(today);
        var totals = Fold(days).Concat(months).GroupBy(m => (m.MonitorId, m.Month))
            .ToDictionary(g => g.Key, g => (Sum: g.Sum(m => m.Sum), Count: g.Sum(m => m.Count)));
        return
        [
            .. services.Select(s => s with
            {
                Months =
                [
                    .. Enumerable.Range(0, length).Select(i => current.AddMonths(i - length + 1)).Select(month =>
                        new ClientMonthUptimeDto(month, totals.TryGetValue((s.MonitorId, month), out var t) && t.Count > 0 ? Math.Clamp(t.Sum / t.Count, 0, 1) : null))
                ]
            })
        ];
    }

    /// <summary>Verdict of a bar from the configured thresholds (in %): good, to watch, down; unknown without a reading.</summary>
    public static ClientCheckLevel Level(double? uptime, double goodPercent, double fairPercent) => uptime switch
    {
        null => ClientCheckLevel.Unknown,
        { } u when u * 100 >= goodPercent => ClientCheckLevel.Ok,
        { } u when u * 100 >= Math.Min(fairPercent, goodPercent) => ClientCheckLevel.Warning,
        _ => ClientCheckLevel.Critical
    };
}
