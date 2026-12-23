using System.Globalization;
using System.Text;
using System.Text.Json;
using Entities.Resources;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp;

/// <summary>Point of a Proxmox history (rrddata): its numeric fields as Proxmox gives them (numbers sometimes as text).</summary>
internal sealed record RrdRow(long Time, IReadOnlyDictionary<string, double> Values)
{
    public double? this[string name] => Values.TryGetValue(name, out var value) ? value : null;
}

/// <summary>What a history shows: a VM or an LXC, a node, a storage.</summary>
internal enum HistoryKind
{
    Guest,
    Node,
    Storage
}

/// <summary>
///     Histories and summaries of the MCP measurement tools (pure core): tolerant reading of the rrddata of Proxmox VE 8 and 9 (PVE 9
///     pressure* and arcsize fields when present), compact response (timestamp, values) with the actual step, CPU in vCPU.
/// </summary>
internal static class McpMetricsRules
{
    public const string TimeframeHelp = "Period: 'hour', 'day', 'week', 'month' or 'year' (Proxmox keeps about 70 points each).";
    public const string CfHelp = "Consolidation: 'AVERAGE' or 'MAX' (the peak within each step).";
    private const double Gib = 1024d * 1024 * 1024;

    private static readonly string[] _Pressures =
        ["pressurecpusome", "pressurecpufull", "pressureiosome", "pressureiofull", "pressurememorysome", "pressurememoryfull"];

    /// <summary>Capacity fields: a point that only has them (node or VM stopped at that moment) is discarded.</summary>
    private static readonly HashSet<string> _Capacity = new(["maxcpu", "maxmem", "memtotal", "swaptotal", "roottotal", "total", "maxdisk"], StringComparer.Ordinal);

