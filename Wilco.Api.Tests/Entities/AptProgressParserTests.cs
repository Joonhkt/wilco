using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Reading of the apt and dpkg output of a node update (Debian 13 / Proxmox VE 9, pveupgrade): total, phase, current package,
///     progress, "\r\n" line endings and "\r" bar, unknown output, bar label.
/// </summary>
[TestFixture]
public sealed class AptProgressParserTests
{
    // Output of "apt-get dist-upgrade" on PVE 9 (Debian 13): 4 packages to update, 1 new (kernel).
    private static readonly string[] _Planning =
    [
        "Starting system upgrade: apt-get dist-upgrade",
        "Reading package lists... Done",
        "Building dependency tree... Done",
        "Reading state information... Done",
        "Calculating upgrade... Done",
        "The following NEW packages will be installed:",
        "  proxmox-kernel-6.14.11-4-pve-signed",
        "The following packages will be upgraded:",
        "  libpve-common-perl pve-manager qemu-server proxmox-kernel-6.14",
        "4 upgraded, 1 newly installed, 0 to remove and 0 not upgraded.",
        "Need to get 112 MB of archives.",
        "After this operation, 590 MB of additional disk space will be used.",
        "Do you want to continue? [Y/n] y"
    ];

    private static readonly string[] _Download =
    [
        "Get:1 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 proxmox-kernel-6.14.11-4-pve-signed amd64 6.14.11-4 [96.5 MB]",
        "Get:2 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 pve-manager all 9.0.11 [2,100 kB]",
        "Get:3 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 qemu-server amd64 9.0.23 [320 kB]",
        "Get:4 http://deb.debian.org/debian trixie/main amd64 libpve-common-perl all 9.0.10 [140 kB]",
        "Get:5 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 proxmox-kernel-6.14 all 6.14.11-4 [1,100 kB]",
        "Fetched 112 MB in 4s (28.0 MB/s)"
    ];

