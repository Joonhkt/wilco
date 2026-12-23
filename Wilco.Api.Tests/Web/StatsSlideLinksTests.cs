extern alias WilcoWeb;

using StatsSlideKind = WilcoWeb::Wilco.Pages.Stats.StatsSlideKind;
using StatsSlideRequest = WilcoWeb::Wilco.Pages.Stats.StatsSlideRequest;

namespace Wilco.Api.Tests.Web;

/// <summary>Stats panel: the links to the page carry the measure of the card shown (fallback card included), not that of the clicked tile.</summary>
[TestFixture]
public sealed class StatsSlideLinksTests
{
    [Test]
    public void Links_WhenFallbackCard_ShouldUseCardMetric()
    {
        var request = new StatsSlideRequest(StatsSlideKind.Node, "dc1", "pve1", "io") { Node = "pve1" };

        Assert.Multiple(() =>
        {
            Assert.That(request.PageHref("day"), Does.Contain("m=io"), "sans carte lue : la mesure de la tuile");
            Assert.That(request.PageHref("day", metric: "disk"), Does.Contain("m=disk").And.Not.Contain("m=io"));
            Assert.That(request.PageHref("day", solo: true, metric: "disk"), Does.Contain("m=disk"));
        });
    }
}
