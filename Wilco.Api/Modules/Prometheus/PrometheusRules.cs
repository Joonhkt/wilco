using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>Window of a read: start and end (Unix seconds) and step (seconds).</summary>
public readonly record struct PromWindow(long Start, long End, int Step);

/// <summary>A series of a Prometheus "matrix" result: points (Unix seconds, value) in time order.</summary>
public sealed record PromSeries(IReadOnlyList<(long Time, double Value)> Points);

/// <summary>Metrics of a guest or a node read from Prometheus, one series (or none) per metric.</summary>
internal sealed record PromMeasures(
    PromSeries? Cpu, PromSeries? MemUsed, PromSeries? MemTotal, PromSeries? NetIn, PromSeries? NetOut, PromSeries? DiskRead, PromSeries? DiskWrite,
    PromSeries? RootUsed = null, PromSeries? RootTotal = null);

/// <summary>Error of a Prometheus read: the message never contains the address or the token.</summary>
public sealed class PrometheusException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
///     Pure core of the Prometheus reading: window and step per period, PromQL queries on the prometheus-pve-exporter metrics
///     (label <c>id="qemu/100"</c>, <c>"lxc/100"</c> or <c>"node/pve1"</c>), reading of a "matrix" result and assembly of the points in the format
///     of the Proxmox charts (<see cref="RrdPoint" />, <see cref="NodeRrdPointDto" />).
/// </summary>
internal static partial class PrometheusRules
{
    /// <summary>Cap on points per series that Prometheus accepts (11,000).</summary>
    private const int MaxPoints = 11000;

    /// <summary>Labels allowed in the Settings filter: <c>nom="valeur"</c>, separated by commas.</summary>
    [GeneratedRegex("""^\s*[a-zA-Z_][a-zA-Z0-9_]*\s*(=|!=|=~|!~)\s*"[^"\\\r\n]*"(\s*,\s*[a-zA-Z_][a-zA-Z0-9_]*\s*(=|!=|=~|!~)\s*"[^"\\\r\n]*")*\s*$""")]
    private static partial Regex LabelFilterPattern();

    /// <summary>Proxmox period (hour, day, week, month, year) to window and step finer than Proxmox's 70 points; null if unknown.</summary>
    public static PromWindow? Window(string timeframe, DateTimeOffset now)
    {
        var (seconds, step) = timeframe switch
        {
            "hour" => (3600, 15),
            "day" => (86400, 120),
            "week" => (604800, 600),
            "month" => (2592000, 1800),
            "year" => (31536000, 21600),
            _ => (0, 0)
        };
        if (seconds == 0)
            return null;
        // Aligned step: two reads of the same period return the same instants (Prometheus places the points on multiples of the step).
        var end = now.ToUnixTimeSeconds() / step * step;
        var start = end - seconds;
        return seconds / step > MaxPoints ? null : new PromWindow(start, end, step);
    }

    /// <summary>
    ///     Label filter from the Settings ready to follow a label: <c>,cluster="prod"</c> (the text "{datacenter}" becomes the datacenter's
    ///     identifier, escaped), "" without a filter; null if the filter is not of the form <c>nom="valeur"</c> (never free-form PromQL).
    /// </summary>
    public static string? Filter(string? setting, string datacenterId)
    {
        if (string.IsNullOrWhiteSpace(setting))
            return "";
        var text = setting.Replace("{datacenter}", Escape(datacenterId), StringComparison.Ordinal);
        return LabelFilterPattern().IsMatch(setting.Replace("{datacenter}", "x", StringComparison.Ordinal)) ? "," + text.Trim() : null;
    }

    /// <summary>PromQL label value (quotes and backslashes escaped).</summary>
    public static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>Identifier of a guest in the exporter: <c>qemu/100</c> or <c>lxc/100</c>.</summary>
    public static string GuestId(bool lxc, int vmId) => string.Create(CultureInfo.InvariantCulture, $"{(lxc ? "lxc" : "qemu")}/{vmId}");

