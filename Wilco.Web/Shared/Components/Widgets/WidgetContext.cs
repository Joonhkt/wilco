using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Shared.Components.Widgets;

/// <summary>
///     What each widget receives: the data read, the chosen tab (datacenter, null: all), the configured thresholds (RAM, critical), the CPU
///     below which a VM hardly uses its vCPUs (fractions), the minimum history of the trend and the window of its recent pace (days).
/// </summary>
public sealed record WidgetContext(DashboardData Data, string? Tab, double RamThreshold, double CriticalThreshold = 0.9, double IdleCpu = 0.1,
    int TrendMinDays = 14, int TrendRecentDays = 90)
{
    /// <summary>Datacenter targeted by the widget (null: all).</summary>
    public string? DatacenterOf(WidgetPlacement widget) => DashboardData.DatacenterOf(widget, Tab);

    /// <summary>Value of a widget setting (its own, otherwise the catalog default).</summary>
    public static string Setting(WidgetPlacement widget, string key) => DashboardCatalog.Find(widget.Type)?.Value(widget, key) ?? "";

    /// <summary>Integer setting of the widget (number of lines, hours, days); <paramref name="fallback" /> if it cannot be read.</summary>
    public static int Integer(WidgetPlacement widget, string key, int fallback) =>
        int.TryParse(Setting(widget, key), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? DashboardCatalog.Find(widget.Type)?.Setting(key) is { Kind: WidgetSettingKind.Integer, Max: > 0 } range ? Math.Clamp(value, range.Min, range.Max) : value
            : fallback;
}
