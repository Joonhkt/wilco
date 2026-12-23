using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Family of a widget: the infrastructure view, the management one (steering), or the clients one.</summary>
public enum WidgetCategory
{
    Infrastructure,
    Direction,
    Clients
}

/// <summary>Kind of a widget setting.</summary>
public enum WidgetSettingKind
{
    /// <summary>Targeted datacenter: "follow the tab" (empty), "all" (<see cref="DashboardCatalog.AllDatacenters" />) or a datacenter.</summary>
    Datacenter,

    /// <summary>A value among <see cref="WidgetSetting.Choices" />.</summary>
    Choice,

    /// <summary>Integer between <see cref="WidgetSetting.Min" /> and <see cref="WidgetSetting.Max" />.</summary>
    Integer
}

/// <summary>Setting declared by a widget type (stable key, label, default value).</summary>
public sealed record WidgetSetting(
    string Key,
    string Label,
    WidgetSettingKind Kind,
    string Default,
    IReadOnlyList<SettingChoice>? Choices = null,
    int Min = 0,
    int Max = 0)
{
    /// <summary>
    ///     Value of an integer setting brought back into its range (Min..Max, when the setting declares one); what is not an integer, or another
    ///     kind of setting, is returned as is.
    /// </summary>
    public string Clamp(string value) =>
        Kind == WidgetSettingKind.Integer && Max > 0 && System.Numerics.BigInteger.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? (number < Min ? Min : number > Max ? Max : (int)number).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : value;
}

/// <summary>
///     Widget type of the catalog: what it shows, the role it requires (set of <see cref="UserRoles" />: it is only offered
///     to those who have it, and the API refuses to save it otherwise), its possible sizes and its settings.
/// </summary>
public sealed record WidgetType(
    string Type,
    string Title,
    string Description,
    string Icon,
    WidgetCategory Category,
    string Roles,
    IReadOnlyList<WidgetSize> Sizes,
    WidgetSize DefaultSize,
    IReadOnlyList<WidgetSetting> Settings)
{
    public WidgetSetting? Setting(string key) => Settings.FirstOrDefault(s => s.Key == key);

    /// <summary>Value of a setting of a placed widget: its own, otherwise the setting default.</summary>
    public string Value(WidgetPlacement placement, string key) =>
        placement.Settings.TryGetValue(key, out var value) ? value : Setting(key)?.Default ?? "";
}

/// <summary>
///     Catalog of the dashboard widgets (pure core, shared by the API and the interface). Type identifiers are stable:
///     they are saved in the layouts.
/// </summary>
public static class DashboardCatalog
{
    /// <summary>Dashboard of the home page ("/").</summary>
    public const string Home = "home";

    /// <summary>Known dashboards (identifier in the API address).</summary>
    public static readonly IReadOnlyList<string> Boards = [Home];

    /// <summary>Value of the "datacenter" setting: all datacenters, whatever tab is selected.</summary>
    public const string AllDatacenters = "*";

    /// <summary>Maximum length of a setting value (datacenter identifier, number).</summary>
    public const int SettingValueMaxLength = 64;

    public const string DatacenterMap = "datacenter-map";
    public const string Ongoing = "ongoing";
    public const string Gauges = "gauges";
    public const string NodeLoad = "node-load";
    public const string GuestsByState = "guests-by-state";
    public const string GuestsSpread = "guests-spread";
    public const string Health = "health";
    public const string Ceph = "ceph";
    public const string Jobs = "jobs";
    public const string Capacity = "capacity";
    public const string Pbs = "pbs";
    public const string LaboTeams = "labo-teams";
    public const string LaboRam = "labo-ram";
    public const string LaboTrend = "labo-trend";
    public const string TopUsers = "labo-top-users";
    public const string Costs = "costs";
    public const string Purchase = "purchase";
    public const string Roi = "roi";
    public const string KeyFigures = "key-figures";
    public const string HalfGauges = "half-gauges";
    public const string DatacenterCards = "datacenter-cards";
    public const string RamByDatacenter = "ram-by-datacenter";
    public const string RamByNode = "ram-by-node";
    public const string TasksWeek = "tasks-week";
    public const string PbsRings = "pbs-rings";
    public const string RamTrend = "ram-trend";
    public const string RamWaterfall = "ram-waterfall";
    public const string Thresholds = "thresholds";
    public const string CpuSizing = "cpu-sizing";
    public const string NodeCpu = "node-cpu";
    public const string RamHeatmap = "ram-heatmap";
    public const string RamHolders = "ram-holders";
    public const string NodeRings = "node-rings";
    public const string CephGauge = "ceph-gauge";
    public const string ClientsRing = "clients-ring";
    public const string ClientRuns = "client-runs";
    public const string ClientAvailability = "client-availability";
    public const string ClientCertificates = "client-certificates";
    public const string ClientIncidents = "client-incidents";
    public const string ClientsToHandle = "clients-to-handle";

