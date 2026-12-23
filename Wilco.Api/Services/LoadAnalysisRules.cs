using Entities.Constants;
using Entities.Models;
using Wilco.Api.Mcp;

namespace Wilco.Api.Services;

/// <summary>
///     History of a guest for the peak summary: allocated vCPU and RAM, points read; then (load report) its status and type.
/// </summary>
internal sealed record PeakGuest(int VmId, string Name, string Node, int VCpus, long MemAllocated, IReadOnlyList<RrdRow> Rows,
    string Status = "", GuestType Type = GuestType.Qemu)
{
    public bool Running => Status == GuestStatuses.Running;
}

/// <summary>History of a node for the peak summary.</summary>
internal sealed record PeakNode(string Name, IReadOnlyList<RrdRow> Rows);

/// <summary>
///     Peaks of a node: sum of the vCPUs used by its guests, node cores, allocated RAM against used RAM; then cores
///     used by the host (p95, p99), time of the host peak with the guests' vCPUs at the same step and the load outside guests (Ceph, PVE),
///     swap peak (bytes), peak and p95 of I/O wait (fraction).
/// </summary>
internal sealed record NodePeak(string Node, double? Cores, double PeakVcpu, long? PeakAt, double P95, double P99, double? HostPeakCores,
    int Guests, int AllocatedVcpus, long MemAllocated, double? GuestMemUsedPeak, double? MemUsedPeak, double? MemTotal,
    double? HostP95Cores = null, double? HostP99Cores = null, long? HostPeakAt = null, double? GuestVcpuAtHostPeak = null, double? OutsideGuestsAtHostPeak = null,
    double? SwapPeak = null, double? IowaitPeak = null, double? IowaitP95 = null);

/// <summary>Guest that reaches its number of vCPUs: share of the points, longest duration in a row.</summary>
internal sealed record SaturatedGuest(int VmId, string Name, string Node, int VCpus, double Share, long LongestSeconds);

/// <summary>Peak summary of a datacenter or a node over a period (without recommendation).</summary>
internal sealed record PeakSummary(long? Step, double PeakVcpu, long? PeakAt, double P95, double P99, IReadOnlyList<NodePeak> Nodes,
    IReadOnlyList<(int Hour, double Average)> TopHours, IReadOnlyList<(DayOfWeek Day, double Average)> TopDays, IReadOnlyList<SaturatedGuest> Saturated);

