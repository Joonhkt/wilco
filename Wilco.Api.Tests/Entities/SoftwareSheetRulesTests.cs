using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>One-page Software tab (SoftwareSheetRules): summary, detected vulnerabilities, pending KBs and their MSRC vulnerabilities.</summary>
[TestFixture]
public sealed class SoftwareSheetRulesTests
{
    private static readonly DateOnly _Today = new(2026, 10, 22);

    private static VulnerabilityDto Cve(string id, VulnerabilitySeverity severity, string? kb = null) => new() { Id = id, Severity = severity, FixedBy = kb };

    private static GuestSoftwareDto Read() => new()
    {
        Software =
        [
            new SoftwareDto { Key = "ubuntu", Category = SoftwareCategory.System, Name = "Ubuntu", Version = "20.04" },
            new SoftwareDto { Key = "nginx", Category = SoftwareCategory.WebServer, Name = "nginx", Version = "1.18.0", Count = 1, Severity = VulnerabilitySeverity.Medium },
            new SoftwareDto
            {
                Key = "php", Category = SoftwareCategory.Language, Name = "PHP", Version = "7.4.3", Count = 6, Severity = VulnerabilitySeverity.Critical,
                Vulnerabilities = [Cve("CVE-1", VulnerabilitySeverity.Critical)]
            },
            new SoftwareDto { Key = "redis", Category = SoftwareCategory.Cache, Name = "Redis", Version = "5.0.7" },
            new SoftwareDto { Key = "wordpress", Category = SoftwareCategory.Cms, Name = "WordPress", Version = "6.2.2" },
            new SoftwareDto { Key = "postgresql", Category = SoftwareCategory.Database, Name = "PostgreSQL", Version = "15" }
        ],
        Packages =
        [
            new PackageDto { Name = "php7.4-fpm", Version = "7.4.3", Count = 6, Severity = VulnerabilitySeverity.Critical, Source = "php7.4", Software = "php" },
            new PackageDto { Name = "libssl1.1", Version = "1.1.1f", Count = 3, Severity = VulnerabilitySeverity.High, Source = "openssl" },
            new PackageDto { Name = "openssl", Version = "1.1.1f", Count = 3, Severity = VulnerabilitySeverity.High, Source = "openssl", Fix = new FixDto { Package = "openssl" } },
            new PackageDto { Name = "sudo", Version = "1.8.31", Count = 1, Severity = VulnerabilitySeverity.High, Source = "sudo" },
            new PackageDto { Name = "zlib1g", Version = "1.2.11" }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PendingKbs_WhenMsrcFixesSomeKbs_ShouldAttachTheirCvesAndPutThemFirst", PendingKbs_WhenMsrcFixesSomeKbs_ShouldAttachTheirCvesAndPutThemFirst),
            ("Updates_WhenWindows_ShouldCountWindowsUpdateOnceRead", Updates_WhenWindows_ShouldCountWindowsUpdateOnceRead),
            ("Support_WhenEndedSoonOrFar_ShouldOnlySpeakOfEndedOrSoon", Support_WhenEndedSoonOrFar_ShouldOnlySpeakOfEndedOrSoon),
            ("Findings_WhenSoftwareAndPackages_ShouldMergeBySourceSkipWhatRunsAndSortByGravity", Findings_WhenSoftwareAndPackages_ShouldMergeBySourceSkipWhatRunsAndSortByGravity),
            ("Updates_WhenPackagesRead_ShouldSayUnreadUpToDateOrPending", Updates_WhenPackagesRead_ShouldSayUnreadUpToDateOrPending),
            ("NoFinding_WhenPackagesNotReadOrNotChecked_ShouldNotClaimNoKnownVulnerability", NoFinding_WhenPackagesNotReadOrNotChecked_ShouldNotClaimNoKnownVulnerability),
            ("VulnerableNames_WhenSeveralBinaryPackagesShareASource_ShouldCountLikeTheFindings", VulnerableNames_WhenSeveralBinaryPackagesShareASource_ShouldCountLikeTheFindings),
            ("Apps_WhenSeveralRunning_ShouldNameTheFirstOnesWithoutTheSystem", Apps_WhenSeveralRunning_ShouldNameTheFirstOnesWithoutTheSystem),
            ("Findings_WhenNothing_ShouldBeEmpty", Findings_WhenNothing_ShouldBeEmpty),
            ("""FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle ("Debian 13", "Debian GNU/Linux 13 (trixie)", "Debian GNU/Linux 13 (trixie)")""", () => FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle("Debian 13", "Debian GNU/Linux 13 (trixie)", "Debian GNU/Linux 13 (trixie)")),
            ("""FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle ("Windows Server 2022", "Microsoft Windows Server 2022 Standard", "Microsoft Windows Server 2022 Standard")""", () => FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle("Windows Server 2022", "Microsoft Windows Server 2022 Standard", "Microsoft Windows Server 2022 Standard")),
            ("""FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle ("AlmaLinux 9.6", " almalinux 9.6 ", null)""", () => FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle("AlmaLinux 9.6", " almalinux 9.6 ", null)),
            ("""FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle ("Ubuntu 24.04", null, null)""", () => FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle("Ubuntu 24.04", null, null)),
            ("""FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle (null, "Debian GNU/Linux 12 (bookworm)", "Debian GNU/Linux 12 (bookworm)")""", () => FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle(null, "Debian GNU/Linux 12 (bookworm)", "Debian GNU/Linux 12 (bookworm)")));

        void PendingKbs_WhenMsrcFixesSomeKbs_ShouldAttachTheirCvesAndPutThemFirst()
        {
            var read = new GuestSoftwareDto
            {
                Software =
                [
                    new SoftwareDto
                    {
                        Key = "windows", Category = SoftwareCategory.System, Name = "Windows 11", Version = "24H2",
                        Vulnerabilities = [Cve("CVE-A", VulnerabilitySeverity.Critical, "KB5068861"), Cve("CVE-B", VulnerabilitySeverity.High, "KB5068861"), Cve("CVE-C", VulnerabilitySeverity.High, "KB5066131")]
                    }
                ]
            };
            WindowsUpdateDto[] updates =
            [
                new() { Id = "a", Kb = "KB5067036", Title = "Pile de maintenance" },
                new() { Id = "b", Kb = "KB5068861", Title = "Cumulative" },
                new() { Id = "c", Title = "Intel, pilote", Kind = WindowsUpdateKind.Driver }
            ];

            var kbs = SoftwareSheetRules.PendingKbs(updates, read);

            Assert.Multiple(() =>
            {
                Assert.That(kbs.Select(k => k.Update.Id), Is.EqualTo(new[] { "b", "a", "c", "msrc:KB5066131" }), "KB5066131 manque d'après MSRC, pas proposée");
                Assert.That((kbs[3].Offered, kbs[3].Vulnerabilities.Single().Id), Is.EqualTo((false, "CVE-C")));
                Assert.That(kbs[0].Vulnerabilities.Select(v => v.Id), Is.EqualTo(new[] { "CVE-A", "CVE-B" }));
                Assert.That(kbs[2].Vulnerabilities, Is.Empty);
                Assert.That(SoftwareSheetRules.PendingKbs(updates, null).Select(k => k.Update.Id), Is.EqualTo(new[] { "a", "b", "c" }));
                Assert.That(kbs.Take(3).All(k => k.Offered), Is.True);
                Assert.That(SoftwareSheetRules.KbsWithVulnerabilities(kbs), Is.EqualTo(2), "l'en-tête compte les KB à faille de la liste");
                Assert.That(SoftwareSheetRules.MissingKbs(updates, read), Is.EqualTo(new[] { "KB5066131" }), "montrée dès l'ouverture de Windows Update");
                Assert.That(SoftwareSheetRules.MissingKbs(updates, null), Is.Empty);
            });
        }

        void Updates_WhenWindows_ShouldCountWindowsUpdateOnceRead()
        {
            var windows = new GuestPackagesStateDto
            {
                Windows = true, PendingAt = DateTimeOffset.UnixEpoch, Pending = 99,
                Updates = [new WindowsUpdateDto { Kb = "KB1", Security = true }, new WindowsUpdateDto { Kb = "KB2" }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(SoftwareSheetRules.Updates(windows), Is.EqualTo(new PackageUpdates(PackageUpdateState.Pending, 2, 1)));
                Assert.That(SoftwareSheetRules.Updates(windows with { Updates = [] }).State, Is.EqualTo(PackageUpdateState.UpToDate));
                Assert.That(SoftwareSheetRules.Updates(windows with { PendingAt = null }).Count, Is.EqualTo(99), "Windows Update pas encore lu : le compte de l'agent");
            });
        }

        void Support_WhenEndedSoonOrFar_ShouldOnlySpeakOfEndedOrSoon()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SoftwareSheetRules.Support(new SupportDto { State = SupportState.EndOfLife, Date = new DateOnly(2025, 5, 31) }, _Today, 180),
                    Is.EqualTo(new SystemSupport(true, new DateOnly(2025, 5, 31))));
                Assert.That(SoftwareSheetRules.Support(new SupportDto { State = SupportState.Supported, Date = new DateOnly(2027, 1, 31) }, _Today, 180),
                    Is.EqualTo(new SystemSupport(false, new DateOnly(2027, 1, 31))), "dans moins de 180 jours");
                Assert.That(SoftwareSheetRules.Support(new SupportDto { State = SupportState.Supported, Date = new DateOnly(2029, 4, 30) }, _Today, 180), Is.Null);
                Assert.That(SoftwareSheetRules.Support(new SupportDto { State = SupportState.FollowsSystem }, _Today, 180), Is.Null);
                Assert.That(SoftwareSheetRules.Support(new SupportDto { State = SupportState.EndOfLife }, _Today, 180), Is.Null, "sans date : rien à dire de plus");
            });
        }

        void Findings_WhenSoftwareAndPackages_ShouldMergeBySourceSkipWhatRunsAndSortByGravity()
        {
            var findings = SoftwareSheetRules.Findings(Read());

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Name), Is.EqualTo(new[] { "PHP", "openssl", "sudo", "nginx" }), "php7.4-fpm porte PHP, déjà là ; libssl1.1 avec openssl");
                Assert.That(findings[1].Fix?.Package, Is.EqualTo("openssl"));
                Assert.That(findings[1].Software, Is.Null);
                Assert.That(findings[0].Software?.Key, Is.EqualTo("php"));
            });
        }

        void Updates_WhenPackagesRead_ShouldSayUnreadUpToDateOrPending()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SoftwareSheetRules.Updates(null), Is.EqualTo(new PackageUpdates(PackageUpdateState.Unread, 0, 0)), "rien de lu");
                Assert.That(SoftwareSheetRules.Updates(new GuestPackagesStateDto()), Is.EqualTo(new PackageUpdates(PackageUpdateState.Unread, 0, 0)), "compte absent : non lu");
                Assert.That(SoftwareSheetRules.Updates(new GuestPackagesStateDto { Pending = 0 }), Is.EqualTo(new PackageUpdates(PackageUpdateState.UpToDate, 0, 0)));
                Assert.That(SoftwareSheetRules.Updates(new GuestPackagesStateDto { Pending = 9, PendingSecurity = 3 }), Is.EqualTo(new PackageUpdates(PackageUpdateState.Pending, 9, 3)));
            });
        }

        void NoFinding_WhenPackagesNotReadOrNotChecked_ShouldNotClaimNoKnownVulnerability() =>
            Assert.Multiple(() =>
            {
                Assert.That(SoftwareSheetRules.NoFinding(Read()), Is.EqualTo(NoFindingState.Checked));
                Assert.That(SoftwareSheetRules.NoFinding(Read() with { Packages = [] }), Is.EqualTo(NoFindingState.PackagesNotRead));
                Assert.That(SoftwareSheetRules.NoFinding(Read() with { Notice = "Système non pris en charge" }), Is.EqualTo(NoFindingState.PackagesNotChecked));
            });

        void VulnerableNames_WhenSeveralBinaryPackagesShareASource_ShouldCountLikeTheFindings() =>
            Assert.That(SoftwareSheetRules.VulnerableNames(Read()), Has.Count.EqualTo(SoftwareSheetRules.Findings(Read()).Count)
                .And.EquivalentTo(new[] { "PHP", "openssl", "sudo", "nginx" }), "libssl1.1 et openssl : une seule ligne, comme « Failles détectées »");

        void Apps_WhenSeveralRunning_ShouldNameTheFirstOnesWithoutTheSystem() =>
            Assert.That(SoftwareSheetRules.Apps(Read()), Is.EqualTo(new[] { "nginx 1.18.0", "PHP 7.4.3", "Redis 5.0.7", "WordPress 6.2.2" }));

        void Findings_WhenNothing_ShouldBeEmpty() =>
            Assert.That(SoftwareSheetRules.Findings(new GuestSoftwareDto()), Is.Empty);

        void FullOs_ShouldOnlyBeSaidWhenItBringsMoreThanTheTitle(string? title, string? full, string? expected) =>
            Assert.That(SoftwareSheetRules.FullOs(title, full), Is.EqualTo(expected));
    }
}
