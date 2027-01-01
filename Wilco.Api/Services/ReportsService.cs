using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     DR Capacity, Updates and Ceph reports: read in the background at startup then at the set interval
///     (<see cref="ReportsScheduler" />); the pages serve the last read, "Refresh" reads again at once. The Reports home
///     (tiles) only serves the last reads, never a read on opening (the Network report has its own scheduler).
/// </summary>
public interface IReportsService
{
    Task<CapacityReportDto> CapacityAsync(string datacenterId, bool refresh, CancellationToken ct);
    Task<IReadOnlyList<NodeUpdatesDto>> UpdatesAsync(string datacenterId, bool refresh, CancellationToken ct);

    /// <summary>Updates of a datacenter and the time of their read (Datacenters page: the last background read, without waiting).</summary>
    Task<(IReadOnlyList<NodeUpdatesDto> Nodes, DateTimeOffset ReadAt)> UpdatesReadAsync(string datacenterId, bool refresh, CancellationToken ct);
    Task<CephReportDto> CephAsync(string datacenterId, bool refresh, CancellationToken ct);

    /// <summary>Reads the three reports of all datacenters again (scheduler); an unreadable datacenter does not stop the others.</summary>
    Task RefreshAllAsync(CancellationToken ct);

    /// <summary>Home tiles, on the datacenters the caller reads entirely, from the last reads only.</summary>
    Task<ReportsSummaryDto> GetSummaryAsync(CancellationToken ct);

    /// <summary>
    ///     "Read now" of the DR Capacity ("pra") or of Updates ("updates"): the datacenters the caller reads
    ///     entirely, in one job under their name (one step per datacenter, its failure in the step); returned at its end.
    /// </summary>
    Task<JobDto> RefreshReportAsync(string report, AppUser user, CancellationToken ct);
}

