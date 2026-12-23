using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     "run-readonly" of the script ("Run" on a read command suggested by the AI): the fake script redoes the check of the
///     real one (tools of the allow list, safe words, node tools refused inside a VM) and answers a simulated output then "wilco-exit=0".
///     Each accepted command is kept (<see cref="ReadOnlyRuns" />) for the tests.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly HashSet<string> _ReadOnlyTools = new(StringComparer.Ordinal)
    {
        "cat", "ls", "df", "du", "free", "uptime", "ip", "ss", "systemctl", "journalctl", "lsblk", "dmesg", "ceph", "qm", "pct", "pvecm", "zpool"
    };

    private static readonly HashSet<string> _HostOnlyTools = new(StringComparer.Ordinal) { "ceph", "qm", "pct", "pvecm", "zpool" };

    private readonly List<(string Node, string Argument)> _ReadOnlyRuns = [];

    /// <summary>Accepted "run-readonly" commands: node and argument ("host,ceph,-s").</summary>
    public IReadOnlyList<(string Node, string Argument)> ReadOnlyRuns
    {
        get
        {
            lock (_Lock)
                return [.. _ReadOnlyRuns];
        }
    }

    /// <summary>"run-readonly où,mot,mot…", or null if it is not that one.</summary>
    internal FakeShellAnswer? AiCommandSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("run-readonly", StringComparison.Ordinal))
            return null;
        FakeShellAnswer Refused() => new(2, [$"commande refusée : {command}"]);
        if (Shell(node).Version < 33)
            return Refused();
        var parts = command.Split(' ');
        if (parts.Length != 2 || parts[1].Split(',') is not [var place, var tool, ..] words || !words.All(w => SafeWord().IsMatch(w))
            || !Place().IsMatch(place) || !_ReadOnlyTools.Contains(tool) || (place != "host" && _HostOnlyTools.Contains(tool)))
            return Refused();
        lock (_Lock)
        {
            _ReadOnlyRuns.Add((node, parts[1]));
        }

        var shown = string.Join(' ', words.Skip(1));
        string[] output = shown switch
        {
            "ceph -s" or "ceph status" =>
            [
                "  cluster:", "    id:     6f1c2b8e-0c1d-4a7e-9a55-1f2e3d4c5b6a", "    health: HEALTH_WARN", "            1 pools have too few placement groups", "",
                "  services:", "    mon: 3 daemons, quorum pve-node-01,pve-node-02,pve-node-03", "    osd: 9 osds: 9 up, 9 in"
            ],
            "uptime" => [" 14:02:11 up 12 days,  3:41,  1 user,  load average: 0.42, 0.38, 0.35"],
            "df -h" => ["Filesystem      Size  Used Avail Use% Mounted on", "/dev/sda1        32G   11G   20G  36% /"],
            _ => [$"(sortie simulée de « {shown} » sur {(place == "host" ? node : place)})"]
        };
        return new FakeShellAnswer(0, [.. output, "", "wilco-exit=0"]);
    }

    [GeneratedRegex(@"^[A-Za-z0-9._/@:=+-]+$")]
    private static partial Regex SafeWord();

    [GeneratedRegex(@"^(host|ct[1-9][0-9]{0,8}|vm[1-9][0-9]{0,8})$")]
    private static partial Regex Place();
}
