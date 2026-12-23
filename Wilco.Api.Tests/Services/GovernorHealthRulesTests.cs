using Entities.Services;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"CPU governor" item of the Health page (pure core HealthService.GovernorFinding), rule of docs/sante.md.</summary>
[TestFixture]
public sealed class GovernorHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GovernorFinding_WhenNodesDeviate_ShouldBeOneInformationInOptimisationsWithEachNodeAndTheToolLink", GovernorFinding_WhenNodesDeviate_ShouldBeOneInformationInOptimisationsWithEachNodeAndTheToolLink),
            ("GovernorFinding_WhenNoNodeDeviates_ShouldBeNull", GovernorFinding_WhenNoNodeDeviates_ShouldBeNull));

        void GovernorFinding_WhenNodesDeviate_ShouldBeOneInformationInOptimisationsWithEachNodeAndTheToolLink()
        {
            var finding = HealthService.GovernorFinding(_Dc, [new GovernorDeviation("pve1", "powersave", "performance", false), new GovernorDeviation("pve2", "performance", "schedutil", true)]);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Info));
                Assert.That(finding.Category, Is.EqualTo(Messages.Sante_Category_Optimizations));
                Assert.That(finding.Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Governor, 2)));
                Assert.That(finding.DatacenterName, Is.EqualTo("Paris"));
                Assert.That(finding.Link, Is.EqualTo("/tools?dc=dc&tool=cpu-governor"));
                Assert.That(finding.Items.Select(i => i.Label), Is.EqualTo(new[] { "pve1", "pve2" }));
                Assert.That(finding.Items[0].Note, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_GovernorNote, "powersave", "performance")));
                Assert.That(finding.Items[1].Note, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_GovernorNoteChosen, "performance", "schedutil")));
            });

            // The cause of the deviation, read from the state of the service installed by the script (governor-boot).
            var facts = new NodeFacts { Version = NodeSshRules.ScriptVersion, Governor = "powersave", Governors = ["performance", "powersave"] };
            var causes = new[]
            {
                NodeTuningRules.CauseOf(facts with { Version = 1 }, "performance"), NodeTuningRules.CauseOf(facts, "performance"),
                NodeTuningRules.CauseOf(facts with { BootGovernor = "powersave" }, "performance"), NodeTuningRules.CauseOf(facts with { BootGovernor = "performance" }, "performance")
            };
            var withCause = HealthService.GovernorFinding(_Dc, [new GovernorDeviation("pve1", "powersave", "performance", false, GovernorCause.NotApplied)])!;
            Assert.Multiple(() =>
            {
                Assert.That(causes, Is.EqualTo(new[] { GovernorCause.OldScript, GovernorCause.NoService, GovernorCause.OtherProfile, GovernorCause.NotApplied }));
                Assert.That(withCause.Items[0].Note, Does.EndWith(" · " + Messages.Sante_GovernorCause_NotApplied));
            });
        }

        void GovernorFinding_WhenNoNodeDeviates_ShouldBeNull() =>
            Assert.That(HealthService.GovernorFinding(_Dc, []), Is.Null);
    }
}
