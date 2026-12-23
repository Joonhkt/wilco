using System.Globalization;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Output of the "route" command of the maintenance script, parsed: tool, default route, one path per target.</summary>
public sealed record NetworkRouteReading(string? Tool, string? DefaultGateway, string? DefaultDevice, IReadOnlyList<NetworkTraceDto> Traces);

/// <summary>
///     Hops of the Network report (pure core, tested): parsing of the output of "route" (wilco-maint). The script writes
///     "tool=…", "default=…" lines (ip route show default), then for each target "trace=&lt;ip&gt;", "via=…" (ip route get) and
///     the raw output of traceroute -n, mtr --report -n or tracepath -n, up to "trace-end=&lt;ip&gt;". Silent hops ("*", "no
///     reply", "???") are kept without an address; only IPv4 ones are read.
/// </summary>
public static partial class NetworkRoutes
{
    /// <summary>Hop rank beyond which a line is no longer read as a hop (the script already limits to 30).</summary>
    private const int MaxHopIndex = 64;

    /// <summary>Parses the output of "route"; null if it is not that of the script (no "tool=" line).</summary>
    public static NetworkRouteReading? Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        string? tool = null;
        string? gateway = null;
        string? device = null;
        var seenTool = false;
        var traces = new List<NetworkTraceDto>();
        string? target = null;
        string? via = null;
        var raw = new List<string>();

        foreach (var line in output.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (target is null)
            {
                if (line.StartsWith("tool=", StringComparison.Ordinal))
                {
                    seenTool = true;
                    tool = line[5..].Trim() is { Length: > 0 } t && t != "none" ? t : null;
                }
                else if (line.StartsWith("default=", StringComparison.Ordinal) && gateway is null && device is null)
                {
                    (gateway, device, _) = RouteLine(line[8..]);
                }
                else if (line.StartsWith("trace=", StringComparison.Ordinal))
                {
                    target = line[6..].Trim();
                    via = null;
                    raw.Clear();
                }

                continue;
            }

            if (line.StartsWith("via=", StringComparison.Ordinal) && via is null && raw.Count == 0)
                via = line[4..];
            else if (line.StartsWith("trace-end=", StringComparison.Ordinal))
            {
                traces.Add(Trace(target, via, raw));
                target = null;
            }
            else
                raw.Add(line);
        }

        // Truncated output (timeout): the last started target is kept with what was read.
        if (target is not null)
            traces.Add(Trace(target, via, raw));
        return seenTool ? new NetworkRouteReading(tool, gateway, device, traces) : null;
    }

    /// <summary>
    ///     Hops of a raw output of traceroute -n, mtr --report -n or tracepath -n, in order; a duplicate rank (tracepath repeats
    ///     a hop) keeps the first answer.
    /// </summary>
    public static IReadOnlyList<NetworkHopDto> Hops(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var hops = new SortedDictionary<int, NetworkHopDto>();
        foreach (var line in lines)
        {
            if (Hop(line) is not { } hop || hop.Index is < 1 or > MaxHopIndex)
                continue;
            if (!hops.TryGetValue(hop.Index, out var seen) || (seen.Ip is null && hop.Ip is not null))
                hops[hop.Index] = hop;
        }

        return [.. hops.Values];
    }

    /// <summary>A hop read from a line (mtr, tracepath, traceroute formats); null if the line is not one (header, summary…).</summary>
    public static NetworkHopDto? Hop(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (MtrRegex().Match(line) is { Success: true } mtr)
        {
            var host = Ipv4(mtr.Groups[2].Value);
            var lost = Number(mtr.Groups[3].Value) >= 100;
            return new NetworkHopDto(Index(mtr.Groups[1].Value), lost ? null : host, host is null || lost ? null : Number(mtr.Groups[4].Value));
        }

        if (TracepathRegex().Match(line) is { Success: true } tracepath)
        {
            var rest = tracepath.Groups[2].Value;
            if (rest.Contains("LOCALHOST", StringComparison.Ordinal))
                return null;
            var host = FirstIpv4(rest);
            return new NetworkHopDto(Index(tracepath.Groups[1].Value), host, host is null ? null : Latency(rest));
        }

        if (TracerouteRegex().Match(line) is { Success: true } traceroute)
        {
            var rest = traceroute.Groups[2].Value;
            var host = FirstIpv4(rest);
            // Neither an address nor "*": not a hop line.
            if (host is null && !rest.Contains('*', StringComparison.Ordinal))
                return null;
            return new NetworkHopDto(Index(traceroute.Groups[1].Value), host, host is null ? null : Latency(rest));
        }

        return null;
    }

    /// <summary>
    ///     "10.30.0.1 via 198.51.100.1 dev vmbr0 src 198.51.100.11" or "default via 198.51.100.1 dev vmbr0": gateway (null: on a network of the
    ///     node), interface; "unreachable", "blackhole", "prohibit" or nothing: no route.
    /// </summary>
    public static (string? Via, string? Device, bool NoRoute) RouteLine(string? text)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words[0] is "unreachable" or "blackhole" or "prohibit" or "throw")
            return (null, null, true);
        string? After(string key) => Array.IndexOf(words, key) is var i and >= 0 && i + 1 < words.Length ? words[i + 1] : null;
        return (Ipv4(After("via") ?? ""), After("dev"), false);
    }

    private static NetworkTraceDto Trace(string target, string? via, IReadOnlyList<string> raw)
    {
        var (gateway, device, noRoute) = via is null ? (null, null, false) : RouteLine(via);
        var hops = Hops(raw);
        var hit = hops.FirstOrDefault(h => h.Ip == target);
        return new NetworkTraceDto
        {
            Target = target, Via = gateway, Device = device, NoRoute = noRoute, Hops = hops, Reached = hit is not null, HopCount = hit?.Index, Ms = hit?.Ms
        };
    }

    private static int Index(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;

    private static double? Number(string text) =>
        double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>First latency "0.412 ms" or "0.412ms" of the line.</summary>
    private static double? Latency(string text) => LatencyRegex().Match(text) is { Success: true } m ? Number(m.Groups[1].Value) : null;

    private static string? FirstIpv4(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => Ipv4(w.Trim('(', ')'))).FirstOrDefault(ip => ip is not null);

    /// <summary>IPv4 written as four numbers, returned in its normal form; null otherwise ("???", name, IPv6).</summary>
    private static string? Ipv4(string text) =>
        NetworkAddress.Ip(text) is { AddressFamily: AddressFamily.InterNetwork } ip ? ip.ToString() : null;

    /// <summary>mtr --report: "  2.|-- 10.0.100.1   0.0%   1   0.4   0.4 …" (rank, host, loss, sent, last, average…).</summary>
    [GeneratedRegex(@"^\s*(\d+)\.\|--\s+(\S+)\s+([\d.]+)%?\s+\d+\s+([\d.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex MtrRegex();

    /// <summary>tracepath: "1?: [LOCALHOST] pmtu 1500", "2:  10.0.100.1   0.412ms", "3:  no reply".</summary>
    [GeneratedRegex(@"^\s*(\d+)\??:\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TracepathRegex();

    /// <summary>traceroute: "1  10.0.100.1  0.412 ms", "2  * * *".</summary>
    [GeneratedRegex(@"^\s*(\d+)\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TracerouteRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s?ms\b", RegexOptions.CultureInvariant)]
    private static partial Regex LatencyRegex();
}
