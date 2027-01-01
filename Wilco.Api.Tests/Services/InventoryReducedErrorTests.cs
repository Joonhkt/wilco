using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Unreadable datacenter shown to somebody who only sees a pool or a VM of it.</summary>
[TestFixture]
public sealed class InventoryReducedErrorTests
{
    [Test]
    public void WithoutDetails_WhenTheDatacenterIsUnreadable_ShouldKeepTheMessageOnly()
    {
        var health = new DatacenterHealth
        {
            Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test),
            Error = new ErrorDetail { Code = "PROXMOX_UNREACHABLE", Message = "Injoignable", TechnicalDetails = "https://node.example:8006 refused" }
        };

        var shown = InventoryService.WithoutDetails(health);

        Assert.Multiple(() =>
        {
            Assert.That(shown.Error?.Message, Is.EqualTo("Injoignable"));
            Assert.That(shown.Error?.TechnicalDetails, Is.Null);
            Assert.That(shown.Error?.Context, Is.Null.Or.Empty);
        });
    }
}
