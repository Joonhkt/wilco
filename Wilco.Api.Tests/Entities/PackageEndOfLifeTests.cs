using System.Diagnostics;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>End-of-life Debian (Debian 11): release classification, archiving by the script, false "up to date".</summary>
[TestFixture]
public sealed class PackageEndOfLifeTests
{
    // VM 990100: bullseye-backports without Release, then every bullseye-security package in 404.
    private static readonly string[] _Backports =
    [
        "Hit:1 http://deb.debian.org/debian bullseye InRelease",
        "Err:5 http://deb.debian.org/debian bullseye-backports Release",
        "  404  Not Found [IP: 151.101.2.132 80]",
        "Hit:6 http://repo.zabbix.com/zabbix/6.0/debian bullseye InRelease",
        "E: The repository 'http://deb.debian.org/debian bullseye-backports Release' no longer has a Release file.",
        "85 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.",
        "Err:7 http://security.debian.org/debian-security bullseye-security/main amd64 libssl1.1 amd64 1.1.1w-0+deb11u2",
        "  404  Not Found [IP: 151.101.66.132 80]",
        "E: Failed to fetch http://security.debian.org/debian-security/pool/updates/main/o/openssl/libssl1.1_1.1.1w-0+deb11u2_amd64.deb  404  Not Found [IP: 151.101.66.132 80]",
        "E: Unable to fetch some archives, maybe run apt-get update or try with --fix-missing?",
        "== fin code=100 reboot=0"
    ];

    // VM 990101: valid security index, pool emptied (mass 404 on security.debian.org, ftp.fr.debian.org serves fine).
    private static readonly string[] _SecurityPool =
    [
        "Get:1 http://security.debian.org/debian-security bullseye-security InRelease [27.2 kB]",
        "Hit:2 http://ftp.fr.debian.org/debian bullseye InRelease",
        "Get:3 http://ftp.fr.debian.org/debian bullseye-updates InRelease [44.0 kB]",
        "133 upgraded, 2 newly installed, 0 to remove and 0 not upgraded.",
        "Get:4 http://ftp.fr.debian.org/debian bullseye/main amd64 base-files amd64 11.1+deb11u11 [70.4 kB]",
        "Err:5 http://security.debian.org/debian-security bullseye-security/main amd64 libc6 amd64 2.31-13+deb11u13",
        "  404  Not Found [IP: 151.101.130.132 80]",
        "Err:6 http://security.debian.org/debian-security bullseye-security/main amd64 openssh-server amd64 1:8.4p1-5+deb11u5",
        "  404  Not Found [IP: 151.101.130.132 80]",
        "E: Unable to fetch some archives, maybe run apt-get update or try with --fix-missing?",
        "== fin code=100 reboot=0"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ArchiveAwk_WhenSuitesAreInError_ShouldRewriteOnlyTheirDebianLinesAndBeIdempotent", ArchiveAwk_WhenSuitesAreInError_ShouldRewriteOnlyTheirDebianLinesAndBeIdempotent),
            ("ShownUpToDate_WhenTheOsIsEndOfLifeOrUpdatesArePendingOrTheReadFailed_ShouldNeverSayUpToDate", ShownUpToDate_WhenTheOsIsEndOfLifeOrUpdatesArePendingOrTheReadFailed_ShouldNeverSayUpToDate),
            ("FailureReason_WhenTheArchiveDoesNotServeThePackagesEither_ShouldSaySecurityGone", FailureReason_WhenTheArchiveDoesNotServeThePackagesEither_ShouldSaySecurityGone),
            ("PkgUpdate_WhenScriptVersion45_ShouldAskForTheArchiveVersion", PkgUpdate_WhenScriptVersion45_ShouldAskForTheArchiveVersion),
            ("FailureReason_WhenBackportsHasNoReleaseAndSecurityAnswers404_ShouldSayBoth", FailureReason_WhenBackportsHasNoReleaseAndSecurityAnswers404_ShouldSayBoth),
            ("FailureReason_WhenTheSecurityPoolIsEmptiedWithAValidRelease_ShouldSaySecurityMirror404", FailureReason_WhenTheSecurityPoolIsEmptiedWithAValidRelease_ShouldSaySecurityMirror404),
            ("ArchiveAwk_WhenDeb822StanzaMixesSuites_ShouldRewriteOnlyTheStanzaFullyInError", ArchiveAwk_WhenDeb822StanzaMixesSuites_ShouldRewriteOnlyTheStanzaFullyInError),
            ("EolAwk_WhenRunOnBothRealOutputs_ShouldListOnlyOfficialDebianSuites", EolAwk_WhenRunOnBothRealOutputs_ShouldListOnlyOfficialDebianSuites),
            ("FailureReason_WhenANonDebianRepoAnswers404_ShouldNotCallItEndOfLife", FailureReason_WhenANonDebianRepoAnswers404_ShouldNotCallItEndOfLife));

