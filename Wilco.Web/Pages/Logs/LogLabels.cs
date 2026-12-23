using Entities.Models;
using static Entities.Localization.Text;

namespace Wilco.Pages.Logs;

/// <summary>Names of the line levels and alert severities of the Logs, written once for the page, its "Level" list and the alert window.</summary>
public static class LogLabels
{
    /// <summary>Choices of the "Level" list, from most to least severe; read on display (user's language).</summary>
    public static IReadOnlyList<SelectOption<LogLineLevel>> LevelOptions =>
        [.. new[] { LogLineLevel.Error, LogLineLevel.Warning, LogLineLevel.Info }.Select(level => new SelectOption<LogLineLevel>(level, Level(level)))];

    public static string Level(LogLineLevel level) => level switch
    {
        LogLineLevel.Error => T("Erreur"),
        LogLineLevel.Warning => T("Avertissement"),
        _ => T("Info")
    };

    public static string Severity(LogAlertSeverity severity) => severity switch
    {
        LogAlertSeverity.Critical => T("Critique"),
        LogAlertSeverity.Warning => T("Attention"),
        _ => T("Info")
    };
}
