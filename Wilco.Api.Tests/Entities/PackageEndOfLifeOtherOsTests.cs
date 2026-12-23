using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Other end-of-life OSes: Ubuntu to old-releases, CentOS / AlmaLinux / Rocky to their vault, RHEL and Windows Server said "end of life".</summary>
[TestFixture]
public sealed class PackageEndOfLifeOtherOsTests
{
    private static readonly string[] _Ubuntu =
    [
        "Hit:1 http://ppa.launchpad.net/ondrej/php/ubuntu mantic InRelease",
        "Err:2 http://archive.ubuntu.com/ubuntu mantic Release",
        "  404  Not Found [IP: 185.125.190.36 80]",
        "Err:3 http://fr.archive.ubuntu.com/ubuntu mantic-updates Release",
        "  404  Not Found [IP: 185.125.190.36 80]",
        "Err:4 http://security.ubuntu.com/ubuntu mantic-security Release",
        "  404  Not Found [IP: 185.125.190.39 80]",
        "E: The repository 'http://archive.ubuntu.com/ubuntu mantic Release' no longer has a Release file."
    ];

    private const string UbuntuList =
        """
        deb http://archive.ubuntu.com/ubuntu mantic main restricted
        deb http://fr.archive.ubuntu.com/ubuntu mantic-updates main
        deb http://security.ubuntu.com/ubuntu mantic-security main
        deb http://archive.ubuntu.com/ubuntu jammy main
        deb http://ports.ubuntu.com/ubuntu-ports mantic main
        deb http://ppa.launchpad.net/ondrej/php/ubuntu mantic main

        """;

    private const string CentOs7Repo =
        """
        [base]
        name=CentOS-$releasever - Base
        mirrorlist=http://mirrorlist.centos.org/?release=$releasever&arch=$basearch&repo=os&infra=$infra
        #baseurl=http://mirror.centos.org/centos/$releasever/os/$basearch/
        gpgcheck=1

        [epel]
        name=EPEL
        metalink=https://mirrors.fedoraproject.org/metalink?repo=epel-7&arch=$basearch
        #baseurl=http://mirror.centos.org/centos/$releasever/os/$basearch/

        """;

    private const string RockyRepo =
        """
        [baseos]
        name=Rocky Linux $releasever - BaseOS
        mirrorlist=https://mirrors.rockylinux.org/mirrorlist?arch=$basearch&repo=BaseOS-$releasever
        #baseurl=http://dl.rockylinux.org/$contentdir/$releasever/BaseOS/$basearch/os/
        enabled=1

        """;