        void ArchiveAwk_WhenSuitesAreInError_ShouldRewriteOnlyTheirDebianLinesAndBeIdempotent()
        {
            const string list = """
                                deb http://deb.debian.org/debian bullseye main
                                deb http://deb.debian.org/debian bullseye-backports main
                                deb [arch=amd64] http://security.debian.org/debian-security bullseye-security main
                                # deb http://deb.debian.org/debian bullseye-backports main
                                deb http://repo.zabbix.com/zabbix/6.0/debian bullseye-backports main

                                """;
            const string suites = " bullseye-backports bullseye-security ";
            var once = RunAwk(NodeSshRules.PackagesArchiveAwk, suites, ("sources.list", list.Replace("\r\n", "\n", StringComparison.Ordinal)));
            var twice = RunAwk(NodeSshRules.PackagesArchiveAwk, suites, ("sources.list", once!));
            Assert.Multiple(() =>
            {
                Assert.That(once!.Split('\n'), Is.EqualTo(new[]
                {
                    "deb http://deb.debian.org/debian bullseye main",
                    "deb [check-valid-until=no] http://archive.debian.org/debian bullseye-backports main",
                    "deb [arch=amd64 check-valid-until=no] http://archive.debian.org/debian-security bullseye-security main",
                    "# deb http://deb.debian.org/debian bullseye-backports main",
                    "deb http://repo.zabbix.com/zabbix/6.0/debian bullseye-backports main",
                    ""
                }));
                Assert.That(twice, Is.EqualTo(once), "deuxième passage : rien à changer");
            });
        }

        void ShownUpToDate_WhenTheOsIsEndOfLifeOrUpdatesArePendingOrTheReadFailed_ShouldNeverSayUpToDate()
        {
            var awaiting = new GuestSoftwareDto { Tally = new VulnerabilityTally { Waiting = 3 } };
            var eol = awaiting with { Software = [new SoftwareDto { Category = SoftwareCategory.System, Support = new SupportDto { State = SupportState.EndOfLife } }] };
            Assert.Multiple(() =>
            {
                Assert.That(VulnerabilityWaitRules.ShownUpToDate(awaiting, null), Is.False, "paquets jamais lus : inconnu, jamais « à jour »");
                Assert.That(VulnerabilityWaitRules.ShownUpToDate(eol, new PackagePendingRead(990100, "apt", [], 0, false, null, false)), Is.False);
                Assert.That(VulnerabilityWaitRules.ShownUpToDate(awaiting, new PackagePendingRead(990100, "apt", ["tzdata"], 0, false, null, false)), Is.False, "un paquet en attente : jamais « à jour »");
                Assert.That(VulnerabilityWaitRules.ShownUpToDate(awaiting, new PackagePendingRead(990100, "apt", [], 0, false, null, false)), Is.True);
                Assert.That(VulnerabilityWaitRules.ShownUpToDate(awaiting, new PackagePendingRead(990100, "apt", [], 0, false, null, true)), Is.False);
                Assert.That(VulnerabilityWaitRules.NothingToInstall(awaiting, 23), Is.False, "nœud avec 23 paquets en attente : pas « à jour »");
                Assert.That(VulnerabilityWaitRules.NothingToInstall(awaiting, 0), Is.True);
                Assert.That(VulnerabilityWaitRules.NothingToInstall(awaiting, null), Is.False, "nombre inconnu : pas « à jour »");
                Assert.That(VulnerabilityWaitRules.NothingToInstall(new GuestSoftwareDto(), 0), Is.False, "rien n'attend de correctif");
                Assert.That(SoftwareSheetRules.Updates(new GuestPackagesStateDto { PendingFailed = true }).State, Is.EqualTo(PackageUpdateState.ReadFailed));
            });
        }

        void FailureReason_WhenTheArchiveDoesNotServeThePackagesEither_ShouldSaySecurityGone()
        {
            string[] output =
            [
                "wilco: archived repo: bullseye-security -> archive.debian.org",
                "Err:9 http://archive.debian.org/debian-security bullseye-security/main amd64 libc6 amd64 2.31-13+deb11u13",
                "  404  Not Found",
                "== fin code=100 reboot=0"
            ];
            Assert.That(PackageUpdateRules.FailureReason(output, 100), Does.Contain(Messages.Packages_Cause_SecurityGone));
        }

