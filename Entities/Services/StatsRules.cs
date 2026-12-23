namespace Entities.Services;

/// <summary>Type title of the stats page: CPU, Memory, Disk, Network.</summary>
public enum StatsSection
{
    Cpu,
    Memory,
    Disk,
    Network
}

/// <summary>Layout of the large chart, like the Inventory: full page, side by side, panel over the grid.</summary>
public enum StatsLayout
{
    Full,
    SideBySide,
    Panel
}

/// <summary>What a click on a page tile does: the right-hand panel on a full page, the stats page in side-by-side view.</summary>
public enum StatsTileOpening
{
    Slide,
    Page,
    Nothing
}

/// <summary>A card of the stats page: its metric (key of the "?m=" address) and its type title.</summary>
public sealed record StatsCardSlot(string Metric, StatsSection Section);

/// <summary>Minimum, average and maximum of the values read from a curve over the period.</summary>
public sealed record StatsSummary(double Min, double Average, double Max);

/// <summary>
///     Stats page of a host or a VM (pure core, tested): cards shown and their order (pressures only if Proxmox VE 9 gives them),
///     min/avg/max, reading of the address ("?m=cpu&amp;t=week") and layout remembered by the browser.
/// </summary>
public static class StatsRules
{
    /// <summary>Proxmox periods (rrddata), in the order of the buttons.</summary>
    public static readonly IReadOnlyList<string> Timeframes = ["hour", "day", "week", "month", "year"];

    /// <summary>Default period: 24 h, like the Load block of the page.</summary>
    public const string DefaultTimeframe = "day";

    /// <summary>Browser key that remembers the layout (same storage as "inventory-view").</summary>
    public const string LayoutPreference = "stats-view";

    /// <summary>Cards of a host, sorted by type; a missing pressure (Proxmox VE 8) removes its card.</summary>
    public static IReadOnlyList<StatsCardSlot> HostCards(bool cpuPressure, bool memoryPressure, bool ioPressure)
    {
        List<StatsCardSlot> cards = [new("cpu", StatsSection.Cpu), new("load", StatsSection.Cpu)];
        if (cpuPressure)
            cards.Add(new StatsCardSlot("cpu-pressure", StatsSection.Cpu));
        cards.Add(new StatsCardSlot("ram", StatsSection.Memory));
        cards.Add(new StatsCardSlot("swap", StatsSection.Memory));
        if (memoryPressure)
            cards.Add(new StatsCardSlot("memory-pressure", StatsSection.Memory));
        cards.Add(new StatsCardSlot("root", StatsSection.Disk));
        if (ioPressure)
            cards.Add(new StatsCardSlot("io-pressure", StatsSection.Disk));
        cards.Add(new StatsCardSlot("net", StatsSection.Network));
        return cards;
    }

    /// <summary>Cards of a VM: everything Proxmox gives per VM; the CPU pressure only if it is read (VE 9, running VM).</summary>
    public static IReadOnlyList<StatsCardSlot> GuestCards(bool cpuPressure)
    {
        List<StatsCardSlot> cards = [new("cpu", StatsSection.Cpu)];
        if (cpuPressure)
            cards.Add(new StatsCardSlot("cpu-pressure", StatsSection.Cpu));
        cards.Add(new StatsCardSlot("ram", StatsSection.Memory));
        cards.Add(new StatsCardSlot("disk", StatsSection.Disk));
        cards.Add(new StatsCardSlot("net", StatsSection.Network));
        return cards;
    }

    /// <summary>Types in page order, each only if it has a card.</summary>
    public static IReadOnlyList<StatsSection> Sections(IReadOnlyList<StatsCardSlot> cards) =>
        [.. cards.Select(c => c.Section).Distinct().Order()];

    /// <summary>At least one value read: a pressure with no value at all over the period is not provided by the node.</summary>
    public static bool HasValues(IEnumerable<double?> values) => values.Any(v => v is not null && !double.IsNaN(v.Value));

    /// <summary>
    ///     The page of the object (node, VM) is read again with the period: never read, or offline / stopped (it may have changed since,
    ///     its "offline" message must not stay once the object is back).
    /// </summary>
    public static bool MustReadDetail(bool hasDetail, bool up) => !hasDetail || !up;

    /// <summary>Min, average and max of the values read (gaps ignored); null without any value.</summary>
    public static StatsSummary? Summary(IEnumerable<double?> values)
    {
        var read = values.OfType<double>().Where(v => !double.IsNaN(v)).ToList();
        return read.Count == 0 ? null : new StatsSummary(read.Min(), read.Average(), read.Max());
    }

    /// <summary>Period of the address ("?t="); unknown or missing: 24 h.</summary>
    public static string Timeframe(string? value) =>
        value is not null && Timeframes.Contains(value.ToLowerInvariant()) ? value.ToLowerInvariant() : DefaultTimeframe;

