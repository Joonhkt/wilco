using System.Collections.Concurrent;
using Entities.Models;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     What a wall reads on top of the dashboard: one-hour curves of the nodes (rrddata, one read per node
///     shared by all TVs and kept for one refresh), disk of the VMs (fullest volume read by the QEMU agent, already re-read by the
///     client checks) and missing services (last services reading, without a new read). Only reads the nodes and VMs given: the
///     scope is the caller's.
/// </summary>
public interface IWallExtrasService
{
    /// <summary>
    ///     Measurements of the wall; <paramref name="timeframes" />: long rrddata periods of the Charts ("day", "week"), read on top of
    ///     the hour; any other value is ignored.
    /// </summary>
    Task<WallExtras> GetAsync(IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests, bool curves, IReadOnlyList<string> timeframes,
        CancellationToken ct);

    /// <summary>The same measurements for the nodes and VMs the caller sees (scope of their dashboard reading).</summary>
    Task<WallExtras> GetForCallerAsync(IReadOnlyList<string> timeframes, CancellationToken ct);
}

internal sealed class WallExtrasService(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ClientChecksStore checks,
    IGuestServicesService services,
    ISettingsService settings,
    TimeProvider time,
    ILogger<WallExtrasService> logger) : IWallExtrasService
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Lazy<Task<IReadOnlyList<WallCurvePoint>>> Read)> _Curves = new(StringComparer.Ordinal);

    /// <summary>Readable long periods (Chart over 6 h, 24 h, 7 d).</summary>
    private static readonly string[] _LongTimeframes = ["day", "week"];

    public async Task<WallExtras> GetForCallerAsync(IReadOnlyList<string> timeframes, CancellationToken ct)
    {
        var all = await inventory.GetDashboardAsync(null, false, ct);
        return await GetAsync(all.Nodes, all.Guests, true, timeframes, ct);
    }

    public async Task<WallExtras> GetAsync(IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests, bool curves, IReadOnlyList<string> timeframes,
        CancellationToken ct)
    {
        var running = guests.Where(g => g is { IsRunning: true, IsTemplate: false }).ToList();
        var stopped = new List<string>();
        var read = new List<string>();
        foreach (var guest in running)
        {
            if (services.GetGuest(guest.DatacenterId, guest.VmId) is not { Error: null } services1)
                continue;
            var key = WallExtras.GuestKey(guest.DatacenterId, guest.VmId);
            read.Add(key);
            if (services1.Gone.Count > 0)
                stopped.Add(key);
        }

        var series = curves ? await CurvesAsync(nodes, "hour", ct) : new Dictionary<string, IReadOnlyList<WallCurvePoint>>();
        var longer = new Dictionary<string, IReadOnlyList<WallCurvePoint>>(StringComparer.Ordinal);
        foreach (var timeframe in _LongTimeframes.Where(timeframes.Contains))
        {
            foreach (var (key, points) in await CurvesAsync(nodes, timeframe, ct))
                longer[key] = points;
        }

        return new WallExtras { Curves = series, LongCurves = longer, Disks = Disks(running), ServicesRead = read, ServicesStopped = stopped };
    }

    private Dictionary<string, double> Disks(IReadOnlyList<GuestSummary> running) => DiskFractions(checks.All.Values.SelectMany(c => c.Disks.Disks), running);

    /// <summary>
    ///     Fullest volume per VM, from the last QEMU agent readings of the client checks; a VM is recognized by its
    ///     datacenter and its number (two datacenters can each have a VM 100 "web").
    /// </summary>
    internal static Dictionary<string, double> DiskFractions(IEnumerable<ClientDiskDto> disks, IReadOnlyList<GuestSummary> running)
    {
        var fractions = disks.GroupBy(d => WallExtras.GuestKey(d.DatacenterId, d.VmId), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Max(d => d.Fraction), StringComparer.Ordinal);
        return running.Select(g => WallExtras.GuestKey(g.DatacenterId, g.VmId)).Where(fractions.ContainsKey).Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, key => fractions[key], StringComparer.Ordinal);
    }

    // One rrddata read per node and per period, shared by all TVs: kept for one refresh (the hour) or at least 5 min (day, week).
    private async Task<Dictionary<string, IReadOnlyList<WallCurvePoint>>> CurvesAsync(IReadOnlyList<NodeSummary> nodes, string timeframe, CancellationToken ct)
    {
        var online = nodes.Where(n => n is { Online: true, StatsUnavailable: false }).ToList();
        var records = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, StringComparer.Ordinal);
        var refresh = Math.Max(5, settings.GetInteger(DashboardSettings.RefreshSeconds));
        var ttl = TimeSpan.FromSeconds(timeframe == "hour" ? refresh : Math.Max(300, refresh));
        var now = time.GetUtcNow();
        var tasks = online.Where(n => records.ContainsKey(n.DatacenterId)).Select(n =>
        {
            var key = timeframe == "hour" ? WallExtras.NodeKey(n.DatacenterId, n.Name) : WallExtras.WindowKey(n.DatacenterId, n.Name, timeframe);
            var record = records[n.DatacenterId];
            var entry = _Curves.AddOrUpdate(key, _ => (now, new Lazy<Task<IReadOnlyList<WallCurvePoint>>>(() => ReadAsync(record, n.Name, timeframe))),
                (_, old) => now - old.At >= ttl || old.Read.Value.IsFaulted || old.Read.Value.IsCanceled
                    ? (now, new Lazy<Task<IReadOnlyList<WallCurvePoint>>>(() => ReadAsync(record, n.Name, timeframe)))
                    : old);
            return (Key: key, Task: entry.Read.Value);
        }).ToList();
        var result = new Dictionary<string, IReadOnlyList<WallCurvePoint>>(StringComparer.Ordinal);
        foreach (var (key, task) in tasks)
            result[key] = await task.WaitAsync(ct);
        return result;
    }

    // rrddata of the node over the period (average; the hour: one point per minute); unreadable: no curve, never a wall error.
    private async Task<IReadOnlyList<WallCurvePoint>> ReadAsync(DatacenterRecord record, string node, string timeframe)
    {
        try
        {
            var points = await clients.CreateReader(record).GetAsync<List<PveNodeRrdPoint>>($"nodes/{node}/rrddata",
                new Dictionary<string, string?> { ["timeframe"] = timeframe });
            return [.. points.Where(p => p.Cpu is not null || p.Iowait is not null).OrderBy(p => p.Time)
                .Select(p => new WallCurvePoint(DateTimeOffset.FromUnixTimeSeconds(p.Time), p.Cpu, p.Iowait,
                    p is { MemUsed: { } used, MemTotal: > 0 } ? used / p.MemTotal.Value : null))];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Any read error (unexpected response, cut-off…): no curve, never an error of the wall or of a TV.
            logger.LogDebug("Courbes du nœud {Node} de {Datacenter} illisibles : {Message}", node, record.Name, ex.Message);
            return [];
        }
    }
}
