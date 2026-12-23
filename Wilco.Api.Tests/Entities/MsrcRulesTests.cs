using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Windows vulnerabilities (MSRC database) on real responses from api.msrc.microsoft.com (22/10/2026, reduced, embedded by the fake MSRC):
///     list of documents, October 2026 document, product of a VM, missing KBs (cumulative, superseded KBs), rendering in a VM's reading.
/// </summary>
[TestFixture]
public sealed class MsrcRulesTests
{
    private static readonly MsrcDocument _October = Parse("cvrf-2026-Oct");

    private static MsrcDocument Parse(string name)
    {
        using var document = JsonDocument.Parse(FakeMsrcApi.Sample(name));
        return MsrcRules.ParseDocument(document.RootElement);
    }

    private static WindowsBuild Server2022(int ubr, string installation = "Server") =>
        new(20348, ubr, "21H2", installation, "ServerStandard", "Windows Server 2022 Standard", "AMD64");

    private static HashSet<string> Kbs(params string[] kbs) => new(kbs, StringComparer.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ParseDocument_WhenRealOctober2026_ShouldKeepWindowsProductsAndKbFixes", ParseDocument_WhenRealOctober2026_ShouldKeepWindowsProductsAndKbFixes),
            ("Apply_WhenBuildNotReadOrProductUnknown_ShouldSayWhyAndKeepTheRead", Apply_WhenBuildNotReadOrProductUnknown_ShouldSayWhyAndKeepTheRead),
            ("Missing_WhenSeptemberCumulative_ShouldListOctoberCvesFixedByKb5126655", Missing_WhenSeptemberCumulative_ShouldListOctoberCvesFixedByKb5126655),
            ("Fix_WhenWindowsVulnerabilities_ShouldNameTheKbsToInstallAndCountWhatTheyFix", Fix_WhenWindowsVulnerabilities_ShouldNameTheKbsToInstallAndCountWhatTheyFix),
            ("Apply_WhenWindowsVmMissesTheCumulative_ShouldShowBuildFailuresAndKbToInstall", Apply_WhenWindowsVmMissesTheCumulative_ShouldShowBuildFailuresAndKbToInstall),
            ("Missing_WhenOldBuildWithoutKb_ShouldListEveryCveAndTheNewestKb", Missing_WhenOldBuildWithoutKb_ShouldListEveryCveAndTheNewestKb),
            ("WindowsProbe_WhenVersion24_ShouldReadTheBuildAndHotFixesOnly", WindowsProbe_WhenVersion24_ShouldReadTheBuildAndHotFixesOnly),
            ("Serialize_WhenDocumentKept_ShouldReadBackTheSameFixes", Serialize_WhenDocumentKept_ShouldReadBackTheSameFixes),
            ("AdvisedKb_WhenTheNewestKbIsReplacedByAnotherMissingOne_ShouldNameTheOneTheFixInstalls", AdvisedKb_WhenTheNewestKbIsReplacedByAnotherMissingOne_ShouldNameTheOneTheFixInstalls),
            ("Covers_WhenBuildBeforeOrAtTheMonthCumulative_ShouldSayWhetherOlderMonthsAreNeeded", Covers_WhenBuildBeforeOrAtTheMonthCumulative_ShouldSayWhetherOlderMonthsAreNeeded),
            ("ParseUpdates_WhenRealList_ShouldKeepSecurityDocumentsNewestFirst", ParseUpdates_WhenRealList_ShouldKeepSecurityDocumentsNewestFirst),
            ("Missing_WhenCumulativeInstalledBeforeRestart_ShouldCoverTheKbsItReplaces", Missing_WhenCumulativeInstalledBeforeRestart_ShouldCoverTheKbsItReplaces),
            ("""ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation ("20348|2700|21H2|Server Core|ServerDatacenter|Windows Server 2022 Datacenter|AMD64", 20348, 2700, "Server Core")""", () => ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation("20348|2700|21H2|Server Core|ServerDatacenter|Windows Server 2022 Datacenter|AMD64", 20348, 2700, "Server Core")),
            ("""ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation ("9600|23398||Server|ServerStandard|Windows Server 2012 R2 Standard|AMD64", 9600, 23398, "Server")""", () => ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation("9600|23398||Server|ServerStandard|Windows Server 2012 R2 Standard|AMD64", 9600, 23398, "Server")),
            ("""ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation ("26100|4061", 26100, 4061, "")""", () => ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation("26100|4061", 26100, 4061, "")),
            ("Apply_WhenEndOfLife_ShouldKeepTheUpgradeAdvice", Apply_WhenEndOfLife_ShouldKeepTheUpgradeAdvice),
            ("Apply_WhenLinuxVm_ShouldChangeNothing", Apply_WhenLinuxVm_ShouldChangeNothing),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows Server 2022 Standard", 20348, "21H2", "Server", "AMD64", "Windows Server 2022")""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows Server 2022 Standard", 20348, "21H2", "Server", "AMD64", "Windows Server 2022")),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows Server 2022 Datacenter", 20348, "21H2", "Server Core", "AMD64", "Windows Server 2022 (Server Core installation)")""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows Server 2022 Datacenter", 20348, "21H2", "Server Core", "AMD64", "Windows Server 2022 (Server Core installation)")),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows Server 2012 R2 Standard", 9600, "", "Server", "AMD64", "Windows Server 2012 R2")""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows Server 2012 R2 Standard", 9600, "", "Server", "AMD64", "Windows Server 2012 R2")),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows 11 Pro", 26100, "24H2", "Client", "AMD64", "Windows 11 Version 24H2 for x64-based Systems")""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows 11 Pro", 26100, "24H2", "Client", "AMD64", "Windows 11 Version 24H2 for x64-based Systems")),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows 10 Pro", 19045, "22H2", "Client", "x86", "Windows 10 Version 22H2 for 32-bit Systems")""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows 10 Pro", 19045, "22H2", "Client", "x86", "Windows 10 Version 22H2 for 32-bit Systems")),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows Server Datacenter", 25398, "23H2", "Server Core", "AMD64", null)""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows Server Datacenter", 25398, "23H2", "Server Core", "AMD64", null)),
            ("""ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct ("Microsoft Windows 8.1 Pro", 9600, "", "Client", "AMD64", null)""", () => ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct("Microsoft Windows 8.1 Pro", 9600, "", "Client", "AMD64", null)),
            ("""ParseBuild_WhenUnreadable_ShouldReturnNull ("")""", () => ParseBuild_WhenUnreadable_ShouldReturnNull("")),
            ("""ParseBuild_WhenUnreadable_ShouldReturnNull ("|2700")""", () => ParseBuild_WhenUnreadable_ShouldReturnNull("|2700")),
            ("""ParseBuild_WhenUnreadable_ShouldReturnNull ("abc|1")""", () => ParseBuild_WhenUnreadable_ShouldReturnNull("abc|1")),
            ("""HotFix_WhenGetHotFixId_ShouldNormalizeKbs ("KB5041160", "KB5041160")""", () => HotFix_WhenGetHotFixId_ShouldNormalizeKbs("KB5041160", "KB5041160")),
            ("""HotFix_WhenGetHotFixId_ShouldNormalizeKbs ("kb5041160", "KB5041160")""", () => HotFix_WhenGetHotFixId_ShouldNormalizeKbs("kb5041160", "KB5041160")),
            ("""HotFix_WhenGetHotFixId_ShouldNormalizeKbs ("5126655", "KB5126655")""", () => HotFix_WhenGetHotFixId_ShouldNormalizeKbs("5126655", "KB5126655")),
            ("""HotFix_WhenGetHotFixId_ShouldNormalizeKbs ("File 1", null)""", () => HotFix_WhenGetHotFixId_ShouldNormalizeKbs("File 1", null)),
            ("""HotFix_WhenGetHotFixId_ShouldNormalizeKbs ("Q123456x", null)""", () => HotFix_WhenGetHotFixId_ShouldNormalizeKbs("Q123456x", null)),
            ("Missing_WhenOctoberBuild_ShouldFindNothing", Missing_WhenOctoberBuild_ShouldFindNothing),
            ("Missing_WhenProductAbsent_ShouldReturnNull", Missing_WhenProductAbsent_ShouldReturnNull));

        void ParseDocument_WhenRealOctober2026_ShouldKeepWindowsProductsAndKbFixes()
        {
            var critical = _October.Cves.Single(c => c.Cve == "CVE-2026-100202");
            var fix = critical.Fixes.Single(f => f.Products.Contains("11923"));

            Assert.Multiple(() =>
            {
                Assert.That(_October.Id, Is.EqualTo("2026-Oct"));
                Assert.That(_October.Released, Is.EqualTo(new DateTimeOffset(2026, 10, 13, 7, 0, 0, TimeSpan.Zero)));
                Assert.That(_October.Products.Keys, Is.EquivalentTo(new[] { "11923", "11924", "10483" }), ".NET Framework (CPE « a: ») écarté");
                Assert.That(_October.Cves.Select(c => c.Cve), Does.Not.Contain("ADV260001").And.Not.Contain("CVE-2026-102869"), "avis et .NET seul écartés");
                Assert.That(critical.Title, Is.EqualTo("Demo: message queue, remote code execution"));
                Assert.That((fix.Kb, fix.FixedBuild, fix.Supersedes.Single()), Is.EqualTo(("KB5126655", "10.0.20348.5761", "KB5122882")));
                Assert.That((critical.Severity["11923"], critical.Score["11923"]), Is.EqualTo(("Critical", 9.8)));
                Assert.That(critical.Fixes.Single(f => f.Products.Contains("10483")).Kb, Is.EqualTo("KB5126836"), "2012 R2 : son propre cumulatif");
            });
        }

        void Apply_WhenBuildNotReadOrProductUnknown_ShouldSayWhyAndKeepTheRead()
        {
            var old = MsrcRules.Apply(Windows(), Read(null), [_October]);
            var unknown = MsrcRules.Apply(Windows(), Read(new WindowsBuild(25398, 1, "23H2", "Server Core", "", "Windows Server Datacenter", "AMD64")) with
            {
                Os = new GuestOsRelease("windows", "10.0.25398", "Microsoft Windows Server Datacenter")
            }, [_October]);
            var never = MsrcRules.Apply(Windows(), Read(Server2022(5622)), []);

            Assert.Multiple(() =>
            {
                Assert.That(old.Notice, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Software_WindowsNotRead, MsrcRules.Since)));
                Assert.That(old.Software[0].Version, Is.EqualTo("2022"));
                Assert.That(unknown.Notice, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Software_WindowsUnsupported, "Microsoft Windows Server Datacenter")));
                Assert.That((never.Software[0].Version, never.Software[0].Count, never.Notice), Is.EqualTo(("2022 (build 20348.5622)", 0, (string?)null)), "MSRC jamais lue");
            });
        }

        void Missing_WhenSeptemberCumulative_ShouldListOctoberCvesFixedByKb5126655()
        {
            var result = MsrcRules.Missing("Windows Server 2022", Server2022(5622), Kbs("KB5122882", "KB5012170"), [_October])!;
            var first = result.Vulnerabilities[0];

            Assert.Multiple(() =>
            {
                Assert.That(result.Vulnerabilities.Select(v => v.Id), Is.EquivalentTo(new[] { "CVE-2026-100201", "CVE-2026-100202", "CVE-2026-100215" }));
                Assert.That(result.LatestKb, Is.EqualTo("KB5126655"));
                Assert.That((first.Id, first.Severity, first.Score, first.FixedBy), Is.EqualTo(("CVE-2026-100202", VulnerabilitySeverity.Critical, (double?)9.8, "KB5126655")));
                Assert.That(first.Link, Is.EqualTo("https://msrc.microsoft.com/update-guide/vulnerability/CVE-2026-100202"));
                Assert.That(result.Vulnerabilities.Single(v => v.Id == "CVE-2026-100201").Severity, Is.EqualTo(VulnerabilitySeverity.High), "Important : haute");
            });
        }

        void Fix_WhenWindowsVulnerabilities_ShouldNameTheKbsToInstallAndCountWhatTheyFix()
        {
            var result = MsrcRules.Missing("Windows Server 2022", Server2022(5622), Kbs("KB5122882", "KB5012170"), [_October])!;

            var fix = MsrcRules.Fix(result.Vulnerabilities, result.Kbs, "Windows Server 2022");

            Assert.Multiple(() =>
            {
                Assert.That(fix.Windows, Is.True);
                Assert.That((fix.Package, fix.Packages), Is.EqualTo(("KB5126655", (IReadOnlyList<string>)["KB5126655"])).Using<(string?, IReadOnlyList<string>)>((a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2)));
                Assert.That((fix.Fixed, fix.Total), Is.EqualTo((3, 3)));
                Assert.That(MsrcRules.Fix(result.Vulnerabilities, [], null).Packages, Is.EqualTo(new[] { "KB5126655" }), "sans liste : les KB des failles");
            });
        }

        void Apply_WhenWindowsVmMissesTheCumulative_ShouldShowBuildFailuresAndKbToInstall()
        {
            var dto = MsrcRules.Apply(Windows(), Read(Server2022(5622), "KB5122882"), [_October]);
            var system = dto.Software[0];

            Assert.Multiple(() =>
            {
                Assert.That($"{system.Name} {system.Version}", Is.EqualTo("Windows Server 2022 (build 20348.5622)"));
                Assert.That((system.Count, system.Severity, system.Risk), Is.EqualTo((3, VulnerabilitySeverity.Critical, SoftwareRisk.Critical)));
                Assert.That(system.Advice, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Software_AdviceInstallKb, "KB5126655")));
                Assert.That((dto.Risk, dto.AtRisk, dto.Notice), Is.EqualTo((SoftwareRisk.Critical, 1, (string?)null)));
            });
        }

        void Missing_WhenOldBuildWithoutKb_ShouldListEveryCveAndTheNewestKb()
        {
            var result = MsrcRules.Missing("Windows Server 2022 (Server Core installation)", Server2022(5000, "Server Core"), Kbs(), [_October])!;

            Assert.Multiple(() =>
            {
                Assert.That(result.Vulnerabilities.Select(v => v.FixedBy).Distinct(), Is.EquivalentTo(new[] { "KB5126655", "KB5122882", "KB5099540" }));
                Assert.That(result.LatestKb, Is.EqualTo("KB5126655"), "le cumulatif le plus récent");
                Assert.That(result.Vulnerabilities.Select(v => v.Severity), Is.Ordered.Descending);
                Assert.That(result.Kbs, Is.EqualTo(new[] { "KB5126655", "KB5099540" }), "KB5122882, remplacée par KB5126655, n'est pas à installer");
            });
        }

        void WindowsProbe_WhenVersion24_ShouldReadTheBuildAndHotFixesOnly()
        {
            var powershell = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(NodeSshRules.WindowsProbeEncoded()));

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(MsrcRules.Since), "build et KB, reçus par self-update");
                Assert.That(powershell, Does.Contain("'winver='+$c.CurrentBuild+'|'+$c.UBR").And.Contain("Get-HotFix").And.Contain("'kb='+$_.HotFixID"));
                Assert.That(powershell, Does.Not.Contain("Install-").And.Not.Contain("Set-"), "lecture seule");
            });
        }

        void Serialize_WhenDocumentKept_ShouldReadBackTheSameFixes()
        {
            var back = MsrcRules.Deserialize(MsrcRules.Serialize(_October))!;

            Assert.Multiple(() =>
            {
                Assert.That(back.Cves.Select(c => c.Cve), Is.EqualTo(_October.Cves.Select(c => c.Cve)));
                Assert.That(back.Cves.SelectMany(c => c.Fixes).Select(f => (f.Kb, f.FixedBuild)), Is.EqualTo(_October.Cves.SelectMany(c => c.Fixes).Select(f => (f.Kb, f.FixedBuild))));
                Assert.That(MsrcRules.Deserialize("{"), Is.Null);
            });
        }

        void AdvisedKb_WhenTheNewestKbIsReplacedByAnotherMissingOne_ShouldNameTheOneTheFixInstalls()
        {
            var result = new MsrcResult("Windows Server 2025", [], "KB5087539") { Kbs = ["KB5082063"] };

            Assert.Multiple(() =>
            {
                Assert.That(MsrcRules.AdvisedKb(result), Is.EqualTo("KB5082063"), "Que faire et la fenêtre de « Résoudre » disent la même KB");
                Assert.That(MsrcRules.AdvisedKb(result with { Kbs = [] }), Is.EqualTo("KB5087539"), "sans liste : la plus récente");
            });
        }

        void Covers_WhenBuildBeforeOrAtTheMonthCumulative_ShouldSayWhetherOlderMonthsAreNeeded() =>
            Assert.Multiple(() =>
            {
                Assert.That(MsrcRules.Covers(_October, "Windows Server 2022", Server2022(5622)), Is.False, "cumulatif d'octobre manquant");
                Assert.That(MsrcRules.Covers(_October, "Windows Server 2022", Server2022(5761)), Is.True, "les mois précédents sont couverts");
                Assert.That(MsrcRules.Covers(_October, "Windows Server 2019", Server2022(5761)), Is.Null, "produit absent du document");
            });

        void ParseUpdates_WhenRealList_ShouldKeepSecurityDocumentsNewestFirst()
        {
            var updates = MsrcRules.ParseUpdates(FakeMsrcApi.Sample("updates"));

            Assert.That(updates, Is.EqualTo(new[] { new MsrcUpdate("2026-Oct", new DateTimeOffset(2026, 10, 13, 7, 0, 0, TimeSpan.Zero), "2026-10-22T01:13:42Z") }),
                "notes de Mariner écartées");
        }

        void Missing_WhenCumulativeInstalledBeforeRestart_ShouldCoverTheKbsItReplaces()
        {
            // Build still from June (5386, restart expected) but KB5126655 installed: it covers October and September (it supersedes KB5122882).
            var result = MsrcRules.Missing("Windows Server 2022", Server2022(5386), Kbs("KB5126655"), [_October])!;

            Assert.That(result.Vulnerabilities, Is.Empty);
        }

        void ParseBuild_WhenWinverLine_ShouldReadBuildUbrAndInstallation(string line, int build, int ubr, string installation)
        {
            var read = MsrcRules.ParseBuild(line)!;
            Assert.That((read.Build, read.Ubr, read.Installation), Is.EqualTo((build, ubr, installation)));
        }

        void Apply_WhenEndOfLife_ShouldKeepTheUpgradeAdvice()
        {
            var dto = MsrcRules.Apply(Windows(support: SupportState.EndOfLife, advice: "Passer à Windows Server 2025"), Read(Server2022(5622)), [_October]);

            Assert.That((dto.Software[0].Advice, dto.Software[0].Risk), Is.EqualTo(("Passer à Windows Server 2025", SoftwareRisk.Critical)));
        }

        void Apply_WhenLinuxVm_ShouldChangeNothing()
        {
            var dto = new GuestSoftwareDto { Software = [new SoftwareDto { Key = "ubuntu", Category = SoftwareCategory.System, Name = "Ubuntu", Version = "24.04" }] };

            Assert.That(MsrcRules.Apply(dto, GuestSoftwareRead.Empty with { Os = new GuestOsRelease("ubuntu", "24.04", "Ubuntu 24.04.3 LTS") }, [_October]), Is.SameAs(dto));
        }

        void ProductName_WhenCaptionAndBuild_ShouldGiveTheMsrcProduct(string caption, int build, string version, string installation, string arch, string? expected) =>
            Assert.That(MsrcRules.ProductName(new GuestOsRelease("windows", "10.0", caption), new WindowsBuild(build, 1, version, installation, "", caption, arch)),
                Is.EqualTo(expected));

        void ParseBuild_WhenUnreadable_ShouldReturnNull(string line) =>
            Assert.That(MsrcRules.ParseBuild(line), Is.Null);

        void HotFix_WhenGetHotFixId_ShouldNormalizeKbs(string id, string? expected) =>
            Assert.That(MsrcRules.HotFix(id), Is.EqualTo(expected));

        void Missing_WhenOctoberBuild_ShouldFindNothing() =>
            Assert.That(MsrcRules.Missing("Windows Server 2022", Server2022(5761), Kbs(), [_October])!.Vulnerabilities, Is.Empty);

        void Missing_WhenProductAbsent_ShouldReturnNull() =>
            Assert.That(MsrcRules.Missing("Windows Server 2019", Server2022(1), Kbs(), [_October]), Is.Null);
    }

    private static GuestSoftwareDto Windows(string version = "2022", SupportState support = SupportState.Supported, string? advice = null) => new()
    {
        Software =
        [
            new SoftwareDto { Key = "windows-server", Category = SoftwareCategory.System, Name = "Windows Server", Version = version, Support = new SupportDto { State = support }, Advice = advice },
            new SoftwareDto { Key = "iis", Category = SoftwareCategory.WebServer, Name = "IIS", Version = "10.0" }
        ]
    };

    private static GuestSoftwareRead Read(WindowsBuild? build, params string[] kbs) =>
        GuestSoftwareRead.Empty with
        {
            Os = new GuestOsRelease("windows", "10.0.20348", "Microsoft Windows Server 2022 Standard"), Manager = "windows", Windows = build, HotFixes = Kbs(kbs)
        };
}
