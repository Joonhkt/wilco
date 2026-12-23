using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports › Installed, list of everything: one line per software, counts, default order, Datacenter, System and State filters.</summary>
[TestFixture]
public sealed class InstalledListRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rows_WhenNoQuery_ShouldListEverySoftwareWithItsCountsAndMostToUpdateFirst", Rows_WhenNoQuery_ShouldListEverySoftwareWithItsCountsAndMostToUpdateFirst),
            ("Stale_WhenTwoDistributions_ShouldNeverCompareTheirVersions", Stale_WhenTwoDistributions_ShouldNeverCompareTheirVersions),
            ("Stale_WhenDebianVersionsUseEpochTildeOrBackports_ShouldFollowDpkgOrder", Stale_WhenDebianVersionsUseEpochTildeOrBackports_ShouldFollowDpkgOrder),
            ("Search_WhenVersionsAreDebian_ShouldListThemInDpkgOrder", Search_WhenVersionsAreDebian_ShouldListThemInDpkgOrder),
            ("Kept_WhenDatacenterOrSystemChosen_ShouldKeepOnlyThoseVms", Kept_WhenDatacenterOrSystemChosen_ShouldKeepOnlyThoseVms),
            ("Filter_WhenStatesChosen_ShouldKeepMatchingRowsAndCountsStayWhole", Filter_WhenStatesChosen_ShouldKeepMatchingRowsAndCountsStayWhole),
            ("Search_WhenNoQuery_ShouldStillReturnTheWholeList", Search_WhenNoQuery_ShouldStillReturnTheWholeList),
            ("Split_WhenAddressListGiven_ShouldRoundTrip", Split_WhenAddressListGiven_ShouldRoundTrip));

        void Rows_WhenNoQuery_ShouldListEverySoftwareWithItsCountsAndMostToUpdateFirst()
        {
            var rows = InstalledListRules.Rows(Fleet(), null);
            var openssl = rows.Single(r => r.Name == "openssl");

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Name), Is.EqualTo(new[] { "openssl", "curl", "sudo", "7-Zip" }),
                    "le plus de VM à mettre à jour d'abord, puis le plus de versions, puis le plus de VM, puis le nom");
                Assert.That((openssl.Guests, openssl.Versions, openssl.ToUpdate, openssl.Vulnerable), Is.EqualTo((3, 2, 2, 1)),
                    "web1 en retard sur web2 (même Debian 12), db1 avec faille");
                Assert.That((openssl.Severity, openssl.Count), Is.EqualTo((VulnerabilitySeverity.High, 2)));
                Assert.That(openssl.Families, Is.EqualTo(new[] { "Linux" }));
                Assert.That(rows.Single(r => r.Name == "7-Zip").Families, Is.EqualTo(new[] { "Windows" }));
                Assert.That(InstalledListRules.Rows(Fleet(), "SSL").Select(r => r.Name), Is.EqualTo(new[] { "openssl" }), "la recherche filtre par nom");
            });
        }

        void Stale_WhenTwoDistributions_ShouldNeverCompareTheirVersions()
        {
            var curl = InstalledListRules.Rows(Fleet(), "curl").Single();

            Assert.That((curl.Versions, curl.ToUpdate), Is.EqualTo((3, 1)), "Ubuntu 7.68 n'est pas « en retard » sur Debian 7.88 ; web1 l'est sur web2");
        }

        void Stale_WhenDebianVersionsUseEpochTildeOrBackports_ShouldFollowDpkgOrder()
        {
            (string Newer, string Older)[] pairs =
            [
                ("2.36-9+deb12u4", "2.36-9"),
                ("1:1.0-1", "2.0-1"),
                ("1.0-1", "1.0~rc1-1"),
                ("1.0-1ubuntu1", "1.0-1")
            ];
            var wrong = new List<string>();
            foreach (var (newer, older) in pairs)
            {
                var fleet = new List<(GuestRefDto Guest, GuestSoftwareDto Read)>
                {
                    Vm("dc1", 301, "a", "Debian 12", "dpkg", P("pkg", newer)),
                    Vm("dc1", 302, "b", "Debian 12", "dpkg", P("pkg", older))
                };
                var hits = fleet.Select(g => (g.Guest, g.Read, Package: g.Read.Packages[0])).ToList();
                var stale = InstalledListRules.Stale(hits);
                if (!stale.SetEquals([("dc1", 302)]))
                    wrong.Add($"{newer} contre {older} : en retard = [{string.Join(", ", stale.Select(k => k.VmId))}]");
            }

            Assert.That(wrong, Is.Empty, string.Join("\n", wrong));
        }

        void Search_WhenVersionsAreDebian_ShouldListThemInDpkgOrder()
        {
            var fleet = new List<(GuestRefDto Guest, GuestSoftwareDto Read)>
            {
                Vm("dc1", 301, "a", "Debian 12", "dpkg", P("pkg", "1:1.0-1")),
                Vm("dc1", 302, "b", "Debian 12", "dpkg", P("pkg", "2.0-1")),
                Vm("dc1", 303, "c", "Debian 12", "dpkg", P("pkg", "1.0~rc1-1"))
            };

            var versions = VulnerabilityRules.Search(fleet, "pkg").Versions.Select(v => v.Version);

            Assert.That(versions, Is.EqualTo(new[] { "1.0~rc1-1", "2.0-1", "1:1.0-1" }), "~ avant tout, l'époque avant la version");
        }

        void Kept_WhenDatacenterOrSystemChosen_ShouldKeepOnlyThoseVms()
        {
            var fleet = Fleet();

            Assert.Multiple(() =>
            {
                Assert.That(InstalledListRules.Kept(fleet, ["dc2"], null).Select(g => g.Guest.Name), Is.EqualTo(new[] { "win1" }));
                Assert.That(InstalledListRules.Kept(fleet, null, ["Debian 12"]).Select(g => g.Guest.Name), Is.EqualTo(new[] { "web1", "web2" }));
                Assert.That(InstalledListRules.Kept(fleet, null, ["Linux"]).Count, Is.EqualTo(3), "une famille garde tous ses systèmes");
                Assert.That(InstalledListRules.Kept(fleet, [], []).Count, Is.EqualTo(4), "rien de coché : tout");
                Assert.That(InstalledListRules.Systems(fleet).Select(s => (s.Name, s.Guests)),
                    Is.EqualTo(new[] { ("Linux", 3), ("Windows", 1), ("Debian 12", 2), ("Ubuntu 22.04", 1), ("Windows Server 2022", 1) }));
            });
        }

        void Filter_WhenStatesChosen_ShouldKeepMatchingRowsAndCountsStayWhole()
        {
            var rows = InstalledListRules.Rows(Fleet(), null);

            Assert.Multiple(() =>
            {
                Assert.That(InstalledListRules.Filter(rows, [InstalledListRules.Vulnerable]).Select(r => r.Name), Is.EqualTo(new[] { "openssl" }));
                Assert.That(InstalledListRules.Filter(rows, [InstalledListRules.UpToDate]).Select(r => r.Name), Is.EqualTo(new[] { "sudo", "7-Zip" }));
                Assert.That(InstalledListRules.Filter(rows, [InstalledListRules.ToUpdate]).Select(r => r.Name), Is.EqualTo(new[] { "openssl", "curl" }));
                Assert.That(InstalledListRules.Filter(rows, []).Count, Is.EqualTo(4));
                Assert.That(InstalledListRules.Counts(rows), Is.EqualTo((4, 2, 1, 2)), "logiciels, à mettre à jour, avec faille, à jour");
            });
        }

        void Search_WhenNoQuery_ShouldStillReturnTheWholeList()
        {
            var all = VulnerabilityRules.Search(Fleet(), "");
            var one = VulnerabilityRules.Search(Fleet(), "openssl");

            Assert.Multiple(() =>
            {
                Assert.That((all.Packages.Count, all.Read, all.Versions.Count), Is.EqualTo((4, 4, 0)), "jamais de page vide");
                Assert.That((one.Versions.Count, one.Guests, one.ToUpdate), Is.EqualTo((2, 3, 2)), "le détail compte comme la liste");
                Assert.That(one.Packages.Select(p => p.Name), Is.EqualTo(new[] { "openssl" }));
            });
        }

        void Split_WhenAddressListGiven_ShouldRoundTrip()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InstalledListRules.Split(" vuln, update,,vuln"), Is.EquivalentTo(new[] { "update", "vuln" }));
                Assert.That(InstalledListRules.Join(InstalledListRules.Split("vuln,update")), Is.EqualTo("update,vuln"));
                Assert.That(InstalledListRules.Join([]), Is.Null, "rien coché : paramètre retiré de l'adresse");
            });
        }
    }

    private static List<(GuestRefDto Guest, GuestSoftwareDto Read)> Fleet() =>
    [
        Vm("dc1", 101, "web1", "Debian 12", "dpkg", P("openssl", "3.0.11"), P("curl", "7.88.1"), P("sudo", "1.9.13")),
        Vm("dc1", 102, "web2", "Debian 12", "dpkg", P("openssl", "3.0.15"), P("curl", "7.88.2"), P("sudo", "1.9.13")),
        Vm("dc1", 103, "db1", "Ubuntu 22.04", "dpkg", P("openssl", "3.0.15", VulnerabilitySeverity.High, 2), P("curl", "7.68.0")),
        Vm("dc2", 201, "win1", "Windows Server 2022", "Windows", P("7-Zip", "23.01"))
    ];

    private static (GuestRefDto, GuestSoftwareDto) Vm(string dc, int id, string name, string os, string manager, params PackageDto[] packages) =>
        (new GuestRefDto { DatacenterId = dc, DatacenterName = dc, VmId = id, Name = name, Os = os },
            new GuestSoftwareDto { DatacenterId = dc, VmId = id, Name = name, Manager = manager, Packages = packages });

    private static PackageDto P(string name, string version, VulnerabilitySeverity severity = VulnerabilitySeverity.Unknown, int count = 0) =>
        new() { Name = name, Version = version, Severity = severity, Count = count };
}
