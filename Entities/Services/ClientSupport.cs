using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Computations of the support dashboard (pure core): operations per day, daily availability of a client, worst day across all clients,
///     state of a client (no issues, to watch, incident).
/// </summary>
public static class ClientSupport
{
    /// <summary>
    ///     Clients needing attention (Support widget): those in incident or to watch (<see cref="State" />), worst first, then those that
    ///     have the most alerts, then by name; at most <paramref name="count" />. <c>Total</c>: how many there are overall ("All" link).
    /// </summary>
    public static (IReadOnlyList<(ClientSummaryDto Client, ClientCheckLevel Level)> Items, int Total) ToHandle(IEnumerable<ClientSummaryDto> clients, int count)
    {
        ArgumentNullException.ThrowIfNull(clients);
        var all = clients.Select(c => (Client: c, Level: State(c))).Where(x => x.Level != ClientCheckLevel.Ok)
            .OrderByDescending(x => x.Level).ThenByDescending(x => x.Client.Alerts.Count)
            .ThenBy(x => x.Client.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return ([.. all.Take(Math.Max(count, 0))], all.Count);
    }

    /// <summary>Operations launched over the last <paramref name="days" /> days (today included), by local day and by family.</summary>
    public static IReadOnlyList<ClientRunDayDto> RunsByDay(IEnumerable<(DateTimeOffset StartedAt, ClientOperationCategory Category)> runs,
        DateTimeOffset now, TimeZoneInfo zone, int days)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = today.AddDays(1 - days);
        var byDay = runs.GroupBy(r => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.StartedAt, zone).DateTime))
            .Where(g => g.Key >= first && g.Key <= today)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Category).ToList());
        return Enumerable.Range(0, days).Select(i => first.AddDays(i)).Select(day =>
        {
            var categories = byDay.GetValueOrDefault(day) ?? [];
            var update = categories.Count(c => c == ClientOperationCategory.Update);
            return new ClientRunDayDto(day, update, categories.Count - update);
        }).ToList();
    }

    /// <summary>Availability of a client over <paramref name="count" /> days ending today: for each day, the worst of its services.</summary>
    public static IReadOnlyList<double?> ClientDays(IEnumerable<ClientUptimeDay> days, DateOnly today, int count)
    {
        var first = today.AddDays(1 - count);
        var worst = days.Where(d => d.Day >= first && d.Day <= today).GroupBy(d => d.Day)
            .ToDictionary(g => g.Key, g => Math.Clamp(g.Min(d => d.Uptime), 0, 1));
        return Enumerable.Range(0, count).Select(i => worst.TryGetValue(first.AddDays(i), out var v) ? v : (double?)null).ToList();
    }

    /// <summary>Worst availability of each day among the clients (null: no client read that day).</summary>
    public static IReadOnlyList<double?> WorstDays(IReadOnlyList<ClientDaysDto> clients)
    {
        var count = clients.Count == 0 ? 0 : clients.Max(c => c.Days.Count);
        return Enumerable.Range(0, count)
            .Select(i => clients.Select(c => i < c.Days.Count ? c.Days[i] : null).OfType<double>().Cast<double?>().DefaultIfEmpty(null).Min())
            .ToList();
    }

    /// <summary>Average of the days read (null: none).</summary>
    public static double? Average(IReadOnlyList<double?> days) => days.OfType<double>().Cast<double?>().DefaultIfEmpty(null).Average();

    /// <summary>
    ///     State of a client: incident (datacenter unreadable, VM stopped, probe down, red check), to watch (other alert,
    ///     orange check), otherwise no issues.
    /// </summary>
    public static ClientCheckLevel State(ClientSummaryDto client)
    {
        var checks = client.Checks is { } c ? new[] { c.Vpn, c.Certificate }.Concat(c.Others.Select(o => o.Level)).ToList() : [];
        if (client.Error is not null || client.Alerts.Any(a => a.Kind is ClientAlertKind.VmStopped or ClientAlertKind.MonitorDown)
            || checks.Contains(ClientCheckLevel.Critical))
            return ClientCheckLevel.Critical;
        return client.Alerts.Count > 0 || checks.Contains(ClientCheckLevel.Warning) ? ClientCheckLevel.Warning : ClientCheckLevel.Ok;
    }
}
