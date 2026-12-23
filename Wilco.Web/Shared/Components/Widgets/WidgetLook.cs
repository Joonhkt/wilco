using Entities.Models;
using Entities.Services;

namespace Wilco.Shared.Components.Widgets;

/// <summary>
///     Look of the frame of a widget according to its type ("datacenter map" home): no title outside edit mode, over two rows of the
///     grid (the narrow widgets that follow it stack next to it), navy panel, title without icon punctuated with the brand's orange dot.
///     The other widgets (steering included) keep the usual frame.
/// </summary>
public sealed record WidgetLook(bool Headless, bool Tall, bool Marine, bool Dotted)
{
    private static readonly WidgetLook _Plain = new(false, false, false, false);

    public static WidgetLook Of(string type) => type switch
    {
        DashboardCatalog.DatacenterMap => new WidgetLook(Headless: true, Tall: true, Marine: false, Dotted: false),
        DashboardCatalog.Health => new WidgetLook(Headless: false, Tall: false, Marine: true, Dotted: true),
        DashboardCatalog.Ongoing => new WidgetLook(Headless: false, Tall: false, Marine: false, Dotted: true),
        // Client availability: over two rows, the narrow widgets that follow it (certificates, incidents) stack next to it.
        DashboardCatalog.ClientAvailability => new WidgetLook(Headless: false, Tall: true, Marine: false, Dotted: true),
        // Dashboard readings: punctuated titles, without icon.
        DashboardCatalog.KeyFigures or DashboardCatalog.HalfGauges or DashboardCatalog.DatacenterCards or DashboardCatalog.RamByDatacenter
            or DashboardCatalog.RamByNode or DashboardCatalog.TasksWeek or DashboardCatalog.PbsRings or DashboardCatalog.RamTrend
            or DashboardCatalog.RamWaterfall or DashboardCatalog.Thresholds or DashboardCatalog.CpuSizing or DashboardCatalog.NodeCpu
            or DashboardCatalog.CephGauge or DashboardCatalog.RamHeatmap or DashboardCatalog.RamHolders or DashboardCatalog.NodeRings
            or DashboardCatalog.ClientsRing or DashboardCatalog.ClientRuns or DashboardCatalog.ClientCertificates or DashboardCatalog.ClientIncidents or DashboardCatalog.ClientsToHandle =>
            new WidgetLook(Headless: false, Tall: false, Marine: false, Dotted: true),
        _ => _Plain
    };

    /// <summary>Frame classes; two rows only next to other widgets (not at full width).</summary>
    public string Css(WidgetSize size, bool compact = false) => string.Join(' ', new[]
    {
        Headless ? "dash-widget-headless" : null,
        Tall && !compact && size != WidgetSize.Full ? "dash-tall" : null,
        Marine ? "dash-widget-marine" : null
    }.OfType<string>());
}
