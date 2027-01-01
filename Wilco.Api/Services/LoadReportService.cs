using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Reports › Load and optimization: read only, same computation as the MCP tool <c>get_peaks</c>.</summary>
public interface ILoadReportService
{
    /// <summary>Report of the datacenters the caller reads in full (one block each); <paramref name="datacenter" />: only one; <paramref name="node"
    /// />: one node.</summary>
    Task<LoadReportDto> GetAsync(string? datacenter, string? node, string timeframe, string cf, CancellationToken ct);

    /// <summary>Same report; <paramref name="refresh" /> first forgets the hardware kept for these datacenters (Refresh button).</summary>
    Task<LoadReportDto> GetAsync(string? datacenter, string? node, string timeframe, string cf, bool refresh, CancellationToken ct);

    /// <summary>
    ///     Reads the same report for its "raw data" zip (inventory, metrics in long format, Ceph, source); errors (unknown datacenter)
    ///     are raised here, before the response. The zip is then written into the stream, never entirely in memory.
    /// </summary>
    Task<LoadRawExport> ExportAsync(string? datacenter, string? node, string timeframe, string cf, CancellationToken ct);

    /// <summary>Snapshot of the report kept warm: the default view of each datacenter, and the recently opened views, re-read in the background.</summary>
    Task WarmAsync(CancellationToken ct);
}

/// <summary>Data read for a load report, ready to be written as a zip into a stream.</summary>
public sealed class LoadRawExport
{
    private readonly IReadOnlyList<LoadDatacenterInput> _Inputs;
    private readonly LoadReportContext _Context;

    internal LoadRawExport(IReadOnlyList<LoadDatacenterInput> inputs, LoadReportContext context)
    {
        _Inputs = inputs;
        _Context = context;
    }

    /// <summary>Writes the zip into <paramref name="destination" />, file by file.</summary>
    public Task WriteToAsync(Stream destination, CancellationToken ct) => LoadReportRules.ZipAsync(_Inputs, _Context, destination, ct);
}

