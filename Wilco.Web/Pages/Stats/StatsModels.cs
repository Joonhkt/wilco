using Entities.Models;
using Entities.Services;

namespace Wilco.Pages.Stats;

/// <summary>A curve of a card: its name (legend, bubble, min/avg/max), its values in point order, its shade (0, 1, 2).</summary>
public sealed record StatsSeries(string Label, IReadOnlyList<double?> Values, int Tone = 0);

/// <summary>
///     A card of the stats page: metric, type, title, subtitle, icon, current value, curves on a same scale (0 to
///     <see cref="Top" />), format of the values and of the top of the scale.
/// </summary>
public sealed record StatsCard(
    StatsCardSlot Slot,
    string Title,
    string Subtitle,
    string Icon,
    string Current,
    IReadOnlyList<StatsSeries> Series,
    double Top,
    Func<double, string> Format,
    Func<double, string> AxisFormat)
{
    public string Metric => Slot.Metric;

    /// <summary>Big two-value figure ("↓ incoming ↑ outgoing"): it goes under the title; a single figure stays at the top right.</summary>
    public bool Paired { get; init; }

    /// <summary>
    ///     The card with the curve of rank <paramref name="index" /> first (area, legend, big figure): the "I/O wait" tile opens the CPU
    ///     card with I/O wait as the big figure, not the CPU. Unknown rank or 0: the card as is.
    /// </summary>
    public StatsCard Leading(int index)
    {
        if (index <= 0 || index >= Series.Count)
            return this;
        var lead = Series[index];
        IReadOnlyList<StatsSeries> series = [lead, .. Series.Where((_, i) => i != index)];
        var now = lead.Values.LastOrDefault(v => v is not null);
        return this with { Series = series, Current = now is { } value ? StatsRules.Headline("io", value) : "—" };
    }
}

/// <summary>Time axis common to the cards: points cut to the period, abscissas, graduations (start, middle, now) and average step.</summary>
public sealed record StatsTimeline(IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<double> Xs, IReadOnlyList<string> Ticks, TimeSpan? Step)
{
    /// <summary>Width of the <see cref="StatsChart" /> plot.</summary>
    public const double Width = 300;

    public static readonly StatsTimeline Empty = new([], [], [], null);

    /// <summary>Points kept: Proxmox returns a bit more than the period, cut to its duration from the last point.</summary>
    public static IReadOnlyList<T> Keep<T>(IReadOnlyList<T> points, Func<T, DateTimeOffset> time, string timeframe)
    {
        if (points.Count == 0)
            return points;
        var since = time(points[^1]) - LoadChart.Window(timeframe);
        return [.. points.Where(p => time(p) >= since)];
    }

    public static StatsTimeline Of(IReadOnlyList<DateTimeOffset> times, string timeframe)
    {
        var xs = LoadChart.Positions(times, LoadChart.Window(timeframe), Width);
        var now = Entities.Localization.Text.T("maintenant");
        var ticks = StatsRules.AxisTicks(times, timeframe, now);
        return new StatsTimeline(times, xs, ticks, LoadChart.Step(times));
    }
}

/// <summary>Object of a stats panel: a host, a VM or the cluster of a datacenter.</summary>
public enum StatsSlideKind
{
    Node,
    Guest,
    Cluster
}

/// <summary>
///     Clicked tile of a page: object, datacenter, displayed name, metric (key of the stats page) and period of the block. Host:
///     <see cref="Node" /> and <see cref="Threads" />; VM: <see cref="VmId" /> and <see cref="Guest" />; cluster: <see cref="Nodes" /> (online nodes).
/// </summary>
public sealed record StatsSlideRequest(StatsSlideKind Kind, string DatacenterId, string Name, string Metric, string Timeframe = StatsRules.DefaultTimeframe)
{
    public string? Node { get; init; }
    public int Threads { get; init; }
    public int VmId { get; init; }
    public GuestSummary? Guest { get; init; }
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>Rank of the curve the tile puts first in the card (<see cref="StatsRules.LeadSeries" />).</summary>
    public int Lead { get; init; }

    /// <summary>
    ///     Stats page of the object on the metric and period (<paramref name="solo" />: the dedicated page of this single metric);
    ///     <paramref name="metric" />: the metric of the card actually shown (fallback card), otherwise that of the tile.
    /// </summary>
    public string? PageHref(string timeframe, bool solo = false, string? metric = null) => Kind switch
    {
        StatsSlideKind.Node => AppLinks.NodeStats(DatacenterId, Node ?? Name, metric ?? Metric, timeframe, solo),
        StatsSlideKind.Guest => AppLinks.GuestStats(DatacenterId, VmId, metric ?? Metric, timeframe, solo),
        _ => AppLinks.ClusterStats(DatacenterId, metric ?? Metric, timeframe, solo)
    };
}

/// <summary>
///     Stats panel of a whole page (VM page, host page, datacenter page), cascaded to the tiles: the page creates the host,
///     places <see cref="StatsSlide" /> which registers with it; <see cref="Embedded" /> (page in the side-by-side view): no panel, the tile leads to the page.
/// </summary>
public sealed class StatsSlideHost(bool embedded = false)
{
    public bool Embedded { get; } = embedded;

    internal Func<StatsSlideRequest, Task>? Opener { get; set; }

    public bool CanOpen => Opener is not null;

    public Task OpenAsync(StatsSlideRequest request) => Opener?.Invoke(request) ?? Task.CompletedTask;
}
