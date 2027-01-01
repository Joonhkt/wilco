using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Package updates inside the VMs (SSH key script) played without a VM: "pkg-update" starts a simulated update
///     (apt for Debian and Ubuntu, dnf for AlmaLinux), whose output "pkg-status" returns bit by bit (a few lines per second), then the end:
///     reboot needed if the kernel, libssl or openssl-libs changed; one VM in ten (number ending in 3) fails, dpkg held by
///     unattended-upgrades. "pkg-pending" reads the pending updates, emptied by a successful update.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Output lines returned per second of a simulated update.</summary>
    private const int PackageLinesPerSecond = 3;

    private readonly ConcurrentDictionary<(int, string), FakePackageRun> _PackageRuns = new();

    /// <summary>Packages already updated per VM (no longer pending).</summary>
    private readonly ConcurrentDictionary<int, HashSet<string>> _PackagesDone = new();

    /// <summary>Reboot needed, as observed (and why), cleared when the VM then restarts.</summary>
    private readonly ConcurrentDictionary<int, (DateTimeOffset At, string Why)> _PackageReboots = new();

    /// <summary>
    ///     VMs whose qm refuses "guest exec" to the package commands only (software is still read): the case of a production VM
    ///     where the agent answers and pkg-update returns 125. Set by a test.
    /// </summary>
    internal ConcurrentDictionary<int, string> PackagesExecRefused { get; } = new();

    /// <summary>
    ///     VM on end-of-life Debian 11 (VM 990100): 0 at the start, the first run returns the real output (bullseye-backports without
    ///     Release, security packages in 404, code 100) and goes to 1; the next one archives ("wilco: archived repo" lines) and succeeds (2). Set by a test.
    /// </summary>
    internal ConcurrentDictionary<int, int> PackagesEndOfLife { get; } = new();

    /// <summary>
    ///     VM of another end-of-life OS: "ubuntu", "centos", "almalinux", "rocky" (failure output, archiving, successful
    ///     retry in the same run) or "rhel" (Red Hat CDN in 403, left as is, failure). Set by a test.
    /// </summary>
    internal ConcurrentDictionary<int, string> PackagesVault { get; } = new();

    /// <summary>
    ///     Appliance VM, set by a test: "pfsense", "pfsense-major" (2.8 available, never started), "opnsense",
    ///     "truenas", "truenas-core" (refused at launch). A successful update empties its pending updates.
    /// </summary>
    internal ConcurrentDictionary<int, string> PackagesAppliance { get; } = new();

    private readonly ConcurrentDictionary<int, bool> _AppliancesDone = new();

    /// <summary>Start of the "pkg-update" output of an end-of-life OS: the real failure, then the script's archiving.</summary>
    private static List<string> VaultOutput(string family)
    {
        const string Backup = "20261031-101500";
        List<string> failure = family switch
        {
            "ubuntu" =>
            [
                "Err:2 http://archive.ubuntu.com/ubuntu mantic Release", "  404  Not Found [IP: 203.0.113.36 80]",
                "Err:3 http://security.ubuntu.com/ubuntu mantic-security Release", "  404  Not Found [IP: 203.0.113.39 80]",
                "E: The repository 'http://archive.ubuntu.com/ubuntu mantic Release' no longer has a Release file."
            ],
            "centos" =>
            [
                "Could not retrieve mirrorlist http://mirrorlist.centos.org/?release=7&arch=x86_64&repo=os&infra=stock error was",
                "14: curl#6 - \"Could not resolve host: mirrorlist.centos.org; Unknown error\"", "Cannot find a valid baseurl for repo: base/7/x86_64"
            ],
            "almalinux" =>
            [
                "Errors during downloading metadata for repository 'baseos':",
                "  - Status code: 404 for https://repo.almalinux.org/almalinux/8.5/BaseOS/x86_64/os/repodata/repomd.xml (IP: 203.0.113.23)",
                "Error: Failed to download metadata for repo 'baseos': Cannot download repomd.xml: Cannot download repodata/repomd.xml: All mirrors were tried"
            ],
            "rocky" => ["Error: Failed to download metadata for repo 'baseos': Cannot prepare internal mirrorlist: No URLs in mirrorlist"],
            _ =>
            [
                "Errors during downloading metadata for repository 'rhel-8-for-x86_64-baseos-rpms':",
                "  - Status code: 403 for https://cdn.redhat.com/content/dist/rhel8/8/x86_64/baseos/os/repodata/repomd.xml (IP: 203.0.113.88)",
                "Error: Failed to download metadata for repo 'rhel-8-for-x86_64-baseos-rpms': Cannot download repomd.xml: All mirrors were tried",
                "wilco: end of life repo left as is: rhel"
            ]
        };
        if (family == "rhel")
            return failure;
        var file = family == "ubuntu" ? "/etc/apt/sources.list" : "/etc/yum.repos.d/" + family + ".repo";
        failure.Add($"wilco: rewritten {file} (backup {file}.wilco-{Backup})");
        failure.AddRange(family == "ubuntu"
            ? ["wilco: archived repo: mantic -> old-releases.ubuntu.com", "wilco: archived repo: mantic-security -> old-releases.ubuntu.com"]
            : [$"wilco: archived repo: {family} -> vault", "wilco: retry after archive"]);
        return failure;
    }

    /// <summary>Real apt output on an end-of-life Debian 11 (VM 990100).</summary>
    private static List<string> EndOfLifeOutput(int count) =>
    [
        "Hit:1 http://deb.debian.org/debian bullseye InRelease",
        "Err:5 http://deb.debian.org/debian bullseye-backports Release",
        "  404  Not Found [IP: 198.51.100.2 80]",
        "E: The repository 'http://deb.debian.org/debian bullseye-backports Release' no longer has a Release file.",
        $"{count} upgraded, 0 newly installed, 0 to remove and 0 not upgraded.",
        "Err:7 http://security.debian.org/debian-security bullseye-security/main amd64 libssl1.1 amd64 1.1.1w-0+deb11u2",
        "  404  Not Found [IP: 198.51.100.66 80]",
        "E: Unable to fetch some archives, maybe run apt-get update or try with --fix-missing?",
        "== fin code=100 reboot=0"
    ];

    private sealed record FakePackageRun(DateTimeOffset StartedAt, IReadOnlyList<string> Lines, int Code, bool Reboot, string Why);

    private sealed record FakePending(string Name, string From, string To, bool Security, string Suite);

    /// <summary>"pkg-*" commands, or null if it is not one.</summary>
    internal FakeShellAnswer? PackagesSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("pkg-", StringComparison.Ordinal) || Shell(node).Version < 23)
            return null;
        var space = command.IndexOf(' ', StringComparison.Ordinal);
        var word = space < 0 ? command : command[..space];
        var argument = space < 0 ? "" : command[(space + 1)..];
        return word switch
        {
            "pkg-update" => PackageUpdate(node, argument),
            "pkg-status" => PackageStatus(node, argument),
            "pkg-pending" => PackagePending(node, argument),
            _ => null
        };
    }

    private FakeShellAnswer PackageUpdate(string node, string argument)
    {
        var match = PkgUpdateRegex().Match(argument);
        if (!match.Success || (match.Groups["mode"].Value == "pkg") != match.Groups["pkgs"].Success)
            return new FakeShellAnswer(2, [$"commande refusée : pkg-update {argument}"]);
        var vmId = int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture);
        var runId = match.Groups["id"].Value;
        if ((GuestProblem(node, vmId) ?? AccentedGuestExec(node, vmId, "pkg_launch", "pkg_run")) is { } problem)
            return problem;
        if (_PackageRuns.ContainsKey((vmId, runId)))
            return new FakeShellAnswer(3, []) { Errors = [$"already started: /var/log/wilco-paquets-{runId}.log"] };
        if (IsWindowsGuest(node, vmId))
            return WindowsUpdate(vmId, runId, match.Groups["mode"].Value, match.Groups["pkgs"].Success ? match.Groups["pkgs"].Value.Split(',') : []);
        var mode = match.Groups["mode"].Value;
        if (PackagesAppliance.TryGetValue(vmId, out var appliance))
            return ApplianceUpdate(vmId, runId, appliance, mode);
        var (apt, _) = PackageOs(node, vmId);
        if (mode is "plus" or "winget")
            return StartRun(vmId, runId, "apt", [$"mode {mode}: Windows only", "== fin code=2 reboot=0"], 2, false, "");
        var named = match.Groups["pkgs"].Success ? match.Groups["pkgs"].Value.Split(',') : [];
        var pending = PendingOf(node, vmId);
        var chosen = mode switch
        {
            "security" => pending.Where(p => p.Security).ToList(),
            "pkg" => pending.Where(p => named.Contains(p.Name, StringComparer.Ordinal)).ToList(),
            _ => pending
        };
        var endOfLife = apt && PackagesEndOfLife.TryGetValue(vmId, out var eolPass) ? eolPass : -1;
        if (endOfLife == 0)
        {
            PackagesEndOfLife[vmId] = 1;
            return StartRun(vmId, runId, "apt", EndOfLifeOutput(chosen.Count), 100, false, "");
        }

        var vault = PackagesVault.TryGetValue(vmId, out var family) ? family : null;
        if (vault == "rhel")
            return StartRun(vmId, runId, "dnf", [.. VaultOutput(vault), "== fin code=1 reboot=0"], 1, false, "");
        var failed = apt && vmId % 10 == 3 && endOfLife < 0 && vault is null;
        var lines = apt ? AptOutput(vmId, chosen, pending.Count - chosen.Count, failed, mode == "pkg" ? named : null) : DnfOutput(chosen);
        if (endOfLife == 1)
        {
            PackagesEndOfLife[vmId] = 2;
            lines.InsertRange(0, ["wilco: rewritten /etc/apt/sources.list (backup /etc/apt/sources.list.wilco-20261031-101500)",
                "wilco: archived repo: bullseye-backports -> archive.debian.org", "wilco: archived repo: bullseye-security -> archive.debian.org"]);
        }
        if (vault is not null)
            lines.InsertRange(0, VaultOutput(vault));
        var rebootPackages = chosen.Where(p => p.Name.StartsWith("linux-image", StringComparison.Ordinal) || p.Name.StartsWith("libssl", StringComparison.Ordinal)
                                              || p.Name is "kernel" or "openssl-libs" or "libc6" or "systemd").Select(p => p.Name).ToList();
        // Like /var/run/reboot-required: a reboot already requested (and not done) stays so.
        if (rebootPackages.Count == 0 && _PackageReboots.TryGetValue(vmId, out var still) && !(Guest(vmId)?.StartedAt > still.At))
            rebootPackages = [.. still.Why.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        var reboot = !failed && rebootPackages.Count > 0;
        var code = failed ? 100 : 0;
        lines.Add($"== fin code={code} reboot={(reboot ? 1 : 0)} {string.Join(' ', rebootPackages)}".TrimEnd());
        _PackageRuns[(vmId, runId)] = new FakePackageRun(Now, lines, code, reboot, string.Join(' ', rebootPackages));
        if (!failed)
        {
            _PackagesDone.AddOrUpdate(vmId, _ => [.. chosen.Select(p => p.Name)], (_, done) =>
            {
                lock (done)
                    done.UnionWith(chosen.Select(p => p.Name));
                return done;
            });
            if (reboot)
                _PackageReboots[vmId] = (Now, string.Join(' ', rebootPackages));
        }

        return new FakeShellAnswer(0, [apt ? "tool=apt" : "tool=dnf", $"started={runId}"]);
    }

    private FakeShellAnswer PackageStatus(string node, string argument)
    {
        var match = PkgStatusRegex().Match(argument);
        if (!match.Success)
            return new FakeShellAnswer(2, [$"commande refusée : pkg-status {argument}"]);
        var vmId = int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture);
        if ((GuestProblem(node, vmId) ?? AccentedGuestExec(node, vmId, "pkg_status")) is { } problem)
            return problem;
        if (!_PackageRuns.TryGetValue((vmId, match.Groups["id"].Value), out var run))
            return new FakeShellAnswer(3, []) { Errors = [$"no log: /var/log/wilco-paquets-{match.Groups["id"].Value}.log"] };
        var from = int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture);
        var visible = (int)Math.Min(run.Lines.Count, Math.Max(0, (Now - run.StartedAt).TotalSeconds) * PackageLinesPerSecond);
        var last = Math.Min(visible, from + 400);
        var output = new List<string>();
        for (var i = from; i < last; i++)
            output.Add("out=" + run.Lines[i]);
        output.Add($"pos={Math.Max(from, last)}");
        if (last >= run.Lines.Count)
            output.Add($"end={run.Code} {(run.Reboot ? 1 : 0)} {run.Why}".TrimEnd());
        return new FakeShellAnswer(0, output);
    }

    private FakeShellAnswer PackagePending(string node, string argument)
    {
        if (argument.Length == 0 || !argument.All(c => c is >= '0' and <= '9' or ',') || argument.Split(',').Any(p => p.Length == 0 || p[0] == '0'))
            return new FakeShellAnswer(2, [$"commande refusée : pkg-pending {argument}"]);
        var output = new List<string>();
        foreach (var vmId in argument.Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)))
        {
            output.Add($"guest={vmId}");
            if ((GuestProblem(node, vmId) ?? AccentedGuestExec(node, vmId, "pkg_pending")) is { } problem)
            {
                // "pkg_in … 2>&1 || echo "exit=$?"": stderr mixed with the output.
                output.AddRange(problem.Output);
                output.AddRange(problem.Errors);
                output.Add($"exit={problem.Exit}");
            }
            else if (IsWindowsGuest(node, vmId))
                output.AddRange(WindowsPending(vmId));
            else if (PackagesAppliance.TryGetValue(vmId, out var appliance))
                output.AddRange(AppliancePending(vmId, appliance));
            else
            {
                var (apt, _) = PackageOs(node, vmId);
                output.Add(apt ? "tool=apt" : "tool=dnf");
                foreach (var p in PendingOf(node, vmId))
                    output.Add(apt ? $"pend={p.Name}/{p.Suite} {p.To} amd64 [upgradable from: {p.From}]" : $"pend={p.Name}.x86_64 {p.To}");
                if (!apt)
                    output.AddRange(PendingOf(node, vmId).Where(p => p.Security).Select(p => $"psec={p.Name}-{p.To}.x86_64"));
                if (_PackageReboots.TryGetValue(vmId, out var reboot))
                {
                    var started = Guest(vmId)?.StartedAt;
                    if (started is { } at && at > reboot.At)
                        _PackageReboots.TryRemove(vmId, out _);
                    else
                        output.Add($"reboot=1 {reboot.Why}");
                }
            }

            output.Add($"guest-end={vmId}");
        }

        return new FakeShellAnswer(0, output);
    }

    /// <summary>"pkg-update" of an appliance: abridged real outputs, never a reboot, major left alone, "all" mode only.</summary>
    private FakeShellAnswer ApplianceUpdate(int vmId, string runId, string appliance, string mode)
    {
        if (appliance == "truenas-core")
            return new FakeShellAnswer(4, []) { Errors = ["truenas core: out of support"] };
        var tool = appliance.Split('-')[0];
        if (mode != "all")
            return StartRun(vmId, runId, tool, [$"mode {mode}: not for {tool}", "== fin code=2 reboot=0"], 2, false, "");
        if (_AppliancesDone.ContainsKey(vmId))
            return StartRun(vmId, runId, tool, ["Your system is up to date", "== fin code=0 reboot=0"], 0, false, "");
        (List<string> Lines, int Code, string Why) run = appliance switch
        {
            "pfsense-major" => (["2.8.0 version of pfSense is available", "wilco: major upgrade 2.7.2 -> 2.8.0 not run"], 6, ""),
            "pfsense" => (["2.7.2_1 version of pfSense is available", ">>> Upgrading pfSense-kernel... done.", ">>> Upgrading pfSense-pkg-WireGuard... done.",
                "Upgrade is complete."], 0, "pfSense 2.7.2_1"),
            "opnsense" => (["Updating OPNsense repository catalogue...", "[1/2] Upgrading opnsense from 25.1.4 to 25.1.5...", "[2/2] Upgrading py311-certifi from 2024.8.30 to 2024.12.14...",
                "Fetching base-25.1.5-amd64.txz: ... done", "Fetching kernel-25.1.5-amd64.txz: ... done", "Please reboot."], 0, "OPNsense base kernel"),
            _ => (["{\"code\": \"NORMAL\", \"status\": {\"current_version\": {\"train\": \"TrueNAS-SCALE-Fangtooth\"}, \"new_version\": {\"version\": \"25.04.2.1\"}}}",
                "[0%] Downloading update...", "[100%] Update completed."], 0, "TrueNAS 25.04.2.1")
        };
        var reboot = run.Code == 0;
        run.Lines.Add($"== fin code={run.Code} reboot={(reboot ? 1 : 0)} {run.Why}".TrimEnd());
        if (reboot)
            _AppliancesDone[vmId] = true;
        return StartRun(vmId, runId, tool, run.Lines, run.Code, reboot, run.Why);
    }

    /// <summary>"pkg-pending" of an appliance: a major comes out as "major=", never as "pend=".</summary>
    private List<string> AppliancePending(int vmId, string appliance)
    {
        var tool = appliance == "truenas-core" ? appliance : appliance.Split('-')[0];
        List<string> output = [$"tool={tool}"];
        if (_AppliancesDone.ContainsKey(vmId) || appliance == "truenas-core")
            return output;
        output.AddRange(appliance switch
        {
            "pfsense-major" => ["major=2.8.0"],
            "pfsense" => ["pend=pfSense 2.7.2_1", "pend=pfSense-pkg-WireGuard 0.2.9"],
            "opnsense" => ["pend=opnsense-base-kernel", "pend=opnsense 25.1.5", "pend=py311-certifi 2024.12.14"],
            _ => ["pend=TrueNAS 25.04.2.1"]
        });
        return output;
    }

    /// <summary>Holds a simulated update (its whole output, returned bit by bit by "pkg-status") and answers like the launcher.</summary>
    private FakeShellAnswer StartRun(int vmId, string runId, string tool, List<string> lines, int code, bool reboot, string why)
    {
        _PackageRuns[(vmId, runId)] = new FakePackageRun(Now, lines, code, reboot, why);
        return new FakeShellAnswer(0, [$"tool={tool}", $"started={runId}"]);
    }

    internal FakeGuest? Guest(int vmId)
    {
        lock (_Lock)
            return _Guests.FirstOrDefault(g => g.VmId == vmId);
    }

    /// <summary>Like the script: VM absent from the node, Windows, stopped or without an agent, guest-exec forbidden (number % 9 = 4).</summary>
    private FakeShellAnswer? GuestProblem(string node, int vmId)
    {
        FakeGuest? guest;
        lock (_Lock)
            guest = _Guests.FirstOrDefault(g => g.VmId == vmId && g.Node == node);
        if (guest is null)
            return new FakeShellAnswer(3, [$"VM {vmId} absente de {node}"]);
        if (guest.Type == "lxc")
            return guest.Status == "running" ? null : new FakeShellAnswer(1, [$"CT {vmId} not running"]);
        // Like the real script: qm writes its reason to stderr, without JSON on stdout, and the decoding returns 125.
        if (guest.Status != "running" || !AgentOn(guest) || AgentSilent(guest))
            return new FakeShellAnswer(125, []) { Errors = ["QEMU guest agent is not running"] };
        if (ExecBlocked(guest))
            return new FakeShellAnswer(125, []) { Errors = ["Agent error: Command guest-exec has been disabled: the command is not allowed"] };
        if (PackagesExecRefused.TryGetValue(vmId, out var refused))
            return new FakeShellAnswer(125, []) { Errors = [refused] };
        return null;
    }

    /// <summary>
    ///     Like the QEMU agent of Debian 13: a non-ASCII argument to "guest exec" brings it down, qm returns "got timeout"
    ///     and the script 125. VM scripts are read from the one received by "self-update"; without it, those of an old script ("déjà lancée",
    ///     "sécurité" in pkg_launch and pkg_run). Windows (base64 PowerShell) and containers (pct exec, without an agent) are not affected.
    /// </summary>
    private FakeShellAnswer? AccentedGuestExec(string node, int vmId, params string[] scripts)
    {
        FakeGuest? guest;
        lock (_Lock)
            guest = _Guests.FirstOrDefault(g => g.VmId == vmId && g.Node == node);
        if (guest is null || guest.Type == "lxc" || IsWindows(guest))
            return null;
        var shell = Shell(node);
        var accented = shell.Script is { } script
            ? GuestScriptRegex().Matches(script).Any(m => scripts.Contains(m.Groups["name"].Value) && m.Groups["body"].Value.Any(c => c > 127))
            : shell.Version is >= 23 and <= 25 && scripts.Contains("pkg_launch");
        return accented ? new FakeShellAnswer(125, []) { Errors = ["qga command 'guest-exec' failed - got timeout"] } : null;
    }

    /// <summary>apt (Debian, Ubuntu, Debian containers) or dnf (AlmaLinux, Rocky Linux), and the family for pending packages.</summary>
    private (bool Apt, string Os) PackageOs(string node, int vmId)
    {
        FakeGuest? guest;
        lock (_Lock)
            guest = _Guests.FirstOrDefault(g => g.VmId == vmId && g.Node == node);
        if (guest?.Type == "lxc")
            return (true, "debian");
        var (osId, _, _, version) = guest is null ? FakeSoftware.LinuxOs(vmId) : LinuxOs(guest);
        var id = FakeSoftware.Family(osId);
        return (id != "almalinux", id == "ubuntu" && version == "20.04" ? "focal" : id);
    }

    /// <summary>Pending updates of a VM, according to its system, minus those already done.</summary>
    private List<FakePending> PendingOf(string node, int vmId)
    {
        var (_, os) = PackageOs(node, vmId);
        List<FakePending> all = os switch
        {
            "focal" =>
            [
                new("curl", "7.68.0-1ubuntu2.24", "7.68.0-1ubuntu2.25", true, "focal-updates,focal-security"),
                new("libcurl4", "7.68.0-1ubuntu2.24", "7.68.0-1ubuntu2.25", true, "focal-updates,focal-security"),
                new("libssl1.1", "1.1.1f-1ubuntu2.20", "1.1.1f-1ubuntu2.23", true, "focal-updates,focal-security"),
                new("nginx-common", "1.18.0-0ubuntu1.4", "1.18.0-0ubuntu1.5", true, "focal-updates,focal-security"),
                new("nginx-core", "1.18.0-0ubuntu1.4", "1.18.0-0ubuntu1.5", true, "focal-updates,focal-security"),
                new("openssl", "1.1.1f-1ubuntu2.20", "1.1.1f-1ubuntu2.23", true, "focal-updates,focal-security"),
                new("php7.4-cli", "7.4.3-4ubuntu2.22", "7.4.3-4ubuntu2.26", true, "focal-updates,focal-security"),
                new("php7.4-fpm", "7.4.3-4ubuntu2.22", "7.4.3-4ubuntu2.26", true, "focal-updates,focal-security"),
                new("php7.4-mysql", "7.4.3-4ubuntu2.22", "7.4.3-4ubuntu2.26", true, "focal-updates,focal-security"),
                new("sudo", "1.8.31-1ubuntu1.5", "1.8.31-1ubuntu1.5+esm1", true, "focal-updates,focal-security"),
                new("linux-image-5.4.0-218-generic", "5.4.0-216.236", "5.4.0-218.238", false, "focal-updates"),
                new("tzdata", "2024a-0ubuntu0.20.04.1", "2025b-0ubuntu0.20.04.1", false, "focal-updates"),
                new("ubuntu-advantage-tools", "30~20.04", "32.3.1~20.04", false, "focal-updates")
            ],
            "almalinux" =>
            [
                new("openssl", "1:3.2.2-6.el9_5.1", "1:3.2.2-6.el9_5.2", true, ""),
                new("openssl-libs", "1:3.2.2-6.el9_5.1", "1:3.2.2-6.el9_5.2", true, ""),
                new("sudo", "1.9.5p2-10.el9_3", "1.9.5p2-10.el9_6.1", true, ""),
                new("kernel", "5.14.0-570.12.1.el9_6", "5.14.0-570.26.1.el9_6", false, ""),
                new("tzdata", "2025a-1.el9", "2025b-1.el9", false, "")
            ],
            _ =>
            [
                new("nginx", "1.22.1-9+deb12u2", "1.22.1-9+deb12u3", true, "bookworm-security"),
                new("nginx-common", "1.22.1-9+deb12u2", "1.22.1-9+deb12u3", true, "bookworm-security"),
                new("libssl3", "3.0.17-1~deb12u2", "3.0.17-1~deb12u3", true, "bookworm-security"),
                new("openssl", "3.0.17-1~deb12u2", "3.0.17-1~deb12u3", true, "bookworm-security"),
                new("tzdata", "2025b-0+deb12u1", "2025b-0+deb12u2", false, "bookworm-updates")
            ]
        };
        if (!_PackagesDone.TryGetValue(vmId, out var done))
            return all;
        lock (done)
            return [.. all.Where(p => !done.Contains(p.Name))];
    }

    /// <summary>Output of apt-get (update, upgrade or install --only-upgrade), in the real format; dpkg busy for a failing VM.</summary>
    private static List<string> AptOutput(int vmId, IReadOnlyList<FakePending> chosen, int notUpgraded, bool failed, IReadOnlyList<string>? named)
    {
        var mirror = vmId % 9 == 6 ? "http://security.ubuntu.com/ubuntu focal-security" : "http://deb.debian.org/debian-security bookworm-security";
        var lines = new List<string>
        {
            $"Hit:1 {mirror} InRelease", "Reading package lists...", "Reading package lists...", "Building dependency tree...", "Reading state information..."
        };
        if (failed)
        {
            lines.Add("E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 1342 (unattended-upgr)");
            lines.Add("E: Unable to acquire the dpkg frontend lock (/var/lib/dpkg/lock-frontend), is another process using it?");
            return lines;
        }

        foreach (var name in named ?? [])
        {
            if (chosen.All(p => p.Name != name))
                lines.Add($"{name} is already the newest version.");
        }

        lines.Add("Calculating upgrade...");
        if (chosen.Count > 0)
        {
            lines.Add("The following packages will be upgraded:");
            lines.Add("  " + string.Join(' ', chosen.Select(p => p.Name)));
        }

        lines.Add($"{chosen.Count} upgraded, 0 newly installed, 0 to remove and {notUpgraded} not upgraded.");
        if (chosen.Count == 0)
            return lines;
        lines.Add($"Need to get {chosen.Count * 941} kB of archives.");
        var n = 0;
        foreach (var p in chosen)
            lines.Add($"Get:{++n} {mirror}/main amd64 {p.Name} amd64 {p.To} [{(n * 317) % 1500 + 40} kB]");
        lines.Add($"Fetched {chosen.Count * 941} kB in 2s ({chosen.Count * 470} kB/s)");
        foreach (var p in chosen)
        {
            lines.Add($"Preparing to unpack .../{p.Name}_{p.To}_amd64.deb ...");
            lines.Add($"Unpacking {p.Name} ({p.To}) over ({p.From}) ...");
        }

        foreach (var p in chosen)
            lines.Add($"Setting up {p.Name} ({p.To}) ...");
        lines.Add("Processing triggers for libc-bin (2.31-0ubuntu9.17) ...");
        lines.Add("Processing triggers for man-db (2.9.1-1) ...");
        if (chosen.Any(p => p.Name.StartsWith("linux-image", StringComparison.Ordinal) || p.Name.StartsWith("libssl", StringComparison.Ordinal)))
            lines.Add("*** System restart required ***");
        return lines;
    }

    /// <summary>Output of dnf -y upgrade, in the real format.</summary>
    private static List<string> DnfOutput(IReadOnlyList<FakePending> chosen)
    {
        var lines = new List<string> { "Last metadata expiration check: 0:41:12 ago.", "Dependencies resolved." };
        if (chosen.Count == 0)
        {
            lines.Add("Nothing to do.");
            lines.Add("Complete!");
            return lines;
        }

        lines.Add("Upgrading:");
        lines.AddRange(chosen.Select(p => $" {p.Name,-20} x86_64   {p.To,-28} baseos   1.2 M"));
        lines.Add("Transaction Summary");
        lines.Add($"Upgrade  {chosen.Count} Packages");
        lines.Add("Running transaction");
        var total = chosen.Count * 2;
        var i = 0;
        foreach (var p in chosen)
            lines.Add($"  Upgrading        : {p.Name}-{p.To}.x86_64   {++i}/{total}");
        foreach (var p in chosen)
            lines.Add($"  Cleanup          : {p.Name}-{p.From}.x86_64   {++i}/{total}");
        lines.Add("Complete!");
        return lines;
    }

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    [GeneratedRegex(@"^(?<vm>[1-9][0-9]{2,8}):(?<mode>all|security|pkg|plus|winget):(?<id>[a-z0-9]{6,16})(:(?<pkgs>[A-Za-z0-9][A-Za-z0-9+._-]{0,99}(,[A-Za-z0-9][A-Za-z0-9+._-]{0,99}){0,19}))?$")]
    private static partial Regex PkgUpdateRegex();

    [GeneratedRegex(@"^(?<vm>[1-9][0-9]{2,8}):(?<id>[a-z0-9]{6,16}):(?<line>0|[1-9][0-9]{0,8})$")]
    private static partial Regex PkgStatusRegex();

    [GeneratedRegex(@"^\s*(?<name>pkg_[a-z]+)='(?<body>[^']*)'", RegexOptions.Multiline)]
    private static partial Regex GuestScriptRegex();
}
