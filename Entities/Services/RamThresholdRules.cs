using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Single threshold of the RAM of a node (pure core, tested): Health warns and turns critical at these thresholds, per datacenter if it has
///     its own; the warning threshold is also the one placements never exceed (maintenance, evacuation, migration).
/// </summary>
public static class RamThresholdRules
{
    public const int MinPercent = 50;
    public const int MaxPercent = 100;

    /// <summary>Thresholds in service: those of the datacenter, otherwise those of Settings; the critical one never below the warning one.</summary>
    public static (int Warning, int Critical) Resolve(HealthThresholdsDto? datacenter, int globalWarning, int globalCritical)
    {
        var warning = Math.Clamp(datacenter?.RamWarningPercent ?? globalWarning, MinPercent, MaxPercent);
        var critical = Math.Clamp(datacenter?.RamCriticalPercent ?? globalCritical, MinPercent, MaxPercent);
        return (warning, Math.Max(warning, critical));
    }

    /// <summary>
    ///     RAM ceiling of a maintenance on a datacenter: that of Settings, never below the warning (for the duration of the work, it
    ///     can be exceeded by saying so) or above the critical (never a target in the red).
    /// </summary>
    public static int MaintenanceCeiling((int Warning, int Critical) thresholds, int ceilingPercent) =>
        Math.Clamp(ceilingPercent, thresholds.Warning, Math.Max(thresholds.Warning, thresholds.Critical));

    /// <summary>Share of the RAM of a target node kept free by a placement: what exceeds the warning threshold.</summary>
    public static int ReservePercent(int warningPercent) => 100 - Math.Clamp(warningPercent, 0, 100);

    /// <summary>Severity of a used RAM (0 to 1): critical, warning, or null under the thresholds.</summary>
    public static HealthSeverity? Severity(double ratio, (int Warning, int Critical) thresholds) =>
        ratio >= thresholds.Critical / 100.0 ? HealthSeverity.Critical
        : ratio >= thresholds.Warning / 100.0 ? HealthSeverity.Warning
        : null;

    /// <summary>Input error of the thresholds of a datacenter, or null: each between 50 and 100%, the critical at least the warning.</summary>
    public static string? Validate(HealthThresholdsDto? thresholds)
    {
        if (thresholds is null)
            return null;
        foreach (var value in new[] { thresholds.RamWarningPercent, thresholds.RamCriticalPercent })
        {
            if (value is < MinPercent or > MaxPercent)
                return string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_RamThreshold_Range, MinPercent, MaxPercent);
        }

        return thresholds is { RamWarningPercent: { } warning, RamCriticalPercent: { } critical } && critical < warning
            ? Messages.Datacenter_RamThreshold_Order
            : null;
    }

    /// <summary>
    ///     Like <see cref="Validate(HealthThresholdsDto?)" />, then the order of the thresholds in service: a critical entered below the warning
    ///     of Settings (or the reverse) is refused with both values, instead of being raised silently.
    /// </summary>
    public static string? Validate(HealthThresholdsDto? thresholds, int globalWarning, int globalCritical)
    {
        if (Validate(thresholds) is { } error)
            return error;
        var warning = thresholds?.RamWarningPercent ?? globalWarning;
        var critical = thresholds?.RamCriticalPercent ?? globalCritical;
        return critical < warning ? string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_RamThreshold_OrderEffective, critical, warning) : null;
    }
}
