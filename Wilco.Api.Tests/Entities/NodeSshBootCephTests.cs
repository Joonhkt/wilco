using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Boot commands and safe Ceph stop commands run by sh with fake tools (first in PATH) and test files: kernel purge, safe Ceph stop,
///     features of a container, EFI partition read without mounting it; then the arguments built in C# (same forms as the script).
/// </summary>
[TestFixture]
public sealed class NodeSshBootCephTests
{
    private string _Root = "";

    [Test]
    public void AllRules()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("shell Linux sans Proxmox requis");
        Scenarios.RunEach(SetUp, TearDown,
            ("KernelPurge_WhenOldKernelsOrSeriesPackagesRemain_ShouldPurgeThemOnlyAfterTheAptSimulation", KernelPurge_WhenOldKernelsOrSeriesPackagesRemain_ShouldPurgeThemOnlyAfterTheAptSimulation),
            ("KernelPurge_WhenAnInstalledPackageRequiresAnOldKernel_ShouldKeepItAndPurgeTheRestAndRefuseWhatAptWouldInstall",
                KernelPurge_WhenAnInstalledPackageRequiresAnOldKernel_ShouldKeepItAndPurgeTheRestAndRefuseWhatAptWouldInstall),
            ("CephOkToStop_WhenCephAnswersEbusyOrFails_ShouldSayNoOrExit1NeverOk", CephOkToStop_WhenCephAnswersEbusyOrFails_ShouldSayNoOrExit1NeverOk),
            ("CtFeatures_WhenTheLineLeavesTheWhitelistOrTheContainerIsUnprivilegedWithMount_ShouldRefuseBeforePct",
                CtFeatures_WhenTheLineLeavesTheWhitelistOrTheContainerIsUnprivilegedWithMount_ShouldRefuseBeforePct),
            ("BootFacts_WhenAnEspIsNotMounted_ShouldReadFreeSpaceFromFsInfoWithoutMounting", BootFacts_WhenAnEspIsNotMounted_ShouldReadFreeSpaceFromFsInfoWithoutMounting),
            ("Arguments_WhenValidOrInvalid_ShouldBuildOnlyWhatTheScriptAccepts", Arguments_WhenValidOrInvalid_ShouldBuildOnlyWhatTheScriptAccepts),
            ("CrushRuleRename_WhenNotTheTemporaryRuleOfAnEdit_ShouldRefuseBeforeCeph", CrushRuleRename_WhenNotTheTemporaryRuleOfAnEdit_ShouldRefuseBeforeCeph));
    }

    [SetUp]
    public void SetUp()
    {
        _Root = Directory.CreateTempSubdirectory("wilco-bootceph-").FullName;
        Directory.CreateDirectory(Path.Combine(_Root, "bin"));
        Directory.CreateDirectory(Path.Combine(_Root, "etc/pve/lxc"));
        Directory.CreateDirectory(Path.Combine(_Root, "etc/kernel"));
        File.WriteAllText(Path.Combine(_Root, "log"), "");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Root, true);

    private void KernelPurge_WhenOldKernelsOrSeriesPackagesRemain_ShouldPurgeThemOnlyAfterTheAptSimulation()
    {
        File.WriteAllText(Path.Combine(_Root, "dpkg"), string.Join('\n', "proxmox-kernel-6.8.12-1-pve-signed", "proxmox-kernel-6.8.12-4-pve-signed",
            "proxmox-kernel-6.8.12-9-pve-signed", "pve-kernel-5.15.108-1-pve", "proxmox-kernel-6.8.12-1-pve;x", "proxmox-kernel-helper") + "\n");
        KernelTools("6.8.12-4-pve");

        var run = Run("kernel-purge");
        Assert.That(run.Exit, Is.Zero, run.Output);
        var log = File.ReadAllText(Path.Combine(_Root, "log"));
        var purge = log.Split('\n').SingleOrDefault(l => l.StartsWith("purge ", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(purge, Is.EqualTo("purge proxmox-kernel-6.8.12-1-pve-signed pve-kernel-5.15.108-1-pve"), "jamais le noyau en cours ni le plus récent\n" + run.Output + log);
            Assert.That(log, Does.Contain("simulate proxmox-kernel-6.8.12-1-pve-signed pve-kernel-5.15.108-1-pve\n"), "simulation avant la purge");
            Assert.That(log, Does.Contain("apt-mark manual proxmox-kernel-6.8.12-4-pve-signed").And.Contain("apt-mark manual proxmox-kernel-6.8.12-9-pve-signed"));
            Assert.That(run.Output, Does.Contain("removed=proxmox-kernel-6.8.12-1-pve-signed\nremoved=pve-kernel-5.15.108-1-pve\npurged=2\nkernels-left=2\nboot-free="));
            Assert.That(log, Does.Not.Contain("apt-mark auto"), "plus de sélection par autoremove");
        });

        // Kernel pinned by proxmox-boot-tool (comment and blanks as in "kernel list"): kept; empty next-boot pin = none.
        File.WriteAllText(Path.Combine(_Root, "dpkg"), string.Join('\n', "proxmox-kernel-6.8.12-1-pve-signed", "proxmox-kernel-6.8.12-4-pve-signed",
            "proxmox-kernel-6.8.12-9-pve-signed", "pve-kernel-5.15.108-1-pve") + "\n");
        File.WriteAllText(Path.Combine(_Root, "log"), "");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "# pinned\n  6.8.12-1-pve \n");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/next-boot-pin"), "");
        var pinned = Run("kernel-purge");
        Assert.Multiple(() =>
        {
            Assert.That(pinned.Output, Does.Contain("removed=pve-kernel-5.15.108-1-pve\npurged=1\nkernels-left=3"), pinned.Output);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Contain("purge pve-kernel-5.15.108-1-pve\n").And.Contain("apt-mark manual proxmox-kernel-6.8.12-1-pve-signed"));
        });

        // Pinned one unreadable (character outside the list, or not a file): nothing purged, the reason stated, apt never run.
        File.WriteAllText(Path.Combine(_Root, "log"), "");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "6.8.12-1-pve;x\n");
        File.Delete(Path.Combine(_Root, "etc/kernel/next-boot-pin"));
        var unsafePin = Run("kernel-purge");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "");
        Directory.CreateDirectory(Path.Combine(_Root, "etc/kernel/next-boot-pin"));
        var folderPin = Run("kernel-purge");
        Assert.Multiple(() =>
        {
            Assert.That(unsafePin.Exit, Is.EqualTo(3), unsafePin.Output);
            Assert.That(unsafePin.Output, Does.Contain("kernel pin unreadable on test (").And.Contain("proxmox-boot-pin): nothing purged"));
            Assert.That(folderPin.Exit, Is.EqualTo(3), folderPin.Output);
            Assert.That(folderPin.Output, Does.Contain("next-boot-pin): nothing purged"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Not.Contain("purge "), "épinglé illisible : apt-get purge jamais lancé");
        });
        Directory.Delete(Path.Combine(_Root, "etc/kernel/next-boot-pin"));

        // Node upgraded from series to series: each series keeps its proxmox-kernel-X.Y package, autoremove offers nothing. The old
        // series go with their kernel; series 7.0 (running and most recent) keeps its package; proxmox-kernel-helper never touched.
        string[] admPve11 =
        [
            "proxmox-kernel-6.14", "proxmox-kernel-6.14.11-9-pve-signed", "proxmox-kernel-6.17", "proxmox-kernel-6.17.13-21-pve-signed", "proxmox-kernel-6.5",
            "proxmox-kernel-6.5.13-6-pve-signed", "proxmox-kernel-6.8", "proxmox-kernel-6.8.12-13-pve-signed", "proxmox-kernel-7.0", "proxmox-kernel-7.0.14-28-pve-signed",
            "proxmox-kernel-7.0.14-29-pve-signed", "proxmox-kernel-helper"
        ];
        File.WriteAllText(Path.Combine(_Root, "log"), "");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "");
        File.WriteAllText(Path.Combine(_Root, "dpkg"), string.Join('\n', admPve11) + "\n");
        Tool("uname", "echo 7.0.14-28-pve");
        var series = Run("kernel-purge");
        const string seriesList = "proxmox-kernel-6.14.11-9-pve-signed proxmox-kernel-6.17.13-21-pve-signed proxmox-kernel-6.5.13-6-pve-signed "
                                  + "proxmox-kernel-6.8.12-13-pve-signed proxmox-kernel-6.14 proxmox-kernel-6.17 proxmox-kernel-6.5 proxmox-kernel-6.8";
        Assert.Multiple(() =>
        {
            Assert.That(series.Exit, Is.Zero, series.Output);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Contain("purge " + seriesList + "\n"), series.Output);
            Assert.That(series.Output, Does.Contain("removed=proxmox-kernel-6.8\npurged=4\nkernels-left=2"), series.Output);
            Assert.That(File.ReadAllLines(Path.Combine(_Root, "dpkg")),
                Is.EquivalentTo(new[] { "proxmox-kernel-7.0", "proxmox-kernel-7.0.14-28-pve-signed", "proxmox-kernel-7.0.14-29-pve-signed", "proxmox-kernel-helper" }));
        });

        // Guard: apt would also remove another package (or the simulation fails): nothing purged, the reason stated.
        File.WriteAllText(Path.Combine(_Root, "log"), "");
        File.WriteAllText(Path.Combine(_Root, "dpkg"), string.Join('\n', admPve11) + "\n");
        File.WriteAllText(Path.Combine(_Root, "extra"), "proxmox-default-kernel\n");
        var refused = Run("kernel-purge");
        File.Delete(Path.Combine(_Root, "extra"));
        File.WriteAllText(Path.Combine(_Root, "simfail"), "");
        var failed = Run("kernel-purge");
        File.Delete(Path.Combine(_Root, "simfail"));
        Assert.Multiple(() =>
        {
            Assert.That(refused.Exit, Is.EqualTo(3), refused.Output);
            Assert.That(refused.Output, Does.Contain("kernel purge refused: apt would also remove proxmox-default-kernel"));
            Assert.That(failed.Exit, Is.EqualTo(3), failed.Output);
            Assert.That(failed.Output, Does.Contain("kernel purge refused: apt simulation failed on test").And.Contain("E: simulated failure"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Not.Contain("purge proxmox").And.Not.Contain("apt-mark"), "garde : ni purge ni marque");
            Assert.That(File.ReadAllLines(Path.Combine(_Root, "dpkg")), Has.Length.EqualTo(admPve11.Length));
        });

        // Old pinned series: its kernel and series package stay; the other series go.
        File.WriteAllText(Path.Combine(_Root, "log"), "");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "6.8.12-13-pve\n");
        var pinSeries = Run("kernel-purge");
        Assert.Multiple(() =>
        {
            Assert.That(pinSeries.Exit, Is.Zero, pinSeries.Output);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")),
                Does.Contain("purge proxmox-kernel-6.14.11-9-pve-signed proxmox-kernel-6.17.13-21-pve-signed proxmox-kernel-6.5.13-6-pve-signed proxmox-kernel-6.14 proxmox-kernel-6.17 proxmox-kernel-6.5\n"),
                pinSeries.Output);
            Assert.That(File.ReadAllLines(Path.Combine(_Root, "dpkg")), Does.Contain("proxmox-kernel-6.8").And.Contain("proxmox-kernel-6.8.12-13-pve-signed"));
        });
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "");

        File.WriteAllText(Path.Combine(_Root, "log"), "");
        Tool("uname", "echo 6.8.12-9-pve");
        File.WriteAllText(Path.Combine(_Root, "dpkg"), "proxmox-kernel-6.8.12-9-pve-signed\n");
        var nothing = Run("kernel-purge");
        Assert.Multiple(() =>
        {
            Assert.That(nothing.Output, Does.Contain("purged=0\nkernels-left=1"), nothing.Output);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Not.Contain("purge "), "rien à purger : apt-get purge jamais lancé");
            Assert.That(Run("kernel-purge x").Exit, Is.EqualTo(2), "aucun argument");
        });
    }

    /// <summary>
    ///     Fake tools of "kernel-purge": dpkg-query (file "dpkg"; with ${Depends}, the file "deps": "ii \t package \t dependencies"),
    ///     apt-get -s -y purge (removes the requested list, plus the packages of the "extra" file, would install those of the "inst" file;
    ///     "simfail": failure; "simnone": nothing listed) and apt-get -y purge (removes from the "dpkg" file).
    /// </summary>
    private void KernelTools(string running)
    {
        Tool("uname", "echo " + running);
        Tool("dpkg-query", "case \"$*\" in *Depends*) cat \"$ROOT/deps\" 2>/dev/null || true ;; *) sed 's/^/ii  /' \"$ROOT/dpkg\" ;; esac");
        Tool("apt-mark", "echo \"apt-mark $*\" >> \"$ROOT/log\"");
        Tool("apt-get", """
                        case "$1" in
                          -s) [ ! -e "$ROOT/simfail" ] || { echo "E: simulated failure"; exit 100; }
                              shift 3; echo "simulate $*" >> "$ROOT/log"
                              [ ! -e "$ROOT/simnone" ] || exit 0
                              for p in $(cat "$ROOT/inst" 2>/dev/null); do echo "Inst $p (1 repo [all])"; done
                              for p in "$@" $(cat "$ROOT/extra" 2>/dev/null); do echo "Purg $p [1]"; done ;;
                          -y) shift 2; echo "purge $*" >> "$ROOT/log"
                              for p in "$@"; do grep -vx "$p" "$ROOT/dpkg" > "$ROOT/t" || true; mv "$ROOT/t" "$ROOT/dpkg"; done ;;
                        esac
                        """);
        Tool("systemd-run", "while [ $# -gt 0 ]; do case \"$1\" in --*) shift ;; *) break ;; esac; done; exec \"$@\"");
        Tool("systemctl", "[ \"$1\" != is-active ] || exit 3");
        Tool("journalctl", "exit 0");
        Tool("sleep", "exit 0");
    }

    /// <summary>
    ///     Node upgraded from series to series, but where an installed package outside the list requires an old kernel: the default series
    ///     package (proxmox-default-kernel → 6.17 while 7.0 is running) and its kernel stay, the rest goes; before, apt removed
    ///     proxmox-default-kernel and proxmox-ve in the simulation and the guard refused the whole purge (nothing went).
    /// </summary>
    private void KernelPurge_WhenAnInstalledPackageRequiresAnOldKernel_ShouldKeepItAndPurgeTheRestAndRefuseWhatAptWouldInstall()
    {
        string[] node =
        [
            "proxmox-kernel-6.14", "proxmox-kernel-6.14.11-9-pve-signed", "proxmox-kernel-6.17", "proxmox-kernel-6.17.13-21-pve-signed", "proxmox-kernel-6.5",
            "proxmox-kernel-6.5.13-6-pve-signed", "proxmox-kernel-6.8", "proxmox-kernel-6.8.12-10-pve-signed", "proxmox-kernel-6.8.12-13-pve-signed", "proxmox-kernel-7.0",
            "proxmox-kernel-7.0.14-28-pve-signed", "proxmox-kernel-7.0.14-29-pve-signed", "proxmox-kernel-helper"
        ];
        // Real dpkg-query format: status, package, "Pre-Depends, Depends" (alternatives, versions, architecture).
        string Deps(string defaultSeries) => string.Join('\n',
            "ii \tproxmox-ve\t, proxmox-default-kernel, proxmox-kernel-helper (>= 9.0), pve-manager",
            $"ii \tproxmox-default-kernel\t, proxmox-kernel-{defaultSeries}",
            "ii \tproxmox-kernel-6.5\t, proxmox-kernel-6.5.13-6-pve-signed | proxmox-kernel-6.5.13-6-pve",
            "ii \tproxmox-kernel-6.8\t, proxmox-kernel-6.8.12-13-pve",
            "ii \tproxmox-kernel-6.14\t, proxmox-kernel-6.14.11-9-pve-signed:any (= 6.14.11-9) | proxmox-kernel-6.14.11-9-pve",
            "ii \tproxmox-kernel-6.17\t, proxmox-kernel-6.17.13-21-pve-signed | proxmox-kernel-6.17.13-21-pve",
            "ii \tproxmox-kernel-7.0\t, proxmox-kernel-7.0.14-29-pve-signed | proxmox-kernel-7.0.14-29-pve",
            "rc \told-tool\t, proxmox-kernel-6.5",
            "ii \tproxmox-kernel-helper\tdpkg (>= 1.17), base-files") + "\n";
        (int Exit, string Output) Purge(string running, string defaultSeries)
        {
            File.WriteAllText(Path.Combine(_Root, "log"), "");
            File.WriteAllText(Path.Combine(_Root, "dpkg"), string.Join('\n', node) + "\n");
            File.WriteAllText(Path.Combine(_Root, "deps"), Deps(defaultSeries));
            KernelTools(running);
            return Run("kernel-purge");
        }

        string Purged() => File.ReadAllText(Path.Combine(_Root, "log")).Split('\n').SingleOrDefault(l => l.StartsWith("purge ", StringComparison.Ordinal)) ?? "";

        // 7.0 is running, the default series is 6.17: its series package and the kernel it requires stay, reported "kept=".
        var optIn = Purge("7.0.14-29-pve", "6.17");
        var optInPurged = Purged();
        // An old kernel of series 6.8 is still running: the 6.8 series package stays (series kept), so the 6.8.12-13 kernel it requires
        // (by its unsigned name, provided by the signed package) stays too; an uninstalled package ("rc") holds nothing back.
        var oldRunning = Purge("6.8.12-10-pve", "7.0");
        var oldRunningPurged = Purged();
        Assert.Multiple(() =>
        {
            Assert.That(optIn.Exit, Is.Zero, optIn.Output);
            Assert.That(optInPurged, Is.EqualTo("purge proxmox-kernel-6.14.11-9-pve-signed proxmox-kernel-6.5.13-6-pve-signed proxmox-kernel-6.8.12-10-pve-signed "
                                                + "proxmox-kernel-6.8.12-13-pve-signed proxmox-kernel-7.0.14-28-pve-signed proxmox-kernel-6.14 proxmox-kernel-6.5 proxmox-kernel-6.8"), optIn.Output);
            Assert.That(optIn.Output, Does.Contain("kept=proxmox-kernel-6.17 (required by an installed package)")
                .And.Contain("kept=proxmox-kernel-6.17.13-21-pve-signed (required by an installed package)").And.Contain("purged=5\nkernels-left=2"));
            Assert.That(oldRunning.Exit, Is.Zero, oldRunning.Output);
            Assert.That(oldRunningPurged, Is.EqualTo("purge proxmox-kernel-6.14.11-9-pve-signed proxmox-kernel-6.17.13-21-pve-signed proxmox-kernel-6.5.13-6-pve-signed "
                                                     + "proxmox-kernel-7.0.14-28-pve-signed proxmox-kernel-6.14 proxmox-kernel-6.17 proxmox-kernel-6.5"), oldRunning.Output);
            Assert.That(oldRunning.Output, Does.Contain("kept=proxmox-kernel-6.8.12-13-pve-signed (required by an installed package)").And.Contain("purged=4\nkernels-left=3"));
        });

        // Guard: apt would install a package (unsigned kernel instead of the signed one) or would remove nothing: nothing purged, the reason stated.
        File.WriteAllText(Path.Combine(_Root, "inst"), "proxmox-kernel-6.5.13-6-pve\n");
        var wouldInstall = Purge("7.0.14-29-pve", "7.0");
        var wouldInstallLog = File.ReadAllText(Path.Combine(_Root, "log"));
        File.Delete(Path.Combine(_Root, "inst"));
        File.WriteAllText(Path.Combine(_Root, "simnone"), "");
        var nothingListed = Purge("7.0.14-29-pve", "7.0");
        var nothingListedLog = File.ReadAllText(Path.Combine(_Root, "log"));
        File.Delete(Path.Combine(_Root, "simnone"));
        File.Delete(Path.Combine(_Root, "deps"));
        Assert.Multiple(() =>
        {
            Assert.That(wouldInstall.Exit, Is.EqualTo(3), wouldInstall.Output);
            Assert.That(wouldInstall.Output, Does.Contain("kernel purge refused: apt would install proxmox-kernel-6.5.13-6-pve"));
            Assert.That(nothingListed.Exit, Is.EqualTo(3), nothingListed.Output);
            Assert.That(nothingListed.Output, Does.Contain("kernel purge refused: apt simulation lists no removal on test"));
            Assert.That(wouldInstallLog + nothingListedLog, Does.Not.Contain("purge proxmox").And.Not.Contain("apt-mark"), "garde : ni purge ni marque");
        });
    }

    private void CephOkToStop_WhenCephAnswersEbusyOrFails_ShouldSayNoOrExit1NeverOk()
    {
        File.WriteAllText(Path.Combine(_Root, "etc/pve/ceph.conf"), "[global]\n");
        Tool("ceph", "echo \"ceph $*\" >> \"$ROOT/log\"; printf '%s\\n' \"$CEPH_OUT\"; exit \"$CEPH_RC\"");
        (int Rc, string Out, int Exit, string Expected)[] table =
        [
            (0, "OSD(s) 1,2,3 are ok to stop without reducing availability", 0, "kind=osd\nok-to-stop=1\ndetail=OSD(s) 1,2,3 are ok to stop"),
            (16, "Error EBUSY: unsafe to stop osd(s) at this time (2 PGs are or would become offline)", 0, "kind=osd\nok-to-stop=0\ndetail=Error EBUSY: unsafe"),
            (1, "Error EBUSY: something", 0, "ok-to-stop=0"),
            (124, "", 1, "ceph osd ok-to-stop failed on test"),
            (2, "Error ENOENT: osd.3 does not exist", 1, "failed on test: Error ENOENT: osd.3 does not exist")
        ];
        Assert.Multiple(() =>
        {
            foreach (var (rc, output, exit, expected) in table)
            {
                var run = Run("ceph-ok-to-stop osd:1,2,3", ("CEPH_RC", rc.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("CEPH_OUT", output));
                Assert.That(run.Exit, Is.EqualTo(exit), $"code {rc} : {run.Output}");
                Assert.That(run.Output, Does.Contain(expected), $"code {rc}");
                if (exit != 0)
                    Assert.That(run.Output, Does.Not.Contain("ok-to-stop="), $"code {rc} : une réponse illisible n'est jamais « ok »");
            }

            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Contain("ceph osd ok-to-stop 1 2 3"));
            var mon = Run("ceph-ok-to-stop mon:pve-1,pve2", ("CEPH_RC", "0"), ("CEPH_OUT", "ok"));
            Assert.That(mon.Output, Does.StartWith("kind=mon\nok-to-stop=1"), mon.Output);
            File.WriteAllText(Path.Combine(_Root, "log"), "");
            foreach (var bad in new[] { "osd:01", "osd:1,", "osd:", "osd:123456", "pool:x", "mon:-a", "mds:a_b", "osd:1;id", "mon:a,,b" })
                Assert.That(Run($"ceph-ok-to-stop {bad}", ("CEPH_RC", "0"), ("CEPH_OUT", "")).Exit, Is.EqualTo(2), bad);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Is.Empty, "argument refusé : Ceph jamais appelé");
            File.Delete(Path.Combine(_Root, "etc/pve/ceph.conf"));
            Assert.That(Run("ceph-ok-to-stop osd:1", ("CEPH_RC", "0"), ("CEPH_OUT", "")).Exit, Is.EqualTo(3), "pas de Ceph sur le nœud");
        });
    }

    private void CtFeatures_WhenTheLineLeavesTheWhitelistOrTheContainerIsUnprivilegedWithMount_ShouldRefuseBeforePct()
    {
        File.WriteAllText(Path.Combine(_Root, "etc/pve/lxc/101.conf"), "arch: amd64\nhostname: nfs\n\n[avant]\nunprivileged: 1\n");
        File.WriteAllText(Path.Combine(_Root, "etc/pve/lxc/102.conf"), "arch: amd64\nunprivileged: 1\n");
        Tool("pct", "echo \"pct $*\" >> \"$ROOT/log\"");
        Assert.Multiple(() =>
        {
            foreach (var bad in new[]
                     {
                         "101:nesting=2", "101:nesting=1,nesting=0", "101:foo=1", "101:", "99:nesting=1", "101:nesting=1,,fuse=1", "101:mount=nfs;smb",
                         "101:nesting=1,keyctl=1,fuse=1,mknod=1,force_rw_sys=1,mount=nfs,x=1", "101", "0101:fuse=1", "101:mount=nfs,mount=cifs"
                     })
                Assert.That(Run($"ct-features {bad}").Exit, Is.EqualTo(2), bad);
            Assert.That(Run("ct-features 103:nesting=1").Exit, Is.EqualTo(3), "conteneur absent");
            var unprivileged = Run("ct-features 102:nesting=1,mount=nfs");
            Assert.That(unprivileged.Exit, Is.EqualTo(3));
            Assert.That(unprivileged.Output, Does.Contain("refused: mount needs a privileged container"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Is.Empty, "refus avant pct");
            Assert.That(Run("ct-features 101:nesting=1,keyctl=1,mount=nfs;cifs").Output, Does.Contain("features=nesting=1,keyctl=1,mount=nfs;cifs"),
                "privilégié : la section d'un snapshot ne compte pas");
            Assert.That(Run("ct-features 102:fuse=1,keyctl=1").Exit, Is.Zero);
            Assert.That(Run("ct-features 101:_").Output, Does.Contain("features=_"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")).Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(new[]
            {
                "pct set 101 --features nesting=1,keyctl=1,mount=nfs;cifs", "pct set 102 --features fuse=1,keyctl=1", "pct set 101 --delete features"
            }));
        });
    }

    private void BootFacts_WhenAnEspIsNotMounted_ShouldReadFreeSpaceFromFsInfoWithoutMounting()
    {
        var mkfs = new[] { "/sbin/mkfs.vfat", "/usr/sbin/mkfs.vfat" }.FirstOrDefault(File.Exists);
        if (mkfs is null)
            Assert.Ignore("mkfs.vfat absent");
        var image = Path.Combine(_Root, "esp.img");
        using (var make = Process.Start(new ProcessStartInfo(mkfs, ["-F", "32", "-C", image, "65536"]) { RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            make.WaitForExit();
            Assert.That(make.ExitCode, Is.Zero, make.StandardError.ReadToEnd());
        }

        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-uuids"), "aaaa-0001\n");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/proxmox-boot-pin"), "# pin\n 6.8.12-4-pve \n");
        File.WriteAllText(Path.Combine(_Root, "etc/kernel/next-boot-pin"), "6.8.12;rm\n");
        Tool("lsblk", $"""
                       echo 'PATH="/dev/sda1" PARTTYPE="0fc63daf-8483-4772-8e79-3d69d8477de4" UUID="" SIZE="1000" MOUNTPOINT="/"'
                       echo 'PATH="{image}" PARTTYPE="C12A7328-F81F-11D2-BA4B-00A0C93EC93B" UUID="AAAA-0001" SIZE="67108864" MOUNTPOINT=""'
                       echo 'PATH="/dev/nonexistent9" PARTTYPE="c12a7328-f81f-11d2-ba4b-00a0c93ec93b" UUID="" SIZE="" MOUNTPOINT=""'
                       """);
        Tool("mount", "echo mount >> \"$ROOT/log\"; exit 1");
        var run = Run("boot-facts");
        var esp = run.Output.Split('\n').Where(l => l.StartsWith("esp=", StringComparison.Ordinal)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(run.Output, Does.Match("^running=.+\nefi=[01]\nboot-free=").And.Contain("\nkernel-size=").And.Contain("\npbt=").And.EndWith("boot-facts-end\n"));
            Assert.That(esp, Has.Count.EqualTo(2), run.Output);
            Assert.That(run.Output.Split('\n').Where(l => l.StartsWith("pin=", StringComparison.Ordinal)), Is.EqualTo(new[] { "pin=6.8.12-4-pve", "pin=?" }),
                "épingles lues comme kernel-purge, valeur hors format : « ? »");
            Assert.That(esp[0], Does.StartWith($"esp={image} uuid=AAAA-0001 total=65536 free=").And.EndWith(" mounted=- tracked=1"));
            var free = long.Parse(esp[0].Split(' ')[3]["free=".Length..], System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(free, Is.InRange(65536 * 93 / 100, 65536), "place libre de la FAT32 neuve (taille moins les FAT, ± 5 %) lue dans FSInfo");
            Assert.That(esp[1], Is.EqualTo("esp=/dev/nonexistent9 uuid=- total=0 free=? mounted=- tracked=0"), "illisible : « ? », jamais un échec");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Is.Empty, "jamais monté");
        });
    }

    private static void Arguments_WhenValidOrInvalid_ShouldBuildOnlyWhatTheScriptAccepts() =>
        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.CephOkToStopArgument("osd", ["0", "3", "12"]), Is.EqualTo("osd:0,3,12"));
            Assert.That(NodeSshRules.CephOkToStopArgument("mon", ["pve-1", "pve2.lab"]), Is.EqualTo("mon:pve-1,pve2.lab"));
            Assert.That(NodeSshRules.CephOkToStopArgument("mds", ["a"]), Is.EqualTo("mds:a"));
            foreach (var (kind, ids) in new (string, string[])[] { ("osd", []), ("osd", ["01"]), ("osd", ["1 2"]), ("mgr", ["a"]), ("mon", ["-a"]), ("mon", ["a;b"]), ("osd", ["a"]) })
                Assert.That(NodeSshRules.CephOkToStopArgument(kind, ids), Is.Null, $"{kind}:{string.Join(',', ids)}");
            Assert.That(NodeSshRules.CephDaemonArgument("pve1"), Is.EqualTo("pve1"));
            Assert.That(new string?[] { null, "", "-a", "a b", "a/b", new string('a', 64) }.Select(NodeSshRules.CephDaemonArgument), Is.All.Null);
            Assert.That(NodeSshRules.CtFeaturesArgument(101, "nesting=1,mount=nfs;cifs"), Is.EqualTo("101:nesting=1,mount=nfs;cifs"));
            Assert.That(NodeSshRules.CtFeaturesArgument(101, null), Is.EqualTo("101:_"));
            Assert.That(NodeSshRules.CtFeaturesArgument(101, ""), Is.EqualTo("101:_"));
            foreach (var (id, line) in new (int, string)[] { (99, "fuse=1"), (101, "fuse=2"), (101, "fuse=1,fuse=0"), (101, "nesting=1,"), (101, "mount=smb"), (101, "foo=1"),
                         (101, "nesting=1,keyctl=1,fuse=1,mknod=1,force_rw_sys=1,mount=nfs,x=1"), (101, "fuse=1 ;reboot") })
                Assert.That(NodeSshRules.CtFeaturesArgument(id, line), Is.Null, $"{id}:{line}");
        });

    /// <summary>
    ///     CRUSH rules: "crush-rule-rename" only serves the provisional rule of a modification (x-new to x);
    ///     never from or to replicated_rule, nor to a sites rule; "crush-rule-new" refuses the sites' names. Ceph never called
    ///     for a refusal, except to read the list.
    /// </summary>
    private void CrushRuleRename_WhenNotTheTemporaryRuleOfAnEdit_ShouldRefuseBeforeCeph()
    {
        Tool("ceph", "echo \"ceph $*\" >> \"$ROOT/log\"; [ \"$*\" != \"osd crush rule ls\" ] || printf 'replicated_rule\\nr1-new\\n'");
        (int Exit, string Output) Crush(string command) => Run(command, "# CRUSH rules of the Ceph page.", "echo \"renamed=$cr_to\" ;;");
        Assert.Multiple(() =>
        {
            foreach (var bad in new[]
                     {
                         "crush-rule-rename replicated_rule:x", "crush-rule-rename r1-new:replicated_rule", "crush-rule-rename replicated_rule-new:replicated_rule",
                         "crush-rule-rename r1:r2", "crush-rule-rename r1-new:r2", "crush-rule-rename wilco_sites_2-new:wilco_sites_2", "crush-rule-rename r1-new",
                         "crush-rule-rename -new:x"
                     })
                Assert.That(Crush(bad).Exit, Is.EqualTo(2), bad);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Is.Empty, "refusé avant tout appel à Ceph");
            Assert.That(Crush("crush-rule-new wilco_hosts_ssd:default:host:ssd"), Is.EqualTo((3, "reserved rule name\n")));
            Assert.That(Crush("crush-rule-rename r1-new:r1"), Is.EqualTo((0, "renamed=r1\n")));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Contain("ceph osd crush rule rename r1-new r1"));
            var longName = new string('a', 64);
            Assert.That(Crush($"crush-rule-rename {CephCrushRuleRules.TempName(longName)}:{longName}").Exit, Is.EqualTo(0), "nom long : 60 premiers caractères puis -new");
            Assert.That(CephCrushRuleRules.RenameArgument("r1-new", "r1"), Is.EqualTo("r1-new:r1"));
            Assert.That(CephCrushRuleRules.RenameArgument("replicated_rule", "x"), Is.Null);
            Assert.That(CephCrushRuleRules.RenameArgument("replicated_rule-new", "replicated_rule"), Is.Null);
            Assert.That(CephCrushRuleRules.RenameArgument("r1-new", "r2"), Is.Null);
        });
    }

    /// <summary>
    ///     Fake tool written by a separate sh: the file is never opened for writing by the test host, hence never inherited by a process
    ///     launched in parallel by another test (otherwise "Text file busy" at launch, full suite). Line endings brought back to LF: the repository
    ///     checks out .cs files as CRLF (.gitattributes), and a "case "$1" in\r" of a multi-line body is a syntax error for sh.
    /// </summary>
    private void Tool(string name, string body)
    {
        var info = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("cat > \"$1.new\" && chmod 700 \"$1.new\" && mv -f \"$1.new\" \"$1\"");
        info.ArgumentList.Add("sh");
        info.ArgumentList.Add(Path.Combine(_Root, "bin", name));
        using var process = Process.Start(info)!;
        process.StandardInput.Write("#!/bin/sh\n" + body.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        process.StandardInput.Close();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, process.StandardError.ReadToEnd());
    }

    /// <summary>The fragment of these commands in the same frame as the real script (set -eu, set -f, a word and an argument), /etc/pve and proxmox-boot-tool paths placed in the test folder.</summary>
    private (int Exit, string Output) Run(string command, params (string Name, string Value)[] env) =>
        Run(command, "# Reads: boot-facts", "ceph-mon-compact-end ;;", env);

    /// <summary>Fragment of the script between two markers (the second included), run like <see cref="Run(string, ValueTuple{string, string}[])" />.</summary>
    private (int Exit, string Output) Run(string command, string from, string to, params (string Name, string Value)[] env)
    {
        var body = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = body.IndexOf(from, StringComparison.Ordinal);
        var end = body.IndexOf(to, start, StringComparison.Ordinal) + to.Length;
        var fragment = body[start..end].Replace("/etc/pve/", _Root + "/etc/pve/", StringComparison.Ordinal)
            .Replace("/etc/kernel/", _Root + "/etc/kernel/", StringComparison.Ordinal);
        var harness = "set -eu\nset -f\nnode=test\nset -- ${SSH_ORIGINAL_COMMAND:-}\ncmd=${1:-}\narg=${2:-}\n"
                      + "refuse() { echo \"commande refusée : ${SSH_ORIGINAL_COMMAND:-}\" >&2; exit 2; }\n[ $# -le 2 ] || refuse\nno_arg() { [ -z \"$arg\" ] || refuse; }\n"
                      + "case \"$cmd\" in\n  " + fragment + "\n  *) refuse ;;\nesac\n";
        var info = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(harness);
        // Closed environment (nothing inherited from the test host: APT_CONFIG, LD_PRELOAD, TMPDIR, language…), empty input: same set on each run.
        info.Environment.Clear();
        info.Environment["SSH_ORIGINAL_COMMAND"] = command;
        info.Environment["ROOT"] = _Root;
        info.Environment["PATH"] = _Root + "/bin:/usr/bin:/bin:/usr/sbin:/sbin";
        info.Environment["HOME"] = _Root;
        info.Environment["TMPDIR"] = _Root;
        info.Environment["LC_ALL"] = "C";
        foreach (var (name, value) in env)
            info.Environment[name] = value;
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + errors.Result);
    }
}
