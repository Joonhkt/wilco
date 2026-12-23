using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Reclaimable amount of a node for its RAM tile: kept for the configured delay per (datacenter, node), reread at 0.</summary>
[TestFixture]
public sealed class RamReclaimSummaryCacheTests
{
    private static (RamReclaimService Service, IInventoryService Inventory) Service(int seconds)
    {
        var dc = TestData.Datacenter();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(dc.Id, Arg.Any<CancellationToken>()).Returns(dc);
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<GuestSummary>());
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<NodeSummary>());
        // Shell of the drain (internal): never called without a VM.
        var service = new RamReclaimService(inventory, Substitute.For<IGuestOperationsService>(), Substitute.For<IGuestCommandService>(),
            null!, Substitute.For<IProxmoxClientFactory>(), Substitute.For<IJobRunner>(),
            CatalogSettings.With((RamReclaimSettings.NodeSummaryCacheSeconds, seconds)), Substitute.For<IAuditService>(), new RamReclaimProgressStore(),
            Substitute.For<IRamReclaimInflationStore>(), NullLogger<RamReclaimService>.Instance);
        return (service, inventory);
    }

    [Test]
    public async Task NodeSummaryAsync_WhenTheTileIsShownTwiceWithinTheDelay_ShouldReadTheVmsOnce()
    {
        var (service, inventory) = Service(120);

        await service.NodeSummaryAsync("dc1", "pve1", CancellationToken.None);
        await service.NodeSummaryAsync("dc1", "pve1", CancellationToken.None);
        await service.NodeSummaryAsync("dc1", "pve2", CancellationToken.None);

        await inventory.Received(2).GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task AnalyseAsync_WhenOpenedAgain_ShouldServeTheKeptAnalysisAndReadOnlyWhenFreshIsAsked()
    {
        var (service, inventory) = Service(120);

        await service.AnalyseAsync("dc1", null, false, CancellationToken.None);
        var kept = await service.AnalyseAsync("dc1", null, false, CancellationToken.None);
        await inventory.Received(1).GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
        await service.AnalyseAsync("dc1", null, true, CancellationToken.None);

        await inventory.Received(2).GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
        Assert.That(kept.Refreshing, Is.False, "lue il y a moins que le délai : pas de relecture en fond");
    }

    [Test]
    public async Task NodeSummaryAsync_WhenTheDelayIsZero_ShouldReadEachTime()
    {
        var (service, inventory) = Service(0);

        await service.NodeSummaryAsync("dc1", "pve1", CancellationToken.None);
        await service.NodeSummaryAsync("dc1", "pve1", CancellationToken.None);

        await inventory.Received(2).GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
    }
}