    /// <summary>Identifier of a node in the exporter: <c>node/pve1</c>.</summary>
    public static string NodeId(string node) => "node/" + node;

    /// <summary>
    ///     Queries of a guest or a node, per metric. The exporter's traffic and disk bytes are counters: <c>rate</c> over a
    ///     window of at least two readings. <c>max</c> discards duplicates (several exporters on the same cluster).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Queries(string id, string filter, int step, bool node)
    {
        var selector = $"{{id=\"{Escape(id)}\"{filter}}}";
        var range = Math.Max(step, 120).ToString(CultureInfo.InvariantCulture) + "s";
        var queries = new Dictionary<string, string>
        {
            ["cpu"] = $"max(pve_cpu_usage_ratio{selector})",
            ["memUsed"] = $"max(pve_memory_usage_bytes{selector})",
            ["memTotal"] = $"max(pve_memory_size_bytes{selector})"
        };
        if (node)
        {
            queries["rootUsed"] = $"max(pve_disk_usage_bytes{selector})";
            queries["rootTotal"] = $"max(pve_disk_size_bytes{selector})";
            return queries;
        }

        queries["netIn"] = $"max(rate(pve_network_receive_bytes{selector}[{range}]))";
        queries["netOut"] = $"max(rate(pve_network_transmit_bytes{selector}[{range}]))";
        queries["diskRead"] = $"max(rate(pve_disk_read_bytes{selector}[{range}]))";
        queries["diskWrite"] = $"max(rate(pve_disk_write_bytes{selector}[{range}]))";
        return queries;
    }

    /// <summary>Address of the Prometheus API (http or https, without credentials or query); null otherwise.</summary>
    public static Uri? BaseUrl(string? setting)
    {
        if (!Uri.TryCreate((setting ?? "").Trim(), UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp))
            return null;
        return url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 ? null : url;
    }

    /// <summary>Address of a <c>query_range</c> read.</summary>
    public static Uri QueryRangeUrl(Uri baseUrl, string query, PromWindow window)
    {
        var path = baseUrl.AbsolutePath.TrimEnd('/') + "/api/v1/query_range";
        var text = string.Create(CultureInfo.InvariantCulture,
            $"query={Uri.EscapeDataString(query)}&start={window.Start}&end={window.End}&step={window.Step}");
        return new UriBuilder(baseUrl) { Path = path, Query = text }.Uri;
    }

