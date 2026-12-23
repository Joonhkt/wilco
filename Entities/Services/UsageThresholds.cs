using Entities.Settings;

namespace Entities.Services;

/// <summary>
///     Thresholds of the usage gauges (fractions from 0 to 1): settings <see cref="FicheVmSettings.UsageWarningPercent" /> and
///     <see cref="FicheVmSettings.UsageCriticalPercent" /> (70 / 90%), for all gauges that have no business thresholds (rings, bars,
///     report mail): a gauge at 75% has the same color everywhere. Critical is never below warning.
///     Kept in memory like the application name: the API sets them when the settings are loaded and at each change, the UI at each
///     read of the public settings.
/// </summary>
public sealed record UsageThresholds
{
    private UsageThresholds(double warning, double critical) => (Warning, Critical) = (warning, Math.Max(warning, critical));

    /// <summary>Usage from which a gauge turns orange.</summary>
    public double Warning { get; }

    /// <summary>Usage from which it turns red.</summary>
    public double Critical { get; }

    /// <summary>Default values of the settings.</summary>
    public static UsageThresholds Default { get; } = Of(SettingRules.AsInteger(FicheVmSettings.UsageWarningPercent, FicheVmSettings.UsageWarningPercent.Default),
        SettingRules.AsInteger(FicheVmSettings.UsageCriticalPercent, FicheVmSettings.UsageCriticalPercent.Default));

    // After Default: static fields are initialized in file order.
    private static UsageThresholds _Current = Default;

    /// <summary>Seuils en service.</summary>
    public static UsageThresholds Current => Volatile.Read(ref _Current);

    /// <summary>Thresholds in percent (bounded from 0 to 100).</summary>
    public static UsageThresholds Of(long warningPercent, long criticalPercent) =>
        new(Math.Clamp(warningPercent, 0, 100) / 100.0, Math.Clamp(criticalPercent, 0, 100) / 100.0);

    /// <summary>Thresholds read from the public settings (key → value); a missing or unreadable value gives the default.</summary>
    public static UsageThresholds From(IReadOnlyDictionary<string, string>? values) =>
        Of(Read(values, FicheVmSettings.UsageWarningPercent), Read(values, FicheVmSettings.UsageCriticalPercent));

    public static void Set(UsageThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        Volatile.Write(ref _Current, thresholds);
    }

    /// <summary>CSS level class of a gauge: <c>usage-critical</c>, <c>usage-warning</c> or <c>usage-ok</c>.</summary>
    public string Level(double fraction) => fraction >= Critical ? "usage-critical" : fraction >= Warning ? "usage-warning" : "usage-ok";

    private static long Read(IReadOnlyDictionary<string, string>? values, SettingDefinition definition) =>
        SettingRules.AsInteger(definition, values is not null && values.TryGetValue(definition.Key, out var value) ? value : definition.Default);
}
