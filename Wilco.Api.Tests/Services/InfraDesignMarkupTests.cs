namespace Wilco.Api.Tests.Services;

/// <summary>
///     Infrastructure area: texts that overlapped or were clipped, misaligned columns, fields and
///     buttons of different heights on a same line. Each test guards the rule that fixed it.
/// </summary>
[TestFixture]
public sealed class InfraDesignMarkupTests
{
    [Test]
    public void DatacenterCard_WhenNodeStatsAreUnreadable_ShouldSayIllisibleAndOfferTheRightsCheckNeverZeroPercent()
    {
        var card = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterCard.razor");
        var ring = Read("Wilco.Web", "Shared", "Components", "Charts", "UsageRing.razor");

        Assert.Multiple(() =>
        {
            Assert.That(card, Does.Contain("NodeStatsRules.AllUnreadable").And.Contain("Unreadable=\"allUnreadable\""), "anneaux CPU et RAM");
            Assert.That(card, Does.Contain("s.Online && s.StatsUnavailable").And.Contain("dcs-node-unreadable"), "brique du nœud : « Illisible » sans barres");
            Assert.That(card, Does.Contain("dcs-banner").And.Contain("<TokenRightsDialog").And.Contain("OpenRightsAsync"), "bandeau et fenêtre des droits");
            Assert.That(ring, Does.Contain("Unreadable ? T(\"Illisible\")"));
            Assert.That(Read("Wilco.Web", "Pages", "Datacenters", "DatacenterCard.razor.css"), Does.Contain(".dcs-banner").And.Contain("var(--warning-bg)"));
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
