using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using static Entities.Localization.Text;
using static Wilco.Pages.Stats.StatsCards;

namespace Wilco.Pages.Stats;

/// <summary>Reading of a datacenter's charts: CPU and RAM cards (one curve per node), on a single time axis; an unreadable node named apart.</summary>
public sealed record ClusterRead(IReadOnlyList<StatsCard> Cards, StatsTimeline Timeline, IReadOnlyList<string> Unread, ErrorDetail? Error, string? Message);

/// <summary>
///     Cluster: Proxmox has no cluster history, the history of each node (rrddata) is read in parallel, one curve per node.
///     Shared by the stats panel of the datacenter tiles and by the datacenter stats page.
/// </summary>
public static class ClusterRrd
{
    public static async Task<ClusterRead> ReadAsync(IProxmoxApiClient api, string datacenterId, IReadOnlyList<string> nodes, string timeframe, CancellationToken ct)
    {
        if (nodes.Count == 0)
            return new ClusterRead([], StatsTimeline.Empty, [], null, T("pas de données"));
        var reads = await Task.WhenAll(nodes.Select(async node => (Node: node, Rrd: await api.GetNodeRrdAsync(datacenterId, node, timeframe, ct))));
        var read = reads.Where(r => r.Rrd is { Success: true, Data: not null }).ToList();
        List<string> unread = [.. reads.Where(r => !read.Contains(r)).Select(r => r.Node)];
        if (read.Count == 0)
            return new ClusterRead([], StatsTimeline.Empty, unread, reads.Select(r => r.Rrd.Error).FirstOrDefault(e => e is not null), null);

        var points = read.Select(r => StatsTimeline.Keep(r.Rrd.Data!, p => p.Time, timeframe)).ToList();
        var step = read.Select(r => LoadChart.Step([.. r.Rrd.Data!.Select(p => p.Time)])).FirstOrDefault(s => s is not null);
        List<StatsCard> cards = [];
        IReadOnlyList<DateTimeOffset> times = [];
        foreach (var ram in new[] { false, true })
        {
            var series = points
                .Select(p => (IReadOnlyList<(DateTimeOffset, double?)>)[.. p.Select(x => (x.Time, ram ? Ratio(x.MemUsed, x.MemTotal) : x.Cpu))])
                .ToList();
            var (merged, values) = StatsRules.MergeOnTime(series, step);
            times = merged;
            IReadOnlyList<StatsSeries> lines = [.. read.Select((r, i) => new StatsSeries(r.Node, values[i], i % 8))];
            cards.Add(new StatsCard(new StatsCardSlot(ram ? "ram" : "cpu", ram ? StatsSection.Memory : StatsSection.Cpu), ram ? "RAM" : "CPU", T("une courbe par nœud"),
                ram ? "bi-memory" : "bi-cpu", "", lines, 1, DisplayFormat.CompactPercent, DisplayFormat.CompactPercent));
        }

        return new ClusterRead(cards, StatsTimeline.Of(times, timeframe), unread, null, null);
    }

    /// <summary>Datacenter name in the page title: the one read, otherwise the one the datacenter page kept, never the identifier (a string of digits and letters).</summary>
    public static string DisplayName(string? read, string? remembered) => read ?? remembered ?? T("Datacenter");

    /// <summary>Names of the nodes of a datacenter, distinct and sorted (the caller's view: a limited account only sees its own).</summary>
    public static IReadOnlyList<string> NodeNames(IEnumerable<NodeSummary> nodes) => [.. nodes.Select(n => n.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
