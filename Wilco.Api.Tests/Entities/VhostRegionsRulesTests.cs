using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>vhost max_mem_regions advice: recommended value (formula of the old script) and reading of "vhost-facts".</summary>
[TestFixture]
public sealed class VhostRegionsRulesTests
{
    private const long Gio = 1024L * 1024 * 1024;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Recommended_WhenScriptExample_ShouldRoundUpTo1024", () => Assert.That(VhostRegionsRules.Recommended(512 * Gio, 40, 2), Is.EqualTo(1024))),
            ("Recommended_WhenAtTheRoundingEdges_ShouldTakeTheNextStep", Recommended_WhenAtTheRoundingEdges_ShouldTakeTheNextStep),
            ("Recommended_WhenHuge_ShouldGiveTheLastStep", () => Assert.That(VhostRegionsRules.Recommended(4096 * Gio, 400, 100), Is.EqualTo(2048))),
            ("Parse_WhenValueOrModuleAbsent_ShouldGiveCurrentAndConfigured", Parse_WhenValueOrModuleAbsent_ShouldGiveCurrentAndConfigured),
            ("Advise_WhenNoVmOrAboveTheNeed_ShouldStaySilent", Advise_WhenNoVmOrAboveTheNeed_ShouldStaySilent));

        void Advise_WhenNoVmOrAboveTheNeed_ShouldStaySilent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VhostRegionsRules.Advise(64, 64 * Gio, 0, 3), Is.False, "aucune VM en marche : pas de conseil, même aux 64 du module");
                Assert.That(VhostRegionsRules.Advise(64, 64 * Gio, 5, 0), Is.True, "besoin brut 132 > 64");
                Assert.That(VhostRegionsRules.Advise(100, 16 * Gio, 1, 0), Is.False, "besoin brut 80 : 100 suffit, même si le palier conseillé est 128");
                Assert.That(VhostRegionsRules.Advise(132, 64 * Gio, 5, 0), Is.False, "à la valeur du besoin : rien à dire");
            });
        }

        void Recommended_WhenAtTheRoundingEdges_ShouldTakeTheNextStep()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VhostRegionsRules.Recommended(64 * Gio, 5, 0), Is.EqualTo(256), "(32 + 20 + 50) * 130 / 100 = 132");
                Assert.That(VhostRegionsRules.Recommended(0, 0, 0), Is.EqualTo(128), "50 * 130 / 100 = 65 : au-dessus des 64 du module");
                Assert.That(VhostRegionsRules.Recommended(98 * Gio, 0, 0), Is.EqualTo(128), "99 * 130 / 100 = 128");
                Assert.That(VhostRegionsRules.Recommended(100 * Gio, 0, 0), Is.EqualTo(256), "100 * 130 / 100 = 130");
            });
        }

        void Parse_WhenValueOrModuleAbsent_ShouldGiveCurrentAndConfigured()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VhostRegionsRules.Parse("max-mem-regions=509\nconfigured=1\n"), Is.EqualTo((509, true)));
                Assert.That(VhostRegionsRules.Parse("vhost-loaded=0\nconfigured=0\n"), Is.EqualTo(((int?)null, false)), "module pas chargé : pas de valeur, donc pas de point");
                Assert.That(VhostRegionsRules.Parse("rien d'utile"), Is.Null);
                Assert.That(VhostRegionsRules.Parse(null), Is.Null);
            });
        }
    }

    [Test]
    public void Advise_WhenCappedValueApplied_ShouldClear()
    {
        // Raw need above the cap: once applied, the recommended value (2048) must not raise the item again.
        var ram = 4096 * Gio;
        Assert.Multiple(() =>
        {
            Assert.That(VhostRegionsRules.Needed(ram, 400, 100), Is.GreaterThan(2048));
            Assert.That(VhostRegionsRules.Advise(VhostRegionsRules.Recommended(ram, 400, 100), ram, 400, 100), Is.False);
            Assert.That(VhostRegionsRules.Advise(1024, ram, 400, 100), Is.True);
        });
    }
}