    /// <summary>
    ///     Series of a <c>matrix</c> result; an error response or one of another shape throws <see cref="PrometheusException" />. Non-finite
    ///     values (NaN, ±Inf) are discarded.
    /// </summary>
    public static IReadOnlyList<PromSeries> ParseMatrix(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) || status.GetString() != "success")
                throw new PrometheusException(root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errorType", out var type)
                    ? "Prometheus refuse la requête (" + type.GetString() + ")"
                    : "Réponse de Prometheus illisible");
            var data = root.GetProperty("data");
            if (data.GetProperty("resultType").GetString() != "matrix")
                throw new PrometheusException("Réponse de Prometheus inattendue");
            var series = new List<PromSeries>();
            foreach (var item in data.GetProperty("result").EnumerateArray())
            {
                var points = new List<(long, double)>();
                foreach (var pair in item.GetProperty("values").EnumerateArray())
                {
                    var time = pair[0].GetDouble();
                    if (double.TryParse(pair[1].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                        points.Add(((long)Math.Floor(time), value));
                }

                series.Add(new PromSeries(points));
            }

            return series;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw new PrometheusException("Réponse de Prometheus illisible", ex);
        }
    }

    /// <summary>Points of a guest (same shape as Proxmox's history); an instant with neither CPU nor RAM is discarded.</summary>
    public static IReadOnlyList<RrdPoint> GuestPoints(PromMeasures m)
    {
        var times = Times(m.Cpu, m.MemUsed, m.MemTotal, m.NetIn, m.NetOut, m.DiskRead, m.DiskWrite);
        var (cpu, memUsed, memTotal, netIn, netOut, diskRead, diskWrite) =
            (Index(m.Cpu), Index(m.MemUsed), Index(m.MemTotal), Index(m.NetIn), Index(m.NetOut), Index(m.DiskRead), Index(m.DiskWrite));
        return
        [
            .. times.Where(t => cpu.ContainsKey(t) || memUsed.ContainsKey(t)).Select(t => new RrdPoint
            {
                Time = DateTimeOffset.FromUnixTimeSeconds(t), Cpu = Of(cpu, t), MemUsed = Of(memUsed, t), MemTotal = Of(memTotal, t), NetIn = Of(netIn, t),
                NetOut = Of(netOut, t), DiskRead = Of(diskRead, t), DiskWrite = Of(diskWrite, t)
            })
        ];
    }

    /// <summary>Points of a node: CPU, RAM and system disk (the exporter has no I/O wait, load, swap or node network).</summary>
    public static IReadOnlyList<NodeRrdPointDto> NodePoints(PromMeasures m)
    {
        var times = Times(m.Cpu, m.MemUsed, m.MemTotal, m.RootUsed, m.RootTotal);
        var (cpu, memUsed, memTotal, rootUsed, rootTotal) = (Index(m.Cpu), Index(m.MemUsed), Index(m.MemTotal), Index(m.RootUsed), Index(m.RootTotal));
        return
        [
            .. times.Where(t => cpu.ContainsKey(t) || memUsed.ContainsKey(t)).Select(t => new NodeRrdPointDto
            {
                Time = DateTimeOffset.FromUnixTimeSeconds(t), Cpu = Of(cpu, t), MemUsed = Of(memUsed, t), MemTotal = Of(memTotal, t),
                RootUsed = Of(rootUsed, t), RootTotal = Of(rootTotal, t)
            })
        ];
    }

    /// <summary>
    ///     Completes the Prometheus points of a node with the fields it does not have (I/O wait, load, swap, network) taken from the closest
    ///     Proxmox point before (or at the same instant); without a Proxmox point, the points stay as is.
    /// </summary>
    public static IReadOnlyList<NodeRrdPointDto> MergeNode(IReadOnlyList<NodeRrdPointDto> prometheus, IReadOnlyList<NodeRrdPointDto> proxmox)
    {
        if (proxmox.Count == 0)
            return prometheus;
        var ordered = proxmox.OrderBy(p => p.Time).ToList();
        var merged = new List<NodeRrdPointDto>(prometheus.Count);
        var cursor = 0;
        foreach (var point in prometheus.OrderBy(p => p.Time))
        {
            while (cursor + 1 < ordered.Count && ordered[cursor + 1].Time <= point.Time)
                cursor++;
            // A Proxmox point more recent than the Prometheus one does not complete it: Proxmox's first reading may be later.
            var near = ordered[cursor].Time <= point.Time ? ordered[cursor] : null;
            merged.Add(near is null
                ? point
                : point with
                {
                    IoWait = near.IoWait, LoadAverage = near.LoadAverage, SwapUsed = near.SwapUsed, SwapTotal = near.SwapTotal,
                    RootUsed = point.RootUsed ?? near.RootUsed, RootTotal = point.RootTotal ?? near.RootTotal, NetIn = near.NetIn, NetOut = near.NetOut
                });
        }

        return merged;
    }

    /// <summary>Is a Prometheus history rich enough to replace Proxmox's one? At least two points.</summary>
    public static bool Usable(int points) => points >= 2;

    private static List<long> Times(params PromSeries?[] series) =>
        [.. series.Where(s => s is not null).SelectMany(s => s!.Points.Select(p => p.Time)).Distinct().Order()];

    private static Dictionary<long, double> Index(PromSeries? series) =>
        series is null ? [] : series.Points.GroupBy(p => p.Time).ToDictionary(g => g.Key, g => g.Last().Value);

    private static double? Of(Dictionary<long, double> index, long time) => index.TryGetValue(time, out var value) ? value : null;
}
