using Wilco.Connecteur.Proxmox;
using System.Collections.Concurrent;
using System.Diagnostics;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     What a person sees of the connectivity indicators: all datacenters (infrastructure team, URLs included), or only those in their
///     scope (datacenter, pool or VM from the Permissions page, Lab datacenter), without URLs; PBS servers with the
///     "See the PBS servers" permission (on "all").
/// </summary>
/// <param name="Infrastructure">Infrastructure reading on "all".</param>
/// <param name="Datacenters">Datacenters in their scope, when they have no reading on "all".</param>
/// <param name="Pbs">PBS server reading on "all".</param>
/// <param name="LaboOnly">Datacenters seen through the Lab right alone: state only.</param>
/// <param name="PartialOnly">Datacenters where only a pool or some VMs are in their scope: neither node names, cluster name nor version.</param>
public sealed record ConnectivityViewer(bool Infrastructure, IReadOnlySet<string> Datacenters, bool Pbs, IReadOnlySet<string>? LaboOnly = null,
    IReadOnlySet<string>? PartialOnly = null);

public interface IConnectivityService
{
    /// <summary>State of each infrastructure the person can see, from the last check (checks first if none has run yet).</summary>
    Task<IReadOnlyList<InfraStatusDto>> GetAsync(ConnectivityViewer viewer, CancellationToken ct);

    /// <summary>One check pass over all infrastructures (only one at a time); pushes a signal if a state or a problem has changed.</summary>
    Task CheckAllAsync(CancellationToken ct);
}

