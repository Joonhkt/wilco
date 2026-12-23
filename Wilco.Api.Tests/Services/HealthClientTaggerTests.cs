using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Client badge in Health: attaching the items to clients, datacenter by datacenter.</summary>
[TestFixture]
public sealed class HealthClientTaggerTests
{
    [Test]
    public async Task TagAsync_WhenOneDatacenterIsUnreadable_ShouldStillTagTheOthers()
    {
        var registry = Substitute.For<IClientRegistry>();
        registry.GetAllAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new ClientDto { Code = "acme", Name = "ACME", DatacenterId = "paris", Pool = "acme" },
            new ClientDto { Code = "delta", Name = "Delta", DatacenterId = "lyon", Pool = "delta" }
        ]);
        var paris = new DatacenterRecord { Id = "paris", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("paris", Arg.Any<CancellationToken>()).Returns(paris);
        inventory.GetDatacenterAsync("lyon", Arg.Any<CancellationToken>()).Returns<DatacenterRecord>(_ => throw ApiException.NotFound("lyon"));
        inventory.GetGuestsAsync(paris, Arg.Any<CancellationToken>())
            .Returns([new GuestSummary { DatacenterId = "paris", DatacenterName = "Paris", VmId = 104, Name = "acme-app", Pool = "acme" }]);
        var report = new HealthReportDto { Findings = [new HealthFindingDto { Category = "VM", Title = "VM arrêtée", Link = "/datacenters/paris/vms/104" }] };

        var tagged = await new HealthClientTagger(registry, inventory, NullLogger<HealthClientTagger>.Instance).TagAsync(report, CancellationToken.None);

        Assert.That(tagged.Findings.Single().ClientCode, Is.EqualTo("acme"));
    }
}
