namespace Wilco.Api.Tests.Services;

/// <summary>Live, the screens: what is checked in the page sources.</summary>
[TestFixture]
public sealed class LiveScreensMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UnreachableDatacenter_ShouldBeSaidOnItsCardWithNothingBlinking", UnreachableDatacenter_ShouldBeSaidOnItsCardWithNothingBlinking),
            ("VmDetail_ShouldFollowItsDetailAndDrawOneChartPerNicAndPerDisk", VmDetail_ShouldFollowItsDetailAndDrawOneChartPerNicAndPerDisk),
            ("NodeTiles_ShouldKeepTheirSizeAndTheirNamesWhole", NodeTiles_ShouldKeepTheirSizeAndTheirNamesWhole));

        void NodeTiles_ShouldKeepTheirSizeAndTheirNamesWhole()
        {
            var map = Read("Wilco.Web", "Shared", "Components", "Widgets", "DatacenterMapWidget.razor");
            var css = Read("Wilco.Web", "Shared", "Components", "Widgets", "DatacenterMapWidget.razor.css");
            var name = css[css.IndexOf(".dcmap-node-name {", StringComparison.Ordinal)..];
            name = name[..name.IndexOf('}', StringComparison.Ordinal)];
            Assert.Multiple(() =>
            {
                Assert.That(map, Does.Contain("DatacenterMap.Spans(nodes.Count, 4)").And.Not.Contain("minmax(0, 1fr))\""), "rangées équilibrées, plus de grille étirée");
                Assert.That(css, Does.Contain("max-width: var(--dcmap-tile-max)").And.Contain("container-type: inline-size"), "tuile de taille constante, qui suit la carte");
                Assert.That(css, Does.Not.Contain("line-clamp").And.Not.Contain("overflow-wrap: anywhere"), "nom jamais coupé ni césuré");
                Assert.That(name, Does.Contain("white-space: nowrap").And.Contain("font-size: clamp("), "nom sur une ligne, police réduite si besoin");
            });
        }

        void UnreachableDatacenter_ShouldBeSaidOnItsCardWithNothingBlinking()
        {
            var map = Read("Wilco.Web", "Shared", "Components", "Widgets", "DatacenterMapWidget.razor").ReplaceLineEndings("\n");
            var styles = new[]
            {
                Read("Wilco.Web", "Shared", "Components", "Charts", "LiveSpark.razor.css"), Read("Wilco.Web", "Shared", "Components", "Charts", "LiveBadge.razor.css"),
                Read("Wilco.Web", "Shared", "Components", "Charts", "LiveDetailHost.razor.css")
            };

            Assert.Multiple(() =>
            {
                Assert.That(map, Does.Contain("Ne répond plus depuis {0}").And.Contain("courbes arrêtées, reprise seule").And.Contain("dcmap-frozen"));
                Assert.That(map, Does.Contain("@if (sites.Any(s => dashboard.Nodes.Any(n => n.DatacenterId == s.Datacenter.Id)))\n            {\n            <div class=\"dcmap-legend\">"),
                    "pas de légende sans nœud visible");
                Assert.That(styles, Has.All.Not.Contain("animation:").And.Not.Contain("@keyframes"));
            });
        }

        void VmDetail_ShouldFollowItsDetailAndDrawOneChartPerNicAndPerDisk()
        {
            var host = Read("Wilco.Web", "Shared", "Components", "Charts", "LiveDetailHost.razor");

            Assert.Multiple(() =>
            {
                Assert.That(host, Does.Contain("LiveTarget.ForGuestDetail("));
                Assert.That(host, Does.Contain("LivePlot.GuestKeys(samples, vmId, disks: false)").And.Contain("LivePlot.GuestKeys(samples, vmId, disks: true)"));
                Assert.That(host, Does.Contain("LivePlot.GuestNic(").And.Contain("LivePlot.GuestDisk(").And.Contain("LiveFormat.Iops"));
                // The page tiles stay on the light subscription: the per-VM read is only made for the open detail window.
                Assert.That(Read("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor"), Does.Not.Contain("ForGuestDetail"));
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