internal sealed class LoadReportService(
    ILoadAnalysisService analysis,
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    ICephService ceph,
    INodeSpecsCache specs,
    CephLatencyCache cephLatency,
    IAccessContext access,
    ISettingsService settings,
    TimeProvider time,
    ILogger<LoadReportService> logger,
    ILoadCapacityPlanStore plans,
    LoadReportProgressStore progress) : ILoadReportService
{
    /// <summary>
    ///     Heavy readings (RRD histories of nodes and guests, previous period, KSM, hardware, Ceph, storages) per datacenter and per view
    ///     ("the report page should display instantly"); the inventory (allocation, node, state) is re-read at each
    ///     opening, so that a VM modified or migrated by wilco is seen right away. An unreadable datacenter is served as is and re-read in the background.
    /// </summary>
    private readonly Prefetch.ViewSnapshot<LoadDatacenterInput> _Snapshot = new(time, input => input.Error is not null);

    /// <summary>Age beyond which a served view is re-read in the background: "Reports re-read" interval, at least the step of its history.</summary>
    private TimeSpan MaxAge(string timeframe) => LoadSnapshotRules.MaxAge(timeframe, Interval());

    private TimeSpan Interval() => TimeSpan.FromSeconds(Math.Max(60, settings.GetInteger(RapportsSettings.RefreshSeconds)));

    /// <summary>
    ///     Background re-read: the views opened within "Load: views kept warm" intervals, each at most at the step of its history
    ///     (the others are forgotten). No more automatic reading of all datacenters (the datacenter is asked before
    ///     starting): only the chosen and started datacenter is kept warm. One view per datacenter, never per person: the rights of
    ///     the caller apply at each service (<see cref="CollectAsync" />).
    /// </summary>
    public Task WarmAsync(CancellationToken ct)
    {
        var interval = Interval();
        var kept = Math.Max(1, settings.GetInteger(RapportsSettings.LoadSnapshotKeptIntervals));
        return _Snapshot.WarmAsync(time.GetUtcNow() - interval * kept, view => LoadRefreshRules.WarmSkipAge(LoadSnapshotRules.TimeframeOf(view), interval), ct);
    }

    public Task<LoadReportDto> GetAsync(string? datacenter, string? node, string timeframe, string cf, CancellationToken ct) =>
        GetAsync(datacenter, node, timeframe, cf, false, ct);

    public async Task<LoadReportDto> GetAsync(string? datacenter, string? node, string timeframe, string cf, bool refresh, CancellationToken ct)
    {
        var (inputs, context, partial) = await CollectAsync(datacenter, node, timeframe, cf, refresh, true, true, ct);
        progress.Enter(LoadReportStepRules.Report, null);
        // "read X ago" of the header: the oldest reading of the datacenters served.
        var readAt = inputs.Count == 0 ? context.Now : inputs.Min(i => i.CephReadAt);
        var report = await plans.ApplyAsync(LoadReportRules.Report(inputs, context) with
        {
            HardwareCacheMinutes = (int)settings.GetInteger(MaterielCacheSettings.CacheMinutes), GeneratedAt = readAt
        }, ct);
        // Limited account: the block of a datacenter of which they only read a pool or VMs is reduced to their VMs.
        return partial.Count == 0 ? report : report with
        {
            Datacenters = [.. report.Datacenters.Select(d => partial.TryGetValue(d.DatacenterId, out var mine) ? ReportsPerimeter.Reduce(d, mine.Contains) : d)]
        };
    }

    public async Task<LoadRawExport> ExportAsync(string? datacenter, string? node, string timeframe, string cf, CancellationToken ct)
    {
        // Raw data: datacenters read in full only (the metrics of all nodes and all VMs).
        var (inputs, context, _) = await CollectAsync(datacenter, node, timeframe, cf, false, false, false, ct);
        return new LoadRawExport(inputs, context);
    }

    /// <summary>
    ///     Datacenters served: those the caller reads in full and, if <paramref name="partialAllowed" />, those of which they only read a pool or
    ///     VMs (without node filter: a node is infrastructure), read in full for the shared snapshot then reduced to their VMs
    ///     (<c>Partial</c>: IDs of their VMs per datacenter). A datacenter outside their rights: 404 like an unknown one; partially seen when the
    ///     whole datacenter is requested (raw data): 403 saying so. Its re-read never forces
    ///     that of the node hardware.
    /// </summary>
    private async Task<(List<LoadDatacenterInput> Inputs, LoadReportContext Context, Dictionary<string, HashSet<int>> Partial)> CollectAsync(string? datacenter,
        string? node, string timeframe, string cf, bool refresh, bool snapshot, bool partialAllowed, CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        bool Part(DatacenterRecord d) => partialAllowed && string.IsNullOrWhiteSpace(node) && !read.CoversDatacenter(d.Id) && read.TouchesDatacenter(d.Id);
        var all = await datacenters.GetAllAsync(ct);
        var chosen = all.Where(d => (read.CoversDatacenter(d.Id) || Part(d)) && (datacenter is null || d.Id == datacenter))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (chosen.Count == 0 && !partialAllowed
            && all.FirstOrDefault(d => (datacenter is null || d.Id == datacenter) && read.TouchesDatacenter(d.Id)) is { } seenInPart)
        {
            // Partially seen datacenter (a pool, VMs): it exists for the caller, it is the whole datacenter they lack.
            var function = FunctionCatalog.Find(Capabilities.Infrastructure)?.Label ?? Capabilities.Infrastructure;
            throw ApiException.Forbidden(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied, function,
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Roles_Scope_Datacenter, seenInPart.Name)));
        }

        if (datacenter is not null && chosen.Count == 0)
            throw ApiException.NotFound(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, datacenter));

        await EnsureNodeAsync(chosen, node, ct);
        var context = Context(timeframe, cf, node);
        var maxGuests = MaxGuests();
        var inputs = new List<LoadDatacenterInput>();
        var partial = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        progress.Plan(LoadReportStepRules.Total(chosen.Count));
        foreach (var dc in chosen)
        {
            if (!Part(dc))
            {
                if (refresh)
                    specs.Forget(dc.Id);
                inputs.Add(snapshot ? await SnapshotAsync(dc, context, maxGuests, refresh, ct) : await ReadAsync(dc, context, maxGuests, ct));
                continue;
            }

            partial[dc.Id] = await ReportsPerimeter.GuestsAsync(read, dc, inventory, ct);
            using (access.Unrestricted())
                inputs.Add(await SnapshotAsync(dc, context, maxGuests, false, ct));
        }
        return (inputs, context, partial);
    }

    /// <summary>
    ///     Datacenter taken from the snapshot (read and awaited only at the first opening of the view or on the Refresh button), then recomposed
    ///     on the current inventory; a guest or a node absent from the snapshot makes the view be re-read in the background.
    /// </summary>
    private async Task<LoadDatacenterInput> SnapshotAsync(DatacenterRecord dc, LoadReportContext context, int maxGuests, bool refresh, CancellationToken ct)
    {
        var view = LoadSnapshotRules.View(context.Node, context.Timeframe, context.Cf, maxGuests, context.Saturation, context.Zone.Id);
        // Background re-read: context (time, thresholds) and datacenter (name changed) re-read at each reading, never those of the first opening.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var input = await _Snapshot.GetAsync(dc.Id, view, async token => await ReadAsync(await datacenters.GetAsync(dc.Id, token) ?? dc,
            Context(context.Timeframe, context.Cf, context.Node), maxGuests, token), MaxAge(context.Timeframe), refresh, ct);
        // Measure in production (like the bell): which view makes the page wait, without a profiler.
        if (clock.ElapsedMilliseconds >= 500)
            logger.LogInformation("Rapport de charge : {Datacenter} ({View}) lu en {Milliseconds} ms (rafraîchi : {Refresh})", dc.Name, view,
                clock.ElapsedMilliseconds, refresh);
        // Current name (datacenter renamed since the kept reading): never that of the snapshot.
        input = input with { DatacenterName = dc.Name };
        if (input.Analysis is not { } read)
            return input;
        try
        {
            var dashboard = await inventory.GetDashboardAsync(dc.Id, false, ct);
            if (dashboard is null)
                return input;
            var live = LoadAnalysisService.Recompose(read, dc.Id, context.Node, dashboard.Nodes, dashboard.Guests, context.Saturation, maxGuests, context.Zone,
                out var missing);
            if (missing)
                _Snapshot.Refresh(dc.Id, view);
            return input with { Analysis = live };
        }
        catch (ApiException ex)
        {
            // Inventory unreadable right now: the snapshot as is (last complete reading).
            logger.LogDebug("Rapport de charge : inventaire de {Datacenter} illisible, instantané servi : {Message}", dc.Name, ex.Message);
            return input;
        }
    }

    /// <summary>
    ///     A node asked for exists on one of these datacenters: each text would otherwise make a view of its own, kept and read again. Inventory
    ///     unreadable: it cannot be told, the report says so itself.
    /// </summary>
    private async Task EnsureNodeAsync(IReadOnlyList<DatacenterRecord> chosen, string? node, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(node))
            return;
        if (ProxmoxValidator.NodeName(node) is { } invalid)
            throw ApiException.Validation(invalid);
        foreach (var dc in chosen)
        {
            try
            {
                var nodes = (await inventory.GetDashboardAsync(dc.Id, false, ct))?.Nodes;
                if (nodes is null or { Count: 0 } || nodes.Any(n => n.DatacenterId == dc.Id && n.Name == node))
                    return;
            }
            catch (ApiException)
            {
                return;
            }
        }

        throw ApiException.NotFound(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Dist_Node_Unknown, node));
    }

    private int MaxGuests() => (int)Math.Max(1, settings.GetInteger(ApiTokenSettings.McpHistoryMaxGuests));

    /// <summary>Context of a report: filters, reading time, catalog thresholds.</summary>
    private LoadReportContext Context(string timeframe, string cf, string? node) =>
        new(timeframe, cf, string.IsNullOrWhiteSpace(node) ? null : node, settings.GetInteger(ApiTokenSettings.McpPeakSaturation) / 100d,
            settings.GetInteger(ChargeSettings.RamAboveAllocated), time.LocalTimeZone, time.GetUtcNow(), new LoadRecommendationThresholds
            {
                CephFullPercent = (int)settings.GetInteger(ChargeSettings.RecoCephFull), IowaitPercent = (int)settings.GetInteger(ChargeSettings.RecoIowait),
                VcpuHeadroomPercent = (int)settings.GetInteger(ChargeSettings.RecoVcpuHeadroom),
                RamSpreadPoints = (int)settings.GetInteger(HealthSettings.RamImbalancePoints), OsdLatencyMs = (int)settings.GetInteger(ChargeSettings.RecoOsdLatency),
                MaxShown = (int)settings.GetInteger(ChargeSettings.RecoShown)
            }, CapacityThresholds());

    /// <summary>Capacity thresholds read from the catalog; business hours and days bounded, unreadable days: Monday to Friday.</summary>
    private LoadCapacityThresholds CapacityThresholds()
    {
        int Get(SettingDefinition d) => (int)settings.GetInteger(d);
        var start = Math.Clamp(Get(ChargeSettings.CapacityWorkStart), 0, 23);
        var defaults = new LoadCapacityThresholds();
        var days = (settings.GetText(ChargeSettings.CapacityWorkDays) ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(d => int.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n is >= 1 and <= 7).Distinct().Order().ToList();
        return new LoadCapacityThresholds
        {
            TargetPercent = Get(ChargeSettings.CapacityTarget), CpuPercent = Get(ChargeSettings.CapacityCpuShort), RamPercent = Get(ChargeSettings.CapacityRamShort),
            StoragePercent = Get(ChargeSettings.CapacityStorageShort), IowaitPercent = Get(ChargeSettings.CapacityIowait),
            ContentionPercent = Get(ChargeSettings.CapacityContention), TrendDays = Get(ChargeSettings.CapacityTrendDays), BuildVcpu = Get(ChargeSettings.CapacityBuildVcpu), PowerPercent = Get(ChargeSettings.CapacityPower),
            CephLatencyMs = Get(ChargeSettings.RecoOsdLatency), ContentionTop = Get(ChargeSettings.CapacityContentionTop),
            UndersizedPercent = Get(ChargeSettings.CapacityUndersizedPercent), UndersizedHours = Get(ChargeSettings.CapacityUndersizedHours),
            AnomalyPercent = Get(ChargeSettings.CapacityAnomalyPercent), AnomalyHours = Get(ChargeSettings.CapacityAnomalyHours),
            BurstPercent = Get(ChargeSettings.CapacityBurstPercent), SwapMib = Get(ChargeSettings.CapacitySwapMib),
            DevPatterns = settings.GetText(ChargeSettings.CapacityDevPatterns) ?? "", CiPatterns = settings.GetText(ChargeSettings.CapacityCiPatterns) ?? "",
            WorkStartHour = start, WorkEndHour = Math.Clamp(Get(ChargeSettings.CapacityWorkEnd), start + 1, 24), WorkDays = days.Count > 0 ? days : defaults.WorkDays
        };
    }

    private async Task<LoadDatacenterInput> ReadAsync(DatacenterRecord dc, LoadReportContext context, int maxGuests, CancellationToken ct)
    {
        try
        {
            progress.Enter(LoadReportStepRules.Rrd, dc.Name);
            // Ceph and storages do not depend on the history: read during it (the bar steps stay in order).
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var cephRead = CephAsync(dc, ct);
            var storagesRead = StoragesAsync(record, ct);
            var result = await analysis.AnalyzeAsync(dc.Id, context.Node, context.Timeframe, context.Cf, context.Saturation, maxGuests, context.Zone, ct);
            var names = (result.NodeRows ?? []).Select(n => n.Name).Distinct(StringComparer.Ordinal).ToList();
            var previousRead = ReadPreviousAsync(record, result.NodeRows ?? [], context, ct);
            progress.Enter(LoadReportStepRules.Hardware, dc.Name);
            var (ksm, nodeSpecs) = await ReadNodesAsync(dc.Id, record, names, ct);
            progress.Enter(LoadReportStepRules.Ceph, dc.Name);
            var overview = await cephRead;
            if (overview is { Error: not null })
                progress.Fail();
            progress.Enter(LoadReportStepRules.Storages, dc.Name);
            var storages = await storagesRead;
            if (storages is null)
                progress.Fail();
            var now = time.GetUtcNow();
            // Each Ceph reading is also a sample; the p95 covers the report period.
            if (overview is { Installed: true, Error: null })
                cephLatency.Record(dc.Id, now, overview.Hosts.SelectMany(h => h.Osds));
            var window = cephLatency.Window(dc.Id, now - LoadChart.Window(context.Timeframe));
            var previous = await previousRead;
            return new LoadDatacenterInput(dc.Id, dc.Name, result, ksm, overview, now, Specs: nodeSpecs, CephLatency: window, Storages: storages, PreviousNodeRows: previous);
        }
        catch (ApiException ex)
        {
            logger.LogWarning(ex, "Rapport de charge : datacenter {Datacenter} illisible", dc.Name);
            progress.FailDatacenter();
            progress.Skip(LoadReportStepRules.PerDatacenter - 1);
            return new LoadDatacenterInput(dc.Id, dc.Name, null, new Dictionary<string, double?>(), null, time.GetUtcNow(), ex.Message);
        }
    }

    /// <summary>
    ///     KSM and hardware of each node, read a few nodes at a time (setting) and kept in memory; a failed reading gives
    ///     null (the report must never fail because of that).
    /// </summary>
    private async Task<(Dictionary<string, double?> Ksm, Dictionary<string, NodeHardwareSpecs?> Specs)> ReadNodesAsync(string datacenterId, DatacenterRecord record,
        IReadOnlyList<string> names, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(MaterielCacheSettings.ParallelNodes)));
        var finished = 0;
        async Task<(double? Ksm, NodeHardwareSpecs? Specs)> Read(string name)
        {
            await gate.WaitAsync(ct);
            try
            {
                var ksm = specs.GetKsmAsync(datacenterId, name, () => analysis.TryReadKsmAsync(record, name, ct));
                var hardware = ReadSpecsAsync(datacenterId, name, ct);
                return (await ksm, await hardware);
            }
            finally
            {
                progress.Percent(Interlocked.Increment(ref finished) * 100 / Math.Max(1, names.Count));
                gate.Release();
            }
        }

        var reads = await Task.WhenAll(names.Select(Read));
        return (names.Zip(reads).ToDictionary(p => p.First, p => p.Second.Ksm, StringComparer.Ordinal),
            names.Zip(reads).ToDictionary(p => p.First, p => p.Second.Specs, StringComparer.Ordinal));
    }

    /// <summary>Longer period containing the previous one: the previous period is read inside it; the year has nothing beyond.</summary>
    private static string? Longer(string timeframe) => timeframe switch { "hour" => "day", "day" => "week", "week" => "month", "month" => "year", _ => null };

    /// <summary>
    ///     Nodes over the period of the same duration just before that of the report, taken from the longer period; empty if it does not exist or does not
    ///     respond. An unreadable node is discarded.
    /// </summary>
    private async Task<IReadOnlyList<PeakNode>> ReadPreviousAsync(DatacenterRecord record, IReadOnlyList<PeakNode> current, LoadReportContext context, CancellationToken ct)
    {
        if (Longer(context.Timeframe) is not { } longer)
            return [];
        var span = LoadChart.Window(context.Timeframe);
        var to = (context.Now - span).ToUnixTimeSeconds();
        var from = (context.Now - span - span).ToUnixTimeSeconds();
        // One node after another made N readings in a row; a few nodes at a time (like the hardware), the node order kept.
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(MaterielCacheSettings.ParallelNodes)));
        var reads = await Task.WhenAll(current.Select(async node =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var rows = await analysis.TryReadAsync(record, $"nodes/{node.Name}", longer, context.Cf, ct);
                return rows is null ? null : new PeakNode(node.Name, [.. rows.Where(r => r.Time >= from && r.Time < to)]);
            }
            finally
            {
                gate.Release();
            }
        }));
        return [.. reads.OfType<PeakNode>()];
    }

    private async Task<NodeHardwareSpecs?> ReadSpecsAsync(string datacenterId, string name, CancellationToken ct)
    {
        try
        {
            return await specs.GetAsync(datacenterId, name, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Rapport de charge : matériel de {Node} illisible", name);
            return null;
        }
    }

    /// <summary>Storages of the datacenter (reading already done by the inventory); null if unreadable: the Storage verdict then falls back to the
    /// system disk.</summary>
    private async Task<IReadOnlyList<StorageSummary>?> StoragesAsync(DatacenterRecord record, CancellationToken ct)
    {
        try
        {
            return await inventory.GetStoragesAsync(record, ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning(ex, "Rapport de charge : stockages de {Datacenter} illisibles", record.Name);
            return null;
        }
    }

    private async Task<CephOverviewDto?> CephAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        }
        catch (ApiException ex)
        {
            // Failed reading (Proxmox timeout, rights): said "unreadable" with its reason, never "No Ceph".
            logger.LogWarning("Rapport de charge : Ceph de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            return new CephOverviewDto { Datacenter = datacenter.ToRef(), Installed = true, Error = ex.Message };
        }
    }
}

