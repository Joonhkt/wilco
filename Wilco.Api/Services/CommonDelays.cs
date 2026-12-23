using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>Adjustable delays read by several services: a single reading of each setting, with its floor.</summary>
internal static class CommonDelays
{
    /// <summary>Pause between two readings of a job wait (maintenance setting, 1 s at least).</summary>
    public static TimeSpan PollInterval(this ISettingsService settings) =>
        TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds)));

    /// <summary>Time left to the guest agent to answer (operations setting, 1 s at least).</summary>
    public static TimeSpan AgentTimeout(this ISettingsService settings) =>
        TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.AgentTimeoutSeconds)));
}