/// <summary>
///     Load computation (pure core): peaks, percentiles and peak hours in local time. A single computation, called by the MCP tool
///     <c>get_peaks</c> and by the "Load and optimization" report (<see cref="ILoadAnalysisService" />).
/// </summary>
internal static class LoadAnalysisRules
{
    /// <summary>Unix time at the local time of <paramref name="zone" /> (offset of that very day: +01:00 in winter, +02:00 in summer).</summary>
    public static DateTimeOffset Local(long unix, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), zone);

    /// <summary>
    ///     Peak summary: at each instant, sum of the vCPUs used by the guests (per node and for the whole scope); peak, 95th and
    ///     99th percentiles; peak hours and days (local time of the <paramref name="zone" /> time zone, daylight saving time included); guests at at
    ///     least <paramref name="saturation" />
    ///     of their vCPUs (share of the points, longest duration in a row); allocated RAM against used RAM. No advice.
    /// </summary>
    public static PeakSummary Peaks(IReadOnlyList<PeakNode> nodes, IReadOnlyList<PeakGuest> guests, double saturation, TimeZoneInfo zone)
    {
        var step = guests.Select(g => McpMetricsRules.Step(g.Rows)).Concat(nodes.Select(n => McpMetricsRules.Step(n.Rows))).OfType<long>().DefaultIfEmpty().Max() is var s and > 0 ? s : (long?)null;
        var total = Sum(guests);
        var perNode = new List<NodePeak>();
        foreach (var name in nodes.Select(n => n.Name).Union(guests.Select(g => g.Node), StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var mine = guests.Where(g => g.Node == name).ToList();
            var sum = Sum(mine);
            var node = nodes.FirstOrDefault(n => n.Name == name)?.Rows ?? [];
            var peak = sum.Count > 0 ? sum.MaxBy(p => p.Value) : default;
            var memSum = mine.SelectMany(g => g.Rows.Where(r => r["mem"] is not null).Select(r => (r.Time, Mem: r["mem"]!.Value)))
                .GroupBy(p => p.Time).Select(t => t.Sum(p => p.Mem)).ToList();
            var cores = node.Select(r => (r.Time, Cores: McpMetricsRules.Vcpu(r))).Where(p => p.Cores is not null).Select(p => (p.Time, Cores: p.Cores!.Value)).ToList();
            var hostPeak = cores.Count > 0 ? cores.MaxBy(p => p.Cores) : default;
            var atPeak = cores.Count > 0 && hostPeak.Cores > 0 ? hostPeak : default((long Time, double Cores)?);
            double? guestsAtPeak = atPeak is null ? null : mine.Count == 0 ? 0 : sum.TryGetValue(atPeak.Value.Time, out var together) ? together : null;
            var swap = node.Select(r => r["swapused"]).OfType<double>().ToList();
            var iowait = node.Select(r => r["iowait"]).OfType<double>().ToList();
            perNode.Add(new NodePeak(name, node.Select(r => r["maxcpu"]).LastOrDefault(v => v is not null), sum.Count > 0 ? peak.Value : 0,
                sum.Count > 0 ? peak.Key : null, McpMetricsRules.Percentile(sum.Values, 0.95), McpMetricsRules.Percentile(sum.Values, 0.99),
                cores.Select(p => p.Cores).DefaultIfEmpty().Max() is var host and > 0 ? host : null,
                mine.Count, mine.Sum(g => g.VCpus), mine.Sum(g => g.MemAllocated), memSum.Count > 0 ? memSum.Max() : null,
                node.Select(r => r["memused"]).OfType<double>().DefaultIfEmpty().Max() is var used and > 0 ? used : null,
                node.Select(r => r["memtotal"]).LastOrDefault(v => v is not null),
                cores.Count > 0 ? McpMetricsRules.Percentile(cores.Select(p => p.Cores), 0.95) : null,
                cores.Count > 0 ? McpMetricsRules.Percentile(cores.Select(p => p.Cores), 0.99) : null,
                atPeak?.Time, guestsAtPeak, atPeak is { } at && guestsAtPeak is { } outsideTogether ? at.Cores - outsideTogether : null,
                swap.Count > 0 ? swap.Max() : null, iowait.Count > 0 ? iowait.Max() : null,
                iowait.Count > 0 ? McpMetricsRules.Percentile(iowait, 0.95) : null));
        }

        var top = total.Count > 0 ? total.MaxBy(p => p.Value) : default;
        var local = total.Select(p => (When: Local(p.Key, zone), p.Value)).ToList();
        IReadOnlyList<(int, double)> hours = step is null or > 3600
            ? []
            : [.. local.GroupBy(p => p.When.Hour).Select(h => (h.Key, h.Average(p => p.Value))).OrderByDescending(h => h.Item2).Take(3)];
        IReadOnlyList<(DayOfWeek, double)> days = step is null or >= 86400
            ? []
            : [.. local.GroupBy(p => p.When.DayOfWeek).Select(d => (d.Key, d.Average(p => p.Value))).OrderByDescending(d => d.Item2).Take(3)];
        var saturated = guests.Select(g => Saturation(g, saturation, step)).OfType<SaturatedGuest>()
            .OrderByDescending(g => g.Share).ThenByDescending(g => g.LongestSeconds).ToList();
        return new PeakSummary(step, total.Count > 0 ? top.Value : 0, total.Count > 0 ? top.Key : null, McpMetricsRules.Percentile(total.Values, 0.95),
            McpMetricsRules.Percentile(total.Values, 0.99), perNode, hours, days, saturated);
    }

    internal static Dictionary<long, double> Sum(IEnumerable<PeakGuest> guests)
    {
        var sum = new Dictionary<long, double>();
        foreach (var guest in guests)
        {
            foreach (var row in guest.Rows)
            {
                if (McpMetricsRules.Vcpu(row, guest.VCpus) is { } used)
                    sum[row.Time] = sum.GetValueOrDefault(row.Time) + used;
            }
        }

        return sum;
    }

    private static SaturatedGuest? Saturation(PeakGuest guest, double saturation, long? step)
    {
        var values = guest.Rows.Select(r => (r.Time, Used: McpMetricsRules.Vcpu(r, guest.VCpus))).Where(p => p.Used is not null).ToList();
        if (values.Count == 0 || guest.VCpus <= 0)
            return null;
        var hits = 0;
        var run = 0;
        var longest = 0;
        foreach (var (_, used) in values)
        {
            var full = used >= saturation * guest.VCpus;
            hits += full ? 1 : 0;
            run = full ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return hits == 0 ? null : new SaturatedGuest(guest.VmId, guest.Name, guest.Node, guest.VCpus, hits / (double)values.Count, longest * (step ?? 0));
    }

    // --- "Load and optimization" report: same series as get_peaks, presented differently ---

    /// <summary>Cell of the heat map: day, local hour, average and maximum of the points of the slot, date of the maximum (Unix), number of
    /// points.</summary>
    internal sealed record HeatCell(DayOfWeek Day, int Hour, double Average, double Max, long MaxAt, int Points);

    /// <summary>
    ///     Heat map: sum of the vCPUs used by the guests at each point (the series of the consolidation read, AVERAGE or MAX),
    ///     arranged by day of week and local hour; each cell is the average, over the period, of the points falling in it. The switch to
    ///     winter time puts two distinct points in the same local hour (the cell then counts twice as many).
    /// </summary>
    public static IReadOnlyList<HeatCell> Heatmap(IReadOnlyList<PeakGuest> guests, TimeZoneInfo zone) =>
    [
        .. Sum(guests).Select(p => (Time: p.Key, Local: Local(p.Key, zone), p.Value))
            .GroupBy(p => (p.Local.DayOfWeek, p.Local.Hour))
            .Select(g =>
            {
                var top = g.MaxBy(p => p.Value);
                return new HeatCell(g.Key.DayOfWeek, g.Key.Hour, g.Average(p => p.Value), top.Value, top.Time, g.Count());
            })
            .OrderBy(c => c.Day).ThenBy(c => c.Hour)
    ];

    /// <summary>Guest with saturated vCPUs: share of the points, number of episodes (consecutive points), cumulated duration and longest streak
    /// (seconds).</summary>
    internal sealed record GuestEpisodes(int VmId, string Name, string Node, int VCpus, double Share, int Episodes, long TotalSeconds, long LongestSeconds);

    /// <summary>
    ///     Episodes where a guest uses at least <paramref name="saturation" /> of its vCPUs: one episode = consecutive points at the threshold.
    ///     Null if the guest never gets there. Durations = number of points × step.
    /// </summary>
    public static GuestEpisodes? Episodes(PeakGuest guest, double saturation, long? step)
    {
        if (guest.VCpus <= 0)
            return null;
        int values = 0, hits = 0, episodes = 0, run = 0, longest = 0;
        long? previous = null;
        foreach (var row in guest.Rows)
        {
            // Hole in the RRD (point without value, or more than one and a half steps without a point): the current episode ends, it does not extend to the
            // other side.
            var gap = previous is { } before && step is > 0 && row.Time - before > step * 3 / 2;
            if (gap)
                run = 0;
            if (McpMetricsRules.Vcpu(row, guest.VCpus) is not { } used)
            {
                run = 0;
                continue;
            }

            previous = row.Time;
            values++;
            if (used >= saturation * guest.VCpus)
            {
                hits++;
                run++;
                episodes += run == 1 ? 1 : 0;
                longest = Math.Max(longest, run);
            }
            else
            {
                run = 0;
            }
        }

        return hits == 0 ? null : new GuestEpisodes(guest.VmId, guest.Name, guest.Node, guest.VCpus, hits / (double)values, episodes,
            hits * (step ?? 0), longest * (step ?? 0));
    }

    /// <summary>RAM of a guest: raw values of the RRD (bytes), peak / allocated.</summary>
    internal sealed record GuestMemory(PeakGuest Guest, long Allocated, double Average, double Peak, double? PeakRatio, long PeakAt = 0, int PointsAbove = 0,
        int Points = 0);

    /// <summary>
    ///     RAM of each guest (average and peak of the RRD's <c>mem</c> field, never corrected), from the highest peak / allocated to the lowest;
    ///     a guest with no known allocated RAM (neither in the inventory nor in the RRD) is ranked last. For each: the date of the peak and the
    ///     points strictly above <paramref name="abovePercent" /> % of the allocated, out of the total of points read.
    /// </summary>
    public static IReadOnlyList<GuestMemory> GuestMemories(IReadOnlyList<PeakGuest> guests, double abovePercent = 100) =>
    [
        .. guests.Select(g =>
            {
                var used = g.Rows.Select(r => r["mem"]).OfType<double>().ToList();
                if (used.Count == 0)
                    return null;
                var allocated = g.MemAllocated > 0 ? g.MemAllocated : (long)(g.Rows.Select(r => r["maxmem"]).LastOrDefault(v => v is not null) ?? 0);
                var peak = g.Rows.Where(r => r["mem"] is not null).MaxBy(r => r["mem"]!.Value)!;
                var above = allocated > 0 ? used.Count(v => v * 100 > allocated * abovePercent) : 0;
                return new GuestMemory(g, allocated, used.Average(), used.Max(), allocated > 0 ? used.Max() / allocated : null, peak.Time, above, used.Count);
            })
            .OfType<GuestMemory>()
            .OrderByDescending(m => m.PeakRatio ?? -1).ThenBy(m => m.Guest.Node, StringComparer.Ordinal).ThenBy(m => m.Guest.VmId)
    ];

    /// <summary>The guests whose peak exceeds the allocated by more than <paramref name="percent" /> % (105: peak / allocated > 1,05).</summary>
    public static IReadOnlyList<GuestMemory> AboveAllocated(IEnumerable<GuestMemory> memories, double percent) =>
        [.. memories.Where(m => m.PeakRatio is { } ratio && ratio * 100 > percent)];

    /// <summary>Average and peak of an RRD field ("some" pressure, load); null if no point carries it.</summary>
    public static (double Average, double Peak)? Stat(IReadOnlyList<RrdRow> rows, string field)
    {
        var values = rows.Select(r => r[field]).OfType<double>().ToList();
        return values.Count == 0 ? null : (values.Average(), values.Max());
    }

    /// <summary>Sum, at each point, of the cores used by the hosts of the scope (cluster); the peak cannot be deduced from the node peaks.</summary>
    public static Dictionary<long, double> HostSeries(IEnumerable<PeakNode> nodes)
    {
        var sum = new Dictionary<long, double>();
        foreach (var row in nodes.SelectMany(n => n.Rows))
        {
            if (McpMetricsRules.Vcpu(row) is { } cores)
                sum[row.Time] = sum.GetValueOrDefault(row.Time) + cores;
        }

        return sum;
    }

    /// <summary>Duration asked for by a Proxmox period, in seconds (0 if unknown).</summary>
    public static long RequestedSeconds(string timeframe) => timeframe switch
    {
        "hour" => 3600L,
        "day" => 86400L,
        "week" => 7 * 86400L,
        "month" => 30 * 86400L,
        "year" => 365 * 86400L,
        _ => 0L
    };

    /// <summary>Period actually covered (Unix seconds, null without a point) and whether it is shorter than the requested period.</summary>
    internal sealed record Coverage(long? From, long? To, long Seconds, bool Short);

    /// <summary>
    ///     Coverage of the nodes' RRD (failing that, the guests'): from the first to the last point. It is short when it misses more than
    ///     5 % of the requested period and more than two steps (a very recent RRD, a node that arrived lately).
    /// </summary>
    public static Coverage Cover(IReadOnlyList<PeakNode> nodes, IReadOnlyList<PeakGuest> guests, string timeframe, long? step)
    {
        var times = nodes.SelectMany(n => n.Rows).Select(r => r.Time).ToList();
        if (times.Count == 0)
            times = [.. guests.SelectMany(g => g.Rows).Select(r => r.Time)];
        if (times.Count == 0)
            return new Coverage(null, null, 0, false);
        var from = times.Min();
        var to = times.Max();
        var requested = RequestedSeconds(timeframe);
        var seconds = to - from;
        var tolerance = Math.Max(requested / 20, 2 * (step ?? 0));
        return new Coverage(from, to, seconds, requested > 0 && seconds + tolerance < requested);
    }

    /// <summary>Missing points of a series: those the step would lead one to expect between its first and last point, minus those read.</summary>
    public static int MissingPoints(IReadOnlyList<RrdRow> rows, long? step)
    {
        if (rows.Count < 2 || step is not > 0)
            return 0;
        var expected = (rows[^1].Time - rows[0].Time) / step.Value + 1;
        return (int)Math.Max(0, expected - rows.Count);
    }
}
