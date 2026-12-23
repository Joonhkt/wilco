using System.Diagnostics;
using System.Globalization;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;

namespace Wilco.Shared.Components.Widgets;

/// <summary>
///     Data of the widgets of a dashboard, read once per refresh for all the widgets that need it (two widgets of the same
///     datacenter share the same reading). The expensive sources (health, Ceph, capacity, PBS, steering) are only reread at
///     the slow interval, or on demand (Refresh button, modified layout). Each reading goes through the API, with the rights of
///     the person: a widget never makes a call they would not be allowed to make (it is not offered to them, or the reading of a
///     datacenter they do not see entirely is replaced by its refusal, without a call: <see cref="DashboardReads" />).
/// </summary>
public sealed class DashboardData
{
    /// <summary>Key of the dashboard of all datacenters.</summary>
    public const string All = "";

    public Dictionary<string, ApiResponse<DashboardDto>> Dashboards { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ApiResponse<CapacityReportDto>> Capacity { get; } = new(StringComparer.Ordinal);
    public ApiResponse<HealthReportDto>? Health { get; private set; }
    public ApiResponse<IReadOnlyList<CephDatacenterDto>>? Ceph { get; private set; }
    public ApiResponse<JobPage>? Jobs { get; private set; }
    public ApiResponse<IReadOnlyList<PbsOverviewDto>>? Pbs { get; private set; }
    public ApiResponse<PilotageDto>? Pilotage { get; private set; }

    /// <summary>Connection of each infrastructure (header badges): state of a datacenter on the map (fallback URL, slowness…).</summary>
    public ApiResponse<IReadOnlyList<InfraStatusDto>>? Connectivity { get; private set; }

    /// <summary>Node maintenance of each reachable datacenter (datacenter map).</summary>
    public Dictionary<string, ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>> Maintenance { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>Recent operations, running and finished ("In progress" widget).</summary>
    public ApiResponse<IReadOnlyList<JobDto>>? RecentJobs { get; private set; }

    /// <summary>Recent Proxmox tasks of all datacenters (failures of the "In progress" widget): expensive source, reread at the slow interval.</summary>
    public ApiResponse<IReadOnlyList<TaskDto>>? Tasks { get; private set; }

    /// <summary>
    ///     RAM of a datacenter (or of all: empty key) over the trend period, added up node by node (key "datacenter|period"):
    ///     expensive source (one history per node), reread at the slow interval.
    /// </summary>
    public Dictionary<string, ApiResponse<IReadOnlyList<TrendPoint>>> Trends { get; } = new(StringComparer.Ordinal);

    /// <summary>Online nodes whose history could not be read, per trend (key <see cref="TrendKey" />): the curve is then only a partial reading.</summary>
    public Dictionary<string, IReadOnlyList<string>> TrendMissing { get; } = new(StringComparer.Ordinal);

    /// <summary>Task failures of the last 24 hours, all datacenters (live and archive: the count of "In progress" and of Health).</summary>
    public ApiResponse<int>? Failures24 { get; private set; }

    /// <summary>
    ///     24 h history of each targeted online node (key <see cref="NodeKey" />): CPU and RAM of the widgets of a datacenter. Expensive
    ///     source (one history per node), reread at the slow interval.
    /// </summary>
    public Dictionary<string, ApiResponse<IReadOnlyList<NodeRrdPointDto>>> NodeDays { get; } = new(StringComparer.Ordinal);

    /// <summary>Client dashboard (state, certificates): expensive source (datacenters, probes, Semaphore), reread at the slow interval.</summary>
    public ApiResponse<AccueilClientsDto>? Clients { get; private set; }

    /// <summary>Operations and availability per day of the clients (read from the database), reread at the slow interval.</summary>
    public ApiResponse<ClientsSupportDto>? Support { get; private set; }

    /// <summary>Datacenters (tabs, "datacenter" setting of the widgets): those of the last dashboard of all datacenters.</summary>
    public IReadOnlyList<DatacenterHealth> Datacenters { get; private set; } = [];

    /// <summary>Period of the maxima of the last dashboard read.</summary>
    public int PeakHours => Dashboards.Values.Select(d => d.Data?.PeakHours).FirstOrDefault(h => h is not null) ?? 24;

    public DateTimeOffset? SlowLoadedAt { get; private set; }

    /// <summary>
    ///     Time of the data shown: the last complete reading, or, when a source did not answer within the timeout (<c>timeout</c> of
    ///     <see cref="LoadAsync" />), the previous one, kept for that source ("Data from …", <see cref="StaleDataRules" />).
    /// </summary>
    public DateTimeOffset? LoadedAt { get; private set; }

    /// <summary>The last reading exceeded its timeout: the late sources keep their last reading and will be reread on the next round.</summary>
    public bool TimedOut { get; private set; }

    /// <summary>Datacenters and PBS servers that do not answer the last reading ("Data from …" banner).</summary>
    public IReadOnlyList<string> Unreachable =>
        StaleDataRules.Sorted(Datacenters.Where(d => !d.Reachable).Select(d => d.Datacenter.Name)
            .Concat((Pbs?.Data ?? []).Where(p => !p.Reachable).Select(p => p.Server.Name)));

    private long _Started;
    private TimeSpan? _Limit;

    /// <summary>
    ///     Waits for the readings until the end of the timeout of the current reading (without timeout: until the end). False: the timeout has passed, what has
    ///     not come back keeps its last reading (the late readings finish on their own, without changing anything here).
    /// </summary>
    private async Task<bool> SettleAsync(IEnumerable<Task> reads)
    {
        var all = Task.WhenAll(reads);
        if (_Limit is not { } limit)
        {
            await all;
            return true;
        }

        var left = limit - Stopwatch.GetElapsedTime(_Started);
        if (all.IsCompleted || (left > TimeSpan.Zero && await Task.WhenAny(all, Task.Delay(left)) == all))
        {
            await all;
            return true;
        }

        TimedOut = true;
        return false;
    }

    /// <summary>Response of a finished reading, null if it is still running (its last reading is then kept).</summary>
    private static T? Done<T>(Task<T>? read) where T : class => read is { IsCompleted: true } ? read.GetAwaiter().GetResult() : null;

    /// <summary>
    ///     Datacenter targeted by a widget: its setting, otherwise the chosen tab (<paramref name="tab" />, null for all). Return: null for
    ///     all datacenters, otherwise its identifier.
    /// </summary>
    public static string? DatacenterOf(WidgetPlacement widget, string? tab)
    {
        var value = widget.Settings.GetValueOrDefault(DashboardCatalog.DatacenterKey) ?? "";
        return value switch
        {
            "" => string.IsNullOrEmpty(tab) ? null : tab,
            DashboardCatalog.AllDatacenters => null,
            _ => value
        };
    }

    /// <summary>Does the widget follow the chosen tab (no datacenter fixed)?</summary>
    public static bool FollowsTab(WidgetPlacement widget) =>
        DashboardCatalog.Find(widget.Type)?.Setting(DashboardCatalog.DatacenterKey) is not null
        && string.IsNullOrEmpty(widget.Settings.GetValueOrDefault(DashboardCatalog.DatacenterKey));

    /// <summary>Dashboard read for a datacenter (null: all), or null if it has not been requested.</summary>
    public ApiResponse<DashboardDto>? Dashboard(string? datacenterId) => Dashboards.GetValueOrDefault(datacenterId ?? All);

    /// <summary>
    ///     Reads what the widgets need. <paramref name="slow" />: also reread the expensive sources (otherwise only if they have
    ///     never been read). The readings start in parallel; a failure stays in the response of the widget concerned. The datacenter map
    ///     reads the health, Ceph, N+1 capacity of each datacenter, the connection, node maintenance and, for those who see the PBS
    ///     servers (<paramref name="readsPbs" />), the PBS. <paramref name="readsWholeDatacenter" />: does the person see this datacenter
    ///     entirely? Otherwise its capacity, its maintenance and the history of its nodes are not read (null: all are read).
    /// </summary>
    public async Task LoadAsync(IProxmoxApiClient api, IReadOnlyList<WidgetPlacement> widgets, string? tab, bool slow, bool readsInventory,
        DateTimeOffset now, bool readsPbs = false, Func<string, bool>? readsWholeDatacenter = null, TimeSpan? timeout = null)
    {
        (_Started, _Limit, TimedOut) = (Stopwatch.GetTimestamp(), timeout, false);
        var whole = readsWholeDatacenter ?? (_ => true);
        var types = widgets.Select(w => w.Type).ToHashSet(StringComparer.Ordinal);
        var map = types.Contains(DashboardCatalog.DatacenterMap);
        var cards = types.Contains(DashboardCatalog.DatacenterCards);
        var thresholds = types.Contains(DashboardCatalog.Thresholds);
        var ongoing = types.Contains(DashboardCatalog.Ongoing);
        var wantsTasks = ongoing || types.Contains(DashboardCatalog.KeyFigures) || types.Contains(DashboardCatalog.TasksWeek);
        var wantsHealth = map || types.Contains(DashboardCatalog.Health) || types.Contains(DashboardCatalog.KeyFigures);
        var wantsCeph = map || cards || thresholds || types.Contains(DashboardCatalog.Ceph) || types.Contains(DashboardCatalog.CephGauge);
        var wantsClients = types.Contains(DashboardCatalog.ClientsRing) || types.Contains(DashboardCatalog.ClientAvailability)
                           || types.Contains(DashboardCatalog.ClientCertificates) || types.Contains(DashboardCatalog.ClientsToHandle);
        var wantsSupport = types.Contains(DashboardCatalog.ClientRuns) || types.Contains(DashboardCatalog.ClientAvailability)
                           || types.Contains(DashboardCatalog.ClientIncidents);
        var wantsPbs = ((map || thresholds) && readsPbs) || types.Contains(DashboardCatalog.Pbs) || types.Contains(DashboardCatalog.PbsRings);
        var dashboardKeys = widgets.Where(w => w.Type is DashboardCatalog.Gauges or DashboardCatalog.NodeLoad or DashboardCatalog.GuestsByState
                or DashboardCatalog.GuestsSpread or DashboardCatalog.KeyFigures or DashboardCatalog.HalfGauges or DashboardCatalog.CpuSizing
                or DashboardCatalog.NodeCpu or DashboardCatalog.RamHeatmap or DashboardCatalog.RamHolders or DashboardCatalog.NodeRings)
            .Select(w => DatacenterOf(w, tab) ?? All).ToHashSet(StringComparer.Ordinal);
        // Datacenters as gauges: the storage of each (without Ceph) comes from its own dashboard.
        if (cards)
            dashboardKeys.UnionWith(Datacenters.Select(d => d.Datacenter.Id));
        // Always all the datacenters for the infrastructure team: tabs and datacenter choice of the widgets.
        if (readsInventory)
            dashboardKeys.Add(All);

        var tasks = new List<Task>();
        var dashboards = dashboardKeys.ToDictionary(k => k, k => api.GetDashboardAsync(k == All ? null : k), StringComparer.Ordinal);
        tasks.AddRange(dashboards.Values);

        var jobCount = widgets.Where(w => w.Type == DashboardCatalog.Jobs)
            .Select(w => int.TryParse(DashboardCatalog.Find(w.Type)!.Value(w, DashboardCatalog.CountKey), NumberStyles.None, CultureInfo.InvariantCulture,
                out var n) ? n : 8).DefaultIfEmpty(0).Max();
        var jobs = jobCount > 0 ? api.GetJobHistoryAsync(new JobQuery { PageSize = jobCount }) : null;
        if (jobs is not null)
            tasks.Add(jobs);
        var recentJobs = ongoing ? api.GetJobsAsync() : null;
        var connectivity = map ? api.GetConnectivityAsync() : null;
        tasks.AddRange(new Task?[] { recentJobs, connectivity }.OfType<Task>());

        var reloadSlow = slow || SlowLoadedAt is null;
        Task<ApiResponse<HealthReportDto>>? health = null;
        Task<ApiResponse<IReadOnlyList<CephDatacenterDto>>>? ceph = null;
        Task<ApiResponse<IReadOnlyList<PbsOverviewDto>>>? pbs = null;
        Task<ApiResponse<PilotageDto>>? pilotage = null;
        Task<ApiResponse<IReadOnlyList<TaskDto>>>? recentTasks = null;
        Task<ApiResponse<int>>? failures24 = null;
        Task<ApiResponse<AccueilClientsDto>>? clients = null;
        Task<ApiResponse<ClientsSupportDto>>? support = null;
        Dictionary<string, Task<ApiResponse<CapacityReportDto>>> capacity = new(StringComparer.Ordinal);
        if (reloadSlow || (wantsHealth && Health is null))
            health = wantsHealth ? api.GetHealthAsync() : null;
        if (reloadSlow || (wantsCeph && Ceph is null))
            ceph = wantsCeph ? api.GetCephDatacentersAsync() : null;
        if (reloadSlow || (wantsPbs && Pbs is null))
            pbs = wantsPbs ? api.GetPbsOverviewsAsync() : null;
        if (reloadSlow || (wantsTasks && Tasks is null))
            recentTasks = wantsTasks ? api.GetTasksAsync() : null;
        var wantsFailures = types.Contains(DashboardCatalog.KeyFigures);
        if (reloadSlow || (wantsFailures && Failures24 is null))
            failures24 = wantsFailures ? api.GetTaskFailuresAsync(24) : null;
        if (reloadSlow || (widgets.Any(w => DashboardCatalog.Find(w.Type)?.Category == WidgetCategory.Direction) && Pilotage is null))
            pilotage = widgets.Any(w => DashboardCatalog.Find(w.Type)?.Category == WidgetCategory.Direction) ? api.GetPilotageAsync() : null;
        if (wantsClients && (reloadSlow || Clients is null))
            clients = api.GetAccueilClientsAsync();
        if (wantsSupport && (reloadSlow || Support is null))
            support = api.GetClientsSupportAsync();
        tasks.AddRange(new Task?[] { health, ceph, pbs, pilotage, recentTasks, failures24, clients, support }.OfType<Task>());

        await SettleAsync(tasks);
        // Built aside then replaced all at once: a render during the readings never shows the cards without their
        // dashboard, nor the map without its nodes in maintenance.
        var read = new Dictionary<string, ApiResponse<DashboardDto>>(StringComparer.Ordinal);
        foreach (var (key, task) in dashboards)
            if ((Done(task) ?? Dashboards.GetValueOrDefault(key)) is { } dashboard)
                read[key] = dashboard;
        var datacenters = read.GetValueOrDefault(All)?.Data is { } all ? all.Datacenters : Datacenters;
        // First reading: the list of datacenters has just arrived, their dashboards follow.
        if (cards)
        {
            var missing = datacenters.Select(d => d.Datacenter.Id).Where(id => !read.ContainsKey(id))
                .ToDictionary(id => id, id => api.GetDashboardAsync(id), StringComparer.Ordinal);
            await SettleAsync(missing.Values);
            foreach (var (key, task) in missing)
                if (Done(task) is { } dashboard)
                    read[key] = dashboard;
        }

        (Dashboards, Datacenters) = (read, datacenters);
        Jobs = jobs is null ? null : Done(jobs) ?? Jobs;
        if (health is not null)
            Health = Done(health) ?? Health;
        if (ceph is not null)
            Ceph = Done(ceph) ?? Ceph;
        if (pbs is not null)
            Pbs = Done(pbs) ?? Pbs;
        if (pilotage is not null)
            Pilotage = Done(pilotage) ?? Pilotage;
        RecentJobs = recentJobs is null ? null : Done(recentJobs) ?? RecentJobs;
        Connectivity = connectivity is null ? null : Done(connectivity) ?? Connectivity;
        if (recentTasks is not null)
            Tasks = Done(recentTasks) ?? Tasks;
        if (failures24 is not null)
            Failures24 = Done(failures24) ?? Failures24;
        if (clients is not null)
            Clients = Done(clients) ?? Clients;
        if (support is not null)
            Support = Done(support) ?? Support;

        // Datacenter map: node maintenance of each reachable datacenter (current reading, the state changes quickly).
        var maintenanceRead = new Dictionary<string, ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>>(StringComparer.Ordinal);
        if (map)
        {
            var maintenance = Datacenters.Where(d => d.Reachable)
                .ToDictionary(d => d.Datacenter.Id, d => whole(d.Datacenter.Id)
                    ? api.GetMaintenanceStatusAsync(d.Datacenter.Id)
                    : Task.FromResult(DashboardReads.NotRead<IReadOnlyList<NodeMaintenanceStatusDto>>(d.Datacenter.Name)), StringComparer.Ordinal);
            await SettleAsync(maintenance.Values);
            foreach (var (id, task) in maintenance)
                if ((Done(task) ?? Maintenance.GetValueOrDefault(id)) is { } status)
                    maintenanceRead[id] = status;
        }

        Maintenance = maintenanceRead;

        // N+1 capacity: one reading per targeted datacenter (all: each one of the list); the map wants them all.
        var capacityTargets = widgets.Where(w => w.Type is DashboardCatalog.Capacity or DashboardCatalog.RamByNode or DashboardCatalog.RamWaterfall)
            .SelectMany(w => DatacenterOf(w, tab) is { } id ? new[] { id } : Datacenters.Select(d => d.Datacenter.Id))
            .Concat(map || cards ? Datacenters.Select(d => d.Datacenter.Id) : [])
            .Distinct(StringComparer.Ordinal).ToList();
        if (reloadSlow || capacityTargets.Any(id => !Capacity.ContainsKey(id)))
        {
            foreach (var id in capacityTargets.Where(id => reloadSlow || !Capacity.ContainsKey(id)))
                capacity[id] = whole(id) ? api.GetCapacityAsync(id) : Task.FromResult(DashboardReads.NotRead<CapacityReportDto>(NameOf(id)));
            await SettleAsync(capacity.Values);
            foreach (var (id, task) in capacity)
                if (Done(task) is { } report)
                    Capacity[id] = report;
        }

        await LoadTrendsAsync(api, widgets, tab, reloadSlow, whole);
        await LoadNodeDaysAsync(api, widgets, tab, reloadSlow, whole);

        // Timeout exceeded: the data time stays that of the previous complete reading, and the slow sources are reread on the next round.
        LoadedAt = TimedOut ? LoadedAt ?? now : now;
        if (reloadSlow && !TimedOut)
            SlowLoadedAt = now;
    }

    /// <summary>Key of a RAM trend: datacenter (empty: all) and period of the Proxmox history.</summary>
    public static string TrendKey(string? datacenterId, string timeframe) => $"{datacenterId ?? All}|{timeframe}";

    // RAM trend: the history of each online node of the targeted datacenter (all: of each datacenter), added up point by point.
    private async Task LoadTrendsAsync(IProxmoxApiClient api, IReadOnlyList<WidgetPlacement> widgets, string? tab, bool reloadSlow,
        Func<string, bool> whole)
    {
        var nodes = Dashboard(null)?.Data?.Nodes ?? [];
        var wanted = widgets.Where(w => w.Type == DashboardCatalog.RamTrend)
            .Select(w => (Dc: DatacenterOf(w, tab), Timeframe: DashboardCatalog.Find(w.Type)!.Value(w, DashboardCatalog.TimeframeKey)))
            .Where(t => reloadSlow || !Trends.ContainsKey(TrendKey(t.Dc, t.Timeframe)))
            .Distinct().ToList();
        foreach (var (dc, timeframe) in wanted)
        {
            var targets = nodes.Where(n => n.Online && (dc is null || n.DatacenterId == dc)).ToList();
            var reads = targets.Select(n => NodeRrdAsync(api, n, timeframe, whole)).ToList();
            if (!await SettleAsync(reads))
                continue;
            var results = await Task.WhenAll(reads);
            TrendMissing[TrendKey(dc, timeframe)] = [.. targets.Where((_, i) => !results[i].Success).Select(n => dc is null ? $"{n.DatacenterName} / {n.Name}" : n.Name)];
            var failed = results.FirstOrDefault(r => !r.Success);
            Trends[TrendKey(dc, timeframe)] = failed is not null && results.All(r => !r.Success)
                ? ApiResponse<IReadOnlyList<TrendPoint>>.Fail(failed.Error!)
                : ApiResponse<IReadOnlyList<TrendPoint>>.Ok(DashboardCharts.RamSeries(results.Where(r => r.Success).Select(r => r.Data ?? [])));
        }
    }

    /// <summary>Gauges widget set to "one figure, one chart, one table": it reads the 24 h history of the nodes, like the node CPU.</summary>
    public static bool IsSummaryGauges(WidgetPlacement widget) =>
        widget.Type == DashboardCatalog.Gauges
        && DashboardCatalog.Find(widget.Type)!.Value(widget, DashboardCatalog.FormKey) == DashboardCatalog.FormSummary;

    /// <summary>Key of the 24 h history of a node.</summary>
    public static string NodeKey(string datacenterId, string node) => $"{datacenterId}|{node}";

    /// <summary>Online nodes targeted by a widget (chosen datacenter, otherwise all), sorted by datacenter then by name.</summary>
    public IReadOnlyList<NodeSummary> NodesOf(string? datacenterId) =>
        (Dashboard(datacenterId)?.Data?.Nodes ?? []).Where(n => n.Online)
        .OrderBy(n => n.DatacenterName, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();

    // CPU and RAM over 24 h: the "day" history of each online node of the targeted datacenters.
    private async Task LoadNodeDaysAsync(IProxmoxApiClient api, IReadOnlyList<WidgetPlacement> widgets, string? tab, bool reloadSlow,
        Func<string, bool> whole)
    {
        var nodes = widgets.Where(w => w.Type is DashboardCatalog.NodeCpu or DashboardCatalog.RamHeatmap or DashboardCatalog.NodeRings || IsSummaryGauges(w))
            .SelectMany(w => NodesOf(DatacenterOf(w, tab)))
            .Where(n => reloadSlow || !NodeDays.ContainsKey(NodeKey(n.DatacenterId, n.Name)))
            .DistinctBy(n => NodeKey(n.DatacenterId, n.Name)).ToList();
        var reads = nodes.ToDictionary(n => NodeKey(n.DatacenterId, n.Name), n => NodeRrdAsync(api, n, "day", whole), StringComparer.Ordinal);
        await SettleAsync(reads.Values);
        foreach (var (key, task) in reads)
            if (Done(task) is { } days)
                NodeDays[key] = days;
    }

    // History of a node: read only in a datacenter the person sees entirely (otherwise refused and logged by the API).
    private static Task<ApiResponse<IReadOnlyList<NodeRrdPointDto>>> NodeRrdAsync(IProxmoxApiClient api, NodeSummary node, string timeframe,
        Func<string, bool> whole) =>
        whole(node.DatacenterId)
            ? api.GetNodeRrdAsync(node.DatacenterId, node.Name, timeframe)
            : Task.FromResult(DashboardReads.NotRead<IReadOnlyList<NodeRrdPointDto>>(node.DatacenterName));

    /// <summary>Name of a datacenter (tabs, widget titles), or its identifier if it is no longer in the list.</summary>
    public string NameOf(string datacenterId) =>
        Datacenters.FirstOrDefault(d => d.Datacenter.Id == datacenterId)?.Datacenter.Name ?? datacenterId;
}