    /// <summary>Metric of the address ("?m=") if the page shows it, otherwise null (no card highlighted).</summary>
    public static string? Metric(string? value, IReadOnlyList<StatsCardSlot> cards) =>
        value is null ? null : cards.FirstOrDefault(c => string.Equals(c.Metric, value, StringComparison.OrdinalIgnoreCase))?.Metric;

    /// <summary>
    ///     Address of the stats page under that of the object page, with the metric and the period (24 h omitted); <paramref name="solo" />: the
    ///     page dedicated to this single metric ("?seule=1", ignored without a metric).
    /// </summary>
    public static string Link(string sheetPath, string? metric = null, string? timeframe = null, bool solo = false)
    {
        List<string> query = [];
        if (!string.IsNullOrEmpty(metric))
            query.Add($"m={Uri.EscapeDataString(metric)}");
        if (timeframe is not null && Timeframe(timeframe) is var t && t != DefaultTimeframe)
            query.Add($"t={t}");
        if (solo && !string.IsNullOrEmpty(metric))
            query.Add($"{SoloParameter}=1");
        return $"{sheetPath}/stats" + (query.Count == 0 ? "" : "?" + string.Join('&', query));
    }

    /// <summary>Top of the scale of a non-% curve: 1, 2 or 5 × 10ⁿ just above the maximum (0 or nothing: 1).</summary>
    public static double NiceTop(double max)
    {
        if (double.IsNaN(max) || max <= 0)
            return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(max)));
        foreach (var step in new[] { 1d, 2d, 5d, 10d })
        {
            if (step * power >= max)
                return step * power;
        }

        return 10 * power;
    }

    /// <summary>
    ///     Top of the scale of a throughput (bytes per second): 1, 2 or 5 × 10ⁿ in the displayed unit (B, KB, MB… in steps of 1024), so that the top
    ///     and the middle of the axis fall on round values ("2 MB/s" and "1 MB/s", never "1.9 MB/s" and "976.6 KB/s"); beyond 500, the next unit.
    /// </summary>
    public static double NiceRateTop(double max)
    {
        if (!double.IsFinite(max) || max <= 0)
            return 1;
        var unit = 1d;
        while (max >= unit * 1024)
            unit *= 1024;
        var top = NiceTop(max / unit);
        return (top > 500 ? 1024 : top) * unit;
    }

    /// <summary>Remembered layout ("full", "split", "panel"); unknown: full page.</summary>
    public static StatsLayout Layout(string? preference) => preference switch
    {
        "split" => StatsLayout.SideBySide,
        "panel" => StatsLayout.Panel,
        _ => StatsLayout.Full
    };

    /// <summary>Value remembered by the browser for a layout.</summary>
    public static string Preference(StatsLayout layout) => layout switch
    {
        StatsLayout.SideBySide => "split",
        StatsLayout.Panel => "panel",
        _ => "full"
    };

    /// <summary>Rank of the curve of the card that the clicked tile puts first: I/O wait is the second curve of the CPU card.</summary>
    public static int LeadSeries(string tile) => tile == "io" ? 1 : 0;

    /// <summary>
    ///     Card shown for the requested metric: that one, otherwise (no I/O pressure on a Proxmox VE 8 node) the system disk for I/O;
    ///     never the first card at random. Null if none.
    /// </summary>
    public static string? CardFor(string metric, IEnumerable<string> available)
    {
        var metrics = available.ToList();
        if (metrics.Contains(metric))
            return metric;
        return metric == "io-pressure" && metrics.Contains("root") ? "root" : null;
    }

    /// <summary>
    ///     Big number of a card, with the rounding rule of the tile that opened it: CPU and RAM (disks of the page) as a whole
    ///     percentage, the other metrics (I/O wait, pressures, swap, disk) as a short percentage.
    /// </summary>
    public static string Headline(string metric, double fraction) =>
        metric is "cpu" or "ram" ? UsageTileMath.Text(fraction, null) : DisplayFormat.CompactPercent(fraction);

    /// <summary>
    ///     Time axis ticks: start, middle and end of the period (not of the first point: a shorter history keeps the axis true).
    ///     1 h: the time; 24 h: the day and time ("Mon 14:05") to know when we are talking about; week and month: day and month ("09/11"); one
    ///     year: with the year ("09/11/25"), otherwise both ends look the same.
    /// </summary>
    public static string[] AxisTicks(IReadOnlyList<DateTimeOffset> times, string timeframe, string nowLabel)
    {
        ArgumentNullException.ThrowIfNull(times);
        if (times.Count < 2)
            return ["", "", nowLabel];
        var window = LoadChart.Window(timeframe);
        var end = times[^1];
        Func<DateTimeOffset, string> format = timeframe switch
        {
            "hour" => DisplayFormat.Time,
            "day" => DisplayFormat.DayTime,
            "year" => DisplayFormat.ShortDateYear,
            _ => DisplayFormat.ShortDate
        };
        return [format(end - window), format(end - window / 2), nowLabel];
    }

    /// <summary>Address parameter of the page dedicated to a metric ("?m=cpu&amp;seule=1").</summary>
    public const string SoloParameter = "seule";

    /// <summary>The page shows only the metric of "?m=": only with "seule=1".</summary>
    public static bool IsSolo(string? value) => value == "1";

    /// <summary>Address of the page dedicated to <paramref name="metric" />: metric and "seule=1" set, large view ("c", "v") removed; the period
    /// is kept.</summary>
    public static IReadOnlyDictionary<string, object?> SoloQuery(string metric) =>
        new Dictionary<string, object?> { ["m"] = metric, [SoloParameter] = "1", ["c"] = null, ["v"] = null };

    /// <summary>Back to the full dashboard from the dedicated page: no more metric nor "seule", the period is kept.</summary>
    public static IReadOnlyDictionary<string, object?> BoardQuery(string? highlight) =>
        new Dictionary<string, object?> { ["m"] = highlight, [SoloParameter] = null, ["c"] = null, ["v"] = null };

    /// <summary>
    ///     Point of <paramref name="times" /> (sorted) closest to <paramref name="at" />; at equal distance the oldest; -1 without points.
    ///     Used for synchronized hover: each chart finds its point for the time hovered in another one.
    /// </summary>
    public static int NearestIndex(IReadOnlyList<DateTimeOffset> times, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(times);
        if (times.Count == 0)
            return -1;
        int low = 0, high = times.Count - 1;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (times[mid] < at)
                low = mid + 1;
            else
                high = mid;
        }

        // low = first point >= at: the closest is that one or the one before it.
        return low > 0 && at - times[low - 1] <= times[low] - at ? low - 1 : low;
    }

    /// <summary>Address of the large view: "?c=" the open card and "?v=" the layout (values remembered by the browser); without a card, neither.</summary>
    public static IReadOnlyDictionary<string, object?> BigQuery(string? card, StatsLayout layout) =>
        new Dictionary<string, object?> { ["c"] = card, ["v"] = card is null ? null : Preference(layout) };

    /// <summary>Layout of the address ("?v="); missing or unknown: null (the layout remembered by the browser applies).</summary>
    public static StatsLayout? LayoutFromQuery(string? value) => value switch
    {
        "full" => StatsLayout.Full,
        "split" => StatsLayout.SideBySide,
        "panel" => StatsLayout.Panel,
        _ => null
    };

    /// <summary>
    ///     Enlarged card: that of the address if the page shows it; otherwise, in side-by-side view (which always shows a card on the right), the
    ///     highlighted card or the first one; otherwise none.
    /// </summary>
    public static string? BigCard(string? fromQuery, string? highlight, StatsLayout layout, IReadOnlyList<StatsCardSlot> cards) =>
        Metric(fromQuery, cards) ?? (layout == StatsLayout.SideBySide ? Metric(highlight, cards) ?? (cards.Count > 0 ? cards[0].Metric : null) : null);

    /// <summary>Metric of the stats page opened by a page tile: I/O wait is on the CPU card, the rest keeps its key.</summary>
    public static string TileMetric(string tile) => tile switch
    {
        "io" => "cpu",
        "iops" => "io-pressure",
        "memory" => "ram",
        "network" => "net",
        _ => tile
    };

    /// <summary>
    ///     Click on a tile: right-hand panel if the page carries one and the object page is not in the side-by-side view; otherwise the stats page
    ///     (the host, the VM and the datacenter have one).
    /// </summary>
    public static StatsTileOpening TileOpening(bool hasSlide, bool embedded, bool hasPage) =>
        hasSlide && !embedded ? StatsTileOpening.Slide : hasPage ? StatsTileOpening.Page : StatsTileOpening.Nothing;

    /// <summary>
    ///     Cluster curves (one per node, Proxmox has no cluster history) laid on a single time axis: instants gathered and sorted,
    ///     brought back to the step (rrd instants shifted by a few seconds from one node to another); a node without a point at an instant has a gap there.
    /// </summary>
    public static (IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<IReadOnlyList<double?>> Values) MergeOnTime(
        IReadOnlyList<IReadOnlyList<(DateTimeOffset Time, double? Value)>> series, TimeSpan? step = null)
    {
        var ticks = step is { Ticks: > 0 } s ? s.Ticks : 0;
        DateTimeOffset Snap(DateTimeOffset time) => ticks == 0 ? time : new DateTimeOffset(time.UtcTicks - time.UtcTicks % ticks, TimeSpan.Zero);
        var maps = series.Select(points =>
        {
            var map = new Dictionary<DateTimeOffset, double?>();
            foreach (var (time, value) in points)
                map[Snap(time)] = value ?? (map.TryGetValue(Snap(time), out var kept) ? kept : null);
            return map;
        }).ToList();
        List<DateTimeOffset> times = [.. maps.SelectMany(m => m.Keys).Distinct().Order()];
        List<IReadOnlyList<double?>> values = [.. maps.Select(m => (IReadOnlyList<double?>)[.. times.Select(t => m.TryGetValue(t, out var v) ? v : null)])];
        return (times, values);
    }
}
