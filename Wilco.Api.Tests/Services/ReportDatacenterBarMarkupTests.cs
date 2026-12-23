namespace Wilco.Api.Tests.Services;

/// <summary>Vulnerabilities and Services: the datacenter bar is that of the Inventory, shown only with several datacenters (only one:
/// nothing to choose).</summary>
[TestFixture]
public sealed class ReportDatacenterBarMarkupTests
{
    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", "Pages", .. parts]));

    [Test]
    public void DatacenterBar_WhenOnlyOneDatacenter_ShouldBeHidden()
    {
        var vulnerabilities = Source("Reports", "VulnerabilitiesReport.razor");
        var services = Source("Reports", "ServicesReport.razor");

        Assert.Multiple(() =>
        {
            Assert.That(vulnerabilities, Does.Contain("@if (_Report is { Datacenters.Count: > 1 } dcReport)"));
            Assert.That(services, Does.Contain("@if (_Read is { Count: > 1 })"));
        });
    }
}
