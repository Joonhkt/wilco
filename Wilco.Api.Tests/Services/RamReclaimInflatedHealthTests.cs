using Entities.Constants;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Balloons inflated by "Free the RAM" and not given back: Health item only outside a running job, on the same VM.</summary>
[TestFixture]
public sealed class RamReclaimInflatedHealthTests
{
    private static readonly DatacenterRecord _Dc = TestData.Datacenter();

    private static (IRamReclaimInflationStore Store, IInventoryService Inventory, IJobRunner Jobs) Setup(string name = "web-01", string status = GuestStatuses.Running)
    {
        var store = Substitute.For<IRamReclaimInflationStore>();
        store.ListAsync(_Dc.Id, Arg.Any<CancellationToken>()).Returns([new RamReclaimInflation(_Dc.Id, 101, "web-01", 32768, "job1", "ali@x", DateTimeOffset.UtcNow)]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(_Dc.Id, Arg.Any<CancellationToken>()).Returns(_Dc);
        inventory.GetGuestsAsync(_Dc, Arg.Any<CancellationToken>()).Returns(
            [new GuestSummary { VmId = 101, Name = name, Node = "pve1", Status = status, Type = GuestType.Qemu, DatacenterId = _Dc.Id, DatacenterName = _Dc.Name }]);
        return (store, inventory, Substitute.For<IJobRunner>());
    }

    private static async Task<List<HealthService.AlertId>> CheckAsync(IRamReclaimInflationStore store, IInventoryService inventory, IJobRunner jobs)
    {
        var found = new List<HealthService.AlertId>();
        await new RamReclaimInflatedHealthContribution(store, inventory, jobs).CheckDatacenterAsync(_Dc,
            (alert, _, _, _, _, _, _, _) => found.Add(alert), CancellationToken.None);
        return found;
    }

    [Test]
    public async Task CheckDatacenterAsync_WhenTheJobIsGone_ShouldOfferToGiveTheBalloonsBack()
    {
        var (store, inventory, jobs) = Setup();

        var found = await CheckAsync(store, inventory, jobs);

        Assert.That(found.Select(f => f.Check), Is.EqualTo(new[] { HealthCheckIds.RamReclaimInflated }));
    }

    [Test]
    public async Task CheckDatacenterAsync_WhenTheJobIsStillRunning_ShouldSayNothing()
    {
        var (store, inventory, jobs) = Setup();
        jobs.Get("job1").Returns(new JobDto { Id = "job1", Tool = "ram", Title = "t", DatacenterId = _Dc.Id, DatacenterName = _Dc.Name, RequestedBy = "ali@x" });

        Assert.That(await CheckAsync(store, inventory, jobs), Is.Empty);
    }

    [Test]
    public async Task CheckDatacenterAsync_WhenTheVmStoppedOrTheNumberWasReused_ShouldForgetTheNote()
    {
        foreach (var (name, status) in new[] { ("web-01", GuestStatuses.Stopped), ("autre", GuestStatuses.Running) })
        {
            var (store, inventory, jobs) = Setup(name, status);

            Assert.That(await CheckAsync(store, inventory, jobs), Is.Empty, $"{name} {status}");
            await store.Received(1).RemoveAsync(_Dc.Id, 101, Arg.Any<CancellationToken>());
        }
    }
}
