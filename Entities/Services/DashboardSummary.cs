using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Status sentence of the dashboard to paste into a ticket or an email ("Copy status"). Pure core, tested.</summary>
public static class DashboardSummary
{
    /// <summary>
    ///     "14:32: 3 of 3 datacenters respond, 0 critical, 1 alert, 2 failures in 24 h". French plural (0 and 1 singular)
    ///     when the language is French, otherwise English plural (only 1 singular). The words come from
    ///     <c>Dashboard_Summary_Words</c>: singular|plural for datacenter, respond, critical, alert, failure.
    /// </summary>
    public static string Sentence(DateTimeOffset at, int datacenters, int reachable, int critical, int warnings, int failures)
    {
        var culture = CultureInfo.CurrentUICulture;
        var words = Messages.Dashboard_Summary_Words.Split('|');
        var french = culture.TwoLetterISOLanguageName == "fr";
        string Word(int pair, int n) => words[(pair * 2) + ((french ? n < 2 : n == 1) ? 0 : 1)];
        return string.Format(culture, Messages.Dashboard_Summary_Sentence, at.ToString("HH:mm", CultureInfo.InvariantCulture), reachable, Word(0, french ? reachable : datacenters),
            datacenters, Word(1, reachable), critical, Word(2, critical), warnings, Word(3, warnings), failures, Word(4, failures));
    }
}
