using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Second corosync link: "corosync-ping ip" answers "reach=1" ("reach=0" for an address ending in .254, the case
///     of an address that does not answer); "corosync-conf-read" returns a corosync.conf in the Proxmox format, built from the nodes;
///     "corosync-link-write" accepts a file that adds a link, bumps the config_version and declares the next link on each node.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Addresses changed by "corosync-link-edit": (node, link) → address.</summary>
    private readonly Dictionary<(string Node, int Link), string> _CorosyncAddresses = [];

    /// <summary>Links removed by "corosync-link-edit".</summary>
    private readonly HashSet<int> _CorosyncRemoved = [];

    /// <summary>knet priority set per link.</summary>
    private readonly Dictionary<int, int> _CorosyncPriorities = [];

    /// <summary>Last corosync.conf received by "corosync-link-edit", for the tests.</summary>
    public string? CorosyncEdited { get; private set; }

    /// <summary>Tests: the "corosync-link-edit" write of this node waits on the node (job held between two nodes, without a clock).</summary>
    internal FakeCorosyncHold? CorosyncEditHold { get; set; }

    /// <summary>"corosync-link-edit" held for this node: arrival signalled, then wait for <see cref="FakeCorosyncHold.Release" />.</summary>
    internal Task CorosyncEditGateAsync(string node, string? command) =>
        command == "corosync-link-edit" && CorosyncEditHold is { } hold && hold.Node == node ? hold.WaitAsync() : Task.CompletedTask;

    /// <summary>
    ///     Address and removals set by "corosync-link-edit" applied to a node of GET /cluster/config/nodes (removed link: its key taken out).
    /// </summary>
    internal void ApplyCorosyncEdits(Dictionary<string, object?> node, string name)
    {
        foreach (var link in _CorosyncRemoved)
            node.Remove($"ring{link}_addr");
        foreach (var ((owner, link), address) in _CorosyncAddresses.Where(a => a.Key.Node == name && !_CorosyncRemoved.Contains(a.Key.Link)))
            node[$"ring{link}_addr"] = address;
    }

    /// <summary>GET /cluster/config/totem: interface by link number (knet priority included), like Proxmox.</summary>
    internal Dictionary<string, object?> CorosyncTotem()
    {
        lock (_Lock)
        {
            var interfaces = Enumerable.Range(0, CorosyncLinkCount).Where(l => !_CorosyncRemoved.Contains(l)).ToDictionary(l => l.ToString(CultureInfo.InvariantCulture), l =>
            {
                var item = new Dictionary<string, object?> { ["linknumber"] = l.ToString(CultureInfo.InvariantCulture) };
                if (_CorosyncPriorities.TryGetValue(l, out var p))
                    item["knet_link_priority"] = p.ToString(CultureInfo.InvariantCulture);
                return (object?)item;
            });
            return new Dictionary<string, object?>
            {
                ["cluster_name"] = Options.ClusterName, ["config_version"] = _CorosyncVersion.ToString(CultureInfo.InvariantCulture), ["interface"] = interfaces,
                ["ip_version"] = "ipv4-6", ["link_mode"] = "passive", ["secauth"] = "on", ["version"] = "2"
            };
        }
    }

    /// <summary>
    ///     "corosync-link-edit": the received text must bump the config_version by 1 and keep link 0; addresses, removals and priorities
    ///     are read back and applied. Test cases: an address ending in .253 → the script rolls back on its own (exit 4); in .252 → written, but the node
    ///     leaves the cluster (lower quorum, seen by cluster/status) until its address is restored.
    /// </summary>
    private FakeShellAnswer CorosyncEdit(string? input)
    {
        var next = _CorosyncVersion + 1;
        if (input is null || !input.Contains($"config_version: {next}", StringComparison.Ordinal))
            return new FakeShellAnswer(3, []) { Errors = ["refused: version"] };
        var seen = new Dictionary<(string Node, int Link), string>();
        var priorities = new Dictionary<int, int>();
        string? name = null;
        int? linknumber = null;
        foreach (var raw in input.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("name:", StringComparison.Ordinal))
                name = line[5..].Trim();
            else if (CorosyncAddressLine().Match(line) is { Success: true } m && name is not null)
                seen[(name, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))] = m.Groups[2].Value;
            else if (line.StartsWith("linknumber:", StringComparison.Ordinal))
                linknumber = int.Parse(line[11..].Trim(), CultureInfo.InvariantCulture);
            else if (line.StartsWith("knet_link_priority:", StringComparison.Ordinal) && linknumber is { } l)
                priorities[l] = int.Parse(line[19..].Trim(), CultureInfo.InvariantCulture);
        }
        lock (_Lock)
        {
            var before = CorosyncNodesUnlocked();
            if (before.Any(n => !seen.TryGetValue(((string)n["name"]!, 0), out var a0) || a0 != (string?)n["ring0_addr"]))
                return new FakeShellAnswer(3, []) { Errors = ["refused: link0"] };
            var output = new List<string> { $"votes-before={_Nodes.Count(x => x.Online)}", "saved=/root/wilco-corosync.conf.1761900100", $"written={next}" };
            foreach (var node in before)
                foreach (var key in node.Keys.Where(k => k.StartsWith("ring", StringComparison.Ordinal)).ToList())
                {
                    var link = key[4] - '0';
                    var (n, now) = ((string)node["name"]!, (string?)node[key]);
                    if (!seen.TryGetValue((n, link), out var wanted))
                        _CorosyncRemoved.Add(link);
                    else if (wanted != now)
                    {
                        if (wanted.EndsWith(".253", StringComparison.Ordinal))
                            return new FakeShellAnswer(4, [.. output, $"rolledback={next + 1}"]) { Errors = ["rolled back to /root/wilco-corosync.conf.1761900100"] };
                        _CorosyncAddresses[(n, link)] = wanted;
                        if (_Nodes.FirstOrDefault(x => x.Name == n) is { } fake)
                            fake.Online = !wanted.EndsWith(".252", StringComparison.Ordinal);
                    }
                }
            foreach (var link in _CorosyncPriorities.Keys.Where(k => !priorities.ContainsKey(k)).ToList())
                _CorosyncPriorities.Remove(link);
            foreach (var (link, p) in priorities)
                _CorosyncPriorities[link] = p;
            _CorosyncRemoved.ExceptWith(seen.Keys.Select(k => k.Link));
            _CorosyncVersion = next;
            CorosyncEdited = input;
            output.AddRange([$"votes-after={_Nodes.Count(x => x.Online)}", $"applied={next}"]);
            return new FakeShellAnswer(0, output);
        }
    }

    [GeneratedRegex(@"^ring([0-7])_addr:\s*(\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CorosyncAddressLine();

    private int _CorosyncLinksWritten;
    private int _CorosyncVersion = 3;

    /// <summary>Links declared by each node: those of the options, plus those written by "corosync-link-write".</summary>
    internal int CorosyncLinkCount => Math.Max(Options.CorosyncLinks, _CorosyncLinksWritten);

    /// <summary>Last corosync.conf received by "corosync-link-write", for the tests.</summary>
    public string? CorosyncWritten { get; private set; }

    internal FakeShellAnswer? CorosyncSsh(string node, string? command, string? input)
    {
        if (command is null)
            return null;
        var parts = command.Split(' ');
        if (parts[0] is not ("corosync-ping" or "corosync-conf-read" or "corosync-link-write" or "corosync-link-edit" or "corosync-links" or "chrony-tracking" or "nic-speeds"))
            return null;
        var wantsArgument = parts[0] == "corosync-ping";
        if (parts.Length != (wantsArgument ? 2 : 1) || Shell(node).Version < (parts[0] == "corosync-link-edit" ? 65 : parts[0] == "nic-speeds" ? 55 : parts[0] == "chrony-tracking" ? 54 : parts[0] == "corosync-links" ? 51 : 47))
            return Refused(command);
        switch (parts[0])
        {
            case "corosync-ping":
                return new FakeShellAnswer(0, [parts[1].EndsWith(".254", StringComparison.Ordinal) ? "reach=0" : "reach=1"]);
            case "corosync-link-edit":
                return CorosyncEdit(input);
            case "corosync-conf-read":
                return new FakeShellAnswer(0, CorosyncConf());
            case "nic-speeds":
                return new FakeShellAnswer(0, ["nic=eno1 speed=10000", "nic=eno2 speed=10000", "nic=eno3 speed=1000", "nic=eno4 speed=0"]);
            case "chrony-tracking":
                return new FakeShellAnswer(0, ["Reference ID    : C0A80001 (ntp.example.local)", "Stratum         : 3",
                    "System time     : 0.000012345 seconds fast of NTP time", "Last offset     : +0.000010000 seconds"]);
            case "corosync-links":
                return new FakeShellAnswer(0, ["Local node ID 1, transport knet", "LINK ID 0 udp", "\taddr\t= 10.0.0.1", "\tstatus:", "\t\tnodeid:          1:\tlocalhost"]);
            default:
            {
                var next = _CorosyncVersion + 1;
                if (input is null || !input.Contains($"config_version: {next}", StringComparison.Ordinal) || !input.Contains("_addr:", StringComparison.Ordinal))
                    return new FakeShellAnswer(3, []) { Errors = ["refused: version"] };
                lock (_Lock)
                {
                    _CorosyncVersion = next;
                    _CorosyncLinksWritten = CorosyncLinkCount + 1;
                    CorosyncWritten = input;
                }
                var v = next.ToString(CultureInfo.InvariantCulture);
                return new FakeShellAnswer(0, ["saved=/root/wilco-corosync.conf.1761900000", $"written={v}", $"applied={v}"]);
            }
        }
    }

    /// <summary>In the format of PVE::Corosync::write_corosync_conf: an empty line after each top-level section, the last one included.</summary>
    private List<string> CorosyncConf()
    {
        var lines = new List<string> { "logging {", "  debug: off", "  to_syslog: yes", "}", "", "nodelist {" };
        foreach (var node in CorosyncNodes())
        {
            lines.Add("  node {");
            lines.AddRange(node.OrderBy(p => p.Key, StringComparer.Ordinal).Where(p => p.Key != "node").Select(p => $"    {p.Key}: {p.Value}"));
            lines.Add("  }");
        }
        lines.AddRange(["}", "", "quorum {"]);
        if ((_QDeviceSet ?? Options.QDeviceHost) is { } qnetd)
            lines.AddRange(["  device {", "    model: net", "    net {", "      algorithm: ffsplit", $"      host: {qnetd}", "      tls: on", "    }", "    votes: 1", "  }"]);
        lines.AddRange(["  provider: corosync_votequorum", "}", "", "totem {", $"  cluster_name: fake{Options.Seed}",
            $"  config_version: {_CorosyncVersion}"]);
        for (var link = 0; link < CorosyncLinkCount; link++)
        {
            if (_CorosyncRemoved.Contains(link))
                continue;
            lines.AddRange(["  interface {", $"    linknumber: {link}"]);
            if (_CorosyncPriorities.TryGetValue(link, out var priority))
                lines.Add($"    knet_link_priority: {priority}");
            lines.Add("  }");
        }
        lines.AddRange(["  ip_version: ipv4-6", "  link_mode: passive", "  secauth: on", "  version: 2", "}", ""]);
        return lines;
    }
}

/// <summary>
///     Tests: holds the "corosync-link-edit" write of a node. <see cref="Arrived" /> completes when the write has reached the node (nothing
///     written yet); it only happens after <see cref="Release" />. The test acts between the two, without depending on a delay.
/// </summary>
internal sealed class FakeCorosyncHold(string node)
{
    private readonly TaskCompletionSource _Arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _Released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Node { get; } = node;

    /// <summary>Completed as soon as the node's write has arrived and is waiting.</summary>
    public Task Arrived => _Arrived.Task;

    /// <summary>Lets the write happen (the following ones of the same node pass right away).</summary>
    public void Release() => _Released.TrySetResult();

    internal Task WaitAsync()
    {
        _Arrived.TrySetResult();
        return _Released.Task;
    }
}