    /// <summary>Points of an rrddata response, in time order; non-numeric fields ignored.</summary>
    public static IReadOnlyList<RrdRow> Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Array)
            return [];
        var rows = new List<RrdRow>();
        foreach (var point in data.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object))
        {
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var property in point.EnumerateObject())
            {
                if (Number(property.Value) is { } value && double.IsFinite(value))
                    values[property.Name] = value;
            }

            if (values.Remove("time", out var time) && values.Keys.Any(k => !_Capacity.Contains(k)))
                rows.Add(new RrdRow((long)time, values));
        }

        return [.. rows.OrderBy(r => r.Time)];
    }

    /// <summary>Actual step of the points (median gap, in seconds); null under two points.</summary>
    public static long? Step(IReadOnlyList<RrdRow> rows)
    {
        if (rows.Count < 2)
            return null;
        var gaps = rows.Zip(rows.Skip(1), (a, b) => b.Time - a.Time).Where(g => g > 0).Order().ToList();
        return gaps.Count == 0 ? null : gaps[gaps.Count / 2];
    }

    /// <summary>vCPUs used at this point: cpu (fraction) × maxcpu (vCPUs of a guest, cores of a node).</summary>
    public static double? Vcpu(RrdRow row, double? fallbackCpus = null) =>
        row["cpu"] is { } cpu && (row["maxcpu"] ?? fallbackCpus) is { } cpus ? cpu * cpus : null;

    /// <summary>
    ///     Compact history: a header line (target, period, actual step, capacity), the columns, then one line per point
    ///     ("2026-10-26T01:00Z 1.25 3.1 …", "-" for a missing value).
    /// </summary>
    public static string History(string label, HistoryKind kind, string timeframe, string cf, IReadOnlyList<RrdRow> rows)
    {
        var columns = Columns(kind, rows);
        var last = rows.Count > 0 ? rows[^1] : null;
        var facts = kind switch
        {
            HistoryKind.Guest => $" · vcpus {Num(last?["maxcpu"])} · mem_max_gib {Num(last?["maxmem"] / Gib)}",
            HistoryKind.Node => $" · cores {Num(last?["maxcpu"])} · mem_total_gib {Num(last?["memtotal"] / Gib)}",
            _ => ""
        };
        var text = new StringBuilder();
        text.Append(string.Format(CultureInfo.InvariantCulture, Messages.Mcp_Hist_Head, label, timeframe, cf, Num(Step(rows)), rows.Count, facts)).Append('\n');
        text.Append("time ").AppendJoin(' ', columns.Select(c => c.Name)).Append('\n');
        foreach (var row in rows)
            text.Append(Time(row.Time)).Append(' ').AppendJoin(' ', columns.Select(c => Num(c.Value(row)))).Append('\n');
        return text.ToString().TrimEnd();
    }

    /// <summary>Columns of a history; the pressures (PVE 9), the ZFS ARC and the available RAM only if Proxmox gives them.</summary>
    internal static IReadOnlyList<(string Name, Func<RrdRow, double?> Value)> Columns(HistoryKind kind, IReadOnlyList<RrdRow> rows)
    {
        bool Has(string field) => rows.Any(r => r[field] is not null);
        var columns = new List<(string, Func<RrdRow, double?>)>();
        switch (kind)
        {
            case HistoryKind.Guest:
                columns.Add(("vcpu", r => Vcpu(r)));
                columns.Add(("mem_gib", r => r["mem"] / Gib));
                columns.Add(("disk_read_bps", r => r["diskread"]));
                columns.Add(("disk_write_bps", r => r["diskwrite"]));
                columns.Add(("net_in_bps", r => r["netin"]));
                columns.Add(("net_out_bps", r => r["netout"]));
                break;
            case HistoryKind.Node:
                columns.Add(("cores_used", r => Vcpu(r)));
                columns.Add(("iowait_pct", r => r["iowait"] * 100));
                columns.Add(("load", r => r["loadavg"]));
                columns.Add(("mem_used_gib", r => r["memused"] / Gib));
                if (Has("memavailable"))
                    columns.Add(("mem_avail_gib", r => r["memavailable"] / Gib));
                if (Has("arcsize"))
                    columns.Add(("zfs_arc_gib", r => r["arcsize"] / Gib));
                columns.Add(("swap_used_gib", r => r["swapused"] / Gib));
                columns.Add(("net_in_bps", r => r["netin"]));
                columns.Add(("net_out_bps", r => r["netout"]));
                break;
            default:
                columns.Add(("used_gib", r => r["used"] / Gib));
                columns.Add(("total_gib", r => r["total"] / Gib));
                break;
        }

        if (kind != HistoryKind.Storage)
            columns.AddRange(_Pressures.Where(Has).Select(p => ("psi_" + p["pressure".Length..], (Func<RrdRow, double?>)(r => r[p]))));
        return columns;
    }

    /// <summary>
    ///     Pressure of a node (PSI, PVE 9) taken from its "hour" history (one point per minute): last minute, average of the last 5,
    ///     average and maximum of the hour; null if Proxmox does not give it (PVE 8).
    /// </summary>
    public static IReadOnlyList<(string Name, double? Last, double? Avg5, double? Avg60, double? Max60)>? Pressure(IReadOnlyList<RrdRow> hour)
    {
        var present = _Pressures.Where(p => hour.Any(r => r[p] is not null)).ToList();
        if (present.Count == 0)
            return null;
        return
        [
            .. present.Select(p =>
            {
                var values = hour.Select(r => r[p]).OfType<double>().ToList();
                var five = values.TakeLast(5).ToList();
                return (p["pressure".Length..], values.Count > 0 ? values[^1] : (double?)null, five.Count > 0 ? five.Average() : (double?)null,
                    values.Count > 0 ? values.Average() : (double?)null, values.Count > 0 ? values.Max() : (double?)null);
            })
        ];
    }

    /// <summary>Memory merged by KSM (bytes) from a node's status ("ksm": { "shared" }), null if missing.</summary>
    public static double? KsmShared(JsonElement status) =>
        status.ValueKind == JsonValueKind.Object && status.TryGetProperty("ksm", out var ksm) && ksm.ValueKind == JsonValueKind.Object &&
        ksm.TryGetProperty("shared", out var shared)
            ? Number(shared)
            : null;

    /// <summary>Summary in compact text, like the other tools (vCPU, GiB, local time), without recommendation.</summary>
    public static string PeaksText(string label, string timeframe, string cf, PeakSummary peaks, int guests, int unread, int limit, TimeZoneInfo zone)
    {
        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.Append(string.Format(inv, Messages.Mcp_Peaks_Head, label, timeframe, cf, Num(peaks.Step), guests));
        if (unread > 0)
            text.Append(string.Format(inv, Messages.Mcp_Peaks_Unread, unread));
        text.Append('\n');
        text.Append(string.Format(inv, Messages.Mcp_Peaks_Total, Num(peaks.PeakVcpu), Local(peaks.PeakAt, zone), Num(peaks.P95), Num(peaks.P99))).Append('\n');
        foreach (var n in peaks.Nodes)
        {
            text.Append(string.Format(inv, Messages.Mcp_Peaks_Node, n.Node, Num(n.Cores), n.Guests, n.AllocatedVcpus, Num(n.PeakVcpu), Local(n.PeakAt, zone),
                Num(n.P95), Num(n.P99), Num(n.HostPeakCores), Num(n.MemAllocated / Gib), Num(n.GuestMemUsedPeak / Gib), Num(n.MemUsedPeak / Gib),
                Num(n.MemTotal / Gib), Num(n.HostP95Cores), Num(n.HostP99Cores), Local(n.HostPeakAt, zone), Num(n.HostPeakCores),
                Num(n.GuestVcpuAtHostPeak), Num(n.OutsideGuestsAtHostPeak), Num(n.SwapPeak / Gib), Num(n.IowaitPeak * 100), Num(n.IowaitP95 * 100))).Append('\n');
        }

        var days = CultureInfo.CurrentUICulture.DateTimeFormat;
        if (peaks.TopHours.Count > 0)
            text.Append(string.Format(inv, Messages.Mcp_Peaks_Hours, string.Join(", ", peaks.TopHours.Select(h => $"{h.Hour:00}h {Num(h.Average)}")))).Append('\n');
        if (peaks.TopDays.Count > 0)
            text.Append(string.Format(inv, Messages.Mcp_Peaks_Days, string.Join(", ", peaks.TopDays.Select(d => $"{days.GetDayName(d.Day)} {Num(d.Average)}")))).Append('\n');
        text.Append(string.Format(inv, Messages.Mcp_Peaks_Saturated, peaks.Saturated.Count)).Append('\n');
        foreach (var g in peaks.Saturated.Take(limit))
        {
            text.Append(string.Format(inv, Messages.Mcp_Peaks_SaturatedGuest, g.Name, g.VmId, g.Node, g.VCpus, Num(g.Share * 100), Num(g.LongestSeconds / 60d))).Append('\n');
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Nearest-rank percentile (0 without a value).</summary>
    internal static double Percentile(IEnumerable<double> values, double rank)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(rank * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    private static double? Number(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    private static string Time(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture);

    private static string Local(long? unix, TimeZoneInfo zone) =>
        unix is { } u ? LoadAnalysisRules.Local(u, zone).ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture) : "-";

    internal static string Num(double? value) => value switch
    {
        null => "-",
        { } v when Math.Abs(v) >= 1000 => v.ToString("0", CultureInfo.InvariantCulture),
        { } v => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture)
    };
}