        void PkgUpdate_WhenScriptVersion45_ShouldAskForTheArchiveVersion()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(45));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.PkgUpdate), Is.GreaterThanOrEqualTo(NodeSshRules.PackagesArchiveSince));
                Assert.That(NodeSshRules.NodeScript(), Does.Contain("apt_archive"));
                Assert.That(NodeSshRules.PackagesProbe, Does.Not.Contain("--fix-missing").And.Not.Contain("dist-upgrade").And.Not.Contain("rm -f \"$f"), "ni mélange de versions, ni montée de Debian, ni suppression de dépôt");
            });
        }

        void FailureReason_WhenBackportsHasNoReleaseAndSecurityAnswers404_ShouldSayBoth()
        {
            var reason = PackageUpdateRules.FailureReason(_Backports, 100);
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.EndOfLifeSuites(_Backports), Is.EqualTo(new[] { "bullseye-backports" }));
                Assert.That(reason, Does.Contain("100").And.Contain("bullseye-backports").And.Contain(Messages.Packages_Cause_MissingSecurity));
                Assert.That(PackageUpdateRules.ReposUnreachable(_Backports), Is.False);
            });
        }

        void FailureReason_WhenTheSecurityPoolIsEmptiedWithAValidRelease_ShouldSaySecurityMirror404()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.EndOfLifeSuites(_SecurityPool), Is.Empty);
                Assert.That(PackageUpdateRules.Missing404(_SecurityPool), Is.EqualTo(new[] { "http://security.debian.org/debian-security" }));
                Assert.That(PackageUpdateRules.FailureReason(_SecurityPool, 100), Does.Contain(Messages.Packages_Cause_MissingSecurity).And.Not.Contain(Messages.Packages_Cause_Missing + " "));
            });
        }

        void ArchiveAwk_WhenDeb822StanzaMixesSuites_ShouldRewriteOnlyTheStanzaFullyInError()
        {
            const string sources = "Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bullseye-backports\nComponents: main\n\n"
                                   + "Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bullseye bullseye-backports\nComponents: main\n";
            var once = RunAwk(NodeSshRules.PackagesArchiveAwk, " bullseye-backports ", ("debian.sources", sources));
            Assert.That(once, Is.EqualTo("Types: deb\nURIs: http://archive.debian.org/debian\nCheck-Valid-Until: no\nSuites: bullseye-backports\nComponents: main\n\n"
                                         + "Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bullseye bullseye-backports\nComponents: main\n"));
        }

        void EolAwk_WhenRunOnBothRealOutputs_ShouldListOnlyOfficialDebianSuites()
        {
            var found = RunAwk(NodeSshRules.PackagesEolAwk, null, ("log", string.Join('\n', [.. _Backports, .. _SecurityPool]) + "\n"));
            Assert.That(found?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().Order(StringComparer.Ordinal),
                Is.EqualTo(new[] { "bullseye-backports", "bullseye-security" }));
        }

        void FailureReason_WhenANonDebianRepoAnswers404_ShouldNotCallItEndOfLife()
        {
            string[] output = ["Err:3 http://repo.zabbix.com/zabbix/6.0/debian bullseye Release", "  404  Not Found", "E: The repository 'http://repo.zabbix.com/zabbix/6.0/debian bullseye Release' no longer has a Release file."];
            Assert.That(PackageUpdateRules.AptCauses(output), Is.Empty);
        }
    }

    /// <summary>awk program passed as in the script (between double quotes of a sh), on a test file; null if sh or awk is missing.</summary>
    internal static string? RunAwk(string program, string? suites, (string Name, string Content) file, string variable = "suites")
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var dir = Directory.CreateTempSubdirectory("wilco-eol-");
        try
        {
            var path = Path.Combine(dir.FullName, file.Name);
            File.WriteAllText(path, file.Content);
            var script = Path.Combine(dir.FullName, "run.sh");
            File.WriteAllText(script, (suites is null ? "" : $"{variable}=\"{suites}\"\n")
                                      + $"awk {(suites is null ? "" : $"-v {variable}=\"${variable}\" ")}\"{NodeSshRules.ShDoubleQuoted(program)}\" \"$1\"\n");
            using var sh = Process.Start(new ProcessStartInfo("/bin/sh", [script, path]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = sh.StandardOutput.ReadToEnd();
            var error = sh.StandardError.ReadToEnd();
            sh.WaitForExit(10_000);
            Assert.That(sh.ExitCode, Is.Zero, error);
            return output;
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
