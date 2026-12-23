using Entities.Settings;
using Wilco.Services;

namespace Wilco.Shared.Components.Widgets;

/// <summary>Orange and red thresholds of the Ceph fill (Health settings, fractions): the same for all the Ceph gauges of the dashboard.</summary>
internal static class CephThresholds
{
    public static double DefaultWarning => SettingRules.DefaultInteger(HealthSettings.CephCapacityWarningPercent) / 100.0;

    public static double DefaultCritical => SettingRules.DefaultInteger(HealthSettings.CephCapacityCriticalPercent) / 100.0;

    public static async Task<(double Warning, double Critical)> ReadAsync(PublicSettingsState settings) =>
        (await settings.GetIntegerAsync(HealthSettings.CephCapacityWarningPercent) / 100.0, await settings.GetIntegerAsync(HealthSettings.CephCapacityCriticalPercent) / 100.0);
}
