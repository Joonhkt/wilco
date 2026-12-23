namespace Wilco.Api.Tests.Services;

/// <summary>
///     Availability (SLA), markup: the "Availability 30 d" tile is on the node, datacenter and PBS pages, with an icon and a
///     link to Reports › Availability; the report is in the report catalog and on the Reports page.
/// </summary>
[TestFixture]
public sealed class AvailabilityMarkupTests
{
    [Test]
    public void AvailabilityTile_ShouldHaveAnIconAndLeadToTheReport()
    {
        var tile = Read("Wilco.Web", "Shared", "Components", "Proxmox", "AvailabilityTile.razor");

        Assert.That(tile, Does.Contain("Icon=\"bi-heart-pulse\"").And.Contain("Href=\"@AppLinks.Availability\"").And.Contain("AvailabilityRules.Level("));
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
