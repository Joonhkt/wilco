using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Proxmox firewall log (GET …/firewall/log: [{ n, t }]), tested pure core: each line split into time ("11/11 09:14:02"),
///     action (ACCEPT, DROP, REJECT), from ("198.51.100.7:51320"), to ("10.9.0.12:8006") and protocol. An unreadable line (logger
///     startup…) only keeps its raw text. Most recent first.
/// </summary>
public static partial class FirewallLogParser
{
    private static readonly string[] _Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary>Split lines, from most recent to oldest.</summary>
    public static IReadOnlyList<FirewallLogLineDto> Parse(IEnumerable<(int N, string Text)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        // "no content": what Proxmox writes for an empty log (not to be shown raw, in English); not a line.
        return [.. lines.Where(l => !string.Equals(l.Text?.Trim(), "no content", StringComparison.OrdinalIgnoreCase)).Select(l => Line(l.N, l.Text!)).OrderByDescending(l => l.N)];
    }

    /// <summary>A line: "105 6 tap105i0-IN 11/Nov/2026:09:14:02 +0100 policy DROP: IN=… SRC=… DST=… PROTO=TCP SPT=… DPT=…".</summary>
    public static FirewallLogLineDto Line(int n, string text)
    {
        text ??= "";
        var line = new FirewallLogLineDto { N = n, Raw = text };
        var time = Stamp().Match(text);
        var action = ActionWord().Match(text);
        var source = Field(text, "SRC");
        if (!time.Success || !action.Success || source is null)
            return line;
        var month = Array.IndexOf(_Months, time.Groups["mon"].Value) + 1;
        var proto = Field(text, "PROTO");
        return line with
        {
            Time = month > 0 ? string.Create(CultureInfo.InvariantCulture, $"{time.Groups["day"].Value}/{month:00} {time.Groups["time"].Value}") : null,
            Action = action.Groups[1].Value,
            From = Endpoint(source, Field(text, "SPT")),
            To = Endpoint(Field(text, "DST"), Field(text, "DPT")),
            Proto = proto
        };
    }

    private static string? Endpoint(string? address, string? port) =>
        address is null ? null : port is null ? address : address.Contains(':', StringComparison.Ordinal) ? $"[{address}]:{port}" : $"{address}:{port}";

    private static string? Field(string text, string name)
    {
        var match = Fields().Matches(text).FirstOrDefault(m => m.Groups["k"].Value == name);
        return match?.Groups["v"].Value;
    }

    [GeneratedRegex(@"(?<day>\d{2})/(?<mon>[A-Z][a-z]{2})/\d{4}:(?<time>\d{2}:\d{2}:\d{2})")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"\b(ACCEPT|DROP|REJECT)\b")]
    private static partial Regex ActionWord();

    [GeneratedRegex(@"\b(?<k>[A-Z]+)=(?<v>[^\s]+)")]
    private static partial Regex Fields();
}