internal sealed class ReportsService(
    IDatacenterRepository datacenters,
    IToolsService tools,
    IPbsServerRepository pbsServers,
    IPbsService pbs,
    IPbsScope pbsScope,
    IInventoryService inventory,
    ICephService ceph,
    INetworkService network,
    IAccessContext access,
    IJobRunner jobs,
    ISettingsService settings,
    IHealthDecisionRepository healthDecisions,
    TimeProvider time,
    ILogger<ReportsService> logger,
    IReportHistory? history = null) : IReportsService
{
    private readonly LatestReadCache<Stamped<CapacityReportDto>> _Capacity = new();
    private readonly LatestReadCache<Stamped<IReadOnlyList<NodeUpdatesDto>>> _Updates = new();
    private readonly LatestReadCache<Stamped<CephReportDto>> _Ceph = new();
    private readonly LatestReadCache<Stamped<NodeUpdatesDto>> _PbsUpdates = new();

    /// <summary>
    ///     PBS servers read as hosts for the Updates tile (like the report): last read kept, served at once
    ///     (the reports home does not wait for a PBS); a server never read goes into a background read and arrives on the next pass;
    ///     an unreadable server is counted "not read" with its error, never omitted; empty without the Proxmox Backup Server permission. Read again by the
    ///     scheduler (<see cref="RefreshAllAsync" />), startup included.
    /// </summary>
    private async Task<List<NodeUpdatesDto>> PbsNodesAsync(CancellationToken ct)
    {
        if (!access.Allows(Capabilities.Pbs))
            return [];
        // The updates are those of the whole server: a right on one of its datastores does not show them.
        var reach = await pbsScope.ReachAsync(Capabilities.Pbs, ct);
        var servers = (await pbsServers.GetAllAsync(ct)).Where(s => reach.CoversServer(s.Id));
        var nodes = new List<NodeUpdatesDto>();
        foreach (var server in servers)
        {
            if (_PbsUpdates.Latest(server.Id) is { } latest)
                nodes.Add(latest.Value);
            else
                ReadPbsInBackground(server);
        }
        return nodes;
    }

    /// <summary>
    ///     First read of a PBS, without the caller (neither their permissions, nor their cancellation): only one per server, even if the background task
    ///     of a second call starts after the first one ends (it then serves the kept read).
    /// </summary>
    private void ReadPbsInBackground(DatacenterRecord server)
    {
        using (ExecutionContext.SuppressFlow())
            _ = Task.Run(() => PbsNodeAsync(server, false, CancellationToken.None));
    }

    /// <summary>
    ///     Updates of a PBS read again and kept; on failure, kept "not read" with its error (never omitted from the tile). The failure is kept
    ///     by the read itself, before it releases its slot: a call arriving right after does not start a second background read.
    /// </summary>
    private async Task<NodeUpdatesDto> PbsNodeAsync(DatacenterRecord server, bool refresh, CancellationToken ct) =>
        (await ReadAsync(_PbsUpdates, server.Id, refresh, async token =>
        {
            try
            {
                return UpdateTriage.PbsAsNode(server.Name, await pbs.GetUpdatesAsync(server.Id, token));
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogInformation("Rapports : mises à jour du PBS {Server} illisibles ({Message})", server.Name, ex.Message);
                return new NodeUpdatesDto { Node = server.Name, Online = false, Error = ex.Message };
            }
        }, ct)).Value;

    public async Task<CapacityReportDto> CapacityAsync(string datacenterId, bool refresh, CancellationToken ct)
    {
        // Unknown datacenter: key without threshold, the read itself answers 404.
        var datacenter = await datacenters.GetAsync(datacenterId, ct);
        var key = datacenter is null ? datacenterId : CapacityKey(datacenter);
        // A host powered off or back on since the last read: read again at once, otherwise the page still showed it online, quorum whole.
        if (!refresh && datacenter is not null && _Capacity.Latest(key) is { } latest)
            refresh = await HostsChangedAsync(datacenter, latest.Value, ct);
        await SeedAsync(ct);
        var read = await ReadAsync(_Capacity, key, refresh, Recorded(ReportHistoryKind.Capacity, datacenterId, token => tools.CapacityAsync(datacenterId, token),
            ReportHistoryRules.CapacityCounters), ct);
        return read.Value with { ReadAt = read.At };
    }

    /// <summary>The inventory (short, cached read) sees the hosts differently from the kept read; false if it is unreadable.</summary>
    private async Task<bool> HostsChangedAsync(DatacenterRecord datacenter, CapacityReportDto latest, CancellationToken ct)
    {
        try
        {
            return PraView.HostsChanged(latest, await inventory.GetNodesAsync(datacenter, ct));
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Capacité de {Datacenter} : hôtes pas relus ({Message}), dernière lecture servie", datacenter.Name, ex.Message);
            return false;
        }
    }

    public async Task<IReadOnlyList<NodeUpdatesDto>> UpdatesAsync(string datacenterId, bool refresh, CancellationToken ct) =>
        (await UpdatesReadAsync(datacenterId, refresh, ct)).Nodes;

    public async Task<(IReadOnlyList<NodeUpdatesDto> Nodes, DateTimeOffset ReadAt)> UpdatesReadAsync(string datacenterId, bool refresh, CancellationToken ct)
    {
        await SeedAsync(ct);
        var read = await ReadAsync(_Updates, datacenterId, refresh, Recorded(ReportHistoryKind.Updates, datacenterId,
            token => tools.UpdatesAsync(datacenterId, token), ReportHistoryRules.UpdateCounters, ReportHistoryRules.UpdateItems), ct);
        return (read.Value, read.At);
    }

    public async Task<CephReportDto> CephAsync(string datacenterId, bool refresh, CancellationToken ct)
    {
        await SeedAsync(ct);
        return (await ReadAsync(_Ceph, datacenterId, refresh, Recorded(ReportHistoryKind.Ceph, datacenterId,
            token => ceph.GetReportAsync(datacenterId, token), ReportHistoryRules.CephCounters), ct)).Value;
    }

    /// <summary>
    ///     Read written to the database on each run: counters, rows and whole report (snapshot), or the failure; in the background, never
    ///     awaited. Without history (tests), the read as is.
    /// </summary>
    private Func<CancellationToken, Task<T>> Recorded<T>(ReportHistoryKind kind, string datacenterId, Func<CancellationToken, Task<T>> read,
        Func<T, IReadOnlyDictionary<string, int>> counters, Func<T, IReadOnlyList<ReportRunItemDto>>? items = null)
    {
        if (history is null)
            return read;
        return async token =>
        {
            var started = time.GetUtcNow();
            if (await datacenters.GetAsync(datacenterId, token) is not { } datacenter)
                return await read(token);
            try
            {
                var value = await read(token);
                history.RecordRun(new ReportRunWrite(kind, datacenter.Id, datacenter.Name, started, time.GetUtcNow(), ReportRunStatus.Ok, counters(value),
                    System.Text.Json.JsonSerializer.Serialize(value, ReportHistoryService.Json), Items: items?.Invoke(value)));
                return value;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                history.RecordRun(new ReportRunWrite(kind, datacenter.Id, datacenter.Name, started, time.GetUtcNow(), ReportRunStatus.Failed,
                    new Dictionary<string, int>(), Error: ex.Message));
                throw;
            }
        };
    }

    private readonly Lock _SeedLock = new();
    private Task? _Seed;

    /// <summary>
    ///     After a restart: the last read of each datacenter kept in the database (DR, updates, Ceph) is served at once, with
    ///     its time, while waiting for the background reread. Once, before the first read; an unreadable database prevents nothing.
    /// </summary>
    private Task SeedAsync(CancellationToken ct)
    {
        if (history is null)
            return Task.CompletedTask;
        lock (_SeedLock)
            return (_Seed ??= SeedOnceAsync(history)).WaitAsync(ct);
    }

    private async Task SeedOnceAsync(IReportHistory stored)
    {
        try
        {
            var all = await datacenters.GetAllAsync(CancellationToken.None);
            var byId = all.ToDictionary(d => d.Id, StringComparer.Ordinal);
            Seed(await stored.LatestSnapshotsAsync(ReportHistoryKind.Updates, CancellationToken.None), _Updates, id => byId.ContainsKey(id) ? id : null);
            Seed(await stored.LatestSnapshotsAsync(ReportHistoryKind.Ceph, CancellationToken.None), _Ceph, id => byId.ContainsKey(id) ? id : null);
            Seed(await stored.LatestSnapshotsAsync(ReportHistoryKind.Capacity, CancellationToken.None), _Capacity,
                id => byId.TryGetValue(id, out var d) ? CapacityKey(d) : null);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Rapports : dernières lectures gardées illisibles ({Message})", ex.Message);
        }
    }

    private void Seed<T>(IReadOnlyList<(string DatacenterId, string Snapshot, DateTimeOffset At)> snapshots, LatestReadCache<Stamped<T>> cache, Func<string, string?> key)
    {
        foreach (var (datacenterId, snapshot, at) in snapshots)
        {
            if (key(datacenterId) is not { } k || cache.Latest(k) is not null)
                continue;
            try
            {
                if (System.Text.Json.JsonSerializer.Deserialize<T>(snapshot, ReportHistoryService.Json) is { } value)
                    cache.Remember(k, new Stamped<T>(value, at));
            }
            catch (System.Text.Json.JsonException ex)
            {
                // Snapshot from an earlier version (changed shape): ignored, the background reread replaces it.
                logger.LogDebug(ex, "Rapports : instantané {Report} de {Datacenter} illisible", typeof(T).Name, datacenterId);
            }
        }
    }

    public async Task RefreshAllAsync(CancellationToken ct)
    {
        var all = await datacenters.GetAllAsync(ct);
        var ids = all.Select(d => d.Id).ToList();
        _Capacity.Keep([.. all.Select(CapacityKey)]);
        _Updates.Keep(ids);
        _Ceph.Keep(ids);
        await Task.WhenAll(all.Select(async dc =>
        {
            foreach (var (name, read) in new (string, Func<Task>)[]
                     {
                         ("capacité", () => CapacityAsync(dc.Id, true, ct)), ("mises à jour", () => UpdatesAsync(dc.Id, true, ct)),
                         ("Ceph", () => CephAsync(dc.Id, true, ct))
                     })
            {
                try
                {
                    await read();
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // Unreachable datacenter, missing permission: the previous read stays served, new attempt at the next interval.
                    logger.LogWarning("Rapports : lecture {Report} de {Datacenter} en échec ({Message})", name, dc.Name, ex.Message);
                }
            }
        }));
        // PBS of the Updates tile: read again here too, so that the home always serves a kept read.
        var servers = await pbsServers.GetAllAsync(ct);
        _PbsUpdates.Keep([.. servers.Select(s => s.Id)]);
        await Task.WhenAll(servers.Select(server => PbsNodeAsync(server, true, ct)));
    }

    public async Task<JobDto> RefreshReportAsync(string report, AppUser user, CancellationToken ct)
    {
        var (title, refresh) = report switch
        {
            ReportPra => (Messages.ReportRead_Pra, (Func<string, CancellationToken, Task>)((id, token) => CapacityAsync(id, true, token))),
            ReportUpdates => (Messages.ReportRead_Updates, (id, token) => UpdatesAsync(id, true, token)),
            _ => throw ApiException.NotFound(Messages.Jobs_NotFound)
        };
        var read = access.Scope(Capabilities.Infrastructure);
        var visible = (await datacenters.GetAllAsync(ct)).Where(d => read.CoversDatacenter(d.Id)).ToList();
        if (visible.Count == 0)
            throw ApiException.NotFound(Messages.ReportRead_NoDatacenter);
        return await jobs.RunReadAsync(title, user, [.. visible.Select(d => (d.Name, (Func<CancellationToken, Task>)(token => refresh(d.Id, token))))], ct,
            throwOnFailure: false);
    }

    /// <summary>Reports read again by <see cref="RefreshReportAsync" />.</summary>
    public const string ReportPra = "pra";

    public const string ReportUpdates = "updates";

    public async Task<ReportsSummaryDto> GetSummaryAsync(CancellationToken ct)
    {
        await SeedAsync(ct);
        var read = access.Scope(Capabilities.Infrastructure);
        var records = (await datacenters.GetAllAsync(ct)).Where(d => read.CoversDatacenter(d.Id)).ToList();
        var visible = records.Select(d => d.Id).ToList();
        var capacity = records.Select(CapacityKey).Select(_Capacity.Latest).OfType<Stamped<CapacityReportDto>>().ToList();
        var updates = visible.Select(_Updates.Latest).OfType<Stamped<IReadOnlyList<NodeUpdatesDto>>>().ToList();
        var cephReads = visible.Select(_Ceph.Latest).OfType<Stamped<CephReportDto>>().ToList();
        var pbsNodes = await PbsNodesAsync(ct);
        // Ceph alerts that Health ignores do not count in the tile (as on the Ceph page).
        var ignored = await healthDecisions.GetRecentAsync((int)settings.GetInteger(HealthSettings.IgnoreHistory), ct);
        NetworkReportDto? report = null;
        try
        {
            // Last read of the Network scheduler (preloaded at startup).
            report = await network.GetReportAsync(false, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Rapports : tuile Réseau indisponible ({Message})", ex.Message);
        }

        var stamps = capacity.Select(c => c.At).Concat(updates.Select(u => u.At)).Concat(cephReads.Select(c => c.At))
            .Concat(report is null ? [] : [report.ReadAt]).ToList();
        return new ReportsSummaryDto
        {
            ReadAt = stamps.Count == 0 ? null : stamps.Min(),
            Datacenters = records.Count,
            Capacity = ReportTiles.Capacity([.. capacity.Select(c => c.Value)]),
            Updates = ReportTiles.Updates([.. updates.Select(u => u.Value), .. (pbsNodes.Count == 0 ? [] : new[] { (IReadOnlyList<NodeUpdatesDto>)pbsNodes })],
                (int)settings.GetInteger(RapportsSettings.ManyUpdates)),
            Ceph = ReportTiles.Ceph([.. cephReads.Select(c => c.Value)], CephCapacityThresholds.From(settings.GetInteger), ignored),
            CephUnread = cephReads.Count < visible.Count,
            Network = report is null ? null : ReportTiles.Network(report)
        };
    }

    /// <summary>
    ///     Key of a datacenter's capacity: with the computation settings (N+1 basis, reserve, overcommit thresholds, RAM gap), so
    ///     that a setting changed in Settings does not serve a read made with the old one; RAM threshold of the datacenter included (its own,
    ///     otherwise that of Settings), changed in its form.
    /// </summary>
    private string CapacityKey(DatacenterRecord datacenter) => string.Join('|', datacenter.Id, settings.GetText(HealthSettings.CapacityBasis),
        Invariant(settings.RamThresholds(datacenter).Warning), Invariant(settings.GetDecimal(HealthSettings.CpuOvercommitWarning)),
        Invariant(settings.GetDecimal(HealthSettings.CpuOvercommitCritical)), Invariant(settings.GetDecimal(HealthSettings.RamOvercommitWarning)),
        Invariant(settings.GetDecimal(HealthSettings.RamOvercommitCritical)), Invariant(settings.GetInteger(HealthSettings.RamImbalancePoints)));

    /// <summary>Number written without the request's culture: the background (French) and an English user build the same key.</summary>
    private static string Invariant(IFormattable value) => value.ToString(null, System.Globalization.CultureInfo.InvariantCulture);

    private Task<Stamped<T>> ReadAsync<T>(LatestReadCache<Stamped<T>> cache, string datacenterId, bool refresh, Func<CancellationToken, Task<T>> read,
        CancellationToken ct)
    {
        Func<CancellationToken, Task<Stamped<T>>> stamped = async token => new Stamped<T>(await read(token), time.GetUtcNow());
        return refresh ? cache.RefreshAsync(datacenterId, stamped, ct) : cache.GetAsync(datacenterId, stamped, ct);
    }

    private sealed record Stamped<T>(T Value, DateTimeOffset At);
}
