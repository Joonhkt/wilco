using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Updates (UpdateTriage): security fix, color of the package count, checkbox of each host, order and counters.</summary>
[TestFixture]
public sealed class UpdateTriageTests
{
    private static NodeUpdatesDto Host(string name, int packages = 0, bool security = false, bool reboot = false, bool online = true) => new()
    {
        Node = name, Online = online, RebootRequired = reboot,
        Packages = [.. Enumerable.Range(1, packages).Select(i => new PackageUpdateDto { Package = $"p{i}", Security = security && i == 1 })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Category_ShouldPutEachHostInOneBoxRebootFirst", Category_ShouldPutEachHostInOneBoxRebootFirst),
            ("Level_ShouldBeGreenUnderTheThresholdOrangeFromItAndRedOnlyForSecurity", Level_ShouldBeGreenUnderTheThresholdOrangeFromItAndRedOnlyForSecurity),
            ("ToTreat_ShouldLeaveUpToDateHostsOutAndOrderByUrgency", ToTreat_ShouldLeaveUpToDateHostsOutAndOrderByUrgency),
            ("ReportCounts_WhenAPbsHasPendingPackages_ShouldCountItWithTheNodes", ReportCounts_WhenAPbsHasPendingPackages_ShouldCountItWithTheNodes),
            ("Counts_ShouldGiveTheFourBoxes", Counts_ShouldGiveTheFourBoxes),
            ("""IsSecurityOrigin_ShouldRecognizeSecurityRepositories ("trixie-security", true)""", () => IsSecurityOrigin_ShouldRecognizeSecurityRepositories("trixie-security", true)),
            ("""IsSecurityOrigin_ShouldRecognizeSecurityRepositories ("Debian-Security", true)""", () => IsSecurityOrigin_ShouldRecognizeSecurityRepositories("Debian-Security", true)),
            ("""IsSecurityOrigin_ShouldRecognizeSecurityRepositories ("Debian", false)""", () => IsSecurityOrigin_ShouldRecognizeSecurityRepositories("Debian", false)),
            ("""IsSecurityOrigin_ShouldRecognizeSecurityRepositories ("Proxmox", false)""", () => IsSecurityOrigin_ShouldRecognizeSecurityRepositories("Proxmox", false)),
            ("IsSecurityOrigin_ShouldRecognizeSecurityRepositories (null, false)", () => IsSecurityOrigin_ShouldRecognizeSecurityRepositories(null, false)));

        void Category_ShouldPutEachHostInOneBoxRebootFirst()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpdateTriage.Category(Host("a", 3, reboot: true), 10), Is.EqualTo(UpdateCategory.Reboot));
                Assert.That(UpdateTriage.Category(Host("a", 1, security: true), 10), Is.EqualTo(UpdateCategory.Many));
                Assert.That(UpdateTriage.Category(Host("a", 2), 10), Is.EqualTo(UpdateCategory.ToUpdate));
                Assert.That(UpdateTriage.Category(Host("a"), 10), Is.EqualTo(UpdateCategory.UpToDate));
                Assert.That(UpdateTriage.Category(Host("a", online: false), 10), Is.EqualTo(UpdateCategory.Unknown));
            });
        }

        void Level_ShouldBeGreenUnderTheThresholdOrangeFromItAndRedOnlyForSecurity()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpdateTriage.Level(Host("a", 9), 10), Is.EqualTo(UpdateLevel.Few));
                Assert.That(UpdateTriage.Level(Host("a", 10), 10), Is.EqualTo(UpdateLevel.Many));
                Assert.That(UpdateTriage.Level(Host("a", 1, security: true), 10), Is.EqualTo(UpdateLevel.Security));
            });
        }

        void ToTreat_ShouldLeaveUpToDateHostsOutAndOrderByUrgency()
        {
            var hosts = new[] { Host("few", 2), Host("done"), Host("many", 12), Host("secu", 1, security: true), Host("reboot", reboot: true) };
            Assert.That(UpdateTriage.ToTreat(hosts, 10).Select(h => h.Node), Is.EqualTo(new[] { "reboot", "secu", "many", "few" }));
        }

        // pbs1 at 122 packages, "0 to update" at the top of the report.
        void ReportCounts_WhenAPbsHasPendingPackages_ShouldCountItWithTheNodes()
        {
            var pbs = UpdateTriage.PbsAsNode("pbs1", new PbsUpdatesDto { Server = new DatacenterRef("pbs", "pbs1", DatacenterProtection.Test), Packages = [.. Enumerable.Range(0, 122).Select(i => new PackageUpdateDto { Package = $"p{i}" })] });
            Assert.That(UpdateTriage.ReportCounts([[Host("a"), Host("b"), Host("c")], null, [pbs]], 10), Is.EqualTo(new UpdateCounts(3, 0, 1, 0, 0)));
        }

        void Counts_ShouldGiveTheFourBoxes() =>
            Assert.That(UpdateTriage.Counts([Host("a"), Host("b"), Host("c", 2), Host("d", 20), Host("e", reboot: true), Host("f", online: false)], 10),
                Is.EqualTo(new UpdateCounts(2, 1, 1, 1, 1)));

        void IsSecurityOrigin_ShouldRecognizeSecurityRepositories(string? origin, bool expected) =>
            Assert.That(UpdateTriage.IsSecurityOrigin(origin), Is.EqualTo(expected));
    }
}
