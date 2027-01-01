using System.Net;
using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Health actions: what cannot be read is said, never taken for "nothing there".</summary>
[TestFixture]
public sealed class HealthUnreadPartsTests
{
    private const string Dc = "dc1";

    private static NodeSummary Node(string name) => new() { DatacenterId = Dc, DatacenterName = "DC", Name = name, Status = "online" };

    private static IInventoryService Inventory(IReadOnlyList<GuestSummary> guests, params NodeSummary[] nodes)
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(Dc, Arg.Any<CancellationToken>()).Returns(TestData.Datacenter(Dc));
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(guests);
        inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(nodes);
        return inventory;
    }

    [Test]
    public async Task RepositoriesDiagnosis_WhenANodeCannotBeRead_ShouldNameIt()
    {
        const string enterprise = """{"standard-repos":[{"handle":"enterprise","name":"Enterprise","status":1}],"files":[],"errors":[]}""";
        var routes = new PveRoutes(new()
        {
            ["nodes/n1/apt/repositories"] = enterprise, ["nodes/n1/subscription"] = """{"status":"notfound"}""", ["nodes/n2/subscription"] = """{"status":"notfound"}"""
        }) { Refused = { ["nodes/n2/apt/repositories"] = HttpStatusCode.Forbidden } };
        var fix = new RepositoriesFix(Inventory([], Node("n1"), Node("n2")), routes.Factory(), null!, null!, null!);

        var diagnosis = await fix.DiagnoseAsync(new HealthFixContext(AppUser.System, Dc, new HealthFindingDto { Category = "c", Title = "t", Check = "host-repos-differ" }),
            CancellationToken.None);

        Assert.That(diagnosis.Cause, Does.Contain("n2"));
        Assert.That(diagnosis.Repos!.Select(r => r.Node), Is.EqualTo(new[] { "n1" }));
    }

    [Test]
    public async Task ReplicationPlanAsync_WhenTheReplicationsCannotBeRead_ShouldOfferNoVm()
    {
        var routes = new PveRoutes(new() { ["nodes/n1/qemu/101/config"] = """{"scsi0":"zfs1:vm-101-disk-0,size=8G"}""" })
            { Refused = { ["cluster/replication"] = HttpStatusCode.Forbidden } };
        var inventory = Inventory([new GuestSummary { DatacenterId = Dc, DatacenterName = "DC", VmId = 101, Name = "web", Node = "n1", Status = "running", Type = GuestType.Qemu }],
            Node("n1"), Node("n2"));
        inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(new[] { "n1", "n2" }
            .Select(n => new StorageSummary { DatacenterId = Dc, Storage = "zfs1", Node = n, Type = "zfspool", Active = true, Content = "images", Total = 1L << 40 }).ToList());
        var service = new HealthGestures2Service(inventory, routes.Factory(), Substitute.For<IGuestOperationsService>(), Substitute.For<ISettingsService>(), TimeProvider.System,
            new HealthAfterChange(Substitute.For<IServiceProvider>()));

        var refused = await service.ReplicationPlanAsync(Dc, [101], null, CancellationToken.None);
        routes.Refused.Clear();
        var readable = await new HealthGestures2Service(inventory, new PveRoutes(new()
        {
            ["nodes/n1/qemu/101/config"] = """{"scsi0":"zfs1:vm-101-disk-0,size=8G"}""", ["cluster/replication"] = "[]"
        }).Factory(), Substitute.For<IGuestOperationsService>(), Substitute.For<ISettingsService>(), TimeProvider.System,
            new HealthAfterChange(Substitute.For<IServiceProvider>())).ReplicationPlanAsync(Dc, [101], null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(readable.Vms.Single().Eligible, Is.True, readable.Vms.Single().Reason);
            Assert.That(refused.Vms.Single().Eligible, Is.False, "an existing replication may be hidden: never a second one");
            Assert.That(refused.Vms.Single().Reason, Does.Contain("illisible"));
            Assert.That(refused.Targets, Is.Empty);
        });
    }
}
