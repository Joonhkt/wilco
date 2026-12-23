using System.Text.RegularExpressions;
using Entities.Models;
using Wilco.Api.Mcp;

namespace Wilco.Api.Services;

/// <summary>VM groups by name pattern (setting): <c>*</c> for any characters, <c>?</c> for a single one, case-insensitive.</summary>
internal sealed class LoadVmGroups(string dev, string ci)
{
    private readonly IReadOnlyList<Regex> _Dev = Parse(dev);
    private readonly IReadOnlyList<Regex> _Ci = Parse(ci);

    public LoadVmGroup Of(string name) => _Dev.Any(r => r.IsMatch(name)) ? LoadVmGroup.Dev : _Ci.Any(r => r.IsMatch(name)) ? LoadVmGroup.Ci : LoadVmGroup.Other;

    /// <summary>Patterns separated by commas, semicolons or spaces; empty: none.</summary>
    internal static IReadOnlyList<Regex> Parse(string patterns) =>
    [
        .. patterns.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => new Regex(
            "^" + Regex.Escape(p).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
    ];
}

/// <summary>Capacity on the VM side (pure core): CPU breakdown by group, simultaneous builds, saturated VMs.</summary>
internal static class LoadCapacityVmRules
{
    private const int TopVms = 5;

    /// <summary>Cores used by group at each step (stacked area) and, per host, the 5 hungriest VMs on average.</summary>
    public static LoadCpuSplitDto Split(IReadOnlyList<PeakNode> nodes, IReadOnlyList<PeakGuest> guests, IReadOnlyDictionary<string, NodeHardwareSpecs?> specs,
        LoadVmGroups groups, LoadTraceDto trace)
    {
        var series = new SortedDictionary<long, (double Dev, double Ci, double Other)>();
        foreach (var guest in guests)
        {
            var group = groups.Of(guest.Name);
            foreach (var row in guest.Rows)
            {
                if (McpMetricsRules.Vcpu(row, guest.VCpus) is not { } used)
                    continue;
                var s = series.GetValueOrDefault(row.Time);
                series[row.Time] = group switch
                {
                    LoadVmGroup.Dev => (s.Dev + used, s.Ci, s.Other),
                    LoadVmGroup.Ci => (s.Dev, s.Ci + used, s.Other),
                    _ => (s.Dev, s.Ci, s.Other + used)
                };
            }
        }

        var hosts = nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => Host(n, guests, specs, groups)).ToList();
        var cores = hosts.Select(h => h.Cores).ToList();
        return new LoadCpuSplitDto
        {
            Series = [.. series.Select(p => new LoadSplitPointDto { Time = DateTimeOffset.FromUnixTimeSeconds(p.Key), Dev = p.Value.Dev, Ci = p.Value.Ci, Other = p.Value.Other })],
            Cores = cores.Count > 0 && cores.All(c => c is not null) ? cores.Sum() : null, Threads = hosts.Sum(h => h.Threads ?? 0), Hosts = hosts, Trace = trace
        };
    }

    private static LoadSplitHostDto Host(PeakNode node, IReadOnlyList<PeakGuest> guests, IReadOnlyDictionary<string, NodeHardwareSpecs?> specs, LoadVmGroups groups)
    {
        var averages = guests.Where(g => g.Node == node.Name)
            .Select(g => (Guest: g, Values: g.Rows.Select(r => McpMetricsRules.Vcpu(r, g.VCpus)).OfType<double>().ToList()))
            .Where(g => g.Values.Count > 0).Select(g => (g.Guest, Average: g.Values.Average()))
            .OrderByDescending(g => g.Average).ThenBy(g => g.Guest.VmId).ToList();
        var threads = node.Rows.Select(r => r["maxcpu"]).LastOrDefault(v => v is not null);
        var cores = LoadCapacityRules.PhysicalCores(specs.GetValueOrDefault(node.Name));
        var running = guests.Where(g => g.Node == node.Name && g.Running).Sum(g => g.VCpus);
        return new LoadSplitHostDto
        {
            Node = node.Name, Cores = cores, Threads = threads, VcpuRunning = running, RatioThreads = threads is > 0 ? running / threads.Value : null,
            RatioCores = cores is > 0 ? running / cores.Value : null,
            Top = [.. averages.Take(TopVms).Select(g => new LoadSplitVmDto { VmId = g.Guest.VmId, Name = g.Guest.Name, Group = groups.Of(g.Guest.Name), AverageCores = g.Average })],
            OtherCores = averages.Skip(TopVms).Sum(g => g.Average)
        };
    }

