using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Filtered links to the clients home page: the legend of the "Client status" ring and the red squares
///     of Incidents lead to <c>/clients?state=ok|surveiller|incident</c>; the home page re-reads the filter and shows it as a chip with its cross.
///     When hovering over an Incidents square: the clients involved that day, worst first.
/// </summary>
public static class ClientStateLinks
{
    /// <summary>"?state=" value of a state.</summary>
    public static string Query(ClientCheckLevel level) => level switch
    {
        ClientCheckLevel.Critical => "incident",
        ClientCheckLevel.Warning => "watch",
        _ => "ok"
    };

    /// <summary>State in plain words (tooltip of a client square): "all good", "to watch", "in incident".</summary>
    public static string Label(ClientCheckLevel level) => level switch
    {
        ClientCheckLevel.Critical => T("en incident"),
        ClientCheckLevel.Warning => T("à surveiller"),
        _ => T("sans souci")
    };

    /// <summary>Link to the clients home page filtered on a state.</summary>
    public static string Link(ClientCheckLevel level) => $"{AppLinks.Clients}?state={Query(level)}";

    /// <summary>
    ///     "All" link of the "Clients to handle" widget: the home page filtered on the state if there is only one (incident or to watch),
    ///     the whole home page otherwise (the filter carries only one; the home page already puts clients in alert first).
    /// </summary>
    public static string ToHandleLink(IEnumerable<ClientCheckLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        var distinct = levels.Where(l => l != ClientCheckLevel.Ok).Distinct().ToList();
        return distinct.Count == 1 ? Link(distinct[0]) : AppLinks.Clients;
    }

    /// <summary>State read from "?state="; null: absent or unknown (the whole list).</summary>
    public static ClientCheckLevel? Parse(string? query) => query?.Trim().ToLowerInvariant() switch
    {
        "incident" => ClientCheckLevel.Critical,
        "watch" => ClientCheckLevel.Warning,
        "ok" => ClientCheckLevel.Ok,
        _ => null
    };

    /// <summary>
    ///     Clients involved on a day of the Incidents calendar: those whose availability that day is under <paramref name="threshold" />
    ///     (the green threshold: everything that is not "no issues"), worst first, then by name.
    /// </summary>
    /// <param name="clients">Daily availability of each client (the same order of days for all).</param>
    /// <param name="day">Index of the day.</param>
    /// <param name="threshold">Threshold, from 0 to 1.</param>
    public static IReadOnlyList<(string Name, double Availability)> Culprits(IEnumerable<ClientDaysDto> clients, int day, double threshold)
    {
        ArgumentNullException.ThrowIfNull(clients);
        return
        [
            .. clients.Select(c => (c.Name, Value: day >= 0 && day < c.Days.Count ? c.Days[day] : null))
                .Where(c => c.Value is { } v && v < threshold)
                .Select(c => (c.Name, c.Value!.Value))
                .OrderBy(c => c.Value).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
        ];
    }
}
