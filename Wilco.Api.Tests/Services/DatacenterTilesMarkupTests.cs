namespace Wilco.Api.Tests.Services;

/// <summary>
///     Page of a datacenter, markup: seven tiles over two rows, three at the top (running objects, VLAN, availability) and
///     four at the bottom (CPU, RAM, Ceph or storage, IOPS); the VLAN tile leads to the datacenter's Network report.
/// </summary>
[TestFixture]
public sealed class DatacenterTilesMarkupTests
{
    [Test]
    public void VlanTile_ShouldHaveAnIconAndLeadToTheDatacenterNetworkReport()
    {
        var page = Overview();

        Assert.That(page, Does.Contain("Icon=\"bi-diagram-3\"").And.Contain("Href=\"@AppLinks.Network(id)\"").And.Contain("DatacenterSheetRules.VlanFigures(Vlans, id)"));
    }

    private static string Overview() => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Datacenters", "DatacenterOverview.razor"));
}