/// <summary>Pure rules of the Load snapshot: key of a view, re-read age at the step of the RRD history of its period.</summary>
internal static class LoadSnapshotRules
{
    /// <summary>Default view of the Load page (period and consolidation of <c>LoadReport.razor</c> and of the controller), read by default.</summary>
    public const string DefaultTimeframe = "month";

    /// <summary>
    ///     Node filter of a view, formatted: names sorted, without duplicates or spaces ("pve2, pve1" and "pve1,pve2" are the same scope,
    ///     hence the same view kept and re-read in the background, not two).
    /// </summary>
    public static string Nodes(string? node) =>
        string.Join(',', (node ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal));

    public static string View(string? node, string timeframe, string cf, int maxGuests, double saturation, string zone) =>
        string.Join('|', Nodes(node), timeframe, cf, maxGuests.ToString(System.Globalization.CultureInfo.InvariantCulture),
            saturation.ToString(System.Globalization.CultureInfo.InvariantCulture), zone);

    public static string TimeframeOf(string view) => view.Split('|') is { Length: > 1 } parts ? parts[1] : "";

    public static TimeSpan RrdStep(string timeframe) => LoadRefreshRules.RrdStep(timeframe);

    public static TimeSpan MaxAge(string timeframe, TimeSpan interval) => LoadRefreshRules.Rhythm(timeframe, interval);
}

/// <summary>
///     Snapshot of the load report kept warm: at the "Reports re-read" interval (setting), the recently opened views
///     are re-read at the step of their history; the page only waits for Proxmox at the first opening of a filter or on the Refresh button.
/// </summary>
internal sealed class LoadReportWarmer(ILoadReportService report, ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<LoadReportWarmer> logger)
    : Scheduling.PeriodicReader(settings, lifetime, time, logger, RapportsSettings.RefreshSeconds, seconds => TimeSpan.FromSeconds(Math.Max(60, seconds)),
        "Rapport de charge : instantané non relu, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => report.WarmAsync(stoppingToken);
}
