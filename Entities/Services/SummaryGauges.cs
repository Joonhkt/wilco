using Entities.Models;

namespace Entities.Services;

/// <summary>Resource that the "one number, one chart, one table" form of the Gauges widget can highlight.</summary>
public enum SummaryResource
{
    Cpu,
    Ram,
    Storage
}

/// <summary>Load of a resource read: fraction 0..1 and maximum of the period (null if the history is not read).</summary>
public sealed record ResourceLoad(SummaryResource Resource, double Fraction, double? Peak);

/// <summary>History of a node (Proxmox "day" points) and its cores, which weigh its share of the total CPU.</summary>
public sealed record SummaryNodeHistory(int Cores, IReadOnlyList<NodeRrdPointDto> Points);

/// <summary>CPU and RAM of all the nodes over the period, point by point (fractions 0..1).</summary>
public sealed record LoadSeries(IReadOnlyList<TrendPoint> Cpu, IReadOnlyList<TrendPoint> Ram)
{
    public bool IsEmpty => Cpu.Count == 0 && Ram.Count == 0;
}

/// <summary>Computations of the "one number, one chart, one table" form of the Gauges widget (pure core).</summary>
public static class SummaryGauges
{
    /// <summary>Step of the series: one point per quarter of an hour, like the CPU of the nodes.</summary>
    private const int BucketMinutes = 15;

    /// <summary>
    ///     The most loaded resource (the big number); on a tie, the first of the list (CPU, RAM, storage); null without any
    ///     load read.
    /// </summary>
    public static ResourceLoad? MostLoaded(IEnumerable<ResourceLoad> loads)
    {
        ArgumentNullException.ThrowIfNull(loads);
        ResourceLoad? best = null;
        foreach (var load in loads)
        {
            if (best is null || load.Fraction > best.Fraction)
                best = load;
        }
        return best;
    }

    /// <summary>
    ///     CPU (average of the nodes weighted by their cores) and RAM (total used over total size) over the <paramref name="hours" /> hours
    ///     ending at <paramref name="now" />, one point per quarter of an hour; a node without a measurement over a quarter of an hour does not count in it.
    /// </summary>
    public static LoadSeries Series(IEnumerable<SummaryNodeHistory> nodes, DateTimeOffset now, int hours = 24)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var start = now.AddHours(-hours);
        var cpu = new SortedDictionary<long, (double Weighted, double Weight, DateTimeOffset Time)>();
        var ram = new SortedDictionary<long, (double Used, double Total, DateTimeOffset Time)>();
        foreach (var node in nodes)
        {
            var weight = Math.Max(1, node.Cores);
            var inWindow = node.Points.Where(p => p.Time > start && p.Time <= now)
                .GroupBy(p => (long)((p.Time - start).TotalMinutes / BucketMinutes));
            foreach (var bucket in inWindow)
            {
                var time = bucket.Max(p => p.Time);
                var cpuPoints = bucket.Where(p => p.Cpu is not null).ToList();
                if (cpuPoints.Count > 0)
                {
                    var value = Math.Clamp(cpuPoints.Average(p => p.Cpu!.Value), 0, 1);
                    var (weighted, total, seen) = cpu.GetValueOrDefault(bucket.Key);
                    cpu[bucket.Key] = (weighted + value * weight, total + weight, seen > time ? seen : time);
                }
                var ramPoints = bucket.Where(p => p is { MemUsed: not null, MemTotal: > 0 }).ToList();
                if (ramPoints.Count > 0)
                {
                    var (used, total, seen) = ram.GetValueOrDefault(bucket.Key);
                    ram[bucket.Key] = (used + ramPoints.Average(p => p.MemUsed!.Value), total + ramPoints.Average(p => p.MemTotal!.Value),
                        seen > time ? seen : time);
                }
            }
        }
        return new LoadSeries(
            cpu.Values.Select(c => new TrendPoint(c.Time, Math.Clamp(c.Weighted / c.Weight, 0, 1))).ToList(),
            ram.Values.Select(r => new TrendPoint(r.Time, Math.Clamp(r.Used / r.Total, 0, 1))).ToList());
    }

    /// <summary>
    ///     Y positions of the names at the end of the curves, spaced by at least <paramref name="minGap" /> (two close curves do not overlap their
    ///     names); the highest keeps its place, the following ones move down. Same order as <paramref name="ys" />.
    /// </summary>
    public static IReadOnlyList<double> SpreadLabels(IReadOnlyList<double> ys, double minGap)
    {
        ArgumentNullException.ThrowIfNull(ys);
        var result = ys.ToArray();
        var order = Enumerable.Range(0, ys.Count).OrderBy(i => ys[i]).ToList();
        for (var k = 1; k < order.Count; k++)
        {
            var previous = result[order[k - 1]];
            if (result[order[k]] - previous < minGap)
                result[order[k]] = previous + minGap;
        }
        return result;
    }
}
