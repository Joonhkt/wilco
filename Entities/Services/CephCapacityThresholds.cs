using Entities.Models;
using Entities.Settings;

namespace Entities.Services;

/// <summary>
///     Thresholds of the raw Ceph capacity (fractions from 0 to 1), read from the public settings <see cref="HealthSettings.CephCapacityWarningPercent" />
///     and <see cref="HealthSettings.CephCapacityCriticalPercent" />: the Health check and the color of the Ceph page apply
///     the same ones. The critical threshold is never below the warning one. With them, the marker (line) of the capacity bar on the Ceph
///     tiles, setting <see cref="InterfaceSettings.CephMarkerPercent" />.
/// </summary>
public sealed record CephCapacityThresholds
{
    private CephCapacityThresholds(double warning, double critical, double marker) =>
        (Warning, Critical, Marker) = (warning, Math.Max(warning, critical), Math.Clamp(marker, 0, 1));

    /// <summary>Usage from which Health warns (orange on the Ceph page).</summary>
    public double Warning { get; }

    /// <summary>Usage from which the item becomes critical (red on the Ceph page).</summary>
    public double Critical { get; }

    /// <summary>Warning threshold in % (0 to 100), for tiles that take their thresholds as percentages.</summary>
    public double WarningPercent => Warning * 100;

    /// <summary>Critical threshold in % (0 to 100).</summary>
    public double CriticalPercent => Critical * 100;

    /// <summary>Marker (line) on the bar of the Raw capacity tile (Ceph card, Ceph page): how far it can safely be filled.</summary>
    public double Marker { get; }

    /// <summary>Default values of the settings.</summary>
    public static CephCapacityThresholds Default { get; } = FromText(_ => null);

    /// <summary>Thresholds read by the API (values of the settings in use, as percentages).</summary>
    public static CephCapacityThresholds From(Func<SettingDefinition, long> percent)
    {
        ArgumentNullException.ThrowIfNull(percent);
        return new CephCapacityThresholds(percent(HealthSettings.CephCapacityWarningPercent) / 100.0,
            percent(HealthSettings.CephCapacityCriticalPercent) / 100.0, percent(InterfaceSettings.CephMarkerPercent) / 100.0);
    }

    /// <summary>Thresholds read from the public settings (Ceph page); missing or unreadable value: the default of the setting.</summary>
    public static CephCapacityThresholds From(IReadOnlyDictionary<string, string>? publicSettings) =>
        FromText(setting => publicSettings is not null && publicSettings.TryGetValue(setting.Key, out var value) ? value : null);

    /// <summary>Severity of a usage (0 to 1): null below the warning threshold.</summary>
    public HealthSeverity? Severity(double usedRatio) => usedRatio >= Critical ? HealthSeverity.Critical
        : usedRatio >= Warning ? HealthSeverity.Warning
        : null;

    /// <summary>Color class of a capacity gauge (same convention as <see cref="DisplayFormat.UsageLevel" />), based on these thresholds.</summary>
    public string UsageLevel(double usedRatio) => Severity(usedRatio) switch
    {
        HealthSeverity.Critical => "usage-critical",
        HealthSeverity.Warning => "usage-warning",
        _ => "usage-ok"
    };

    private static CephCapacityThresholds FromText(Func<SettingDefinition, string?> text) =>
        From(setting => SettingRules.AsInteger(setting, text(setting) ?? setting.Default));
}
