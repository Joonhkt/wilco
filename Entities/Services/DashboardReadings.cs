using Entities.Models;

namespace Entities.Services;

/// <summary>Ready-made view of the home dashboard: identifier ("?reading=" address), badge name and its widgets.</summary>
public sealed record DashboardReading(string Id, string Label, IReadOnlyList<WidgetPlacement> Widgets);

/// <summary>
///     Ready-made views of the home dashboard (pure core): next to "My layout", layouts ready to read (capacity,
///     management), which can be taken over into one's own. A view is only offered with the allowed widgets.
/// </summary>
public static class DashboardReadings
{
    public const string Capacity = "capacity";
    public const string Direction = "direction";
    public const string Support = "support";

    // Only three badges. Gauges, Breakdown, One datacenter and Clients (duplicate of the Clients space) are no longer
    // views; their widgets remain in the catalog of "My layout".
    public static readonly IReadOnlyList<DashboardReading> All =
    [
        new(Capacity, "Capacité",
        [
            W(DashboardCatalog.RamTrend, WidgetSize.Full), W(DashboardCatalog.RamWaterfall, WidgetSize.Medium), W(DashboardCatalog.Thresholds, WidgetSize.Medium),
            W(DashboardCatalog.CpuSizing, WidgetSize.Full)
        ]),
        new(Direction, "Direction@@lecture",
        [
            W(DashboardCatalog.Purchase, WidgetSize.Medium), W(DashboardCatalog.Roi, WidgetSize.Medium), W(DashboardCatalog.Costs, WidgetSize.Medium),
            W(DashboardCatalog.LaboRam, WidgetSize.Medium), W(DashboardCatalog.LaboTrend, WidgetSize.Medium), W(DashboardCatalog.TopUsers, WidgetSize.Medium),
            W(DashboardCatalog.LaboTeams, WidgetSize.Full)
        ]),
        // Support: badge next to Capacity and Management, no longer just a button hidden in edit mode.
        new(Support, "Support", DashboardLayouts.Support())
    ];

    /// <summary>Views offered to a person (<paramref name="inAny" />: do they have a role of this set), limited to their widgets.</summary>
    public static IReadOnlyList<DashboardReading> For(Func<string, bool> inAny) =>
        All.Select(r => r with { Widgets = DashboardLayouts.Allowed(r.Widgets, inAny).Kept })
            .Where(r => r.Widgets.Count > 0)
            .ToList();

    /// <summary>View requested by the address, among those offered; null: their layout.</summary>
    public static DashboardReading? Find(IReadOnlyList<DashboardReading> offered, string? id) =>
        string.IsNullOrEmpty(id) ? null : offered.FirstOrDefault(r => r.Id == id);

    private static WidgetPlacement W(string type, WidgetSize size) => new() { Id = type, Type = type, Size = size };
}
