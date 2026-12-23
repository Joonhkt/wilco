using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the check of a client's VPN, read from the log of the Semaphore template run on the firewall: output of
///     <c>swanctl --list-sas</c> (strongSwan: IKE connection, state, remote peer, age, child SAs and remote networks), then that of
///     <c>ping</c> to the remote IP (Linux "rtt min/avg/max/mdev" or BSD "round-trip min/avg/max"). Lines may arrive as
///     JSON strings (Ansible debug): they are cleaned first (<see cref="AnsibleOutput.Clean" />).
/// </summary>
public static partial class VpnCheckParser
{
    /// <summary>
    ///     Verdict: tunnel established and full ping → online; established but ping lost (partly: orange, entirely: red); absent
    ///     or not established → down. No connection read: down if the task succeeded (swanctl listed nothing), failed otherwise.
    /// </summary>
    /// <param name="lines">Task log.</param>
    /// <param name="hint">Client code: among several connections, the one whose name contains it (otherwise the first).</param>
    /// <param name="taskSucceeded">The task finished successfully.</param>
    public static ClientVpnDto Parse(IEnumerable<string> lines, string? hint, bool taskSucceeded)
    {
        var sas = new List<Sa>();
        Sa? current = null;
        var inChild = false;
        string? pingTarget = null;
        int? sent = null, received = null;
        double? average = null;

        foreach (var line in AnsibleOutput.CleanAll(lines))
        {
            if (IkeRegex().Match(line) is { Success: true } ike)
            {
                current = new Sa(ike.Groups["name"].Value, ike.Groups["state"].Value);
                sas.Add(current);
                inChild = false;
                continue;
            }

            if (ChildRegex().Match(line) is { Success: true } child && current is not null)
            {
                inChild = true;
                current.ChildSeen = true;
                if (child.Groups["state"].Value == "INSTALLED")
                    current.ChildInstalled = true;
                continue;
            }

            if (current is not null && RemoteIkeRegex().Match(line) is { Success: true } remote && !inChild)
            {
                current.Peer = remote.Groups["ip"].Value;
                continue;
            }

            if (current is not null && EstablishedRegex().Match(line) is { Success: true } established && !inChild)
            {
                current.EstablishedSeconds = long.Parse(established.Groups["seconds"].Value, CultureInfo.InvariantCulture);
                continue;
            }

            if (current is not null && inChild && RemoteTsRegex().Match(line) is { Success: true } ts)
            {
                current.RemoteNetworks.AddRange(ts.Groups["nets"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                continue;
            }

            if (PingRegex().Match(line) is { Success: true } ping)
            {
                pingTarget = ping.Groups["target"].Value;
                current = null;
                continue;
            }

            if (StatsRegex().Match(line) is { Success: true } stats)
            {
                sent = int.Parse(stats.Groups["sent"].Value, CultureInfo.InvariantCulture);
                received = int.Parse(stats.Groups["received"].Value, CultureInfo.InvariantCulture);
                continue;
            }

            if (RttRegex().Match(line) is { Success: true } rtt
                && double.TryParse(rtt.Groups["avg"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var avg))
                average = avg;
        }

        var sa = (string.IsNullOrWhiteSpace(hint) ? null : sas.FirstOrDefault(s => s.Name.Contains(hint, StringComparison.OrdinalIgnoreCase)))
                 ?? sas.FirstOrDefault();
        var state = State(sa, sent, received, taskSucceeded);
        return new ClientVpnDto
        {
            State = state,
            Level = Level(state, received),
            Tunnel = sa?.Name,
            TunnelState = sa?.State,
            EstablishedSeconds = sa?.EstablishedSeconds,
            Peer = sa?.Peer,
            RemoteNetworks = sa is null ? [] : [.. sa.RemoteNetworks.Distinct(StringComparer.Ordinal)],
            PingTarget = pingTarget,
            PingSent = sent ?? 0,
            PingReceived = received ?? 0,
            PingAverageMs = received is > 0 ? average : null
        };
    }

    /// <summary>Severity of a state: online → good; ping partly lost → orange, entirely → red; tunnel absent → red.</summary>
    public static ClientCheckLevel Level(ClientVpnState state, int? received) => state switch
    {
        ClientVpnState.Up => ClientCheckLevel.Ok,
        ClientVpnState.PingFailed => received is > 0 ? ClientCheckLevel.Warning : ClientCheckLevel.Critical,
        ClientVpnState.TunnelDown => ClientCheckLevel.Critical,
        ClientVpnState.Failed => ClientCheckLevel.Warning,
        _ => ClientCheckLevel.Unknown
    };

    private static ClientVpnState State(Sa? sa, int? sent, int? received, bool taskSucceeded)
    {
        if (sa is null)
            return taskSucceeded ? ClientVpnState.TunnelDown : ClientVpnState.Failed;
        // IKE established but no child SA installed: traffic does not pass.
        if (!string.Equals(sa.State, "ESTABLISHED", StringComparison.Ordinal) || (sa.ChildSeen && !sa.ChildInstalled))
            return ClientVpnState.TunnelDown;
        // Established without a ping read (template that does not do it): the tunnel alone is authoritative.
        if (sent is null or 0)
            return ClientVpnState.Up;
        return received >= sent ? ClientVpnState.Up : ClientVpnState.PingFailed;
    }

    private sealed class Sa(string name, string state)
    {
        public string Name { get; } = name;
        public string State { get; } = state;
        public string? Peer { get; set; }
        public long? EstablishedSeconds { get; set; }
        public bool ChildSeen { get; set; }
        public bool ChildInstalled { get; set; }
        public List<string> RemoteNetworks { get; } = [];
    }

    // "acme-ipsec: #12, ESTABLISHED, IKEv2, 1a2b…_i* 9c8d…_r"
    [GeneratedRegex(@"^(?<name>[\w.\-]+): #\d+, (?<state>[A-Z_]+), IKEv\d", RegexOptions.CultureInvariant)]
    private static partial Regex IkeRegex();

    // "acme-net: #34, reqid 3, INSTALLED, TUNNEL, ESP:AES_CBC-256/HMAC_SHA2_256_128"
    [GeneratedRegex(@"^(?<name>[\w.\-]+): #\d+, reqid \d+, (?<state>[A-Z_]+),", RegexOptions.CultureInvariant)]
    private static partial Regex ChildRegex();

    // "remote '198.51.100.1' @ 198.51.100.1[4500]"
    [GeneratedRegex(@"^remote\s+'[^']*'\s+@\s+(?<ip>[0-9A-Fa-f.:]+)\[", RegexOptions.CultureInvariant)]
    private static partial Regex RemoteIkeRegex();

    // "established 2655s ago, rekeying in 11291s"
    [GeneratedRegex(@"^established (?<seconds>\d+)s ago", RegexOptions.CultureInvariant)]
    private static partial Regex EstablishedRegex();

    // "remote 10.40.0.0/24 10.41.0.0/24" (traffic selectors of a child SA)
    [GeneratedRegex(@"^remote\s+(?<nets>[0-9A-Fa-f.:/]+(?:\s+[0-9A-Fa-f.:/]+)*)$", RegexOptions.CultureInvariant)]
    private static partial Regex RemoteTsRegex();

    // "PING 10.40.0.10 (10.40.0.10) 56(84) bytes of data."
    [GeneratedRegex(@"^PING (?<target>[^\s(]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PingRegex();

    // "4 packets transmitted, 4 received, 0% packet loss" (Linux) / "4 packets transmitted, 4 packets received, 0.0% packet loss" (BSD)
    [GeneratedRegex(@"(?<sent>\d+) packets transmitted, (?<received>\d+) (?:packets )?received", RegexOptions.CultureInvariant)]
    private static partial Regex StatsRegex();

    // "rtt min/avg/max/mdev = 11.9/12.3/12.8/0.3 ms" / "round-trip min/avg/max/stddev = 11.9/12.3/12.8/0.3 ms"
    [GeneratedRegex(@"(?:rtt|round-trip) min/avg/max(?:/\w+)? = [\d.]+/(?<avg>[\d.]+)/", RegexOptions.CultureInvariant)]
    private static partial Regex RttRegex();
}