    /// <summary>"datacenter" setting of the infrastructure widgets.</summary>
    public const string DatacenterKey = "datacenter";

    /// <summary>"period" (days) setting of the trend.</summary>
    public const string PeriodKey = "periode";

    /// <summary>"number of rows" setting (recent jobs, in progress).</summary>
    public const string CountKey = "nombre";

    /// <summary>"hours" setting: period of the recent failures of the "In progress" widget.</summary>
    public const string HoursKey = "heures";

    /// <summary>"additional people" setting of the purchase decision (empty: the application setting).</summary>
    public const string PeopleKey = "personnes";

    /// <summary>"period" setting of the RAM trend: Proxmox history of one month or one year.</summary>
    public const string TimeframeKey = "historique";

    /// <summary>"shape" setting of the Gauges widget: five rings (default) or "one figure, one chart, one table".</summary>
    public const string FormKey = "forme";

    /// <summary>Value of the "shape" setting: the original five rings.</summary>
    public const string FormRings = "anneaux";

    /// <summary>Value of the "shape" setting: the most loaded resource in large, its 24 h curve, a table.</summary>
    public const string FormSummary = "resume";

    private static readonly WidgetSize[] _AnySize = [WidgetSize.Small, WidgetSize.Medium, WidgetSize.Large, WidgetSize.Full];
    private static readonly WidgetSize[] _Wide = [WidgetSize.Medium, WidgetSize.Large, WidgetSize.Full];
    private static readonly WidgetSize[] _VeryWide = [WidgetSize.Large, WidgetSize.Full];

    private static WidgetSetting _Datacenter => _DatacenterByLanguage.Value;

    private static readonly PerLanguage<WidgetSetting> _DatacenterByLanguage = new(() => new(DatacenterKey, Messages.Dashboard_Setting_Datacenter, WidgetSettingKind.Datacenter, ""));

    public static IReadOnlyList<WidgetType> All => _All.Value;

