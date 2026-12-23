using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Major release upgrade played without a VM or a node: "dist-check" reads the VM system (Debian 12 by
///     default), its pending packages (those of the simulated updates), a third-party repository (docker.list) for an even VM; "dist-upgrade"
///     returns an apt output followed by "pkg-status", then switches the VM to Debian 13. "pve8to9", "pve-upgrade" and "repo-back" simulate
///     Proxmox VE 8 → 9 on the nodes set to 8.4 (<see cref="NodesOnPve8" />). Failures set by a test (<see cref="DistFail" />,
///     <see cref="MajorFail" />).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Proxmox VE version of a node still on 8 (demo and tests).</summary>
    internal const string Pve8Release = "8.4.14";

    /// <summary>Nodes still on Proxmox VE 8.4 (set by a test or FAKEPVE_PVE8); a successful "pve-upgrade" moves them to 9.</summary>
    internal ConcurrentDictionary<string, bool> NodesOnPve8 { get; } = new(StringComparer.Ordinal);

    /// <summary>Failure set for a node's "Upgrade to 9": "pve8to9" (one FAIL), "ceph" (Reef repository), "update" (code 4), "upgrade" (code 1).</summary>
    internal ConcurrentDictionary<string, string> MajorFail { get; } = new(StringComparer.Ordinal);

    /// <summary>Failure set for a VM upgrade: exit code of the script (13 mixed file, 20 apt-get update, 22 full-upgrade).</summary>
    internal ConcurrentDictionary<int, int> DistFail { get; } = new();

    /// <summary>VMs whose read still sees pending packages even when up to date (set by a test); by default, those of the simulated updates.</summary>
    internal ConcurrentDictionary<int, bool> DistReady { get; } = new();

    /// <summary>Proxmox VE version returned for this node (status, version).</summary>
    private string PveReleaseOf(string node) => NodesOnPve8.ContainsKey(node) ? Pve8Release : IsUpgraded(node) ? "9.0.11" : "9.0.10";

    /// <summary>"nodes/{node}/version" (read again after the upgrade).</summary>
    internal object NodeVersion(string node)
    {
        EnsureNode(node);
        var release = PveReleaseOf(node);
        return new Dictionary<string, object?> { ["version"] = release, ["release"] = release[..release.LastIndexOf('.')], ["repoid"] = "deadbeef" };
    }

    /// <summary>Commands, or null if it is not one.</summary>
    internal FakeShellAnswer? DistUpgradeSsh(string node, string? command)
    {
        if (command is null || Shell(node).Version < 69)
            return null;
        var space = command.IndexOf(' ', StringComparison.Ordinal);
        var word = space < 0 ? command : command[..space];
        var argument = space < 0 ? "" : command[(space + 1)..];
        return word switch
        {
            "dist-check" => DistCheck(node, argument),
            "dist-upgrade" => DistUpgrade(node, argument),
            "pve8to9" => Pve8to9(node),
            "pve-upgrade" => PveUpgrade(node, argument),
            "repo-back" => RepoBack(argument),
            _ => null
        };
    }

    private FakeShellAnswer DistCheck(string node, string argument)
    {
        if (!int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) || vmId < 100)
            return new FakeShellAnswer(2, [$"commande refusée : dist-check {argument}"]);
        if (GuestProblem(node, vmId) is { } problem)
            return problem;
        var guest = Guest(vmId)!;
        var (id, _, _, version) = LinuxOs(guest);
        var codename = id == "debian" ? version switch { "11" => "bullseye", "12" => "bookworm", "13" => "trixie", _ => "" } : "";
        var pending = DistReady.ContainsKey(vmId) ? 0 : PendingOf(node, vmId).Count;
        List<string> lines =
        [
            $"os={id} ver={version} code={codename}", "free=8123456", $"pend={pending}", "failed=0",
            "file=/etc/apt/sources.list", $"uri=http://deb.debian.org/debian {codename}", $"uri=http://security.debian.org/debian-security {codename}-security"
        ];
        if (vmId % 2 == 0)
            lines.AddRange(["file=/etc/apt/sources.list.d/docker.list", $"uri=https://download.docker.com/linux/debian {codename}"]);
        return new FakeShellAnswer(0, lines);
    }

    private FakeShellAnswer DistUpgrade(string node, string argument)
    {
        var match = DistUpgradeRegex().Match(argument);
        if (!match.Success)
            return new FakeShellAnswer(2, [$"commande refusée : dist-upgrade {argument}"]);
        var vmId = int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture);
        var runId = match.Groups["id"].Value;
        var (from, to) = (match.Groups["from"].Value, match.Groups["to"].Value);
        var keep = match.Groups["keep"].Success ? match.Groups["keep"].Value.Split(',') : [];
        if (GuestProblem(node, vmId) is { } problem)
            return problem;
        if (_PackageRuns.ContainsKey((vmId, runId)))
            return new FakeShellAnswer(3, []) { Errors = [$"already started: /var/log/wilco-paquets-{runId}.log"] };
        var guest = Guest(vmId)!;
        var (id, _, _, version) = LinuxOs(guest);
        var current = id == "debian" && version == "12" ? "bookworm" : id == "debian" && version == "11" ? "bullseye" : $"{id}{version}";
        if (current != from)
            return StartRun(vmId, runId, "apt", [$"wilco: refused: system {id}:{current} is not debian:{from}", "== fin code=10 reboot=0 not-" + from], 10, false, "not-" + from);

        var docker = vmId % 2 == 0;
        List<string> lines = ["wilco: step=checks", "wilco: step=backup", "wilco: backup /var/backups/wilco-apt-20261112-153000.tar.gz", "wilco: step=sources",
            $"wilco: sources /etc/apt/sources.list: {from} -> {to}"];
        if (docker)
            lines.Add("wilco: repo disabled: /etc/apt/sources.list.d/docker.list");
        var fail = DistFail.TryGetValue(vmId, out var code) ? code : 0;
        if (fail == 13)
            return StartRun(vmId, runId, "apt", ["wilco: step=checks", "wilco: refused: /etc/apt/sources.list mixes debian and another repo", "== fin code=13 reboot=0 mixed"], 13, false, "mixed");
        lines.AddRange(["wilco: step=update", $"Get:1 http://deb.debian.org/debian {to} InRelease [140 kB]", $"Get:2 http://deb.debian.org/debian {to}/main amd64 Packages [9670 kB]"]);
        if (fail == 20)
        {
            lines.AddRange([$"E: The repository 'http://deb.debian.org/debian {to} Release' does not have a Release file.", "wilco: sources restored", "== fin code=20 reboot=0 update"]);
            return StartRun(vmId, runId, "apt", lines, 20, false, "update");
        }

        lines.AddRange(["wilco: step=upgrade", "0 upgraded, 0 newly installed, 0 to remove and 412 not upgraded.", "wilco: step=full-upgrade",
            "412 upgraded, 96 newly installed, 18 to remove and 0 not upgraded.", "Unpacking libc6:amd64 (2.41-12) over (2.36-9+deb12u10) ...",
            "Setting up libc6:amd64 (2.41-12) ...", "Unpacking linux-image-6.12.48+deb13-amd64 (6.12.48-1) ...", "Setting up systemd (257.8-1~deb13u2) ..."]);
        if (fail == 22)
        {
            lines.AddRange(["E: Sub-process /usr/bin/dpkg returned an error code (1)", "== fin code=22 reboot=0 full-upgrade"]);
            return StartRun(vmId, runId, "apt", lines, 22, false, "full-upgrade");
        }

        lines.Add("wilco: step=repos");
        if (docker)
            lines.Add(keep.Contains("docker.list", StringComparer.Ordinal)
                ? $"wilco: repo enabled for {to}: /etc/apt/sources.list.d/docker.list"
                : "wilco: repo left disabled: /etc/apt/sources.list.d/docker.list");
        lines.Add("== fin code=0 reboot=1 dist-upgrade");
        // Debian 13 at the next agent start (the read after the reboot sees it).
        lock (_Lock)
            guest.LinuxSystem = to == "trixie" ? ("debian", "Debian GNU/Linux", "Debian GNU/Linux 13 (trixie)", "13") : ("debian", "Debian GNU/Linux", "Debian GNU/Linux 12 (bookworm)", "12");
        return StartRun(vmId, runId, "apt", lines, 0, true, "dist-upgrade");
    }

    private FakeShellAnswer Pve8to9(string node)
    {
        if (!NodesOnPve8.ContainsKey(node))
            return new FakeShellAnswer(3, []) { Errors = ["pve8to9 absent: proxmox-ve 8.4 needed"] };
        var fail = MajorFail.TryGetValue(node, out var where) && where == "pve8to9";
        List<string> lines =
        [
            "= CHECKING VERSION INFORMATION FOR PVE PACKAGES =", "", "Checking for package updates..", "PASS: all packages up-to-date", "",
            $"PASS: proxmox-ve package has version >= 8.4-0", "", "= CHECKING CLUSTER HEALTH/SETTINGS =", "",
            fail ? "FAIL: corosync.conf (3) and pmxcfs (4) don't agree about size of nodelist." : "PASS: systemd unit 'pve-cluster.service' is in state 'active'",
            "PASS: Cluster Filesystem is quorate.", "", "= CHECKING VIRTUAL GUEST RESOURCE PROPERTIES =", "",
            "WARN: VMs with the machine version 'pc-i440fx-8.1' pinned:", "    101, 104", "", "= SUMMARY =", "", "TOTAL:    6", "PASSED:   4", "SKIPPED:  0",
            "WARNINGS: 1", $"FAILURES: {(fail ? 1 : 0)}", "", "wilco-sources:", "os=debian ver=12 code=bookworm",
            "file=/etc/apt/sources.list", "uri=http://deb.debian.org/debian bookworm", "uri=http://security.debian.org/debian-security bookworm-security",
            "file=/etc/apt/sources.list.d/pve-no-subscription.list", "uri=http://download.proxmox.com/debian/pve bookworm",
            "file=/etc/apt/sources.list.d/ceph.list", "uri=http://download.proxmox.com/debian/ceph-squid bookworm",
            "file=/etc/apt/sources.list.d/zabbix.list", "uri=https://repo.zabbix.com/zabbix/7.0/debian bookworm"
        ];
        return new FakeShellAnswer(0, lines);
    }

    private FakeShellAnswer PveUpgrade(string node, string argument)
    {
        if (argument != "bookworm:trixie")
            return new FakeShellAnswer(2, [$"commande refusée : pve-upgrade {argument}"]);
        if (!NodesOnPve8.ContainsKey(node))
            return new FakeShellAnswer(3, []) { Errors = ["system is trixie, not bookworm"] };
        var fail = MajorFail.TryGetValue(node, out var where) ? where : null;
        if (fail == "ceph")
            return new FakeShellAnswer(3, []) { Errors = ["ceph repo older than squid in /etc/apt/sources.list.d/ceph.list: upgrade ceph first"] };
        List<string> lines =
        [
            "wilco: backup /var/backups/wilco-apt-20261112-153000.tar.gz", "wilco: sources /etc/apt/sources.list: bookworm -> trixie",
            "wilco: sources /etc/apt/sources.list.d/pve-no-subscription.list: bookworm -> trixie", "wilco: sources /etc/apt/sources.list.d/ceph.list: bookworm -> trixie",
            "wilco: repo disabled: /etc/apt/sources.list.d/zabbix.list", "wilco: step=update", "Get:1 http://download.proxmox.com/debian/pve trixie InRelease [2771 B]"
        ];
        if (fail == "update")
            return new FakeShellAnswer(4, [.. lines, "wilco: sources restored"]) { Errors = ["apt-get update failed: sources restored"] };
        lines.AddRange(["wilco: step=dist-upgrade", "831 upgraded, 112 newly installed, 9 to remove and 0 not upgraded.",
            "Setting up pve-manager (9.0.10) ...", "Setting up proxmox-ve (9.0.0) ..."]);
        if (fail == "upgrade")
            return new FakeShellAnswer(1, [.. lines, "E: Sub-process /usr/bin/dpkg returned an error code (1)"])
            {
                Errors = [$"major upgrade failed (code 1): journalctl -u wilco-major.service"]
            };
        NodesOnPve8.TryRemove(node, out _);
        return new FakeShellAnswer(0, lines);
    }

    private static FakeShellAnswer RepoBack(string argument)
    {
        var match = RepoBackRegex().Match(argument);
        if (!match.Success)
            return new FakeShellAnswer(2, [$"commande refusée : repo-back {argument}"]);
        var keep = match.Groups["keep"].Success ? match.Groups["keep"].Value.Split(',') : [];
        return new FakeShellAnswer(0,
        [
            keep.Contains("zabbix.list", StringComparer.Ordinal)
                ? $"wilco: repo enabled for {match.Groups["to"].Value}: /etc/apt/sources.list.d/zabbix.list"
                : "wilco: repo left disabled: /etc/apt/sources.list.d/zabbix.list"
        ]);
    }

    [GeneratedRegex(@"^(?<vm>[1-9][0-9]{2,8}):(?<from>[a-z]{3,12}):(?<to>[a-z]{3,12}):(?<id>[a-z0-9]{6,16})(:(?<keep>[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)(,[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)){0,19}))?$")]
    private static partial Regex DistUpgradeRegex();

    [GeneratedRegex(@"^(?<from>[a-z]{3,12}):(?<to>[a-z]{3,12})(:(?<keep>[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)(,[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.(list|sources)){0,19}))?$")]
    private static partial Regex RepoBackRegex();
}
