using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Capacity Load report, sections below the top of the page: wired into a datacenter's block, nothing without capacity, one
///     foldable section each (the CPU distribution unfolded), traceability in a tooltip, never "Buy", nor "…", underline or edging.
/// </summary>
[TestFixture]
public sealed partial class LoadCapacitySectionsMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LoadCapacitySections_WhenRendered_ShouldHaveEverySectionCollapsibleAndOnlyTheCpuOpen", LoadCapacitySections_WhenRendered_ShouldHaveEverySectionCollapsibleAndOnlyTheCpuOpen),
            ("LoadCapacitySections_WhenDataIsMissing_ShouldSayItIsNotReadYet", LoadCapacitySections_WhenDataIsMissing_ShouldSayItIsNotReadYet),
            ("LoadCapacitySectionFiles_WhenRead_ShouldKeepTheDisplayRules", LoadCapacitySectionFiles_WhenRead_ShouldKeepTheDisplayRules),
            ("LoadCapacitySections_WhenCapacityIsNull_ShouldRenderNothing", LoadCapacitySections_WhenCapacityIsNull_ShouldRenderNothing),
            ("LoadCapacitySectionFiles_WhenChartsAreDrawn_ShouldGiveEveryMeasureATraceTooltip", LoadCapacitySectionFiles_WhenChartsAreDrawn_ShouldGiveEveryMeasureATraceTooltip));

        void LoadCapacitySections_WhenRendered_ShouldHaveEverySectionCollapsibleAndOnlyTheCpuOpen()
        {
            var sections = Read("Wilco.Web", "Pages", "Reports", "LoadCapacitySections.razor");
            var box = Read("Wilco.Web", "Pages", "Reports", "LoadCapacitySectionsBox.razor");
            var open = Files().Where(f => Read("Wilco.Web", "Pages", "Reports", f).Contains("Open=\"true\"", StringComparison.Ordinal)).ToList();

            Assert.Multiple(() =>
            {
                foreach (var part in new[] { "Cpu", "Contention", "Builds", "Saturated", "Memory", "Disks", "Power", "Reference" })
                    Assert.That(sections, Does.Contain("<LoadCapacitySections" + part + " "), part);
                Assert.That(box, Does.Contain("<details class=\"lcs-sec\" open=\"@Open\">"));
                Assert.That(open, Is.EqualTo(new[] { "LoadCapacitySectionsCpu.razor" }));
            });
        }

        void LoadCapacitySections_WhenDataIsMissing_ShouldSayItIsNotReadYet()
        {
            var power = Read("Wilco.Web", "Pages", "Reports", "LoadCapacitySectionsPower.razor");
            var reference = Read("Wilco.Web", "Pages", "Reports", "LoadCapacitySectionsReference.razor");
            var disks = Read("Wilco.Web", "Pages", "Reports", "LoadCapacitySectionsDisks.razor");

            Assert.Multiple(() =>
            {
                Assert.That(power, Does.Contain("pas encore lue (IPMI)"));
                Assert.That(reference, Does.Contain("Aucune référence : enregistrez-en une avant un changement pour en mesurer le gain.").And.Contain("ManageCapacityPlan").And.Contain("Enregistrer comme référence"));
                Assert.That(disks, Does.Contain("Latence de commit Ceph, valeur instantanée"));
            });
        }

        void LoadCapacitySectionFiles_WhenRead_ShouldKeepTheDisplayRules()
        {
            foreach (var file in Files().Append("LoadCapacitySections.razor.css"))
            {
                var text = Read("Wilco.Web", "Pages", "Reports", file);
                Assert.Multiple(() =>
                {
                    Assert.That(text, Does.Not.Contain(".Sum(").And.Not.Contain("PostAsync").And.Not.Contain("Acheter").And.Not.Contain("text-decoration").And.Not.Contain("border-left"), file);
                    Assert.That(Ellipsis().IsMatch(text), Is.False, file + " : pas de « … » dans les libellés");
                });
            }
        }

        void LoadCapacitySections_WhenCapacityIsNull_ShouldRenderNothing()
        {
            var block = Read("Wilco.Web", "Pages", "Reports", "LoadDatacenterBlock.razor");
            var sections = Read("Wilco.Web", "Pages", "Reports", "LoadCapacitySections.razor");

            Assert.Multiple(() =>
            {
                Assert.That(block, Does.Contain("<LoadCapacitySections Dc=\"Dc\"/>"));
                Assert.That(sections, Does.Contain("@if (Dc.Capacity is { } capacity)"));
            });
        }

        void LoadCapacitySectionFiles_WhenChartsAreDrawn_ShouldGiveEveryMeasureATraceTooltip()
        {
            foreach (var file in new[] { "LoadCapacitySectionsContention.razor", "LoadCapacitySectionsSaturated.razor", "LoadCapacitySectionsMemory.razor", "LoadCapacitySectionsDisks.razor", "LoadCapacitySectionsPower.razor" })
                Assert.That(Read("Wilco.Web", "Pages", "Reports", file), Does.Contain("Tip=\"@").And.Contain("Trace(").Or.Contain("Source {0}"), file);
        }
    }

    private static IEnumerable<string> Files() =>
        Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports"), "LoadCapacitySections*.razor").Select(Path.GetFileName).OfType<string>().OrderBy(f => f, StringComparer.Ordinal);

    [GeneratedRegex("…|\\.\\.\\.")]
    private static partial Regex Ellipsis();

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
