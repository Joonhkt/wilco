using System.Diagnostics;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     ZFS ARC run by sh with fake tools (first in PATH) and test files in place of /sys/module/zfs, /proc,
///     /run/lock and /etc/modprobe.d (real awk, sed, cp, mv, flock): "boot-facts" lines (module absent, present, unreadable parts,
///     several files, frozen zpool), then "zfs-arc-max" (refusal before any write, zfs.conf created or rewritten, other file commented
///     out, initramfs rebuilt only if the root is on ZFS, failures). The fake module recomputes nothing: arcstats carries in advance
///     the c_max ZFS would display (equal to the requested value: taken; other: ignored).
/// </summary>
[TestFixture]
public sealed class NodeSshZfsArcTests
{
    private const long Gib = 1L << 30;
    private string _Root = "";

    [Test]
    public void AllRules()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("shell Linux sans Proxmox requis");
        Scenarios.RunEach(SetUp, TearDown,
            ("BootFacts_WhenNoZfsModule_ShouldSayZfs0AndNothingElse", BootFacts_WhenNoZfsModule_ShouldSayZfs0AndNothingElse),
            ("BootFacts_WhenZfsIsLoaded_ShouldGiveTheArcTheRamTheSettingsOfEveryFileTheRootAndThePools",
                BootFacts_WhenZfsIsLoaded_ShouldGiveTheArcTheRamTheSettingsOfEveryFileTheRootAndThePools),
            ("BootFacts_WhenPartsAreUnreadable_ShouldGiveQuestionMarksAndNeverFail", BootFacts_WhenPartsAreUnreadable_ShouldGiveQuestionMarksAndNeverFail),
            ("ZfsArcMax_WhenTheArgumentOrTheNodeIsWrong_ShouldRefuseBeforeWritingAnything", ZfsArcMax_WhenTheArgumentOrTheNodeIsWrong_ShouldRefuseBeforeWritingAnything),
            ("ZfsArcMax_WhenNoZfsConf_ShouldApplyCreateItAndSkipTheInitramfsOffZfsRoot", ZfsArcMax_WhenNoZfsConf_ShouldApplyCreateItAndSkipTheInitramfsOffZfsRoot),
            ("ZfsArcMax_WhenFilesAlreadySetIt_ShouldReplaceKeepOtherLinesCommentTheOtherFileAndBackUp",
                ZfsArcMax_WhenFilesAlreadySetIt_ShouldReplaceKeepOtherLinesCommentTheOtherFileAndBackUp),
            ("ZfsArcMax_WhenTheRootIsOnZfs_ShouldRebuildTheInitramfsInItsUnitAndFailLoudly", ZfsArcMax_WhenTheRootIsOnZfs_ShouldRebuildTheInitramfsInItsUnitAndFailLoudly),
            ("ZfsArcMax_WhenTheModuleRefusesTheValue_ShouldExitNonZeroAndPersistNothing", ZfsArcMax_WhenTheModuleRefusesTheValue_ShouldExitNonZeroAndPersistNothing),
            ("BootFacts_WhenZpoolHangs_ShouldAnswerWithoutWaitingForIt", BootFacts_WhenZpoolHangs_ShouldAnswerWithoutWaitingForIt),
            ("ZfsArcMax_WhenZfsIgnoresTheValue_ShouldPutTheOldOneBackAndKeepNothing", ZfsArcMax_WhenZfsIgnoresTheValue_ShouldPutTheOldOneBackAndKeepNothing),
            ("ZfsArcMax_WhenAFileIsALinkPrivateOrWindowsEnded_ShouldKeepTheLinkTheModeAndTheOtherOptions",
                ZfsArcMax_WhenAFileIsALinkPrivateOrWindowsEnded_ShouldKeepTheLinkTheModeAndTheOtherOptions),
            ("ZfsArcMax_WhenTheOptionSitsOnAContinuedLine_ShouldRefuseBeforeWritingAnything", ZfsArcMax_WhenTheOptionSitsOnAContinuedLine_ShouldRefuseBeforeWritingAnything),
            ("ZfsArcMax_WhenZfsConfCannotBeWritten_ShouldPutTheModuleBackAndLeaveTheOtherFileAlone",
                ZfsArcMax_WhenZfsConfCannotBeWritten_ShouldPutTheModuleBackAndLeaveTheOtherFileAlone),
            ("ZfsArcMax_WhenTheNodeIsBusyOrItsRootUnreadable_ShouldRefuseBeforeWritingAnything", ZfsArcMax_WhenTheNodeIsBusyOrItsRootUnreadable_ShouldRefuseBeforeWritingAnything),
            ("ZfsArcMax_WhenAValueHidesInsideAnotherOption_ShouldFailLoudlyBeforeTheInitramfs", ZfsArcMax_WhenAValueHidesInsideAnotherOption_ShouldFailLoudlyBeforeTheInitramfs));
    }

    [SetUp]
    public void SetUp()
    {
        _Root = Directory.CreateTempSubdirectory("wilco-zfsarc-").FullName;
        Directory.CreateDirectory(Path.Combine(_Root, "bin"));
        Directory.CreateDirectory(Path.Combine(_Root, "proc/spl/kstat/zfs"));
        Directory.CreateDirectory(Path.Combine(_Root, "etc/modprobe.d"));
        File.WriteAllText(Path.Combine(_Root, "log"), "");
        File.WriteAllText(Path.Combine(_Root, "proc/meminfo"), "MemTotal:       67108864 kB\nMemFree:         1000 kB\n");
        File.WriteAllText(Path.Combine(_Root, "proc/mounts"), "rootfs / rootfs rw 0 0\n/dev/mapper/pve-root / ext4 rw,relatime 0 0\n");
        Tool("findmnt", "echo ext4");
        Tool("pgrep", "exit 1");
        Tool("update-initramfs", "exit 0");
        Tool("zpool", "printf '%s\\n' 2199023255552 2199023255552");
        Tool("systemctl", "echo \"systemctl $*\" >> \"$ROOT/log\"; [ \"$1\" != is-active ] || exit 3; exit 0");
        Tool("journalctl", "exit 0");
        Tool("systemd-run", "echo \"systemd-run $*\" >> \"$ROOT/log\"; exit ${INITRAMFS_RC:-0}");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Root, true);

    /// <summary>zfs module loaded; <paramref name="cMax" />: the maximum arcstats displays (after writing too: the fake module recomputes nothing).</summary>
    private void Module(long size = 30 * Gib, long cMax = 32 * Gib, long cMin = 2 * Gib, string param = "0")
    {
        Directory.CreateDirectory(Path.Combine(_Root, "sys/module/zfs/parameters"));
        File.WriteAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max"), param + "\n");
        File.WriteAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_min"), "0\n");
        File.WriteAllText(Path.Combine(_Root, "proc/spl/kstat/zfs/arcstats"),
            $"13 1 0x01 147 39984 4385453545 1398498789\nname                            type data\nhits                            4    100\nc                               4    {cMax}\n"
            + $"c_min                           4    {cMin}\nc_max                           4    {cMax}\nsize                            4    {size}\n");
    }

    private void BootFacts_WhenNoZfsModule_ShouldSayZfs0AndNothingElse()
    {
        var run = Facts();
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(run.Output, Is.EqualTo("zfs=0\nboot-facts-end\n"));
            Assert.That(ZfsArcRules.Parse(run.Output), Is.Null, "pas de module : pas d'ARC, pas d'alerte");
        });
    }

    private void BootFacts_WhenZfsIsLoaded_ShouldGiveTheArcTheRamTheSettingsOfEveryFileTheRootAndThePools()
    {
        Module();
        File.WriteAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max"), $"{32 * Gib}\n");
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf"), $"# ZFS\noptions zfs zfs_arc_max={32 * Gib}\n");
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/tune.conf"), "options zfs zfs_arc_min=1073741824 zfs-arc-max=4294967296\n");
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/old.conf.bak"), "options zfs zfs_arc_max=1\n");
        Tool("findmnt", "echo zfs");

        var run = Facts();
        var arc = ZfsArcRules.Parse(run.Output);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(run.Output, Does.StartWith($"zfs=1\narc-size={30 * Gib}\narc-c-max={32 * Gib}\narc-c-min={2 * Gib}\narc-param-max={32 * Gib}\narc-param-min=0\nmem-total-kb=67108864\n"));
            Assert.That(run.Output.Split('\n').Where(l => l.StartsWith("arc-conf=", StringComparison.Ordinal)),
                Is.EqualTo(new[] { $"arc-conf=4294967296 {_Root}/etc/modprobe.d/tune.conf", $"arc-conf={32 * Gib} {_Root}/etc/modprobe.d/zfs.conf" }),
                "chaque fichier .conf qui pose zfs_arc_max (tiret ou souligné), jamais un .bak");
            Assert.That(run.Output, Does.Contain("\nroot-fs=zfs\nzpool-size=2199023255552\nzpool-size=2199023255552\nboot-facts-end\n"));
            Assert.That(arc, Is.Not.Null);
            Assert.That((arc!.Size, arc.CMax, arc.CMin, arc.MemTotal, arc.PoolBytes, arc.RootOnZfs), Is.EqualTo((30 * Gib, 32 * Gib, 2 * Gib, 64 * Gib, 4L << 40, true)));
            Assert.That(arc.Configured.Select(c => c.Value), Is.EqualTo(new long?[] { 4 * Gib, 32 * Gib }));
        });
    }

    private void BootFacts_WhenPartsAreUnreadable_ShouldGiveQuestionMarksAndNeverFail()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "sys/module/zfs"));
        File.Delete(Path.Combine(_Root, "proc/meminfo"));
        File.Delete(Path.Combine(_Root, "proc/mounts"));
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf"), "options zfs zfs_arc_max=lots\n");
        Tool("findmnt", "exit 1");
        Tool("zpool", "echo 'cannot open' >&2; exit 1");

        var run = Facts();
        var arc = ZfsArcRules.Parse(run.Output);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(run.Output, Is.EqualTo($"zfs=1\narc-size=?\narc-c-max=?\narc-c-min=?\narc-param-max=?\narc-param-min=?\nmem-total-kb=?\n"
                                               + $"arc-conf=? {_Root}/etc/modprobe.d/zfs.conf\nroot-fs=?\nzpool-size=?\nboot-facts-end\n"));
            Assert.That((arc!.Size, arc.CMax, arc.MemTotal, arc.RootFs, arc.PoolBytes), Is.EqualTo(((long?)null, (long?)null, (long?)null, (string?)null, 0L)));
            Assert.That(arc.PoolsUnread, Is.True, "zpool list en échec : taille des pools inconnue, jamais « aucun pool »");
            Assert.That(Directory.GetDirectories(_Root, "tmp.*"), Is.Empty, "dossier temporaire de zpool list retiré");
            Assert.That(arc.Configured.Single().Value, Is.Null);
        });
    }

    private void ZfsArcMax_WhenTheArgumentOrTheNodeIsWrong_ShouldRefuseBeforeWritingAnything()
    {
        Assert.Multiple(() =>
        {
            foreach (var bad in new[] { "zfs-arc-max", "zfs-arc-max 0", "zfs-arc-max 12a", "zfs-arc-max 12345678", "zfs-arc-max 01073741824", "zfs-arc-max 1;reboot",
                         "zfs-arc-max 123456789012345", "zfs-arc-max -1073741824" })
                Assert.That(Write(bad).Exit, Is.EqualTo(2), bad);
            Assert.That(Write($"zfs-arc-max {8 * Gib}"), Is.EqualTo((3, "no zfs module on test\n")), "module absent");
            Module();
            Assert.That(Write($"zfs-arc-max {64 * Gib}").Output, Does.Contain("is not below the memory of test"));
            Assert.That(Write($"zfs-arc-max {2 * Gib}").Output, Does.Contain("must be above the arc minimum"), "à c_min : ZFS l'ignorerait");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max")), Is.EqualTo("0\n"), "rien posé");
            Assert.That(Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")), Is.Empty, "rien écrit");
        });
    }

    private void ZfsArcMax_WhenNoZfsConf_ShouldApplyCreateItAndSkipTheInitramfsOffZfsRoot()
    {
        Module(cMax: 8 * Gib);
        var run = Write($"zfs-arc-max {8 * Gib}");
        Module(cMax: 7 * Gib);
        var again = Write($"zfs-arc-max {7 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(again.Exit, Is.Zero, again.Output);
            Assert.That(File.ReadAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max")), Is.EqualTo($"{7 * Gib}\n"), "posé tout de suite");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf")), Is.EqualTo($"options zfs zfs_arc_max={7 * Gib}\n"));
            Assert.That(run.Output, Is.EqualTo($"arc-max={8 * Gib}\npersisted={_Root}/etc/modprobe.d/zfs.conf\ninitramfs=skipped\narc-size={30 * Gib}\n"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Not.Contain("systemd-run"), "racine hors ZFS : pas d'initramfs");
            Assert.That(Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")).Select(Path.GetFileName).Order(), Is.EqualTo(new[] { "zfs.conf", "zfs.conf.wilco-bak" }),
                "pas de temporaire laissé");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf.wilco-bak")), Is.Empty,
                "pas de zfs.conf avant wilco : copie vide, jamais le fichier écrit par wilco au premier passage");
            Assert.That(ModeOf(Path.Combine(_Root, "etc/modprobe.d/zfs.conf")) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite), Is.EqualTo(UnixFileMode.None), "644");
        });
    }

    private void ZfsArcMax_WhenFilesAlreadySetIt_ShouldReplaceKeepOtherLinesCommentTheOtherFileAndBackUp()
    {
        Module();
        const string own = "# reglages ZFS\noptions zfs zfs_prefetch_disable=1\noptions zfs zfs_arc_max=34359738368 zfs_arc_min=2147483648\noptions zfs zfs_arc_max=1\n";
        const string other = "blacklist foo\noptions zfs zfs_arc_max=999 zfs_txg_timeout=5\n  options zfs zfs-arc-max=7\n";
        const string unrelated = "options zfs zfs_arc_min=2147483648\n";
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf"), own);
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/tune.conf"), other);
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/min.conf"), unrelated);

        Module(cMax: 6 * Gib);
        var run = Write($"zfs-arc-max {6 * Gib}");
        string Read(string name) => File.ReadAllText(Path.Combine(_Root, "etc/modprobe.d", name));
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(Read("zfs.conf"), Is.EqualTo($"# reglages ZFS\noptions zfs zfs_prefetch_disable=1\noptions zfs zfs_arc_max={6 * Gib} zfs_arc_min=2147483648\n"),
                "valeur remplacée à sa place, autres options et lignes gardées, doublon retiré");
            Assert.That(Read("tune.conf"), Is.EqualTo("blacklist foo\n# wilco-arc: options zfs zfs_arc_max=999 zfs_txg_timeout=5\noptions zfs zfs_txg_timeout=5\n# wilco-arc:   options zfs zfs-arc-max=7\n"),
                "une seule valeur au démarrage : l'autre fichier en commentaire, ses autres options gardées");
            Assert.That(Read("zfs.conf.wilco-bak"), Is.EqualTo(own));
            Assert.That(Read("tune.conf.wilco-bak"), Is.EqualTo(other));
            Assert.That(Read("min.conf"), Is.EqualTo(unrelated));
            Assert.That(File.Exists(Path.Combine(_Root, "etc/modprobe.d/min.conf.wilco-bak")), Is.False, "fichier sans zfs_arc_max jamais touché");
            Assert.That(run.Output, Does.Contain($"commented={_Root}/etc/modprobe.d/tune.conf\n"));
        });

        // A second time: the first copy stays the one from before wilco.
        Module(cMax: 7 * Gib);
        var again = Write($"zfs-arc-max {7 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(again.Exit, Is.Zero, again.Output);
            Assert.That(Read("zfs.conf.wilco-bak"), Is.EqualTo(own));
            Assert.That(Read("zfs.conf"), Does.Contain($"options zfs zfs_arc_max={7 * Gib} zfs_arc_min=2147483648\n"));
            Assert.That(again.Output, Does.Not.Contain("commented="), "déjà en commentaire");
        });
    }

    private void ZfsArcMax_WhenTheRootIsOnZfs_ShouldRebuildTheInitramfsInItsUnitAndFailLoudly()
    {
        Module(cMax: 8 * Gib);
        Tool("findmnt", "echo zfs");
        var run = Write($"zfs-arc-max {8 * Gib}");
        Module(cMax: 9 * Gib);
        var failed = Write($"zfs-arc-max {9 * Gib}", ("INITRAMFS_RC", "1"));
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(run.Output, Does.Contain("initramfs=updated"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")),
                Does.Contain("systemd-run --unit=wilco-zfs-initramfs.service --wait --quiet update-initramfs -u -k all"));
            Assert.That(failed.Exit, Is.EqualTo(1), failed.Output);
            Assert.That(failed.Output, Does.Contain("update-initramfs failed (code 1) on test: zfs_arc_max applied and written to"));
            Assert.That(failed.Output, Does.Not.Contain("initramfs=updated"));
        });
    }

    private void BootFacts_WhenZpoolHangs_ShouldAnswerWithoutWaitingForIt()
    {
        Module();
        Tool("zpool", "trap '' TERM; sleep 4; echo 1099511627776");
        var clock = Stopwatch.StartNew();
        // Wait reduced from 12 s to 0.3 s: the frozen zpool (deaf to TERM) is still running when boot-facts has already returned.
        var run = Facts(("[ \"$za_n\" -lt 120 ]", "[ \"$za_n\" -lt 3 ]"));
        clock.Stop();
        var arc = ZfsArcRules.Parse(run.Output);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(run.Output, Does.EndWith("root-fs=ext4\nzpool-size=?\nboot-facts-end\n"), "lignes des noyaux et fin de boot-facts jamais retenues");
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "zpool (4 s) pas attendu");
            Assert.That(arc!.PoolsUnread, Is.True);
            Assert.That(ZfsArcRules.Alert(arc, new ZfsArcPolicy(25, 10, 16, 2, 1)), Is.False, "taille des pools inconnue : pas d'alerte au plancher faux");
        });
    }

    private void ZfsArcMax_WhenZfsIgnoresTheValue_ShouldPutTheOldOneBackAndKeepNothing()
    {
        // ZFS keeps in the parameter a value it ignores: only c_max (arcstats) tells the truth; here it stays at 32 GB.
        Module(cMax: 32 * Gib, param: "5368709120");
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf"), "options zfs zfs_arc_max=5368709120\n");
        var run = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.EqualTo(1), run.Output);
            Assert.That(run.Output, Does.Contain($"zfs ignored zfs_arc_max={8 * Gib} on test (arc maximum still {32 * Gib} bytes): nothing changed"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max")), Is.EqualTo("5368709120\n"), "ancienne valeur remise sur le module");
            Assert.That(Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")).Select(Path.GetFileName), Is.EqualTo(new[] { "zfs.conf" }), "ni copie ni réécriture");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf")), Is.EqualTo("options zfs zfs_arc_max=5368709120\n"));
        });
    }

    private void ZfsArcMax_WhenAFileIsALinkPrivateOrWindowsEnded_ShouldKeepTheLinkTheModeAndTheOtherOptions()
    {
        Module(cMax: 8 * Gib);
        var dir = Path.Combine(_Root, "etc/modprobe.d");
        Directory.CreateDirectory(Path.Combine(_Root, "store"));
        File.WriteAllText(Path.Combine(_Root, "store/real.conf"), "# c\r\noptions zfs zfs_arc_max=1 zfs_arc_min=2\r\n");
        File.CreateSymbolicLink(Path.Combine(dir, "zfs.conf"), Path.Combine(_Root, "store/real.conf"));
        File.WriteAllText(Path.Combine(dir, "kvm.conf"), "options kvm ignore_msrs=1\noptions\tzfs\tzfs-arc-max=3\tfoo=1");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(dir, "kvm.conf"), UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var run = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.Zero, run.Output);
            Assert.That(File.ReadAllText(Path.Combine(dir, "zfs.conf")), Is.EqualTo($"# c\r\noptions zfs zfs_arc_max={8 * Gib} zfs_arc_min=2\r\n"), "fins de ligne Windows : autres options gardées");
            Assert.That(new FileInfo(Path.Combine(dir, "zfs.conf")).LinkTarget, Is.Null, "zfs.conf devient un vrai fichier");
            Assert.That(new FileInfo(Path.Combine(dir, "zfs.conf.wilco-bak")).LinkTarget, Is.EqualTo(Path.Combine(_Root, "store/real.conf")), "copie = le lien d'avant wilco");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "store/real.conf")), Does.Contain("zfs_arc_max=1 "), "cible du lien jamais touchée");
            Assert.That(File.ReadAllText(Path.Combine(dir, "kvm.conf")), Is.EqualTo("options kvm ignore_msrs=1\n# wilco-arc: options\tzfs\tzfs-arc-max=3\tfoo=1\noptions zfs foo=1\n"),
                "options des autres modules et autres options zfs gardées, sans fin de ligne au départ");
            Assert.That(ModeOf(Path.Combine(dir, "kvm.conf")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite), "droits du fichier gardés (600)");
            Assert.That(Directory.GetFiles(dir, "*.wilco-new"), Is.Empty);
        });
    }

    private void ZfsArcMax_WhenTheOptionSitsOnAContinuedLine_ShouldRefuseBeforeWritingAnything()
    {
        Module(cMax: 8 * Gib);
        const string continued = "options zfs \\\n  zfs_arc_max=9\n";
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/zz.conf"), continued);
        var run = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.EqualTo(3), run.Output);
            Assert.That(run.Output, Does.Contain("zfs_arc_max sits on a continued line").And.Contain("zz.conf"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max")), Is.EqualTo("0\n"), "rien posé");
            Assert.That(Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")).Select(Path.GetFileName), Is.EqualTo(new[] { "zz.conf" }), "rien écrit");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/modprobe.d/zz.conf")), Is.EqualTo(continued));
        });
    }

    private void ZfsArcMax_WhenZfsConfCannotBeWritten_ShouldPutTheModuleBackAndLeaveTheOtherFileAlone()
    {
        Module(cMax: 8 * Gib, param: "34359738368");
        const string other = "options zfs zfs_arc_max=34359738368\n";
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/arc.conf"), other);
        Directory.CreateDirectory(Path.Combine(_Root, "etc/modprobe.d/zfs.conf.wilco-new"));
        var run = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.EqualTo(1), run.Output);
            Assert.That(run.Output, Does.Contain("nothing kept, previous zfs_arc_max put back on the module"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "etc/modprobe.d/arc.conf")), Is.EqualTo(other),
                "zfs.conf d'abord : l'autre fichier n'est jamais mis en commentaire sans lui (sinon ARC par défaut au redémarrage)");
            Assert.That(File.ReadAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max")), Is.EqualTo("34359738368\n"));
            Assert.That(run.Output, Does.Not.Contain("commented="));
        });
    }

    private void ZfsArcMax_WhenTheNodeIsBusyOrItsRootUnreadable_ShouldRefuseBeforeWritingAnything()
    {
        Module(cMax: 8 * Gib);
        Tool("findmnt", "echo zfs");
        Tool("pgrep", "echo \"pgrep $*\" >> \"$ROOT/log\"; exit 0");
        var apt = Write($"zfs-arc-max {8 * Gib}");
        Tool("pgrep", "exit 1");
        Tool("systemctl", "exit 0");
        var rebuilding = Write($"zfs-arc-max {8 * Gib}");
        Tool("systemctl", "[ \"$1\" != is-active ] || exit 3; exit 0");
        Tool("flock", "exit 1");
        var locked = Write($"zfs-arc-max {8 * Gib}");
        File.Delete(Path.Combine(_Root, "bin/flock"));
        Tool("findmnt", "exit 1");
        File.WriteAllText(Path.Combine(_Root, "proc/mounts"), "rpool/ROOT/pve-1 / zfs rw,relatime 0 0\n");
        var fallback = Write($"zfs-arc-max {8 * Gib}");
        var none = Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")).Length;
        File.Delete(Path.Combine(_Root, "etc/modprobe.d/zfs.conf"));
        File.Delete(Path.Combine(_Root, "etc/modprobe.d/zfs.conf.wilco-bak"));
        File.WriteAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max"), "0\n");
        File.WriteAllText(Path.Combine(_Root, "proc/mounts"), "");
        var unreadable = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(apt, Is.EqualTo((3, "refused: packages or initramfs busy on test (apt, dpkg, update-initramfs or proxmox-boot-tool running), retry later\n")));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Contain("pgrep -x apt|apt-get|dpkg|unattended-upgr|update-initramf|mkinitramfs|proxmox-boot-to"),
                "noms de processus coupés à 15 caractères, comme le noyau les donne");
            Assert.That(rebuilding, Is.EqualTo((3, "refused: the initramfs of test is still being rebuilt, retry later\n")));
            Assert.That(locked, Is.EqualTo((3, "refused: zfs_arc_max is already being set on test\n")));
            Assert.That(fallback.Exit, Is.Zero, fallback.Output);
            Assert.That(fallback.Output, Does.Contain("initramfs=updated"), "findmnt muet : racine lue dans /proc/mounts, initramfs refait quand même");
            Assert.That(none, Is.EqualTo(2), "les trois refus n'avaient rien écrit : zfs.conf et sa copie viennent du passage réussi");
            Assert.That(unreadable, Is.EqualTo((3, "refused: root filesystem unreadable on test\n")));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max")), Is.EqualTo("0\n"), "racine illisible : rien posé");
            Assert.That(Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")), Is.Empty, "racine illisible : rien écrit");
        });
    }

    private void ZfsArcMax_WhenAValueHidesInsideAnotherOption_ShouldFailLoudlyBeforeTheInitramfs()
    {
        Module(cMax: 8 * Gib);
        Tool("findmnt", "echo zfs");
        File.WriteAllText(Path.Combine(_Root, "etc/modprobe.d/zfs.conf"), "options zfs foo=zfs_arc_max=5\n");
        var run = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.EqualTo(1), run.Output);
            Assert.That(run.Output, Does.Contain("unexpected zfs_arc_max left in").And.Contain("zfs.conf=5").And.Contain("initramfs not rebuilt"));
            Assert.That(File.ReadAllText(Path.Combine(_Root, "log")), Does.Not.Contain("systemd-run"), "dossier relu avant l'initramfs : jamais refait sur un état douteux");
        });
    }

    private void ZfsArcMax_WhenTheModuleRefusesTheValue_ShouldExitNonZeroAndPersistNothing()
    {
        Module();
        File.Delete(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max"));
        Directory.CreateDirectory(Path.Combine(_Root, "sys/module/zfs/parameters/zfs_arc_max"));
        var run = Write($"zfs-arc-max {8 * Gib}");
        Assert.Multiple(() =>
        {
            Assert.That(run.Exit, Is.EqualTo(1), run.Output);
            Assert.That(run.Output, Does.Contain("cannot write").And.Contain("nothing changed"));
            Assert.That(Directory.GetFiles(Path.Combine(_Root, "etc/modprobe.d")), Is.Empty, "rien gardé pour le démarrage");
        });
    }

    /// <summary>Unix permissions of a file (the test only runs on Linux).</summary>
    private static UnixFileMode ModeOf(string path) => OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);

    /// <summary>Fake tool written by a separate sh (never inherited by another test run in parallel), LF line endings.</summary>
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

    /// <summary>The ARC lines of "boot-facts", in the "boot-facts" case of the real script (earlier boot lines not played).</summary>
    private (int Exit, string Output) Facts((string Old, string New)? swap = null)
    {
        var body = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = body.IndexOf("# ZFS ARC (zfs module loaded)", StringComparison.Ordinal);
        const string end = "echo boot-facts-end ;;";
        Assert.That(start, Is.GreaterThan(0), "lignes de l'ARC posées dans boot-facts");
        var fragment = "boot-facts) no_arg\n    " + body[start..(body.IndexOf(end, start, StringComparison.Ordinal) + end.Length)];
        if (swap is { } change)
        {
            Assert.That(fragment, Does.Contain(change.Old));
            fragment = fragment.Replace(change.Old, change.New, StringComparison.Ordinal);
        }

        return Run("boot-facts", fragment);
    }

    /// <summary>"zfs-arc-max" as the real script carries it.</summary>
    private (int Exit, string Output) Write(string command, params (string Name, string Value)[] env)
    {
        var body = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = body.IndexOf("zfs-arc-max)", StringComparison.Ordinal);
        const string end = "\"$zm_stats\" 2>/dev/null || true)\" ;;";
        return Run(command, body[start..(body.IndexOf(end, start, StringComparison.Ordinal) + end.Length)], env);
    }

    /// <summary>The fragment in the same frame as the real script (set -eu, set -f, one word and one argument), node paths placed in the test folder.</summary>
    private (int Exit, string Output) Run(string command, string fragment, params (string Name, string Value)[] env)
    {
        fragment = fragment.Replace("/sys/module/zfs", _Root + "/sys/module/zfs", StringComparison.Ordinal)
            .Replace("/proc/spl/", _Root + "/proc/spl/", StringComparison.Ordinal)
            .Replace("/proc/meminfo", _Root + "/proc/meminfo", StringComparison.Ordinal)
            .Replace("/proc/mounts", _Root + "/proc/mounts", StringComparison.Ordinal)
            .Replace("/run/lock", _Root + "/run/lock", StringComparison.Ordinal)
            .Replace("/etc/modprobe.d", _Root + "/etc/modprobe.d", StringComparison.Ordinal);
        var harness = "set -eu\nset -f\nnode=test\nset -- ${SSH_ORIGINAL_COMMAND:-}\ncmd=${1:-}\narg=${2:-}\n"
                      + "refuse() { echo \"commande refusée : ${SSH_ORIGINAL_COMMAND:-}\" >&2; exit 2; }\n[ $# -le 2 ] || refuse\nno_arg() { [ -z \"$arg\" ] || refuse; }\n"
                      + "case \"$cmd\" in\n  " + fragment + "\n  *) refuse ;;\nesac\n";
        var info = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(harness);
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
