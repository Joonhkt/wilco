using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reads of the whole datacenter (capacity, maintenance): only requested for those the API would give them to.</summary>
[TestFixture]
public sealed class DashboardReadsTests
{
    [Test]
    public void ReadsWholeDatacenter_WhenTheSessionHoldsOnlyANodeAndAVmOfIt_ShouldBeFalse() =>
        Assert.That(DashboardReads.ReadsWholeDatacenter(
        [
            new AccessGrant(Capabilities.Infrastructure, ScopeType.Node, "dc1/pve-01", null),
            new AccessGrant(Capabilities.Infrastructure, ScopeType.Vm, "dc1/100", null)
        ], "dc1"), Is.False);

    [Test]
    public void ReadsWholeDatacenter_WhenTheSessionReadsTheDatacenter_ShouldBeTrue() =>
        Assert.That(DashboardReads.ReadsWholeDatacenter([new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc1", null)], "dc1"), Is.True);

    [Test]
    public void ReadsWholeDatacenter_WhenTheRightsAreNotRead_ShouldLetTheApiDecide() =>
        Assert.That(DashboardReads.ReadsWholeDatacenter(null, "dc1"), Is.True);
}