    /// <summary>
    ///     Simultaneous builds: at each step, number of VMs of the dev group above the threshold of used vCPUs; histogram (duration per
    ///     number of builds) and hour × day heat map in local time.
    /// </summary>
    public static LoadBuildsDto Builds(IReadOnlyList<PeakGuest> guests, LoadVmGroups groups, LoadCapacityThresholds t, long? step, TimeZoneInfo zone, LoadTraceDto trace)
    {
        var counts = new SortedDictionary<long, int>();
        foreach (var guest in guests.Where(g => groups.Of(g.Name) == LoadVmGroup.Dev))
        {
            foreach (var row in guest.Rows)
            {
                if (McpMetricsRules.Vcpu(row, guest.VCpus) is not { } used)
                    continue;
                counts[row.Time] = counts.GetValueOrDefault(row.Time) + (used > t.BuildVcpu ? 1 : 0);
            }
        }

        return new LoadBuildsDto
        {
            HasDevGroup = !string.IsNullOrWhiteSpace(t.DevPatterns), Peak = counts.Count > 0 ? counts.Values.Max() : 0,
            Histogram = [.. counts.GroupBy(c => c.Value).OrderBy(g => g.Key).Select(g => new LoadBuildBarDto { Builds = g.Key, Seconds = step is { } s ? g.Count() * s : null })],
            Heat =
            [
                .. counts.Select(c => (Local: LoadAnalysisRules.Local(c.Key, zone), Count: c.Value)).GroupBy(c => (c.Local.DayOfWeek, c.Local.Hour))
                    .OrderBy(g => g.Key.DayOfWeek).ThenBy(g => g.Key.Hour)
                    .Select(g => new LoadBuildCellDto { Day = (int)g.Key.DayOfWeek, Hour = g.Key.Hour, Average = g.Average(c => c.Count), Max = g.Max(c => c.Count) })
            ],
            Trace = trace
        };
    }

    /// <summary>
    ///     Saturated VMs (used / allocated): likely anomaly if the anomaly threshold is held continuously longer than the configured duration;
    ///     undersized if the hours at the threshold, brought back to a month, exceed the configured duration; capped in bursts if it hits the
    ///     ceiling without a high average. One category per VM, in this order.
    /// </summary>
    public static IReadOnlyList<LoadSaturatedVmDto> Saturated(IReadOnlyList<PeakGuest> guests, LoadVmGroups groups, LoadCapacityThresholds t, long? step) =>
    [
        .. guests.Select(g => Saturation(g, groups, t, step)).OfType<LoadSaturatedVmDto>().OrderBy(v => v.Category).ThenByDescending(v => v.BusyHoursPerMonth)
            .ThenByDescending(v => v.LongestFullSeconds).ThenByDescending(v => v.CeilingSeconds).ThenBy(v => v.VmId)
    ];

    internal static LoadSaturatedVmDto? Saturation(PeakGuest guest, LoadVmGroups groups, LoadCapacityThresholds t, long? step)
    {
        if (guest.VCpus <= 0)
            return null;
        var points = guest.Rows.OrderBy(r => r.Time).Select(r => (r.Time, Used: McpMetricsRules.Vcpu(r, guest.VCpus))).Where(p => p.Used is not null)
            .Select(p => (p.Time, Percent: p.Used!.Value / guest.VCpus * 100)).ToList();
        if (points.Count == 0)
            return null;
        var stepSeconds = step ?? 0;
        var busy = points.Count(p => p.Percent >= t.UndersizedPercent) * stepSeconds;
        var ceiling = points.Count(p => p.Percent >= t.BurstPercent) * stepSeconds;
        var run = 0;
        var longest = 0;
        foreach (var (_, percent) in points)
        {
            run = percent >= t.AnomalyPercent ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var span = points[^1].Time - points[0].Time + stepSeconds;
        // Brought back to a 30-day month; a shorter period is not extrapolated (a busy day does not make 30 busy days).
        var perMonth = busy / 3600d * LoadCapacityRules.MonthSeconds / Math.Max(span, LoadCapacityRules.MonthSeconds);
        var average = points.Average(p => p.Percent);
        var longestSeconds = longest * stepSeconds;
        LoadSaturation? category = longestSeconds > t.AnomalyHours * 3600L ? LoadSaturation.Anomaly
            : perMonth > t.UndersizedHours ? LoadSaturation.Undersized
            : ceiling > 0 && average < t.UndersizedPercent ? LoadSaturation.Burst
            : null;
        return category is not { } c
            ? null
            : new LoadSaturatedVmDto
            {
                VmId = guest.VmId, Name = guest.Name, Node = guest.Node, Group = groups.Of(guest.Name), VCpus = guest.VCpus, Category = c, AveragePercent = average,
                PeakPercent = points.Max(p => p.Percent), BusySeconds = busy, BusyHoursPerMonth = perMonth, LongestFullSeconds = longestSeconds, CeilingSeconds = ceiling
            };
    }
}
