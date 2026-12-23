using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Arms of the SSH key script run in a shell (set -f like the real script), node paths moved into a temporary
///     folder: repository files read by glob, third-party repositories returned, Ceph monitor database, immediate refusal of the major
///     version upgrade, own MAC address of the cards of a bond.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class MaintenanceScriptRunTests
{
    private string _Root = "";
    private string _Script = "";

    [SetUp]
    public void SetUp()
    {
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh, ou un vrai nœud Proxmox");
        _Root = Directory.CreateTempSubdirectory("maint-run-").FullName;
        Directory.CreateDirectory(Path.Combine(_Root, "bin"));
        _Script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [TearDown]
    public void TearDown()
    {
        if (_Root.Length > 0 && Directory.Exists(_Root))
            Directory.Delete(_Root, true);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.RunEach(
            SetUp,
            TearDown,
            ("DistFiles_WhenSourcesListDExists_ShouldListEveryRepoFile", DistFiles_WhenSourcesListDExists_ShouldListEveryRepoFile),
            ("RepoBack_WhenARepoWasDisabled_ShouldPutItBack", RepoBack_WhenARepoWasDisabled_ShouldPutItBack),
            ("CephSpace_WhenMonStoreExists_ShouldPrintMonStore", CephSpace_WhenMonStoreExists_ShouldPrintMonStore),
            ("PveUpgrade_WhenReposRefused_ShouldExitImmediatelyWithCode3", PveUpgrade_WhenReposRefused_ShouldExitImmediatelyWithCode3),
            ("NicNames_WhenSlaveOfBond_ShouldWritePermanentMac", NicNames_WhenSlaveOfBond_ShouldWritePermanentMac),
            ("NicNames_WhenTwoCardsGiveTheSameMac_ShouldRefuseBeforeWriting", NicNames_WhenTwoCardsGiveTheSameMac_ShouldRefuseBeforeWriting));
    }

    private void DistFiles_WhenSourcesListDExists_ShouldListEveryRepoFile()
    {
        WriteApt();
        var run = Run(DistFunctions() + "\ndist_files\n");
        Assert.That(run.Exit, Is.Zero, run.Error);
        Assert.That(run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Path.GetFileName),
            Is.EquivalentTo(new[] { "sources.list", "pve.list", "debian.sources" }), "chaque fichier de dépôts, joker développé");
    }

    private void RepoBack_WhenARepoWasDisabled_ShouldPutItBack()
    {
        WriteApt();
        Write("etc/apt/sources.list.d/docker.list.wilco-off-20000101-000000", "deb https://download.docker.com/linux/debian bookworm stable\n");
        Write("bin/apt-get", "#!/bin/sh\nexit 0\n");
        MakeExecutable("bin/apt-get");
        var run = Run(DistFunctions() + "\ndist_node_back bookworm trixie docker.list\n");
        Assert.That(run.Exit, Is.Zero, run.Error);
        Assert.That(run.Output, Does.Contain("repo enabled for trixie"), run.Output);
        Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/apt/sources.list.d/docker.list")), Does.Contain("trixie"));
    }

    private void CephSpace_WhenMonStoreExists_ShouldPrintMonStore()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "var/lib/ceph/mon/ceph-pve1/store.db"));
        Write("var/lib/ceph/mon/ceph-pve1/store.db/000001.sst", new string('x', 4096));
        Write("etc/pve/ceph.conf", "[global]\n");
        Write("bin/ceph", "#!/bin/sh\nexit 0\n");
        MakeExecutable("bin/ceph");
        var body = Between("  ceph-space) no_arg", "  ceph-trash-purge)");
        var run = Run(Helpers("refuse()", "no_arg()") + "\nnode=pve1\narg=\ncmd=ceph-space\ncase \"$cmd\" in\n" + body + "esac\n");
        Assert.That(run.Exit, Is.Zero, run.Error);
        Assert.That(run.Output, Does.Contain("mon-store=pve1:"), "base du moniteur lue par joker");
    }

    private void PveUpgrade_WhenReposRefused_ShouldExitImmediatelyWithCode3()
    {
        WriteApt();
        Write("etc/os-release", "ID=debian\nVERSION_CODENAME=bullseye\n");
        // The log follow never stops on its own: it must be killed when the script exits.
        Write("bin/journalctl", "#!/bin/sh\nexec sleep 20\n");
        Write("bin/systemctl", "#!/bin/sh\nexit 1\n");
        MakeExecutable("bin/journalctl");
        MakeExecutable("bin/systemctl");
        var body = Between("  pve-upgrade) ", "  repo-back) ");
        var clock = Stopwatch.StartNew();
        var run = Run(Helpers("refuse()", "no_arg()") + "\n" + DistFunctions() + "\nnode=pve1\narg=bookworm:trixie\ncmd=pve-upgrade\ncase \"$cmd\" in\n" + body + "esac\n");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.EqualTo(3), run.Error);
            Assert.That(run.Error, Does.Contain("system is bullseye"));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "sortie rendue sans attendre le suivi du journal");
        });
    }

    private void NicNames_WhenSlaveOfBond_ShouldWritePermanentMac()
    {
        WriteNics("bc:24:11:00:00:01", "bc:24:11:00:00:02");
        var run = RunNicNames("ens18:nic0,ens19:nic1");
        Assert.That(run.Exit, Is.Zero, run.Error);
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(Path.Combine(_Root, "usr/local/lib/systemd/network/50-wilco-nic0.link")), Does.Contain("MACAddress=bc:24:11:00:00:01"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "usr/local/lib/systemd/network/50-wilco-nic1.link")), Does.Contain("MACAddress=bc:24:11:00:00:02"));
        });
    }

    private void NicNames_WhenTwoCardsGiveTheSameMac_ShouldRefuseBeforeWriting()
    {
        WriteNics("bc:24:11:00:00:01", "BC:24:11:00:00:01");
        var run = RunNicNames("ens18:nic0,ens19:nic1");
        Assert.That(run.Exit, Is.EqualTo(3), run.Output);
        Assert.That(Directory.Exists(Path.Combine(_Root, "usr/local/lib/systemd/network")) && Directory.EnumerateFiles(Path.Combine(_Root, "usr/local/lib/systemd/network")).Any(),
            Is.False, "aucun fichier .link écrit");
    }

    private void WriteNics(string mac18, string mac19)
    {
        // Two cards of a bond: "address" carries the bond's MAC, "perm_hwaddr" the card's own MAC.
        foreach (var (nic, mac) in new[] { ("ens18", mac18), ("ens19", mac19) })
        {
            Directory.CreateDirectory(Path.Combine(_Root, $"sys/class/net/{nic}/bonding_slave"));
            Write($"sys/class/net/{nic}/address", "bc:24:11:00:00:01\n");
            Write($"sys/class/net/{nic}/bonding_slave/perm_hwaddr", mac + "\n");
        }

        Directory.CreateDirectory(Path.Combine(_Root, "etc/network"));
        Write("etc/network/interfaces", "auto bond0\niface bond0 inet manual\n\tbond-slaves ens18 ens19\n");
        foreach (var tool in new[] { "python3", "update-initramfs", "systemd-run" })
        {
            Write($"bin/{tool}", "#!/bin/sh\nexit 0\n");
            MakeExecutable($"bin/{tool}");
        }
    }

    private (int Exit, string Output, string Error) RunNicNames(string arg)
    {
        var body = Between("  nic-names) ", "  # \"net-apply seconds");
        var script = Helpers("refuse()", "each()", "nic_name()", "nic_pair()") + $"\nnode=pve1\narg={arg}\ncmd=nic-names\ncase \"$cmd\" in\n" + body + "esac\n";
        return Run(script.Replace("/sys/class/net", _Root + "/sys/class/net", StringComparison.Ordinal)
            .Replace("/usr/local/lib/systemd/network", _Root + "/usr/local/lib/systemd/network", StringComparison.Ordinal)
            .Replace("/etc/network/interfaces", _Root + "/etc/network/interfaces", StringComparison.Ordinal));
    }

    private void WriteApt()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "etc/apt/sources.list.d"));
        Write("etc/apt/sources.list", "deb http://deb.debian.org/debian bookworm main\n");
        Write("etc/apt/sources.list.d/pve.list", "deb http://download.proxmox.com/debian/pve bookworm pve-no-subscription\n");
        Write("etc/apt/sources.list.d/debian.sources", "Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bookworm-updates\n");
    }

    private string DistFunctions() => string.Join('\n', _Script.Split('\n')
        .SkipWhile(l => !l.StartsWith("dist_files()", StringComparison.Ordinal))
        .TakeWhile(l => !l.TrimStart().StartsWith("dist_check='", StringComparison.Ordinal)));

    private string Helpers(params string[] names) => string.Join('\n', _Script.Split('\n').Where(l => names.Any(n => l.StartsWith(n, StringComparison.Ordinal)))
        .Select(l => l.StartsWith("each()", StringComparison.Ordinal) ? Block(l) : l));

    private string Block(string first)
    {
        var lines = _Script.Split('\n');
        var start = Array.IndexOf(lines, first);
        var end = Array.IndexOf(lines, "}", start);
        return string.Join('\n', lines[start..(end + 1)]);
    }

    private string Between(string from, string to)
    {
        var start = _Script.IndexOf(from, StringComparison.Ordinal);
        return _Script[start.._Script.IndexOf(to, start, StringComparison.Ordinal)];
    }

    private (int Exit, string Output, string Error) Run(string body)
    {
        var script = "set -eu\nset -f\n" + body;
        foreach (var path in new[] { "/etc/apt", "/etc/os-release", "/var/lib/ceph/mon", "/etc/pve/ceph.conf", "/var/backups" })
            script = script.Replace(path, _Root + path, StringComparison.Ordinal);
        var info = new ProcessStartInfo("/bin/sh", ["-s"])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["PATH"] = $"{_Root}/bin:/usr/bin:/bin" }
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_Root, path))!);
        File.WriteAllText(Path.Combine(_Root, path), text);
    }

    private void MakeExecutable(string path)
    {
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(Path.Combine(_Root, path), UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
    }
}