    private static readonly PerLanguage<IReadOnlyList<WidgetType>> _All = new(() =>
    [
        new(DatacenterMap, Messages.Dashboard_Widget_DatacenterMap, Messages.Dashboard_Widget_DatacenterMap_Description, "bi-map",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _Wide, WidgetSize.Large, []),
        new(Gauges, Messages.Dashboard_Widget_Gauges, Messages.Dashboard_Widget_Gauges_Description, "bi-speedometer2", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _VeryWide, WidgetSize.Full,
            [
                _Datacenter,
                new(FormKey, Messages.Dashboard_Setting_Form, WidgetSettingKind.Choice, FormRings,
                    [new(FormRings, Messages.Dashboard_Setting_FormRings), new(FormSummary, Messages.Dashboard_Setting_FormSummary)])
            ]),
        new(NodeLoad, Messages.Dashboard_Widget_NodeLoad, Messages.Dashboard_Widget_NodeLoad_Description, "bi-buildings", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Full, [_Datacenter]),
        new(GuestsByState, Messages.Dashboard_Widget_GuestsByState, Messages.Dashboard_Widget_GuestsByState_Description, "bi-power",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, [_Datacenter]),
        new(GuestsSpread, Messages.Dashboard_Widget_GuestsSpread, Messages.Dashboard_Widget_GuestsSpread_Description, "bi-diagram-3",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, [_Datacenter]),
        new(Health, Messages.Dashboard_Widget_Health, Messages.Dashboard_Widget_Health_Description, "bi-heart-pulse", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Small, []),
        new(Ceph, Messages.Dashboard_Widget_Ceph, Messages.Dashboard_Widget_Ceph_Description, "bi-hdd-network", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, [_Datacenter]),
        new(Jobs, Messages.Dashboard_Widget_Jobs, Messages.Dashboard_Widget_Jobs_Description, "bi-clock-history", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Medium,
            [new(CountKey, Messages.Dashboard_Setting_Count, WidgetSettingKind.Integer, "8", Min: 3, Max: 30)]),
        new(Ongoing, Messages.Dashboard_Widget_Ongoing, Messages.Dashboard_Widget_Ongoing_Description, "bi-activity", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Small,
            [
                new(CountKey, Messages.Dashboard_Setting_Lines, WidgetSettingKind.Integer, "6", Min: 3, Max: 30),
                new(HoursKey, Messages.Dashboard_Setting_Hours, WidgetSettingKind.Integer, "24", Min: 1, Max: 168)
            ]),
        new(Capacity, Messages.Dashboard_Widget_Capacity, Messages.Dashboard_Widget_Capacity_Description, "bi-shield-check", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, [_Datacenter]),
        new(KeyFigures, Messages.Dashboard_Widget_KeyFigures, Messages.Dashboard_Widget_KeyFigures_Description, "bi-123", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Full, [_Datacenter]),
        new(HalfGauges, Messages.Dashboard_Widget_HalfGauges, Messages.Dashboard_Widget_HalfGauges_Description, "bi-speedometer",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _Wide, WidgetSize.Full, [_Datacenter]),
        new(DatacenterCards, Messages.Dashboard_Widget_DatacenterCards, Messages.Dashboard_Widget_DatacenterCards_Description, "bi-grid-3x2-gap",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _Wide, WidgetSize.Full, []),
        new(RamByDatacenter, Messages.Dashboard_Widget_RamByDatacenter, Messages.Dashboard_Widget_RamByDatacenter_Description, "bi-pie-chart",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, []),
        new(RamByNode, Messages.Dashboard_Widget_RamByNode, Messages.Dashboard_Widget_RamByNode_Description, "bi-bar-chart-steps",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _Wide, WidgetSize.Medium, [_Datacenter]),
        new(TasksWeek, Messages.Dashboard_Widget_TasksWeek, Messages.Dashboard_Widget_TasksWeek_Description, "bi-bar-chart", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, []),
        new(RamTrend, Messages.Dashboard_Widget_RamTrend, Messages.Dashboard_Widget_RamTrend_Description, "bi-graph-up", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Full,
            [
                _Datacenter,
                new(TimeframeKey, Messages.Dashboard_Setting_Timeframe, WidgetSettingKind.Choice, "year",
                    [new("month", Messages.Dashboard_Setting_TimeframeMonth), new("year", Messages.Dashboard_Setting_TimeframeYear)])
            ]),
        new(RamWaterfall, Messages.Dashboard_Widget_RamWaterfall, Messages.Dashboard_Widget_RamWaterfall_Description, "bi-bar-chart-line",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, [_Datacenter]),
        new(Thresholds, Messages.Dashboard_Widget_Thresholds, Messages.Dashboard_Widget_Thresholds_Description, "bi-rulers", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _AnySize, WidgetSize.Medium, []),
        new(CpuSizing, Messages.Dashboard_Widget_CpuSizing, Messages.Dashboard_Widget_CpuSizing_Description, "bi-cpu", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Full, [_Datacenter]),
        new(NodeCpu, Messages.Dashboard_Widget_NodeCpu, Messages.Dashboard_Widget_NodeCpu_Description, "bi-graph-up", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Large, [_Datacenter]),
        new(CephGauge, Messages.Dashboard_Widget_CephGauge, Messages.Dashboard_Widget_CephGauge_Description, "bi-speedometer",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _AnySize, WidgetSize.Small, [_Datacenter]),
        new(RamHeatmap, Messages.Dashboard_Widget_RamHeatmap, Messages.Dashboard_Widget_RamHeatmap_Description, "bi-grid-3x3", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Large, [_Datacenter]),
        new(RamHolders, Messages.Dashboard_Widget_RamHolders, Messages.Dashboard_Widget_RamHolders_Description, "bi-bounding-box",
            WidgetCategory.Infrastructure, UserRoles.ReadInventory, _AnySize, WidgetSize.Medium,
            [_Datacenter, new(CountKey, Messages.Dashboard_Setting_Vms, WidgetSettingKind.Integer, "5", Min: 2, Max: 12)]),
        new(NodeRings, Messages.Dashboard_Widget_NodeRings, Messages.Dashboard_Widget_NodeRings_Description, "bi-circle", WidgetCategory.Infrastructure,
            UserRoles.ReadInventory, _Wide, WidgetSize.Full, [_Datacenter]),
        new(ClientsRing, Messages.Dashboard_Widget_ClientsRing, Messages.Dashboard_Widget_ClientsRing_Description, "bi-pie-chart",
            WidgetCategory.Clients, UserRoles.UseClients, _AnySize, WidgetSize.Small, []),
        new(ClientRuns, Messages.Dashboard_Widget_ClientRuns, Messages.Dashboard_Widget_ClientRuns_Description, "bi-bar-chart", WidgetCategory.Clients,
            UserRoles.UseClients, _Wide, WidgetSize.Large, []),
        new(ClientAvailability, Messages.Dashboard_Widget_ClientAvailability, Messages.Dashboard_Widget_ClientAvailability_Description, "bi-activity",
            WidgetCategory.Clients, UserRoles.UseClients, _Wide, WidgetSize.Large,
            [new(CountKey, Messages.Dashboard_Setting_Lines, WidgetSettingKind.Integer, "4", Min: 2, Max: 20)]),
        new(ClientCertificates, Messages.Dashboard_Widget_ClientCertificates, Messages.Dashboard_Widget_ClientCertificates_Description, "bi-shield-lock",
            WidgetCategory.Clients, UserRoles.UseClients, _AnySize, WidgetSize.Small, []),
        new(ClientIncidents, Messages.Dashboard_Widget_ClientIncidents, Messages.Dashboard_Widget_ClientIncidents_Description, "bi-calendar3",
            WidgetCategory.Clients, UserRoles.UseClients, _AnySize, WidgetSize.Small, []),
        new(ClientsToHandle, Messages.Dashboard_Widget_ClientsToHandle, Messages.Dashboard_Widget_ClientsToHandle_Description, "bi-exclamation-circle",
            WidgetCategory.Clients, UserRoles.UseClients, _AnySize, WidgetSize.Medium,
            [new(CountKey, Messages.Dashboard_Setting_Lines, WidgetSettingKind.Integer, "5", Min: 2, Max: 20)]),
        new(Pbs, Messages.Dashboard_Widget_Pbs, Messages.Dashboard_Widget_Pbs_Description, "bi-archive", WidgetCategory.Infrastructure,
            UserRoles.ReadPbs, _AnySize, WidgetSize.Medium, []),
        new(PbsRings, Messages.Dashboard_Widget_PbsRings, Messages.Dashboard_Widget_PbsRings_Description, "bi-record-circle", WidgetCategory.Infrastructure,
            UserRoles.ReadPbs, _AnySize, WidgetSize.Medium, []),
        new(LaboTeams, Messages.Dashboard_Widget_LaboTeams, Messages.Dashboard_Widget_LaboTeams_Description, "bi-people", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _Wide, WidgetSize.Full, []),
        new(LaboRam, Messages.Dashboard_Widget_LaboRam, Messages.Dashboard_Widget_LaboRam_Description, "bi-memory", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _AnySize, WidgetSize.Medium, []),
        new(LaboTrend, Messages.Dashboard_Widget_LaboTrend, Messages.Dashboard_Widget_LaboTrend_Description, "bi-graph-up", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _AnySize, WidgetSize.Medium,
            [new(PeriodKey, Messages.Dashboard_Setting_Period, WidgetSettingKind.Choice, "30",
                [new("30", Messages.Dashboard_Setting_Period30), new("90", Messages.Dashboard_Setting_Period90)])]),
        new(TopUsers, Messages.Dashboard_Widget_TopUsers, Messages.Dashboard_Widget_TopUsers_Description, "bi-trophy", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _AnySize, WidgetSize.Medium, []),
        new(Costs, Messages.Dashboard_Widget_Costs, Messages.Dashboard_Widget_Costs_Description, "bi-currency-euro", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _AnySize, WidgetSize.Medium, []),
        new(Purchase, Messages.Dashboard_Widget_Purchase, Messages.Dashboard_Widget_Purchase_Description, "bi-cart-check", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _AnySize, WidgetSize.Medium,
            [new(PeopleKey, Messages.Dashboard_Setting_People, WidgetSettingKind.Integer, "", Min: 1, Max: 1000)]),
        new(Roi, Messages.Dashboard_Widget_Roi, Messages.Dashboard_Widget_Roi_Description, "bi-graph-up-arrow", WidgetCategory.Direction,
            UserRoles.ReadPilotage, _AnySize, WidgetSize.Medium, []),
        // Widgets of the modules (Entities/Modules), appended.
        .. Modules.ModuleCatalog.Widgets.Select(w => new WidgetType(w.Type, Text.T(w.Title), Text.T(w.Description), w.Icon, w.Category, w.Roles, w.Sizes, w.DefaultSize, []))
    ]);

    public static WidgetType? Find(string? type) => type is null ? null : All.FirstOrDefault(t => t.Type == type);

    /// <summary>Is the widget allowed to a person (<paramref name="inAny" />: do they have a role of this set)?</summary>
    public static bool Allowed(WidgetType type, Func<string, bool> inAny) => inAny(type.Roles);

    /// <summary>Types the person can add, in catalog order.</summary>
    public static IReadOnlyList<WidgetType> AllowedFor(Func<string, bool> inAny) => All.Where(t => Allowed(t, inAny)).ToList();

    /// <summary>Number of columns (out of 12) of a widget size.</summary>
    public static int Columns(WidgetSize size) => size switch
    {
        WidgetSize.Small => 3,
        WidgetSize.Medium => 6,
        WidgetSize.Large => 9,
        _ => 12
    };

    /// <summary>Name of a size, for buttons and tooltips.</summary>
    public static string SizeLabel(WidgetSize size) => size switch
    {
        WidgetSize.Small => "S",
        WidgetSize.Medium => "M",
        WidgetSize.Large => "L",
        _ => Messages.Dashboard_Size_Full
    };
}
