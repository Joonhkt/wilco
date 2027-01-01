using System.Diagnostics;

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

    [SetUp]
    public void SetUp()
    {
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh, ou un vrai nœud Proxmox");
        _Root = Directory.CreateTempSubdirectory("maint-run-").FullName;
        Directory.CreateDirectory(Path.Combine(_Root, "bin"));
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
            ("PackagesBusy_WhenTheDpkgLockIsHeld_ShouldSayItForTheNodeOnly", PackagesBusy_WhenTheDpkgLockIsHeld_ShouldSayItForTheNodeOnly),
            ("UpgradeOnly_ShouldUpdateTheChosenPackagesOrNothing", UpgradeOnly_ShouldUpdateTheChosenPackagesOrNothing),
            ("NicNames_WhenSlaveOfBond_ShouldWritePermanentMac", NicNames_WhenSlaveOfBond_ShouldWritePermanentMac),
            ("NicNames_WhenTheNewFileIsCutShort_ShouldLeaveTheNetworkAsItWas", NicNames_WhenTheNewFileIsCutShort_ShouldLeaveTheNetworkAsItWas),
            ("NicNames_WhenTwoCardsGiveTheSameMac_ShouldRefuseBeforeWriting", NicNames_WhenTwoCardsGiveTheSameMac_ShouldRefuseBeforeWriting),
            ("HelperLxc_WhenThePublicScriptEnds_ShouldOnlyTellAContainerThatExists", HelperLxc_WhenThePublicScriptEnds_ShouldOnlyTellAContainerThatExists));
    }

    private void DistFiles_WhenSourcesListDExists_ShouldListEveryRepoFile()
    {
        WriteApt();
        var run = Run("", "dist_files");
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
        var run = Run("repo-back bookworm:trixie:docker.list");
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
        var run = Run("ceph-space");
        Assert.That(run.Exit, Is.Zero, run.Error);
        Assert.That(run.Output, Does.Contain("mon-store=pve1:"), "base du moniteur lue par joker");
    }

    private void PackagesBusy_WhenTheDpkgLockIsHeld_ShouldSayItForTheNodeOnly()
    {
        Write("var/lib/dpkg/lock-frontend", "");
        Write("container/lock-frontend", "");
        Write("proc/locks", "1: POSIX  ADVISORY  WRITE 41 00:2f:12 0 EOF\n2: FLOCK  ADVISORY  WRITE 42 00:2f:13 0 EOF\n2: -> POSIX  ADVISORY  WRITE 42 00:2f:13 0 EOF\n");
        Directory.CreateDirectory(Path.Combine(_Root, "proc/41/fd"));
        Directory.CreateDirectory(Path.Combine(_Root, "proc/42/fd"));
        // A container installs its own packages; another process only waits for the lock of the node.
        File.CreateSymbolicLink(Path.Combine(_Root, "proc/41/fd/4"), Path.Combine(_Root, "container/lock-frontend"));
        File.CreateSymbolicLink(Path.Combine(_Root, "proc/42/fd/4"), Path.Combine(_Root, "var/lib/dpkg/lock-frontend"));
        Write("bin/systemctl", "#!/bin/sh\nexit 1\n");
        MakeExecutable("bin/systemctl");
        var free = Run("packages-busy");
        File.CreateSymbolicLink(Path.Combine(_Root, "proc/41/fd/5"), Path.Combine(_Root, "var/lib/dpkg/lock-frontend"));
        var held = Run("packages-busy");
        Assert.Multiple(() =>
        {
            Assert.That((free.Exit, free.Output.Trim()), Is.EqualTo((0, "packages-busy=0")), free.Error);
            Assert.That((held.Exit, held.Output.Trim()), Is.EqualTo((0, "packages-busy=1")), held.Error);
        });
    }

    private void UpgradeOnly_ShouldUpdateTheChosenPackagesOrNothing()
    {
        (string Name, string Body)[] tools =
        [
            ("systemctl", "exit 1"), ("journalctl", "exec sleep 20"), ("dpkg-query", "[ \"$3\" != absent ] && printf 'ii '"),
            ("systemd-run", "while [ \"$1\" != sh ]; do shift; done; exec \"$@\""),
            ("apt-get", $"echo \"$*\" >> '{_Root}/apt.log'; case \"$*\" in \"-s \"*breaks*) echo 'Remv pve-manager [9.0.10]' ;; esac")
        ];
        foreach (var (name, body) in tools)
        {
            Write($"bin/{name}", $"#!/bin/sh\n{body}\n");
            MakeExecutable($"bin/{name}");
        }

        string[] Calls(string command, int exit)
        {
            File.Delete(Path.Combine(_Root, "apt.log"));
            var run = Run(command);
            Assert.That(run.Exit, Is.EqualTo(exit), $"{command}: {run.Output} {run.Error}");
            return File.Exists(Path.Combine(_Root, "apt.log")) ? File.ReadAllLines(Path.Combine(_Root, "apt.log")) : [];
        }

        var done = Calls("upgrade-only openssl,absent", 0);
        Assert.Multiple(() =>
        {
            Assert.That(done[..2], Is.EqualTo(new[] { "update", "-s install --only-upgrade openssl" }), "simulated first, without the package that is not installed");
            Assert.That(done[^1], Does.Contain("--force-confold").And.EndsWith("--no-remove install --only-upgrade openssl"));
            Assert.That(Calls("upgrade-only breaks", 3), Is.EqualTo(new[] { "update", "-s install --only-upgrade breaks" }), "a package would be removed: nothing installed");
            Assert.That(Calls("upgrade-only absent", 3), Is.Empty);
            foreach (var bad in new[] { "upgrade-only", "upgrade-only openssl-", "upgrade-only openssl-,bash", "upgrade-only openssl;id", "upgrade-only -o", "upgrade-only $(id)", "upgrade-only a,,b", "upgrade-only a b" })
                Assert.That(Calls(bad, 2), Is.Empty, bad);
        });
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
        var clock = Stopwatch.StartNew();
        var run = Run("pve-upgrade bookworm:trixie");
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
        var run = Run("nic-names ens18:nic0,ens19:nic1");
        Assert.That(run.Exit, Is.Zero, run.Error);
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(Path.Combine(_Root, "usr/local/lib/systemd/network/50-wilco-nic0.link")), Does.Contain("MACAddress=bc:24:11:00:00:01"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "usr/local/lib/systemd/network/50-wilco-nic1.link")), Does.Contain("MACAddress=bc:24:11:00:00:02"));
        });
    }

    /// <summary>Network file written alongside: a write that stops half-way leaves the one in place, and no new name either.</summary>
    private void NicNames_WhenTheNewFileIsCutShort_ShouldLeaveTheNetworkAsItWas()
    {
        WriteNics("bc:24:11:00:00:01", "bc:24:11:00:00:02");
        var before = File.ReadAllText(Path.Combine(_Root, "etc/network/interfaces"));
        // Disk full, cut: only the start of the new file is written.
        Write("bin/cat", "#!/bin/sh\ncase \"$*\" in */nic-names/interfaces) head -c 5 \"$1\"; exit 1 ;; esac\nexec /bin/cat \"$@\"\n");
        MakeExecutable("bin/cat");
        var cut = Run("nic-names ens18:nic0,ens19:nic1");
        var kept = File.ReadAllText(Path.Combine(_Root, "etc/network/interfaces"));
        var links = Directory.EnumerateFiles(Path.Combine(_Root, "usr/local/lib/systemd/network")).ToList();

        File.Delete(Path.Combine(_Root, "bin/cat"));
        var done = Run("nic-names ens18:nic0,ens19:nic1");
        Assert.Multiple(() =>
        {
            Assert.That(cut.Exit, Is.Not.Zero, cut.Output);
            Assert.That(cut.Output, Does.Not.Contain("reboot="));
            Assert.That(kept, Is.EqualTo(before));
            Assert.That(links, Is.Empty);
            Assert.That(done.Exit, Is.Zero, done.Error);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/network/interfaces")), Does.Contain("bond-slaves nic0 nic1"));
            Assert.That(Directory.EnumerateFiles(_Root, "*part", SearchOption.AllDirectories), Is.Empty);
        });
    }

    private void NicNames_WhenTwoCardsGiveTheSameMac_ShouldRefuseBeforeWriting()
    {
        WriteNics("bc:24:11:00:00:01", "BC:24:11:00:00:01");
        var run = Run("nic-names ens18:nic0,ens19:nic1");
        Assert.That(run.Exit, Is.EqualTo(3), run.Output);
        Assert.That(Directory.Exists(Path.Combine(_Root, "usr/local/lib/systemd/network")) && Directory.EnumerateFiles(Path.Combine(_Root, "usr/local/lib/systemd/network")).Any(),
            Is.False, "aucun fichier .link écrit");
    }

    /// <summary>What the public script says of itself is not believed: its container is looked for, and its last error told when there is none.</summary>
    private void HelperLxc_WhenThePublicScriptEnds_ShouldOnlyTellAContainerThatExists()
    {
        (string Case, bool Created, int Ends, string Journal, int Exit, string Said)[] table =
        [
            ("created", true, 0, "", 0, ""),
            // A question that nobody can answer: the script leaves with code 0.
            ("asked", false, 0, "  \u001b[36mUsing Generated Settings\u001b[m\n\r\u001b[K  ✖️  \u001b[01;31mUser exited script\u001b[m\n\n", 3,
                "terminé sans créer le conteneur 120 : User exited script\n"),
            // The number is still that of a volume: the script takes the next one.
            ("moved", false, 0, "  💡  Container ID 120 is already in use. Using next available ID: 121\n  ✔️  Completed successfully!\n", 3,
                "Container ID 120 is already in use. Using next available ID: 121\n"),
            ("failed", true, 100, "  Error: APT: a package failed\n  ✖️  Could not read your response\n  ✖️  Remove it manually: pct destroy 120\n", 100,
                "en échec (code 100) : Error: APT: a package failed ; le conteneur 120 est resté sur pve1\n")
        ];
        var made = Path.Combine(_Root, "etc/pve/lxc/120.conf");
        foreach (var folder in new[] { "etc/pve/nodes/pve1", "etc/pve/lxc" })
            Directory.CreateDirectory(Path.Combine(_Root, folder));
        Write("bin/curl", "#!/bin/sh\nwhile [ \"$1\" != -o ]; do shift; done\necho 'exit 0' >\"$2\"\n");
        Write("bin/journalctl", $"#!/bin/sh\ncase \" $* \" in *' -f '*) ;; *) cat '{_Root}/journal' ;; esac\n");
        foreach (var tool in new[] { "systemctl", "sleep" })
            Write($"bin/{tool}", "#!/bin/sh\nexit 0\n");
        foreach (var (name, created, ends, journal, exit, said) in table)
        {
            File.Delete(made);
            Write("journal", journal);
            Write("bin/systemd-run", $"#!/bin/sh\necho \"$*\" >'{_Root}/asked'\n{(created ? $": >'{made}'" : ":")}\nexit {ends}\n");
            foreach (var tool in new[] { "curl", "journalctl", "systemctl", "sleep", "systemd-run" })
                MakeExecutable($"bin/{tool}");

            var run = NodeScriptParts.Run(_Root, "helper-lxc debian:120:web:1:512:4:data:local:vmbr0:192.0.2.9/24:192.0.2.1:30", ["/etc/pve"]);

            Assert.Multiple(() =>
            {
                Assert.That(run.Exit, Is.EqualTo(exit), $"{name} : {run.Error}");
                Assert.That(run.Output.Contains("\nhelper=120\n", StringComparison.Ordinal), Is.EqualTo(exit == 0), $"{name} : {run.Output}");
                Assert.That(run.Error, Does.Contain(said), name);
                Assert.That(File.ReadAllText(Path.Combine(_Root, "asked")), Does.Contain("--setenv=mode=generated ").And.Contain("--setenv=var_container_storage=data "), name);
            });
        }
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
        foreach (var tool in new[] { "update-initramfs", "systemd-run" })
        {
            Write($"bin/{tool}", "#!/bin/sh\nexit 0\n");
            MakeExecutable($"bin/{tool}");
        }
    }

    private void WriteApt()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "etc/apt/sources.list.d"));
        Write("etc/apt/sources.list", "deb http://deb.debian.org/debian bookworm main\n");
        Write("etc/apt/sources.list.d/pve.list", "deb http://download.proxmox.com/debian/pve bookworm pve-no-subscription\n");
        Write("etc/apt/sources.list.d/debian.sources", "Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bookworm-updates\n");
    }

    private (int Exit, string Output, string Error) Run(string command, string? call = null) =>
        NodeScriptParts.Run(_Root, command, ["/etc/apt", "/etc/os-release", "/var/lib/ceph/mon", "/etc/pve/ceph.conf", "/var/backups", "/var/lib/dpkg", "/proc"], call);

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
