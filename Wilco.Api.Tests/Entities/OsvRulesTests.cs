using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>OSV vulnerability database: ecosystem of a distribution, grouped queries, records, CVSS v3 score, severity, one row per CVE.</summary>
[TestFixture]
public sealed class OsvRulesTests
{
    // Real record from api.osv.dev (trimmed): Ubuntu vulnerability of a CVE, CVSS v3 vector and Ubuntu rating.
    private const string UbuntuRecord =
        """
        {"id":"UBUNTU-CVE-2022-37454","details":"The Keccak XKCP SHA-3 reference implementation before fdc6fef has an integer overflow and resultant buffer overflow that allows attackers to execute arbitrary code or eliminate expected cryptographic properties. This occurs in the sponge function interface.",
         "modified":"2026-10-21T23:00:14.898570Z","published":"2022-10-21T06:15:00Z","upstream":["CVE-2022-37454"],
         "severity":[{"type":"CVSS_V3","score":"CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H"},{"type":"Ubuntu","score":"medium"}],
         "affected":[{"package":{"ecosystem":"Ubuntu:20.04:LTS","name":"php7.4"}}]}
        """;

    // GHSA: database rating without a vector; ALSA: "Important:" at the start of the summary; USN: several upstream CVEs.
    private const string GhsaRecord =
        """{"id":"GHSA-2865-hh9g-w894","summary":"ASP.NET Core Denial of Service Vulnerability","aliases":["CVE-2024-38168"],"database_specific":{"severity":"MODERATE","github_reviewed":true}}""";

    private const string AlsaRecord = """{"id":"ALSA-2025:7619","summary":"Important: nginx security update","details":"nginx is a web server."}""";

