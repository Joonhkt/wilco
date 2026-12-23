namespace Wilco.Api.Tests.Services;

/// <summary>Accurate figures: what is checked in the page sources.</summary>
[TestFixture]
public sealed class AccurateFiguresMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage ("Shared", "Components", "Widgets", "DatacenterCardsWidget.razor")""", () => OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage("Shared", "Components", "Widgets", "DatacenterCardsWidget.razor")),
            ("""OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage ("Pages", "Datacenters", "NodeDetail.razor")""", () => OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage("Pages", "Datacenters", "NodeDetail.razor")),
            ("""OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage ("Pages", "Datacenters", "NodePlan.razor")""", () => OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage("Pages", "Datacenters", "NodePlan.razor")),
            ("""OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage ("Pages", "Datacenters", "DatacenterCluster.razor")""", () => OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage("Pages", "Datacenters", "DatacenterCluster.razor")),
            ("HomeNodeBar_WhenTheNodeHasNoStats_ShouldSayUnknownRatherThanZero", HomeNodeBar_WhenTheNodeHasNoStats_ShouldSayUnknownRatherThanZero));

        void OfflineNode_WhenShown_ShouldSayItInTheViewersLanguage(params string[] path)
        {
            var markup = Source(["Wilco.Web", .. path]);
            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Not.Contain(": \"hors ligne\"").And.Not.Contain("? \"hors ligne\""), "« hors ligne » en dur, resté en français en anglais");
                Assert.That(global::Entities.Localization.Text.English.GetValueOrDefault("hors ligne"), Is.EqualTo("offline"));
            });
        }

        void HomeNodeBar_WhenTheNodeHasNoStats_ShouldSayUnknownRatherThanZero() =>
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Widgets", "DatacenterCardsWidget.razor"),
                Does.Contain("node.StatsUnavailable ? T(\"Illisible\") : DisplayFormat.WholePercent(used)"));
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
