using System.Globalization;
using Entities.Models;
using Entities.Modules;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     "Alertes sur motif des Journaux" check, contributed to Health by the module: an alert triggered in the
///     last 24 hours, with "See the lines".
/// </summary>
internal sealed class LogAlertHealthContribution(ILogAlertService logAlerts, TimeProvider time) : IHealthContribution
{
    /// <summary>Window of the triggers shown by Health.</summary>
    private static readonly TimeSpan _Window = TimeSpan.FromHours(24);

    public string Name => Messages.Sante_Check_Logs;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        var firings = await logAlerts.RecentAsync(time.GetUtcNow() - _Window, ct);
        foreach (var firing in firings.Where(f => f.DatacenterId == dc.Id).GroupBy(f => f.Number).Select(g => g.First()))
            add(new(JournauxModuleDeclaration.LogAlertCheck, firing.Number.ToString(CultureInfo.InvariantCulture)), Severity(firing.Severity),
                () => Messages.Sante_Category_Logs, () => Title(firing.Number, firing.Pattern, firing.Count),
                () => Messages.Sante_LogAlertDetail, LogAlertService.Link(firing.Number));
    }

    /// <summary>Title of the item of a pattern alert, "line" in the singular for 1.</summary>
    internal static string Title(int number, string pattern, int count) =>
        F(Words.Of(count, Messages.Sante_LogAlert_One, Messages.Sante_LogAlert_Many), number, pattern, count);

    /// <summary>Severity of the alert carried over as is by Health.</summary>
    internal static HealthSeverity Severity(LogAlertSeverity severity) => severity switch
    {
        LogAlertSeverity.Critical => HealthSeverity.Critical,
        LogAlertSeverity.Warning => HealthSeverity.Warning,
        _ => HealthSeverity.Info
    };
}