    private static readonly string[] _Install =
    [
        "(Reading database ... 74213 files and directories currently installed.)",
        "Preparing to unpack .../0-pve-manager_9.0.11_all.deb ...",
        "Unpacking pve-manager (9.0.11) over (9.0.10) ...",
        "Selecting previously unselected package proxmox-kernel-6.14.11-4-pve-signed.",
        "Preparing to unpack .../1-proxmox-kernel-6.14.11-4-pve-signed_6.14.11-4_amd64.deb ...",
        "Unpacking proxmox-kernel-6.14.11-4-pve-signed (6.14.11-4) ...",
        "Setting up pve-manager (9.0.11) ...",
        "Setting up proxmox-kernel-6.14.11-4-pve-signed (6.14.11-4) ...",
        "update-initramfs: Generating /boot/initrd.img-6.14.11-4-pve",
        "Running hook script 'proxmox-boot-tool p'.",
        "Processing triggers for man-db (2.13.1-1) ..."
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Feed_WhenTheListIsAnnounced_ShouldCountItWhileTheHeaderIsMissing", Feed_WhenTheListIsAnnounced_ShouldCountItWhileTheHeaderIsMissing),
            ("Feed_WhenTheHeaderIsRead_ShouldTakeNPlusMAsTotal", Feed_WhenTheHeaderIsRead_ShouldTakeNPlusMAsTotal),
            ("Feed_WhenPackagesAreDownloaded_ShouldNameTheCurrentOneAndAdvanceTenPercentAtMost", Feed_WhenPackagesAreDownloaded_ShouldNameTheCurrentOneAndAdvanceTenPercentAtMost),
            ("Feed_WhenInstalling_ShouldFollowPhaseAndPackage", Feed_WhenInstalling_ShouldFollowPhaseAndPackage),
            ("Feed_WhenTheKernelIsConfigured_ShouldReportKernelPhase", Feed_WhenTheKernelIsConfigured_ShouldReportKernelPhase),
            ("Feed_WhenEverythingIsDone_ShouldStayBelowHundredAndCountAllPackages", Feed_WhenEverythingIsDone_ShouldStayBelowHundredAndCountAllPackages),
            ("Feed_WhenLinesEndWithCrLfOrCarriageReturnBars_ShouldNormalise", Feed_WhenLinesEndWithCrLfOrCarriageReturnBars_ShouldNormalise),
            ("Feed_WhenOutputIsSplitInChunks_ShouldGiveTheSameResult", Feed_WhenOutputIsSplitInChunks_ShouldGiveTheSameResult),
            ("Feed_WhenNothingToUpgrade_ShouldGiveNoProgress", Feed_WhenNothingToUpgrade_ShouldGiveNoProgress),
            ("Feed_WhenTheOutputIsUnknown_ShouldFallBackToRunningWithTheLastLine", Feed_WhenTheOutputIsUnknown_ShouldFallBackToRunningWithTheLastLine),
            ("Feed_WhenDpkgPrintsAProgressPercentWithoutTotal_ShouldUseIt", Feed_WhenDpkgPrintsAProgressPercentWithoutTotal_ShouldUseIt),
            ("Feed_WhenAptUpdateIndexesAreDownloaded_ShouldNotCountThemAsPackages", Feed_WhenAptUpdateIndexesAreDownloaded_ShouldNotCountThemAsPackages),
            ("Feed_WhenTheSameLineRepeats_ShouldNotCountTwice", Feed_WhenTheSameLineRepeats_ShouldNotCountTwice),
            ("Feed_ShouldSayWhenTheProgressChanged", Feed_ShouldSayWhenTheProgressChanged),
            ("Label_ShouldReadPackagesAndAction", Label_ShouldReadPackagesAndAction),
            ("Label_WhenTheTotalIsUnknown_ShouldSayRunningAndTheLastLine", Label_WhenTheTotalIsUnknown_ShouldSayRunningAndTheLastLine),
            ("Percent_ShouldRoundAndStopAtNinetyNine", Percent_ShouldRoundAndStopAtNinetyNine));
    }

    private static AptProgressParser Parse(params IEnumerable<string>[] parts)
    {
        var parser = new AptProgressParser();
        foreach (var line in parts.SelectMany(p => p))
            parser.Feed(line);
        return parser;
    }

    private static void Feed_WhenTheListIsAnnounced_ShouldCountItWhileTheHeaderIsMissing()
    {
        var parser = Parse(_Planning.Take(9));

        Assert.That(parser.Total, Is.EqualTo(5));
        Assert.That(parser.Snapshot(), Is.EqualTo(new NodeUpgradeDto(0, 5, NodeUpgradePhase.Preparing, null, null, 0)));
    }

    private static void Feed_WhenTheHeaderIsRead_ShouldTakeNPlusMAsTotal()
    {
        var parser = Parse(_Planning);

        Assert.That(parser.Total, Is.EqualTo(5), "4 upgraded + 1 newly installed");
        Assert.That(parser.Snapshot()!.Phase, Is.EqualTo(NodeUpgradePhase.Preparing));
    }

    private static void Feed_WhenPackagesAreDownloaded_ShouldNameTheCurrentOneAndAdvanceTenPercentAtMost()
    {
        var parser = Parse(_Planning, _Download.Take(2));
        var snapshot = parser.Snapshot()!;

        Assert.That(snapshot.Phase, Is.EqualTo(NodeUpgradePhase.Downloading));
        Assert.That(snapshot.Package, Is.EqualTo("pve-manager"));
        Assert.That(snapshot.Fraction, Is.EqualTo(0.10 * 2 / 5).Within(1e-9));
        Assert.That(Parse(_Planning, _Download).Snapshot()!.Fraction, Is.EqualTo(0.10).Within(1e-9));
        Assert.That(Parse(_Planning, _Download).Snapshot()!.Phase, Is.EqualTo(NodeUpgradePhase.Unpacking), "« Fetched » ouvre le dépaquetage");
    }

    private static void Feed_WhenInstalling_ShouldFollowPhaseAndPackage()
    {
        var unpacking = Parse(_Planning, _Download, _Install.Take(3)).Snapshot()!;
        var configuring = Parse(_Planning, _Download, _Install.Take(7)).Snapshot()!;
        var triggers = Parse(_Planning, _Download, _Install.Take(11)).Snapshot()!;

        Assert.That((unpacking.Phase, unpacking.Package, unpacking.Done), Is.EqualTo((NodeUpgradePhase.Unpacking, "pve-manager", 0)));
        Assert.That((configuring.Phase, configuring.Package), Is.EqualTo((NodeUpgradePhase.Configuring, "pve-manager")));
        Assert.That(configuring.Done, Is.EqualTo(1), "2 dépaquetages + 1 configuration = 3 moitiés, soit 1 paquet fait");
        Assert.That((triggers.Phase, triggers.Package), Is.EqualTo((NodeUpgradePhase.Triggers, "man-db")));
    }

    private static void Feed_WhenTheKernelIsConfigured_ShouldReportKernelPhase()
    {
        var setup = Parse(_Planning, _Download, _Install.Take(8)).Snapshot()!;
        var initramfs = Parse(_Planning, _Download, _Install.Take(9)).Snapshot()!;
        var hook = Parse(_Planning, _Download, _Install.Take(10)).Snapshot()!;

        Assert.That((setup.Phase, setup.Package), Is.EqualTo((NodeUpgradePhase.Kernel, "proxmox-kernel-6.14.11-4-pve-signed")));
        Assert.That(initramfs.Phase, Is.EqualTo(NodeUpgradePhase.Kernel));
        Assert.That(hook.Phase, Is.EqualTo(NodeUpgradePhase.Kernel));
        Assert.That(hook.Package, Is.EqualTo("proxmox-kernel-6.14.11-4-pve-signed"), "le paquet reste celui du noyau");
    }

    private static void Feed_WhenEverythingIsDone_ShouldStayBelowHundredAndCountAllPackages()
    {
        string[] names = ["pve-manager", "qemu-server", "libpve-common-perl", "proxmox-kernel-6.14", "proxmox-kernel-6.14.11-4-pve-signed"];
        var lines = names.Select(n => $"Unpacking {n} (1.0) ...").Concat(names.Select(n => $"Setting up {n} (1.0) ..."));

        var snapshot = Parse(_Planning, _Download, lines).Snapshot()!;

        Assert.That((snapshot.Done, snapshot.Total), Is.EqualTo((5, 5)));
        Assert.That(snapshot.Fraction, Is.EqualTo(0.99));
        Assert.That(NodeUpgradeProgress.Percent(snapshot), Is.EqualTo(99));
    }

    private static void Feed_WhenLinesEndWithCrLfOrCarriageReturnBars_ShouldNormalise()
    {
        var parser = new AptProgressParser();
        parser.Feed(string.Join("\r\n", _Planning) + "\r\n");
        parser.Feed("\r0% [Working]\r42% [Connecting to download.proxmox.com]\rGet:1 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 pve-manager all 9.0.11 [2,100 kB]\r\n");
        parser.Feed("Setting up pve-manager (9.0.11) ...\r\n");

        var snapshot = parser.Snapshot()!;

        Assert.That((snapshot.Total, snapshot.Phase, snapshot.Package), Is.EqualTo((5, NodeUpgradePhase.Configuring, "pve-manager")));
    }

    private static void Feed_WhenOutputIsSplitInChunks_ShouldGiveTheSameResult()
    {
        var whole = Parse(_Planning, _Download, _Install).Snapshot();
        var parser = new AptProgressParser();
        foreach (var line in _Planning.Concat(_Download).Concat(_Install))
            parser.Feed(line + "\n");

        Assert.That(parser.Snapshot(), Is.EqualTo(whole));
    }

    private static void Feed_WhenNothingToUpgrade_ShouldGiveNoProgress()
    {
        var parser = Parse(["Starting system upgrade: apt-get dist-upgrade", "Reading package lists... Done", "Calculating upgrade... Done",
            "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "Your System is up-to-date"]);

        Assert.That(parser.NothingToDo, Is.True);
        Assert.That(parser.Snapshot(), Is.Null);
    }

    private static void Feed_WhenTheOutputIsUnknown_ShouldFallBackToRunningWithTheLastLine()
    {
        var parser = Parse(["Une sortie que personne n'a prévue", "Encore autre chose : 12 %"]);
        var snapshot = parser.Snapshot()!;

        Assert.That(snapshot.Total, Is.Zero);
        Assert.That(snapshot.Fraction, Is.Null);
        Assert.That(snapshot.LastLine, Is.EqualTo("Encore autre chose : 12 %"));
        Assert.That(Parse(["x"]).Snapshot()!.Phase, Is.EqualTo(NodeUpgradePhase.Preparing));
        Assert.That(new AptProgressParser().Snapshot(), Is.Null, "rien lu, rien à montrer");
    }

    private static void Feed_WhenDpkgPrintsAProgressPercentWithoutTotal_ShouldUseIt()
    {
        var snapshot = Parse(["Progress: [ 45%]", "Progress: [ 46%]"]).Snapshot()!;

        Assert.That(snapshot.Fraction, Is.EqualTo(0.46).Within(1e-9));
        Assert.That(Parse(["Progress: [100%]"]).Snapshot()!.Fraction, Is.EqualTo(0.99), "jamais plein avant la fin");
    }

    private static void Feed_WhenAptUpdateIndexesAreDownloaded_ShouldNotCountThemAsPackages()
    {
        var parser = Parse(
        [
            "Hit:1 http://deb.debian.org/debian trixie InRelease",
            "Get:2 http://security.debian.org/debian-security trixie-security InRelease [43.4 kB]",
            "Get:3 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 Packages [408 kB]",
            "Fetched 452 kB in 1s (452 kB/s)"
        ], _Planning.Skip(8), _Download.Take(1));
        var snapshot = parser.Snapshot()!;

        Assert.That(snapshot.Fraction, Is.EqualTo(0.10 / 5).Within(1e-9), "seul le téléchargement du paquet compte");
    }

    private static void Feed_WhenTheSameLineRepeats_ShouldNotCountTwice()
    {
        var once = Parse(_Planning, ["Unpacking pve-manager (9.0.11) over (9.0.10) ..."]).Snapshot();
        var twice = Parse(_Planning, ["Unpacking pve-manager (9.0.11) over (9.0.10) ...", "Unpacking pve-manager (9.0.11) over (9.0.10) ..."]).Snapshot();

        Assert.That(twice, Is.EqualTo(once));
    }

    private static void Feed_ShouldSayWhenTheProgressChanged()
    {
        var parser = new AptProgressParser();
        var first = parser.Feed("Reading package lists... Done\n");
        var same = parser.Feed("Reading package lists... Done\n");
        var next = parser.Feed("4 upgraded, 1 newly installed, 0 to remove and 0 not upgraded.\n");

        Assert.That((first, same, next), Is.EqualTo((true, false, true)));
    }

    private static void Label_ShouldReadPackagesAndAction()
    {
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(37, 112, NodeUpgradePhase.Configuring, "pve-manager", null, 0.4)), Is.EqualTo("37 / 112 paquets · configuration de pve-manager"));
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(0, 112, NodeUpgradePhase.Downloading, "qemu-server", null, 0.01)), Is.EqualTo("0 / 112 paquets · téléchargement de qemu-server"));
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(40, 112, NodeUpgradePhase.Unpacking, null, null, 0.4)), Is.EqualTo("40 / 112 paquets · dépaquetage"));
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(110, 112, NodeUpgradePhase.Kernel, "proxmox-kernel-6.14", null, 0.9)), Is.EqualTo("110 / 112 paquets · noyau et initramfs"));
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(111, 112, NodeUpgradePhase.Triggers, "man-db", null, 0.9)), Is.EqualTo("111 / 112 paquets · déclencheurs de man-db"));
    }

    private static void Label_WhenTheTotalIsUnknown_ShouldSayRunningAndTheLastLine()
    {
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(0, 0, NodeUpgradePhase.Preparing, null, "Setting up truc", null)), Is.EqualTo("en cours · Setting up truc"));
        Assert.That(NodeUpgradeProgress.Label(new NodeUpgradeDto(0, 0, NodeUpgradePhase.Preparing, null, null, null)), Is.EqualTo("en cours"));
    }

    private static void Percent_ShouldRoundAndStopAtNinetyNine()
    {
        Assert.That(NodeUpgradeProgress.Percent(new NodeUpgradeDto(0, 10, NodeUpgradePhase.Preparing, null, null, 0.345)), Is.EqualTo(35));
        Assert.That(NodeUpgradeProgress.Percent(new NodeUpgradeDto(0, 0, NodeUpgradePhase.Preparing, null, null, null)), Is.Null);
    }
}
