using System.Globalization;
using Entities.Settings;

namespace Entities.Services;

/// <summary>Shapes of the compact indicator of the Inventory: thin bar (by default), ring or half ring.</summary>
public static class MeterShapes
{
    public const string Bar = "barre";
    public const string Ring = "anneau";
    public const string Half = "demi";

    /// <summary>Known code (spaces and case ignored), null otherwise.</summary>
    public static string? Normalize(string? shape) => shape?.Trim().ToLowerInvariant() switch
    {
        Bar => Bar,
        Ring => Ring,
        Half => Half,
        _ => null
    };

    /// <summary>Retained shape: that of Settings, otherwise the bar.</summary>
    public static string Effective(string? configured) => Normalize(configured) ?? Bar;

    /// <summary>Stylesheet class of the shape ("meter-ring", "meter-half", "meter-barre"): the shape code is in French, the stylesheet in English.</summary>
    public static string CssClass(string shape) => Normalize(shape) switch
    {
        Ring => "meter-ring",
        Half => "meter-half",
        _ => "meter-barre"
    };
}

/// <summary>Color of an indicator: blue, orange, red; <see cref="Off" /> for a stopped VM or a template (nothing fills).</summary>
public enum MeterLevel
{
    Ok,
    Warning,
    Critical,
    Off
}

/// <summary>
///     Pure core of the compact CPU / RAM indicator of the Inventory: in the center the configured value (vCPU, GB of
///     RAM), the fill shows the usage read with the inventory. Blue, orange from the warning threshold of the RAM of a node (Health, 80%),
///     red from its critical threshold (95%).
/// </summary>
public static class ResourceMeterRules
{
    private const double Gibibyte = 1024d * 1024 * 1024;

    /// <summary>Thresholds (in %) read from Settings, the critical one never below the warning; Health defaults if nothing is read.</summary>
    public static (int Warning, int Critical) Thresholds(IReadOnlyDictionary<string, string>? values)
    {
        var warning = (int)SettingRules.IntegerOf(HealthSettings.NodeRamPercent, values);
        var critical = (int)SettingRules.IntegerOf(HealthSettings.NodeRamCriticalPercent, values);
        return RamThresholdRules.Resolve(null, warning, critical);
    }

    /// <summary>Level of a usage (fraction 0..1): grey if the VM is not running, orange from the warning, red from the critical.</summary>
    public static MeterLevel Level(double ratio, bool active, (int Warning, int Critical) thresholds)
    {
        if (!active)
            return MeterLevel.Off;
        var percent = Percent(ratio);
        return percent >= thresholds.Critical ? MeterLevel.Critical : percent >= thresholds.Warning ? MeterLevel.Warning : MeterLevel.Ok;
    }

    /// <summary>Usage as a whole percentage, bounded to 0..100 (an unreadable value is 0).</summary>
    public static int Percent(double ratio) => double.IsNaN(ratio) ? 0 : (int)Math.Round(Math.Clamp(ratio, 0, 1) * 100, MidpointRounding.AwayFromZero);

    /// <summary>Fill 0..100 of a bar or an arc, one decimal; nothing as long as the VM is not running.</summary>
    public static double Fill(double ratio, bool active) => !active || double.IsNaN(ratio) ? 0 : Math.Round(Math.Clamp(ratio, 0, 1) * 100, 1);

    /// <summary>Fill in CSS format (decimal point whatever the language).</summary>
    public static string FillText(double ratio, bool active) => Fill(ratio, active).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Configured vCPU, "—" if Proxmox no longer gives them (node unreachable).</summary>
    public static string Cores(int cores) => cores > 0 ? cores.ToString(CultureInfo.CurrentCulture) : "—";

    /// <summary>Configured RAM in GB, without the unit: 4 → "4", 512 → "512", 0,5 → "0,5"; "—" without a value.</summary>
    public static string Memory(long bytes)
    {
        if (bytes <= 0)
            return "—";
        var gibibytes = bytes / Gibibyte;
        return gibibytes.ToString(gibibytes < 1 ? "0.##" : "0.#", CultureInfo.CurrentCulture);
    }

    /// <summary>CSS class of the level ("meter-ok", "meter-warn", "meter-bad", "meter-off").</summary>
    public static string CssClass(MeterLevel level) => level switch
    {
        MeterLevel.Warning => "meter-warn",
        MeterLevel.Critical => "meter-bad",
        MeterLevel.Off => "meter-off",
        _ => "meter-ok"
    };
}