    private const string AlmaRepo =
        """
        [baseos]
        name=AlmaLinux $releasever - BaseOS
        mirrorlist=https://mirrors.almalinux.org/mirrorlist/$releasever/baseos
        # baseurl=https://repo.almalinux.org/almalinux/$releasever/BaseOS/$basearch/os/
        enabled=1

        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("YumEolAwk_WhenRunOnARealFailure_ShouldNameOnlyAnEndOfLifeFamily", YumEolAwk_WhenRunOnARealFailure_ShouldNameOnlyAnEndOfLifeFamily),
            ("""YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce (CentOs7Repo, "centos", "baseurl=http://vault.centos.org/centos/$releasever/os/$basearch/", "#mirrorlist=http://mirrorlist.centos.org/")""", () => YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce(CentOs7Repo, "centos", "baseurl=http://vault.centos.org/centos/$releasever/os/$basearch/", "#mirrorlist=http://mirrorlist.centos.org/")),
            ("""YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce (RockyRepo, "rocky", "baseurl=https://dl.rockylinux.org/vault/rocky/$releasever/BaseOS/$basearch/os/", "#mirrorlist=https://mirrors.rockylinux.org/")""", () => YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce(RockyRepo, "rocky", "baseurl=https://dl.rockylinux.org/vault/rocky/$releasever/BaseOS/$basearch/os/", "#mirrorlist=https://mirrors.rockylinux.org/")),
            ("""YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce (AlmaRepo, "almalinux", "baseurl=https://vault.almalinux.org/$releasever/BaseOS/$basearch/os/", "#mirrorlist=https://mirrors.almalinux.org/")""", () => YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce(AlmaRepo, "almalinux", "baseurl=https://vault.almalinux.org/$releasever/BaseOS/$basearch/os/", "#mirrorlist=https://mirrors.almalinux.org/")),
            ("ArchiveAwk_WhenUbuntuSuitesAreEndOfLife_ShouldMoveOnlyThemToOldReleasesOnce", ArchiveAwk_WhenUbuntuSuitesAreEndOfLife_ShouldMoveOnlyThemToOldReleasesOnce),
            ("FailureReason_WhenTheVaultStillFailsOrRedHatRefuses_ShouldSayItAndNeverBlameTheNetwork", FailureReason_WhenTheVaultStillFailsOrRedHatRefuses_ShouldSayItAndNeverBlameTheNetwork),
            ("NodeScript_WhenVersion46_ShouldCarryTheVaultInAsciiWithoutDeletingARepo", NodeScript_WhenVersion46_ShouldCarryTheVaultInAsciiWithoutDeletingARepo),
            ("EndOfLifeSuites_WhenUbuntuReleasesAre404_ShouldListOnlyOfficialUbuntuSuites", EndOfLifeSuites_WhenUbuntuReleasesAre404_ShouldListOnlyOfficialUbuntuSuites),
            ("""WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport ("Windows Server 2012 R2 Standard 6.3.9600", true)""", () => WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport("Windows Server 2012 R2 Standard 6.3.9600", true)),
            ("""WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport ("Microsoft Windows Server 2008 R2 Datacenter", true)""", () => WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport("Microsoft Windows Server 2008 R2 Datacenter", true)),
            ("""WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport ("Windows Server 2016 Standard", false)""", () => WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport("Windows Server 2016 Standard", false)),
            ("""WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport ("Windows Server 2022 (21H2)", false)""", () => WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport("Windows Server 2022 (21H2)", false)),
            ("WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport (null, false)", () => WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport(null, false)));

        void YumEolAwk_WhenRunOnARealFailure_ShouldNameOnlyAnEndOfLifeFamily()
        {
            (string os, string log, string expected)[] table =
            [
                ("centos", "Could not retrieve mirrorlist http://mirrorlist.centos.org/?release=7&arch=x86_64&repo=os&infra=stock error was\n14: curl#6 - \"Could not resolve host: mirrorlist.centos.org; Unknown error\"\nCannot find a valid baseurl for repo: base/7/x86_64", "centos"),
                ("centos", "Error: Failed to download metadata for repo 'appstream': Cannot prepare internal mirrorlist: No URLs in mirrorlist", "centos"),
                ("rocky", "Error: Failed to download metadata for repo 'baseos': Cannot prepare internal mirrorlist: No URLs in mirrorlist", "rocky"),
                ("almalinux", "  - Status code: 404 for https://repo.almalinux.org/almalinux/8.5/BaseOS/x86_64/os/repodata/repomd.xml (IP: 203.0.113.23)", "almalinux"),
                ("rhel", "  - Status code: 403 for https://cdn.redhat.com/content/dist/rhel8/8/x86_64/baseos/os/repodata/repomd.xml", "rhel"),
                ("rocky", "  - Curl error (6): Couldn't resolve host name for https://mirrors.rockylinux.org/mirrorlist?arch=x86_64&repo=BaseOS-9 [Could not resolve host: mirrors.rockylinux.org]", ""),
                ("almalinux", "  - Status code: 404 for https://download.docker.com/linux/centos/8/x86_64/stable/repodata/repomd.xml", ""),
                ("almalinux", "Error: Failed to download metadata for repo 'docker-ce-stable': Cannot prepare internal mirrorlist: No URLs in mirrorlist", ""),
                ("ubuntu", "Cannot find a valid baseurl for repo: base/7/x86_64", ""),
            ];
            var fautes = new List<string>();
            foreach (var (os, log, expected) in table)
                try { YumEolAwk_WhenRunOnARealFailure_ShouldNameOnlyAnEndOfLifeFamilyCas(os, log, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({os}, {log}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void YumArchiveAwk_WhenAFamilyIsEndOfLife_ShouldPointOnlyItsOfficialSectionsToTheVaultOnce(string repo, string family, string baseUrl, string mirrorList)
        {
            var once = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesYumArchiveAwk, $" {family} ", ("os.repo", repo.Replace("\r\n", "\n", StringComparison.Ordinal)));
            var twice = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesYumArchiveAwk, $" {family} ", ("os.repo", once!));
            var other = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesYumArchiveAwk, " rhel ", ("os.repo", repo.Replace("\r\n", "\n", StringComparison.Ordinal)));
            Assert.Multiple(() =>
            {
                Assert.That(once, Does.Contain(baseUrl + "\n").And.Contain(mirrorList));
                Assert.That(twice, Is.EqualTo(once), "deuxième passage : rien à changer");
                Assert.That(other, Is.EqualTo(repo.Replace("\r\n", "\n", StringComparison.Ordinal)), "RHEL : aucun dépôt public, rien n'est touché");
                if (family == "centos")
                    Assert.That(once, Does.Contain("metalink=https://mirrors.fedoraproject.org").And.Not.Contain("#metalink"), "section EPEL (miroir non officiel) laissée");
            });
        }

        void ArchiveAwk_WhenUbuntuSuitesAreEndOfLife_ShouldMoveOnlyThemToOldReleasesOnce()
        {
            var once = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesArchiveAwk, " mantic mantic-updates mantic-security ", ("sources.list", UbuntuList.Replace("\r\n", "\n", StringComparison.Ordinal)));
            var twice = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesArchiveAwk, " mantic mantic-updates mantic-security ", ("sources.list", once!));
            Assert.Multiple(() =>
            {
                Assert.That(once, Does.Contain("deb http://old-releases.ubuntu.com/ubuntu mantic main restricted\n"));
                Assert.That(once, Does.Contain("deb http://old-releases.ubuntu.com/ubuntu mantic-updates main\n").And.Contain("deb http://old-releases.ubuntu.com/ubuntu mantic-security main\n"));
                Assert.That(once, Does.Contain("deb http://archive.ubuntu.com/ubuntu jammy main").And.Contain("ports.ubuntu.com/ubuntu-ports mantic").And.Contain("ppa.launchpad.net"), "ni une autre suite, ni ports, ni un PPA");
                Assert.That(once, Does.Not.Contain("check-valid-until"));
                Assert.That(twice, Is.EqualTo(once), "deuxième passage : rien à changer");
            });
        }

        void FailureReason_WhenTheVaultStillFailsOrRedHatRefuses_ShouldSayItAndNeverBlameTheNetwork()
        {
            string[] vault = ["Error: Failed to download metadata for repo 'appstream': Cannot prepare internal mirrorlist: No URLs in mirrorlist",
                "wilco: archived repo: centos -> vault", "wilco: retry after archive", "Error: Failed to download metadata for repo 'extras'", "== fin code=1 reboot=0"];
            string[] rhel = ["  - Status code: 403 for https://cdn.redhat.com/content/dist/rhel8/8/x86_64/baseos/os/repodata/repomd.xml",
                "Error: Failed to download metadata for repo 'rhel-8-for-x86_64-baseos-rpms'", "wilco: end of life repo left as is: rhel", "== fin code=1 reboot=0"];
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.FailureReason(vault, 1), Does.Contain("CentOS").And.Not.Contain(Messages.Packages_Failed_Repos));
                Assert.That(PackageUpdateRules.FailureReason(rhel, 1), Does.Contain(Messages.Packages_Cause_RhelGone));
                Assert.That(PackageUpdateRules.YumCauses(["Error: Failed to download metadata for repo 'baseos': Curl error (6)"]), Is.Empty);
            });
        }

        void NodeScript_WhenVersion46_ShouldCarryTheVaultInAsciiWithoutDeletingARepo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.PackagesVaultSince));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.PkgUpdate), Is.EqualTo(NodeSshRules.PackagesAppliancesSince));
                Assert.That(NodeSshRules.NodeScript(), Does.Contain("yum_archive").And.Contain("vault.centos.org").And.Not.Contain("@YUM"));
                Assert.That(NodeSshRules.PackagesProbe, Does.Not.Contain("rm -f \"$f").And.Not.Contain("distro-sync").And.Not.Contain("releasever="), "ni suppression de dépôt, ni montée de version");
                Assert.That(NodeSshRules.PackagesYumEolAwk + NodeSshRules.PackagesYumArchiveAwk, Has.None.Matches<char>(c => c > 127 || c == '\''), "ASCII, jamais d'apostrophe");
            });
        }

        void EndOfLifeSuites_WhenUbuntuReleasesAre404_ShouldListOnlyOfficialUbuntuSuites()
        {
            var found = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesEolAwk, null, ("log", string.Join('\n', _Ubuntu) + "\n"));
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.EndOfLifeSuites(_Ubuntu), Is.EqualTo(new[] { "mantic", "mantic-security", "mantic-updates" }));
                Assert.That(found!.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().Order(StringComparer.Ordinal), Is.EqualTo(new[] { "mantic", "mantic-security", "mantic-updates" }));
                Assert.That(PackageUpdateRules.FailureReason(_Ubuntu, 100), Does.Contain("mantic-updates"));
            });
        }

        void WindowsEndOfSupport_WhenEsuIsOver_ShouldSayEndOfSupport(string? system, bool expected) =>
            Assert.That(PackageUpdateRules.WindowsEndOfSupport(system), Is.EqualTo(expected));
    }

    private static void YumEolAwk_WhenRunOnARealFailure_ShouldNameOnlyAnEndOfLifeFamilyCas(string os, string log, string expected)
    {
        var found = PackageEndOfLifeTests.RunAwk(NodeSshRules.PackagesYumEolAwk, os, ("log", log + "\n"), "os");
        Assert.That(string.Join(' ', found!.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct()), Is.EqualTo(expected), "jamais une panne DNS ni un dépôt tiers sur un OS encore suivi");
    }
}
