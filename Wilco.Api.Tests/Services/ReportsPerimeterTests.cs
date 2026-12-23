using Entities.Models;
using Entities.Resources;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Reports of an account limited to pools or VMs: never a text coming from the infrastructure.</summary>
[TestFixture]
public sealed class ReportsPerimeterTests
{
    [Test]
    public void Reduce_WhenTheDatacenterCouldNotBeRead_ShouldGiveANeutralReasonNeverTheProxmoxOne()
    {
        var block = new LoadDatacenterDto { DatacenterId = "a", DatacenterName = "Alpha", Error = "pve1 (10.0.0.11:8006) : connexion refusée" };

        var seen = ReportsPerimeter.Reduce(block, _ => true);

        Assert.That((seen.Partial, seen.Error), Is.EqualTo((true, Messages.Load_Perimeter_Unreadable)));
    }
}
