using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Mcp;

namespace Wilco.Api.Services;

/// <summary>Latencies of an OSD over a period: commit and apply p95, number of readings.</summary>
internal sealed record CephLatencyWindow(int Samples, DateTimeOffset? From, IReadOnlyDictionary<string, (double? CommitP95, double? ApplyP95)> Osds)
{
    public static CephLatencyWindow Empty { get; } = new(0, null, new Dictionary<string, (double?, double?)>());
}

/// <summary>
///     Readings of OSD latencies (Proxmox only gives the current value, without history), kept in memory per datacenter and fed by every Ceph
///     reading (<see cref="CephLatencySampler" /> and Load report), as <see cref="UsagePeakCache" /> does for peaks. Configured retention
///     ("Load: Ceph latency history"); lost on API restart, which the source states (first reading).
/// </summary>
internal sealed class CephLatencyCache(ISettingsService settings)
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, List<(DateTimeOffset At, string Osd, double? Commit, double? Apply)>> _Samples = new(StringComparer.Ordinal);

    /// <summary>Adds a reading (one line per OSD at instant <paramref name="at" />) and forgets readings older than the retention.</summary>
    public void Record(string datacenterId, DateTimeOffset at, IEnumerable<CephOsdDto> osds)
    {
        var keep = at - TimeSpan.FromHours(Math.Max(1, settings.GetInteger(ChargeSettings.CephSampleHours)));
        lock (_Lock)
        {
            if (!_Samples.TryGetValue(datacenterId, out var list))
                _Samples[datacenterId] = list = [];
            if (list.Count > 0 && list[^1].At == at)
                return;
            list.RemoveAll(s => s.At < keep);
            list.AddRange(osds.Select(o => (at, o.Name, o.CommitLatencyMs, o.ApplyLatencyMs)));
        }
    }

    /// <summary>Background readings taken into account in the steady latency of an OSD: those of the last 3 reading intervals (30 min by default).</summary>
    internal const int SteadyReadings = 3;

    /// <summary>
    ///     Ceph view where each OSD carries its steady latency (<see cref="CephPageRules.SteadyLatency" />): median of the view's reading and of the readings
    ///     of the last <see cref="SteadyReadings" /> intervals; without readings, the current reading alone (as before).
    /// </summary>
    public CephOverviewDto WithSteadyLatency(CephOverviewDto overview, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var since = now - TimeSpan.FromMinutes(SteadyReadings * Math.Max(1, settings.GetInteger(ChargeSettings.CephSampleMinutes)));
        Dictionary<string, List<double>> recent;
        lock (_Lock)
        {
            recent = (_Samples.GetValueOrDefault(overview.Datacenter.Id) ?? []).Where(s => s.At >= since && s.At < now && (s.Commit ?? s.Apply) is not null)
                .GroupBy(s => s.Osd, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(s => Math.Max(s.Commit ?? 0, s.Apply ?? 0)).ToList(), StringComparer.Ordinal);
        }

        return overview with
        {
            Hosts = overview.Hosts.Select(h => h with
            {
                Osds = h.Osds.Select(o => o with { SteadyLatencyMs = CephPageRules.SteadyLatency(CephPageRules.ReadLatency(o), recent.GetValueOrDefault(o.Name)) })
                    .ToList()
            }).ToList()
        };
    }

    /// <summary>Forgets the readings of datacenters that are no longer known (deleted datacenter).</summary>
    public void Retain(IReadOnlyCollection<string> knownDatacenterIds)
    {
        lock (_Lock)
        {
            foreach (var id in _Samples.Keys.Where(k => !knownDatacenterIds.Contains(k, StringComparer.Ordinal)).ToList())
                _Samples.Remove(id);
        }
    }

    /// <summary>p95 per OSD of the readings since <paramref name="since" />; <see cref="CephLatencyWindow.Empty" /> without readings.</summary>
    public CephLatencyWindow Window(string datacenterId, DateTimeOffset since)
    {
        lock (_Lock)
        {
            if (!_Samples.TryGetValue(datacenterId, out var list))
                return CephLatencyWindow.Empty;
            var kept = list.Where(s => s.At >= since).ToList();
            return kept.Count == 0 ? CephLatencyWindow.Empty : Stats(kept.Select(s => (s.At, s.Osd, s.Commit, s.Apply)));
        }
    }

    /// <summary>Pure core: commit and apply p95 per OSD; number of readings = distinct instants.</summary>
    internal static CephLatencyWindow Stats(IEnumerable<(DateTimeOffset At, string Osd, double? Commit, double? Apply)> samples)
    {
        var all = samples.ToList();
        static double? P95(IEnumerable<double?> values) => values.OfType<double>().ToList() is { Count: > 0 } v ? McpMetricsRules.Percentile(v, 0.95) : null;
        var osds = all.GroupBy(s => s.Osd, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (P95(g.Select(s => s.Commit)), P95(g.Select(s => s.Apply))),
            StringComparer.Ordinal);
        return new CephLatencyWindow(all.Select(s => s.At).Distinct().Count(), all.Count > 0 ? all.Min(s => s.At) : null, osds);
    }
}

/// <summary>Samples the OSD latencies of each datacenter at the configured interval ("Load: Ceph latency sampling"), read only.</summary>
internal sealed class CephLatencySampler(IDatacenterRepository repository, ICephService ceph, CephLatencyCache cache, ISettingsService settings, TimeProvider time,
    ILogger<CephLatencySampler> logger) : BackgroundService
{
    /// <summary>
    ///     One sampling round: each datacenter in its own try/catch (an error is logged, the next ones are sampled), then purge of the readings of
    ///     datacenters that no longer exist.
    /// </summary>
    internal async Task SampleAsync(CancellationToken ct)
    {
        var all = await repository.GetAllAsync(ct);
        foreach (var datacenter in all)
        {
            try
            {
                var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
                if (overview is { Installed: true, Error: null })
                    cache.Record(datacenter.Id, time.GetUtcNow(), overview.Hosts.SelectMany(h => h.Osds));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Relevé des latences Ceph impossible pour {Datacenter}", datacenter.Name);
            }
        }

        cache.Retain([.. all.Select(d => d.Id)]);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SampleAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Relevé des latences Ceph impossible");
            }

            await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ChargeSettings.CephSampleMinutes))), time, stoppingToken);
        }
    }
}
