using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Availability (SLA) texts: line below the tile of a page, detail on hover of a tile or a report cell.</summary>
public static class AvailabilityDisplay
{
    /// <summary>Short line: "2 outages · 12 min", otherwise "measured since 24/10" (put into service within the period), otherwise "no outage".</summary>
    public static string Note(AvailabilityFiguresDto figures)
    {
        ArgumentNullException.ThrowIfNull(figures);
        if (figures.Percent is null)
            return T("pas encore mesurée");
        if (figures.Outages > 0)
            return T("{0} · {1}", Outages(figures.Outages), Durations.Format(TimeSpan.FromSeconds(figures.DownSeconds)));
        return figures.Since is { } since ? T("mesurée depuis le {0}", DisplayFormat.ShortDate(since)) : T("aucune coupure");
    }

    /// <summary>"1 outage", "3 outages".</summary>
    public static string Outages(int count) => Words.N(count, T("coupure"), T("coupures"));

    /// <summary>
    ///     Detail on hover: % of the period, outages and their duration, maintenance excluded, time without measurement, start of measurement,
    ///     target.
    /// </summary>
    public static string Detail(string period, AvailabilityFiguresDto figures, double objective)
    {
        ArgumentNullException.ThrowIfNull(figures);
        if (figures.Percent is null)
            return T("{0} : pas encore mesurée (relevée à chaque vérification de la connexion)", period);
        var parts = new List<string>
        {
            T("{0} : {1}", period, AvailabilityRules.Format(figures.Percent)),
            figures.Outages == 0 ? T("aucune coupure") : T("{0} ({1})", Outages(figures.Outages), Durations.Format(TimeSpan.FromSeconds(figures.DownSeconds)))
        };
        if (figures.MaintenanceSeconds > 0)
            parts.Add(T("maintenance exclue : {0}", Durations.Format(TimeSpan.FromSeconds(figures.MaintenanceSeconds))));
        if (figures.UnmeasuredSeconds > 0)
            parts.Add(T("sans mesure : {0}", Durations.Format(TimeSpan.FromSeconds(figures.UnmeasuredSeconds))));
        if (figures.Since is { } since)
            parts.Add(T("mesurée depuis le {0}", DisplayFormat.DateMinutes(since)));
        parts.Add(T("objectif {0}", AvailabilityRules.Format(objective)));
        return string.Join(" · ", parts);
    }
}
