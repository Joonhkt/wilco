using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Journaux;

/// <summary>Bounds of the log settings, read in the same place by the reads, the stores and the alerts.</summary>
internal static class JournauxLimits
{
    /// <summary>Maximum number of lines read (setting bounded from 1 to 5,000).</summary>
    public static int MaxLines(ISettingsService settings) => (int)Math.Clamp(settings.GetInteger(JournauxSettings.MaxLines), 1, 5000);

    /// <summary>Time allowed to a regular expression (at least 10 ms).</summary>
    public static TimeSpan RegexTimeout(ISettingsService settings) =>
        TimeSpan.FromMilliseconds(Math.Max(10, settings.GetInteger(JournauxSettings.RegexMilliseconds)));
}
