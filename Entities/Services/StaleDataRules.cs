using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Data from …" banner of the pages that show the last view of an unreachable or slow source (without it, the
///     dashboard, Reports and Capacity had no marker). Same texts as Health (<see cref="HealthUnreachableRules" />).
/// </summary>
public static class StaleDataRules
{
    /// <summary>Unreachable datacenters and PBS servers (red badge), sorted by name.</summary>
    public static IReadOnlyList<string> UnreachableNames(IReadOnlyList<InfraStatusDto>? statuses) =>
        Sorted((statuses ?? []).Where(s => s.State == InfraState.Down).Select(s => s.Name));

    /// <summary>Sorted names, without duplicates (a name read by two sources).</summary>
    public static IReadOnlyList<string> Sorted(IEnumerable<string> names) =>
        names.Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    ///     Banner text, null if nothing is stale. Unreachable: "Data from …: X unreachable"; otherwise, reading too slow: "Data from …:
    ///     slow reading". Without a data time (never read), only the unreachability is stated.
    /// </summary>
    public static string? Banner(DateTimeOffset? dataAt, IReadOnlyList<string> unreachable, bool slow)
    {
        ArgumentNullException.ThrowIfNull(unreachable);
        var names = string.Join(", ", unreachable);
        var time = dataAt is { } at ? DisplayFormat.DateTimeMinutes(at) : null;
        return (unreachable.Count, time, slow) switch
        {
            (> 0, null, _) => string.Format(CultureInfo.CurrentCulture, Messages.Health_Unreachable, names),
            (> 0, _, _) => string.Format(CultureInfo.CurrentCulture, Messages.Health_StaleBanner, time, names),
            (_, not null, true) => string.Format(CultureInfo.CurrentCulture, Messages.Health_StaleSlow, time),
            _ => null
        };
    }
}