/// <summary>
///     Header connectivity indicators: at the configured interval, each datacenter and each PBS server is checked with a light call that
///     has no effect (GET /version) on each of its entry nodes (the ping, measured, with the server's clock and version), then, if it
///     answers, the cluster state of a datacenter (quorum, nodes online) or the list of datastores of a PBS (token rights). The outcomes of
///     the latest checks give the losses. Read-only, through the application's Proxmox client, with no more privileges than those of
///     the inventory. A change of state or problem is pushed through SignalR (no content: each front end re-reads what it is allowed to see).
/// </summary>
internal sealed class ConnectivityService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IProxmoxClientFactory clients,
    IHubNotifier hub,
    IAvailabilityService availability,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ConnectivityService> logger,
    HealthAfterChange? health = null) : BackgroundService, IConnectivityService
{
    private readonly ConcurrentDictionary<string, Entry> _Entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _Pass = new(1, 1);
    /// <summary>Health runs requested for an outage that no pass saw, for each infrastructure (under <see cref="_Pass" />).</summary>
    private readonly Dictionary<string, int> _ReturnRuns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ServiceRuns = new(StringComparer.Ordinal);
    /// <summary>A pass has run (read outside the lock by the readers).</summary>
    private volatile bool _Checked;

    public async Task<IReadOnlyList<InfraStatusDto>> GetAsync(ConnectivityViewer viewer, CancellationToken ct)
    {
        if (!_Checked)
        {
            try
            {
                // First reading before the first pass (API startup): wait for the one in progress rather than running another.
                await PassAsync(onlyIfNeverChecked: true, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The indicators stay grey (unknown): the header must never make a page fail.
                logger.LogWarning(ex, "Première vérification de la connexion aux infrastructures en échec");
            }
        }

        // Current infrastructures: one just added is grey (not checked yet), a deleted one disappears without waiting for the next
        // pass.
        return (await RecordsAsync(ct))
            .Where(r => r.Kind == EndpointKind.Pbs ? viewer.Pbs : viewer.Infrastructure || viewer.Datacenters.Contains(r.Id))
            // Configuration changed since the check (URL, fingerprint, token…): grey until the next pass, never the state of the old one.
            .Select(r => _Entries.TryGetValue(Key(r), out var entry) && entry.Record.UpdatedAt == r.UpdatedAt
                ? entry.InLanguage() with { Name = r.Name, Protection = r.Protection }
                : Unchecked(r))
            .OrderBy(s => s.Kind).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => viewer.Infrastructure ? s
                : viewer.LaboOnly?.Contains(s.Id) == true ? ConnectivityRules.StateOnly(s)
                : ConnectivityRules.Reduced(s, viewer.PartialOnly?.Contains(s.Id) == true))
            .ToList();
    }

    public Task CheckAllAsync(CancellationToken ct) => PassAsync(onlyIfNeverChecked: false, ct);

    private async Task PassAsync(bool onlyIfNeverChecked, CancellationToken ct)
    {
        await _Pass.WaitAsync(ct);
        try
        {
            if (onlyIfNeverChecked && _Checked)
                return;
            var records = await RecordsAsync(ct);
            var keys = records.Select(Key).ToHashSet(StringComparer.Ordinal);
            var changed = false;
            foreach (var gone in _Entries.Keys.Where(k => !keys.Contains(k)).ToList())
                changed |= _Entries.TryRemove(gone, out _);

            var started = time.GetUtcNow();
            var results = await Task.WhenAll(records.Select(record => CheckAsync(record, _Entries.GetValueOrDefault(Key(record)), ct)));
            foreach (var entry in results)
            {
                var previous = _Entries.GetValueOrDefault(Key(entry.Record));
                // Configuration saved since the previous pass: the card was grey (not checked), it must get its state back even if identical.
                changed |= ConnectivityRules.SignalChanged(previous?.Status, entry.Status) || previous?.Record.UpdatedAt != entry.Record.UpdatedAt;
                // Datacenter that is doing better (node back, quorum recovered, reachable again): its Health is rechecked without waiting for the
                // scheduled check, and the "offline" alert clears by itself.
                var better = HealthRefreshRules.AfterConnectivity(previous?.Status, entry.Status);
                if (better)
                    _ServiceRuns.Remove(entry.Record.Id);
                // A service found stopped may still be starting with its node: read again as well, a few times at most.
                if (better || SaidTooEarly(entry, started, _ReturnRuns, health?.UnreachableAt(entry.Record.Id))
                    || SaidTooEarly(entry, started, _ServiceRuns, health?.ServiceFailedAt(entry.Record.Id)))
                    health?.Request(entry.Record.Id);
                _Entries[Key(entry.Record)] = entry;
            }

            _Checked = true;
            if (changed)
                await hub.InfraStatusChangedAsync();
            await RecordAvailabilityAsync(results, ct);
        }
        finally
        {
            _Pass.Release();
        }
    }

    /// <summary>Health still at an alert (<paramref name="saidAt" />) that the time may have cleared: rerun, a few times at most.</summary>
    private static bool SaidTooEarly(Entry entry, DateTimeOffset started, Dictionary<string, int> done, DateTimeOffset? saidAt)
    {
        if (saidAt is null)
            done.Remove(entry.Record.Id);
        var runs = done.GetValueOrDefault(entry.Record.Id);
        if (runs >= HealthRefreshRules.MaxReturnRuns || !HealthRefreshRules.ReturnedUnseen(entry.Status, saidAt, started))
            return false;
        done[entry.Record.Id] = runs + 1;
        return true;
    }

    /// <summary>Availability (SLA): the pass is recorded as intervals; a failure (database unavailable) does not affect the indicators.</summary>
    private async Task RecordAvailabilityAsync(IReadOnlyList<Entry> results, CancellationToken ct)
    {
        try
        {
            await availability.RecordAsync([.. results.Select(e => (e.Record.Id, e.Probe))], time.GetUtcNow(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Disponibilité : relevé de la passe impossible");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAllAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Vérification de la connexion aux infrastructures en échec");
            }

            // Interval re-read at each pass: a change in Settings applies from the next one.
            await Task.Delay(TimeSpan.FromSeconds(settings.GetInteger(DashboardSettings.PingSeconds)), time, stoppingToken);
        }
    }

    /// <summary>
    ///     Checks an infrastructure: ping of each entry node (response time, clock, version), then, if it answers, the cluster state
    ///     of a datacenter (quorum, nodes online) or the list of datastores of a PBS (token rights).
    /// </summary>
    private async Task<Entry> CheckAsync(DatacenterRecord record, Entry? previous, CancellationToken ct)
    {
        // An unreadable infrastructure (client impossible to build, unexpected response) is unreachable: it does not make the check of the
        // others fail.
        ProxmoxClient? reader = null;
        IReadOnlyList<EntryPointProbe> probes;
        var throughConnector = false;
        try
        {
            reader = clients.CreateReader(record);
            var timeout = TimeSpan.FromSeconds(settings.GetInteger(HealthSettings.EntryPointProbeSeconds));
            probes = await reader.ProbeEntryPointsAsync(timeout, ct);
            // Not probed from here: only its connector sees its entry points.
            throughConnector = probes.Count == 0;
            if (throughConnector)
                probes = [await ReadThroughConnectorAsync(reader, record, timeout, ct)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Vérification de la connexion à {Name} impossible", record.Name);
            probes = [new EntryPointProbe(record.ApiUrl, 0, ex.Message) { Failure = ProbeFailure.Connection }];
        }

        var now = time.GetUtcNow();
        var entries = clients.EntryPoints(record);
        // Silent default entry points (cluster members): left out of the state and the card (cluster network address, often unreachable from wilco).
        var counted = probes.Where(p => EntryDoorRules.CountsForStatus(p.Url, p.Error is null, record.ApiUrl, record.FallbackUrls)).ToList();
        var activeIndex = throughConnector || probes.Any(p => p.ByModule) ? 0 : Math.Max(0, entries.ToList().FindIndex(e => e.Active));
        var reachable = probes.Any(p => p.Error is null);
        var active = probes.FirstOrDefault(p => p.Index == activeIndex && p.Error is null) ?? probes.FirstOrDefault(p => p.Error is null);
        var latencyMs = active?.Latency is { } elapsed ? (long)Math.Round(elapsed.TotalMilliseconds) : (long?)null;
        var failures = reachable ? 0 : (previous?.Failures ?? 0) + 1;
        var outcomes = ConnectivityRules.Remember(previous?.Outcomes ?? [], reachable, (int)settings.GetInteger(DashboardSettings.PingLossWindow));
        // Failure reason: that of the active URL (a token refused everywhere shows on it), otherwise the first one.
        var failed = probes.FirstOrDefault(p => p.Index == activeIndex && p.Error is not null) ?? probes.FirstOrDefault(p => p.Error is not null);

        string? clusterName = null;
        bool? quorate = null;
        int online = 0, total = 0;
        IReadOnlyList<string> offline = [];
        bool clusterRefused = false, noDatastore = false, clusterRead = false, datastoresFailed = false;
        IReadOnlyList<(string Name, bool Online)> members = [];
        var nodeByIp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int? datastores = null;
        string? error = reachable ? null : string.Join(Words.Semicolon, counted.Select(p => p.Error).Where(e => e is not null).Distinct());
        if (reachable && reader is not null && record.Kind == EndpointKind.Pve)
        {
            try
            {
                var status = await reader.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct);
                (clusterName, quorate) = InventoryMapper.Cluster(status);
                var nodes = status.Where(s => s.Type == "node").ToList();
                total = nodes.Count;
                online = nodes.Count(n => n.Online == 1);
                offline = [.. nodes.Where(n => n.Online != 1).Select(n => n.Name ?? "?").Order(StringComparer.Ordinal)];
                members = [.. nodes.Where(n => n.Name is not null).Select(n => (n.Name!, n.Online == 1))];
                foreach (var node in nodes.Where(n => n.Name is not null && !string.IsNullOrEmpty(n.Ip)))
                    nodeByIp.TryAdd(node.Ip!, node.Name!);
                clusterRead = true;
            }
            catch (ApiException ex)
            {
                clusterRefused = ex is ProxmoxApiException { ProxmoxStatus: 403 };
                logger.LogDebug("État du cluster {Datacenter} illisible : {Message}", record.Name, ex.Message);
            }
        }
        else if (reachable && reader is not null)
        {
            try
            {
                // A PBS token with no rights on any datastore sees none: empty list, no error.
                datastores = (await reader.GetAsync<List<PbsDatastoreListItem>>("admin/datastore", ct: ct)).Count;
                noDatastore = datastores == 0;
            }
            catch (ApiException ex)
            {
                noDatastore = ex is ProxmoxApiException { ProxmoxStatus: 403 };
                datastoresFailed = !noDatastore;
                logger.LogDebug("Datastores du PBS {Name} illisibles : {Message}", record.Name, ex.Message);
            }
        }

        var window = TimeSpan.FromMinutes(settings.GetInteger(DashboardSettings.PingAverageMinutes));
        var samples = (previous?.Samples ?? []).Where(s => s.At >= now - window).ToList();
        if (latencyMs is { } ms)
            samples.Add((now, ms));
        var peakWindow = TimeSpan.FromHours(settings.GetInteger(DashboardSettings.PingPeakHours));
        var peaks = ConnectivityRules.RememberPeak(previous?.Peaks ?? [], now, latencyMs, peakWindow);

        var check = new ConnectivityCheck
        {
            Reachable = reachable,
            Failure = reachable ? ProbeFailure.None : failed?.Failure ?? ProbeFailure.Connection,
            Failures = failures,
            Error = error,
            LatencyMs = latencyMs,
            RecentChecks = outcomes.Count,
            RecentFailures = ConnectivityRules.Losses(outcomes, (int)settings.GetInteger(DashboardSettings.PingFailuresBeforeDown)),
            FallbackInUse = entries.Count > 1 && activeIndex > 0,
            EntriesDown = counted.Count > 1 ? counted.Count(p => p.Error is not null) : 0,
            Quorate = quorate,
            NodesOnline = online,
            NodesTotal = total,
            ClockSkewSeconds = ConnectivityRules.ClockSkew(active?.ServerDate, now),
            Versions = [.. probes.Select(p => p.Version).OfType<string>()],
            ClusterStatusRefused = clusterRefused,
            NoDatastoreVisible = noDatastore
        };
        var thresholds = new ConnectivityThresholds(settings.GetInteger(DashboardSettings.PingSlowMs),
            (int)settings.GetInteger(DashboardSettings.PingFailuresBeforeDown), (int)settings.GetInteger(DashboardSettings.PingLossFailures),
            (int)settings.GetInteger(DashboardSettings.PingClockSkewSeconds));
        var evaluation = ConnectivityRules.Evaluate(check, thresholds);
        // Ongoing maintenances: read by the availability recording.
        var probe = new AvailabilityProbe(record.Kind, reachable, check.Failure, failures, thresholds.FailuresBeforeDown, clusterRead, quorate, members,
            datastoresFailed, new HashSet<string>(), false);
        if (previous is not null && previous.Status.State != evaluation.State)
        {
            logger.LogInformation("Connexion à {Name} : {Before} → {After}{Reason}", record.Name, previous.Status.State, evaluation.State,
                evaluation.Reason is null ? "" : $" ({evaluation.Reason})");
        }

        return new Entry(record, failures, outcomes, samples, peaks, new InfraStatusDto
        {
            Id = record.Id,
            Name = record.Name,
            Kind = record.Kind,
            Protection = record.Protection,
            State = evaluation.State,
            Issues = evaluation.Issues,
            Reason = evaluation.Reason,
            LatencyMs = latencyMs,
            AverageLatencyMs = ConnectivityRules.Average(samples, now - window),
            AverageMinutes = (int)window.TotalMinutes,
            MaxLatencyMs = ConnectivityRules.Peak(peaks),
            MaxHours = (int)peakWindow.TotalHours,
            RecentChecks = check.RecentChecks,
            RecentFailures = check.RecentFailures,
            ActiveUrl = entries.Count > activeIndex ? entries[activeIndex].Url : record.ApiUrl,
            FallbackInUse = check.FallbackInUse,
            ClusterName = clusterName,
            Quorate = quorate,
            NodesOnline = online,
            NodesTotal = total,
            NodesOffline = offline,
            Version = active?.Version,
            DatastoreCount = datastores,
            ClockSkewSeconds = check.ClockSkewSeconds,
            CheckedAt = now,
            Failures = failures,
            Entries = counted.Count > 1
                ? counted.OrderBy(p => p.Index).Select(p => new EntryPingDto
                {
                    Url = p.Url, Name = ConnectivityRules.EntryShortName(p.Url, nodeByIp), Active = p.Index == activeIndex, Error = p.Error, Version = p.Version,
                    LatencyMs = p.Latency is { } l ? (long)Math.Round(l.TotalMilliseconds) : null
                }).ToList()
                : [],
            SlowMs = thresholds.SlowMs,
            Link = LinkOf(record)
        }, check, thresholds, probe);
    }

    /// <summary>One short read through the connector of this server tells whether it answers, in how long, and otherwise why not.</summary>
    private static async Task<EntryPointProbe> ReadThroughConnectorAsync(ProxmoxClient reader, DatacenterRecord record, TimeSpan timeout, CancellationToken ct)
    {
        EntryPointProbe Silent(string error, ProbeFailure failure) => new(record.ApiUrl, 0, error) { Failure = failure };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var version = await reader.GetAsync<PveVersion>("version", null, timeout, deadline.Token);
            return new EntryPointProbe(record.ApiUrl, 0, null, stopwatch.Elapsed) { Version = version.Version };
        }
        catch (ApiException error)
        {
            return Silent(error.Message, error switch
            {
                ProxmoxApiException { Tls: true } => ProbeFailure.Certificate,
                ProxmoxApiException { ProxmoxStatus: StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden } => ProbeFailure.Token,
                ProxmoxApiException { ProxmoxStatus: not null } => ProbeFailure.BadAnswer,
                ProxmoxApiException => ProbeFailure.Connection,
                // Refused by the connector itself: nothing is known of the server.
                _ => ProbeFailure.Module
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Silent(ProxmoxApiErrors.Timeout(record.Name, null).Message, ProbeFailure.Timeout);
        }
    }

    private async Task<IReadOnlyList<DatacenterRecord>> RecordsAsync(CancellationToken ct) =>
        [.. await datacenters.GetAllAsync(ct), .. await pbsServers.GetAllAsync(ct)];

    /// <summary>Indicator of an infrastructure not checked yet (added since the last pass): grey.</summary>
    private static InfraStatusDto Unchecked(DatacenterRecord record) => new()
    {
        Id = record.Id, Name = record.Name, Kind = record.Kind, Protection = record.Protection, State = InfraState.Unknown, ActiveUrl = record.ApiUrl,
        Link = LinkOf(record)
    };

    private static string LinkOf(DatacenterRecord record) => record.Kind == EndpointKind.Pbs ? AppLinks.Pbs(record.Id) : AppLinks.Datacenter(record.Id);

    private static string Key(DatacenterRecord record) => $"{record.Kind}:{record.Id}";

    public override void Dispose()
    {
        _Pass.Dispose();
        base.Dispose();
    }

    /// <summary>
    ///     Last known state of an infrastructure, the outcome of the latest checks (losses), the pings of the averaging period and the
    ///     highest of each minute of the maximum period.
    /// </summary>
    private sealed record Entry(DatacenterRecord Record, int Failures, IReadOnlyList<bool> Outcomes, IReadOnlyList<(DateTimeOffset At, long Ms)> Samples,
        IReadOnlyList<(DateTimeOffset At, long Ms)> Peaks, InfraStatusDto Status, ConnectivityCheck Check, ConnectivityThresholds Thresholds,
        AvailabilityProbe Probe)
    {
        /// <summary>State in the viewer's language: the background pass names problems in the server's language ("clock skew").</summary>
        public InfraStatusDto InLanguage()
        {
            var evaluation = ConnectivityRules.Evaluate(Check, Thresholds);
            return Status with { Issues = evaluation.Issues, Reason = evaluation.Reason };
        }
    }
}
