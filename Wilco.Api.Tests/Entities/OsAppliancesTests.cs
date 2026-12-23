using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OsAppliancesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("System_WhenTrueNasCore_ShouldBeEndedWithoutDate", System_WhenTrueNasCore_ShouldBeEndedWithoutDate),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("FreeBSD 14.0-CURRENT #1 RELENG_2_7_2-n255948: pfSense", "pfsense", "2.7")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("FreeBSD 14.0-CURRENT #1 RELENG_2_7_2-n255948: pfSense", "pfsense", "2.7")),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("pfSense 2.8.1-RELEASE", "pfsense", "2.8")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("pfSense 2.8.1-RELEASE", "pfsense", "2.8")),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("FreeBSD 14.1-RELEASE-p6 stable/24.7-n267 OPNsense", "opnsense", "24.7")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("FreeBSD 14.1-RELEASE-p6 stable/24.7-n267 OPNsense", "opnsense", "24.7")),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("OPNsense 25.1.4", "opnsense", "25.1")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("OPNsense 25.1.4", "opnsense", "25.1")),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("TrueNAS SCALE 24.10.2", "truenas", "24.10")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("TrueNAS SCALE 24.10.2", "truenas", "24.10")),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("Linux 6.6.44-production+truenas TrueNAS-SCALE-25.04.1", "truenas", "25.04")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("Linux 6.6.44-production+truenas TrueNAS-SCALE-25.04.1", "truenas", "25.04")),
            ("""Detect_WhenApplianceText_ShouldGiveProductAndBranch ("FreeBSD 13.1 TrueNAS-13.0-U6.1", "truenas-core", "13.0")""", () => Detect_WhenApplianceText_ShouldGiveProductAndBranch("FreeBSD 13.1 TrueNAS-13.0-U6.1", "truenas-core", "13.0")),
            ("System_WhenTrueNasScaleOnDebian_ShouldWinOverDebian", System_WhenTrueNasScaleOnDebian_ShouldWinOverDebian),
            ("""Detect_WhenOrdinarySystem_ShouldBeNull ("Debian GNU/Linux 12 (bookworm)")""", () => Detect_WhenOrdinarySystem_ShouldBeNull("Debian GNU/Linux 12 (bookworm)")),
            ("""Detect_WhenOrdinarySystem_ShouldBeNull ("FreeBSD 14.1-RELEASE releng/14.1-n267679")""", () => Detect_WhenOrdinarySystem_ShouldBeNull("FreeBSD 14.1-RELEASE releng/14.1-n267679")),
            ("""Detect_WhenOrdinarySystem_ShouldBeNull ("")""", () => Detect_WhenOrdinarySystem_ShouldBeNull("")),
            ("Label_WhenAppliance_ShouldNameFamilyAndVersion", Label_WhenAppliance_ShouldNameFamilyAndVersion));

        void System_WhenTrueNasCore_ShouldBeEndedWithoutDate()
        {
            var system = SoftwareCatalog.System(null, "FreeBSD", [], "TrueNAS-13.0-U6.1")!.Value;
            var cycles = OsSupportTable.Cycles(OsSupportTable.Default, system.Known.EndOfLife!);
            var status = EndOfLifeRules.Status(cycles!, system.Cycle!, new DateOnly(2026, 10, 31));
            Assert.Multiple(() =>
            {
                Assert.That(system.Known.Name, Is.EqualTo("TrueNAS CORE"));
                Assert.That(OsSupportRules.Of(status, new DateOnly(2026, 10, 31), 90).State, Is.EqualTo(OsSupportState.Ended));
            });
        }

        void Detect_WhenApplianceText_ShouldGiveProductAndBranch(string text, string product, string cycle)
        {
            var found = OsAppliances.Detect(null, text);
            Assert.Multiple(() =>
            {
                Assert.That(found?.Product, Is.EqualTo(product));
                Assert.That(found?.Cycle, Is.EqualTo(cycle));
            });
        }

        void System_WhenTrueNasScaleOnDebian_ShouldWinOverDebian()
        {
            var system = SoftwareCatalog.System(new GuestOsRelease("debian", "12", "Debian GNU/Linux 12 (bookworm)"), null, [], "Linux 6.6.44-production+truenas TrueNAS SCALE 25.04")!.Value;
            Assert.That((system.Known.EndOfLife, system.Cycle), Is.EqualTo(("truenas", "25.04")));
        }

        void Detect_WhenOrdinarySystem_ShouldBeNull(string text) => Assert.That(OsAppliances.Detect(text), Is.Null);

        void Label_WhenAppliance_ShouldNameFamilyAndVersion() => Assert.That(OsLabelRules.Label("OPNsense 24.7.3", null), Is.EqualTo("OPNsense 24.7"));
    }

    [Test]
    public void Detect_WhenTruenasWithoutScaleWord_ShouldDetectScale()
    {
        var scale = OsAppliances.Detect(null, "TrueNAS 25.04");
        var core = OsAppliances.Detect(null, "TrueNAS-13.0-U6.1");
        var linux = OsAppliances.Detect("Debian GNU/Linux 12 (bookworm)", "Linux 6.6.44-production+truenas TrueNAS 25.04");
        Assert.Multiple(() =>
        {
            Assert.That((linux?.Product, linux?.Cycle), Is.EqualTo(("truenas", "25.04")), "noyau Linux, sans le mot SCALE");
            Assert.That((scale?.Product, scale?.Cycle), Is.EqualTo(("truenas", "25.04")));
            Assert.That((core?.Product, core?.Cycle), Is.EqualTo(("truenas-core", "13.0")));
        });
    }
}
