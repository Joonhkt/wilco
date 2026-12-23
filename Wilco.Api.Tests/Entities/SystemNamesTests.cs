using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Vulnerabilities report: one group per operating system, not per build; the build in the VM row.</summary>
[TestFixture]
public sealed class SystemNamesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Name_WhenSystemAndVersion_ShouldDropTheBuildAndKeepItForTheVmLine", Name_WhenSystemAndVersion_ShouldDropTheBuildAndKeepItForTheVmLine),
            ("Report_WhenTwoBuildsOfTheSameSystem_ShouldMakeOneRowWithEachBuildOnItsVm", Report_WhenTwoBuildsOfTheSameSystem_ShouldMakeOneRowWithEachBuildOnItsVm));

        void Name_WhenSystemAndVersion_ShouldDropTheBuildAndKeepItForTheVmLine()
        {
            (string name, string version, string group, string? build)[] table =
            [
                ("Windows Server", "2022 (build 20348.2700)", "Windows Server 2022", "build 20348.2700"),
                ("Windows Server", "2012 R2 (build 9600.23398)", "Windows Server 2012 R2", "build 9600.23398"),
                ("Debian", "12.5", "Debian 12", "12.5"),
                ("Debian", "12", "Debian 12", null),
                ("Ubuntu", "22.04.3", "Ubuntu 22.04", "22.04.3"),
                ("Ubuntu", "20.04", "Ubuntu 20.04", null),
                ("AlmaLinux", "9.4", "AlmaLinux 9", "9.4"),
                ("Alpine", "3.19.1", "Alpine 3.19", "3.19.1"),
            ];
            var fautes = new List<string>();
            foreach (var (name, version, group, build) in table)
                try { Name_WhenSystemAndVersion_ShouldDropTheBuildAndKeepItForTheVmLineCas(name, version, group, build); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {version}, {group}, {build}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Report_WhenTwoBuildsOfTheSameSystem_ShouldMakeOneRowWithEachBuildOnItsVm()
        {
            var old = Windows("win-01", "2022 (build 20348.2340)", "CVE-1", "CVE-2");
            var recent = Windows("win-02", "2022 (build 20348.2700)", "CVE-1");
            var other = Windows("win-03", "2012 R2 (build 9600.23398)", "CVE-9");

            var (rows, guests) = VulnerabilityRules.Report([old, recent, other]);
            var row = rows.Single(r => r.Version == "2022");

            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(2), "2022 d'un côté, 2012 R2 de l'autre");
                Assert.That($"{row.Name} {row.Version}", Is.EqualTo("Windows Server 2022"));
                Assert.That(row.Guests.Select(g => (g.Name, g.Build)), Is.EqualTo(new[] { ("win-01", "build 20348.2340"), ("win-02", "build 20348.2700") }));
                Assert.That((row.Count, row.Ids), Is.EqualTo((2, new[] { "CVE-1", "CVE-2" })));
                Assert.That(guests.Single(g => g.Guest.Name == "win-01").Software, Is.EqualTo(new[] { "Windows Server 2022 (build 20348.2340)" }), "le build reste dans la vue par VM");
                Assert.That(guests.Single(g => g.Guest.Name == "win-01").Fixes, Is.EqualTo(new[] { "KB1" }), "Résoudre : la KB qui corrige");
                Assert.That(guests.Single(g => g.Guest.Name == "win-01").Windows, Is.True);
            });
        }
    }

    private static void Name_WhenSystemAndVersion_ShouldDropTheBuildAndKeepItForTheVmLineCas(string name, string version, string group, string? build) =>
        Assert.Multiple(() =>
        {
            Assert.That(SystemNames.Name(name, version), Is.EqualTo(group));
            Assert.That(SystemNames.Build(name, version), Is.EqualTo(build));
        });

    private static (GuestRefDto, GuestSoftwareDto) Windows(string name, string version, params string[] cves)
    {
        var vulnerabilities = cves.Select(c => new VulnerabilityDto { Id = c, OsvId = c, Severity = VulnerabilitySeverity.High, FixedBy = "KB1" }).ToList();
        var guest = new GuestRefDto { DatacenterId = "dc", Name = name, VmId = name.GetHashCode(StringComparison.Ordinal) & 0xffff };
        return (guest, new GuestSoftwareDto
        {
            Software =
            [
                new SoftwareDto
                {
                    Key = "windows", Category = SoftwareCategory.System, Name = "Windows Server", Version = version, Risk = SoftwareRisk.High,
                    Severity = VulnerabilitySeverity.High, Count = vulnerabilities.Count, Vulnerabilities = vulnerabilities,
                    Fix = MsrcRules.Fix(vulnerabilities, ["KB1"], "Windows Server 2022")
                }
            ]
        });
    }
}