    private const string UsnRecord =
        """{"id":"USN-5717-1","summary":"PHP vulnerabilities","details":"Several security issues were fixed in PHP.","upstream":["CVE-2022-31625","CVE-2022-31626","CVE-2022-37454"]}""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Ecosystem_WhenDistribution_ShouldGiveTheOsvEcosystem", Ecosystem_WhenDistribution_ShouldGiveTheOsvEcosystem),
            ("Cvss3_WhenFullVector_ShouldComputeTheBaseScore", Cvss3_WhenFullVector_ShouldComputeTheBaseScore),
            ("Merge_WhenQueryGiven_ShouldGiveTheFixLinksAndNoFixPerPackage", Merge_WhenQueryGiven_ShouldGiveTheFixLinksAndNoFixPerPackage),
            ("ParseVulnerability_WhenRealRecords_ShouldReadCveScoreRatingAndSummary", ParseVulnerability_WhenRealRecords_ShouldReadCveScoreRatingAndSummary),
            ("Merge_WhenNoticeGroupsCvesThatHaveTheirOwnRecord_ShouldKeepOneLinePerCve", Merge_WhenNoticeGroupsCvesThatHaveTheirOwnRecord_ShouldKeepOneLinePerCve),
            ("Queries_WhenRpmFamily_ShouldAskTheWayEachDatabaseNamesItsPackages", Queries_WhenRpmFamily_ShouldAskTheWayEachDatabaseNamesItsPackages),
            ("BatchRequest_WhenPageToken_ShouldAskForTheNextPage", BatchRequest_WhenPageToken_ShouldAskForTheNextPage),
            ("ParseBatch_WhenRealAnswer_ShouldKeepTheOrderAndTheNextPage", ParseBatch_WhenRealAnswer_ShouldKeepTheOrderAndTheNextPage),
            ("Queries_WhenDebianFamily_ShouldAskForTheSourcePackage", Queries_WhenDebianFamily_ShouldAskForTheSourcePackage),
            ("Severity_WhenScoreOrRating_ShouldPreferTheScoreAndTheThresholds", Severity_WhenScoreOrRating_ShouldPreferTheScoreAndTheThresholds),
            ("ParseVulnerability_WhenNoSummary_ShouldKeepTheWholeDetailsAndAShortPreview", ParseVulnerability_WhenNoSummary_ShouldKeepTheWholeDetailsAndAShortPreview),
            ("Links_WhenSiteAndQuery_ShouldPointToOsv", Links_WhenSiteAndQuery_ShouldPointToOsv),
            ("BatchRequest_WhenAlmaLinuxPackage_ShouldAskForTheBinaryNameWithItsEpoch", BatchRequest_WhenAlmaLinuxPackage_ShouldAskForTheBinaryNameWithItsEpoch),
            ("ParseVulnerability_WhenAffectedRanges_ShouldKeepEveryFixedVersionByPackage", ParseVulnerability_WhenAffectedRanges_ShouldKeepEveryFixedVersionByPackage),
            ("""FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion ("6.0.25", "6.0.32")""", () => FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion("6.0.25", "6.0.32")),
            ("""FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion ("8.0.1", "8.0.7")""", () => FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion("8.0.1", "8.0.7")),
            ("""FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion ("8.0.7", null)""", () => FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion("8.0.7", null)),
            ("FixedFor_WhenRedHatStream_ShouldMatchTheOtherStreamOfTheSameRelease", FixedFor_WhenRedHatStream_ShouldMatchTheOtherStreamOfTheSameRelease),
            ("""Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull ("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H")""", () => Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H")),
            ("""Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull ("CVSS:4.0/AV:N/AC:L/AT:N/PR:N/UI:N/VC:H/VI:H/VA:H/SC:N/SI:N/SA:N")""", () => Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull("CVSS:4.0/AV:N/AC:L/AT:N/PR:N/UI:N/VC:H/VI:H/VA:H/SC:N/SI:N/SA:N")),
            ("""Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull ("AV:N/AC:L/Au:N/C:P/I:P/A:P")""", () => Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull("AV:N/AC:L/Au:N/C:P/I:P/A:P")));

        void Ecosystem_WhenDistribution_ShouldGiveTheOsvEcosystem()
        {
            (string id, string version, string? expected)[] table =
            [
                ("ubuntu", "20.04", "Ubuntu:20.04:LTS"),
                ("ubuntu", "24.10", "Ubuntu:24.10"),
                ("debian", "12", "Debian:12"),
                ("almalinux", "9.6", "AlmaLinux:9"),
                ("rocky", "9.5", "Rocky Linux:9"),
                ("alpine", "3.19.4", "Alpine:v3.19"),
                ("rhel", "9.4", "Red Hat:enterprise_linux:9"),
                ("rhel", "7.9", "Red Hat:enterprise_linux:7"),
                ("rhel", "10.0", "Red Hat:enterprise_linux:10.0"),
                ("rhel", "6.10", null),
                ("opensuse-leap", "15.5", "openSUSE:Leap 15.5"),
                ("ol", "9.4", null),
                ("centos", "9", null),
                ("fedora", "41", null),
                ("sles", "15.5", null),
                ("debian", "", null),
                ("windows", "10.0.20348", null),
            ];
            var fautes = new List<string>();
            foreach (var (id, version, expected) in table)
                try { Ecosystem_WhenDistribution_ShouldGiveTheOsvEcosystemCas(id, version, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({id}, {version}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Cvss3_WhenFullVector_ShouldComputeTheBaseScore()
        {
            (string vector, double expected)[] table =
            [
                ("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H", 9.8),
                ("CVSS:3.1/AV:N/AC:L/PR:L/UI:N/S:U/C:H/I:H/A:H", 8.8),
                ("CVSS:3.1/AV:L/AC:L/PR:L/UI:N/S:U/C:H/I:H/A:H", 7.8),
                ("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:H", 7.5),
                ("CVSS:3.1/AV:N/AC:H/PR:N/UI:N/S:U/C:H/I:N/A:H", 7.4),
                ("CVSS:3.1/AV:N/AC:L/PR:N/UI:R/S:U/C:N/I:H/A:N", 6.5),
                ("CVSS:3.1/AV:N/AC:L/PR:N/UI:R/S:C/C:L/I:L/A:N", 6.1),
                ("CVSS:3.1/AV:N/AC:H/PR:N/UI:N/S:U/C:L/I:L/A:L", 5.6),
                ("CVSS:3.0/AV:N/AC:L/PR:N/UI:N/S:C/C:H/I:H/A:H", 10.0),
                ("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:N", 0.0),
            ];
            var fautes = new List<string>();
            foreach (var (vector, expected) in table)
                try { Cvss3_WhenFullVector_ShouldComputeTheBaseScoreCas(vector, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({vector}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Merge_WhenQueryGiven_ShouldGiveTheFixLinksAndNoFixPerPackage()
        {
            var vulnerability = OsvRules.ParseVulnerability(RangesRecord)!;

            var linux = OsvRules.Merge([vulnerability], SeverityThresholds.Default, new OsvQuery("NuGet", "Microsoft.NetCore.App.Runtime.linux-x64", "6.0.25"), "https://osv.dev").Single();
            var windows = OsvRules.Merge([vulnerability], SeverityThresholds.Default, new OsvQuery("NuGet", "Microsoft.NetCore.App.Runtime.win-x64", "6.0.25"), "https://osv.dev").Single();
            var old = OsvRules.Merge([vulnerability with { Fixes = null }], SeverityThresholds.Default, new OsvQuery("NuGet", "Microsoft.NetCore.App.Runtime.linux-x64", "6.0.25")).Single();

            Assert.Multiple(() =>
            {
                Assert.That((linux.Fixed, linux.NoFix), Is.EqualTo(("6.0.32", false)));
                Assert.That((windows.Fixed, windows.NoFix), Is.EqualTo(((string?)null, true)), "lue, sans version corrigée : pas encore de correctif");
                Assert.That((old.Fixed, old.NoFix), Is.EqualTo(((string?)null, false)), "fiche lue avant qu'on garde les versions : inconnu");
                Assert.That(linux.Links.Select(l => l.Url), Is.EqualTo(new[]
                {
                    "https://osv.dev/vulnerability/GHSA-447r-wph3-92pm", "https://nvd.nist.gov/vuln/detail/CVE-2024-38095", "https://github.com/advisories/GHSA-447r-wph3-92pm"
                }));
                Assert.That(old.Links, Is.Empty, "sans site d'OSV");
            });
        }

        void ParseVulnerability_WhenRealRecords_ShouldReadCveScoreRatingAndSummary()
        {
            var ubuntu = OsvRules.ParseVulnerability(UbuntuRecord)!;
            var ghsa = OsvRules.ParseVulnerability(GhsaRecord)!;
            var alsa = OsvRules.ParseVulnerability(AlsaRecord)!;
            var usn = OsvRules.ParseVulnerability(UsnRecord)!;

            Assert.Multiple(() =>
            {
                Assert.That((ubuntu.Cve, ubuntu.Score, ubuntu.Rating), Is.EqualTo(("CVE-2022-37454", (double?)9.8, VulnerabilitySeverity.Medium)));
                Assert.That(ubuntu.Summary, Does.StartWith("The Keccak XKCP SHA-3"), "première phrase des détails");
                Assert.That(ubuntu.Summary, Has.Length.LessThanOrEqualTo(160));
                Assert.That((ghsa.Cve, ghsa.Score, ghsa.Rating, ghsa.Shown), Is.EqualTo(("CVE-2024-38168", (double?)null, VulnerabilitySeverity.Medium, "CVE-2024-38168")));
                Assert.That((alsa.Cve, alsa.Rating, alsa.Shown), Is.EqualTo(((string?)null, VulnerabilitySeverity.High, "ALSA-2025:7619")));
                Assert.That(usn.Cve, Is.Null, "plusieurs CVE : aucun n'est le sien");
                Assert.That(usn.Upstream, Has.Count.EqualTo(3));
            });
        }

        void Merge_WhenNoticeGroupsCvesThatHaveTheirOwnRecord_ShouldKeepOneLinePerCve()
        {
            var records = new[]
            {
                OsvRules.ParseVulnerability(UbuntuRecord)!, OsvRules.ParseVulnerability(UsnRecord)!,
                new OsvVulnerability("UBUNTU-CVE-2022-31625", "CVE-2022-31625", 9.8, VulnerabilitySeverity.Medium, "", ["CVE-2022-31625"]),
                new OsvVulnerability("UBUNTU-CVE-2024-2756", "CVE-2024-2756", 6.5, VulnerabilitySeverity.Medium, "", ["CVE-2024-2756"])
            };

            var merged = OsvRules.Merge(records, SeverityThresholds.Default);

            Assert.Multiple(() =>
            {
                Assert.That(merged.Select(v => v.Id), Is.EqualTo(new[] { "CVE-2022-31625", "CVE-2022-37454", "CVE-2024-2756", "USN-5717-1" }),
                    "l'USN reste : CVE-2022-31626 n'a pas sa fiche ; du plus grave au moins grave");
                Assert.That(merged[0].OsvId, Is.EqualTo("UBUNTU-CVE-2022-31625"));
                Assert.That(merged[3].Severity, Is.EqualTo(VulnerabilitySeverity.Unknown), "sans note : en dernier");
            });
        }

        // Checked on api.osv.dev on 22/10/2026: AlmaLinux and Red Hat name each package (python3-libs: 26 vulnerabilities, python3.9: none);
        // Rocky only names the .src.rpm (openssl-libs: none, openssl: 12); Red Hat 9 answers per repository (BaseOS, AppStream), not without it.
        void Queries_WhenRpmFamily_ShouldAskTheWayEachDatabaseNamesItsPackages()
        {
            var libs = new InstalledPackage("python3-libs", "3.9.25-7.el9_8.3", "python3.9", "3.9.25-7.el9_8.3");

            Assert.Multiple(() =>
            {
                Assert.That(OsvRules.Queries("AlmaLinux:9", libs), Is.EqualTo(new[] { new OsvQuery("AlmaLinux:9", "python3-libs", "3.9.25-7.el9_8.3") }));
                Assert.That(OsvRules.Queries("Rocky Linux:9", libs), Is.EqualTo(new[] { new OsvQuery("Rocky Linux:9", "python3.9", "3.9.25-7.el9_8.3") }));
                Assert.That(OsvRules.Queries("openSUSE:Leap 15.5", new InstalledPackage("libopenssl1_1", "1.1.1l-150500.17.3.1", "openssl-1_1", "1.1.1l-150500.17.3.1")),
                    Is.EqualTo(new[] { new OsvQuery("openSUSE:Leap 15.5", "openssl-1_1", "1.1.1l-150500.17.3.1") }));
                Assert.That(OsvRules.Queries("Red Hat:enterprise_linux:9", libs).Select(q => q.Ecosystem),
                    Is.EqualTo(new[] { "Red Hat:enterprise_linux:9::baseos", "Red Hat:enterprise_linux:9::appstream" }));
                Assert.That(OsvRules.Queries("Red Hat:enterprise_linux:7", libs).Single().Ecosystem, Is.EqualTo("Red Hat:enterprise_linux:7::server"));
                Assert.That(OsvRules.Queries("Red Hat:enterprise_linux:10.0", libs).Single().Ecosystem, Is.EqualTo("Red Hat:enterprise_linux:10.0"));
            });
        }

        void BatchRequest_WhenPageToken_ShouldAskForTheNextPage()
        {
            using var json = System.Text.Json.JsonDocument.Parse(
                OsvRules.BatchRequest([new OsvQuery("Debian:12", "nginx", "1.22.1-9+deb12u2"), new OsvQuery("Debian:12", "curl", "7.88.1")], [null, "abc"]));
            var queries = json.RootElement.GetProperty("queries");

            Assert.Multiple(() =>
            {
                Assert.That(queries.GetArrayLength(), Is.EqualTo(2));
                Assert.That(queries[0].GetProperty("package").GetProperty("ecosystem").GetString(), Is.EqualTo("Debian:12"));
                Assert.That(queries[0].GetProperty("version").GetString(), Is.EqualTo("1.22.1-9+deb12u2"));
                Assert.That(queries[0].TryGetProperty("page_token", out _), Is.False);
                Assert.That(queries[1].GetProperty("page_token").GetString(), Is.EqualTo("abc"));
            });
        }

        void ParseBatch_WhenRealAnswer_ShouldKeepTheOrderAndTheNextPage()
        {
            var results = OsvRules.ParseBatch(
                """{"results":[{"vulns":[{"id":"DEBIAN-CVE-2023-44487","modified":"2026-10-21T23:00:14Z"},{"id":"DEBIAN-CVE-2025-53859","modified":"2026-09-01T00:00:00Z"}],"next_page_token":"tok"},{}]}""");

            Assert.Multiple(() =>
            {
                Assert.That(results, Has.Count.EqualTo(2));
                Assert.That(results[0].Vulns.Select(v => v.Id), Is.EqualTo(new[] { "DEBIAN-CVE-2023-44487", "DEBIAN-CVE-2025-53859" }));
                Assert.That(results[0].NextPage, Is.EqualTo("tok"));
                Assert.That(results[1].Vulns, Is.Empty, "aucune faille : objet vide");
            });
        }

        void Queries_WhenDebianFamily_ShouldAskForTheSourcePackage()
        {
            var package = new InstalledPackage("libssl1.1", "1.1.1f-1ubuntu2.20", "openssl", "1.1.1f-1ubuntu2.20");

            Assert.Multiple(() =>
            {
                Assert.That(OsvRules.Queries("Ubuntu:20.04:LTS", package), Is.EqualTo(new[] { new OsvQuery("Ubuntu:20.04:LTS", "openssl", "1.1.1f-1ubuntu2.20") }));
                Assert.That(OsvRules.Queries("Alpine:v3.22", new InstalledPackage("libcrypto3", "3.5.9-r0", "openssl", "3.5.9-r0")),
                    Is.EqualTo(new[] { new OsvQuery("Alpine:v3.22", "openssl", "3.5.9-r0") }), "Alpine : l'origine du paquet");
                Assert.That(OsvRules.Queries(null, package), Is.Empty);
            });
        }

        void Severity_WhenScoreOrRating_ShouldPreferTheScoreAndTheThresholds()
        {
            var ubuntu = OsvRules.ParseVulnerability(UbuntuRecord)!;
            var ghsa = OsvRules.ParseVulnerability(GhsaRecord)!;

            Assert.Multiple(() =>
            {
                Assert.That(OsvRules.Severity(ubuntu, SeverityThresholds.Default), Is.EqualTo(VulnerabilitySeverity.Critical), "9,8 l'emporte sur « medium »");
                Assert.That(OsvRules.Severity(ubuntu, new SeverityThresholds(9.9, 9.5, 4)), Is.EqualTo(VulnerabilitySeverity.High), "seuils des Paramètres");
                Assert.That(OsvRules.Severity(ghsa, SeverityThresholds.Default), Is.EqualTo(VulnerabilitySeverity.Medium), "sans score : la note de la base");
            });
        }

        void ParseVulnerability_WhenNoSummary_ShouldKeepTheWholeDetailsAndAShortPreview()
        {
            var vulnerability = OsvRules.ParseVulnerability(UbuntuRecord)!;

            Assert.Multiple(() =>
            {
                Assert.That(vulnerability.Details, Does.EndWith("This occurs in the sponge function interface."), "résumé entier, pour le détail");
                Assert.That(vulnerability.Summary.Length, Is.LessThanOrEqualTo(160), "aperçu de la ligne fermée");
                Assert.That(vulnerability.Fixes, Is.Empty, "paquet touché, sans plage : aucune version corrigée");
            });
        }

        void Links_WhenSiteAndQuery_ShouldPointToOsv()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OsvRules.SearchLink("https://osv.dev/", new OsvQuery("Ubuntu:20.04:LTS", "php7.4", "7.4.3")), Is.EqualTo("https://osv.dev/list?ecosystem=Ubuntu&q=php7.4"));
                Assert.That(OsvRules.VulnerabilityLink("https://osv.dev", "ALSA-2025:7619"), Is.EqualTo("https://osv.dev/vulnerability/ALSA-2025%3A7619"));
            });
        }

        void BatchRequest_WhenAlmaLinuxPackage_ShouldAskForTheBinaryNameWithItsEpoch()
        {
            // Real row from an AlmaLinux 9.0 (original openssl); this body, sent as is to api.osv.dev on 22/10/2026, returns 16 vulnerabilities (ALSA-2022:7288…).
            var read = SoftwareProbeParser.Parse("os=almalinux|9.0|AlmaLinux 9.0 (Emerald Puma)\npkgs=rpm\npkg=openssl-libs|1:3.0.1-41.el9_0|openssl-3.0.1-41.el9_0.src.rpm|\n")!;
            var queries = OsvRules.Queries(OsvRules.Ecosystem(read.Os), read.Packages.Single());

            Assert.That(OsvRules.BatchRequest(queries),
                Is.EqualTo("""{"queries":[{"package":{"name":"openssl-libs","ecosystem":"AlmaLinux:9"},"version":"1:3.0.1-41.el9_0"}]}"""));
        }

        void ParseVulnerability_WhenAffectedRanges_ShouldKeepEveryFixedVersionByPackage()
        {
            var vulnerability = OsvRules.ParseVulnerability(RangesRecord)!;

            Assert.That(vulnerability.Fixes, Is.EqualTo(new[]
            {
                new OsvFix("NuGet", "Microsoft.NetCore.App.Runtime.linux-x64", "6.0.32"), new OsvFix("NuGet", "Microsoft.NetCore.App.Runtime.linux-x64", "8.0.7")
            }));
        }

        void FixedFor_WhenSeveralBranches_ShouldGiveTheFirstFixAboveTheInstalledVersion(string installed, string? expected)
        {
            var fixes = OsvRules.ParseVulnerability(RangesRecord)!.Fixes!;

            Assert.That(OsvRules.FixedFor(fixes, new OsvQuery("NuGet", "Microsoft.NetCore.App.Runtime.linux-x64", installed)), Is.EqualTo(expected));
        }

        void FixedFor_WhenRedHatStream_ShouldMatchTheOtherStreamOfTheSameRelease()
        {
            OsvFix[] fixes = [new("Red Hat:enterprise_linux:9::appstream", "nginx", "2:1.20.1-22.el9_6.4"), new("Red Hat:enterprise_linux:8::appstream", "nginx", "1:1.14.1-9.el8")];

            Assert.That(OsvRules.FixedFor(fixes, new OsvQuery("Red Hat:enterprise_linux:9::baseos", "nginx", "2:1.20.1-22.el9_6.3")), Is.EqualTo("2:1.20.1-22.el9_6.4"));
        }

        void Cvss3_WhenIncompleteOrOtherVersion_ShouldReturnNull(string vector) =>
            Assert.That(OsvRules.Cvss3(vector), Is.Null);
    }

    private static void Cvss3_WhenFullVector_ShouldComputeTheBaseScoreCas(string vector, double expected) =>
        Assert.That(OsvRules.Cvss3(vector), Is.EqualTo(expected));

    private static void Ecosystem_WhenDistribution_ShouldGiveTheOsvEcosystemCas(string id, string version, string? expected) =>
        Assert.That(OsvRules.Ecosystem(new GuestOsRelease(id, version, "")), Is.EqualTo(expected));

    // .NET record (GHSA): one range per branch (6.0, 8.0), as on OSV; a range without "fixed": no fix yet.
    private const string RangesRecord =
        """
        {"id":"GHSA-447r-wph3-92pm","summary":".NET Denial of Service Vulnerability","details":"A denial of service vulnerability exists in .NET 6.0 and .NET 8.0.","aliases":["CVE-2024-38095"],
         "affected":[{"package":{"ecosystem":"NuGet","name":"Microsoft.NetCore.App.Runtime.linux-x64"},
           "ranges":[{"type":"ECOSYSTEM","events":[{"introduced":"6.0.0"},{"fixed":"6.0.32"}]},{"type":"ECOSYSTEM","events":[{"introduced":"8.0.0"},{"fixed":"8.0.7"}]}]},
          {"package":{"ecosystem":"NuGet","name":"Microsoft.NetCore.App.Runtime.win-x64"},"ranges":[{"type":"ECOSYSTEM","events":[{"introduced":"0"}]}]}]}
        """;
}
