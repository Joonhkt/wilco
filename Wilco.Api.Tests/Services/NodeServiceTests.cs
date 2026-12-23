using Entities.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Page of an offline node (the fake Proxmox cannot power off a node): the inventory only, with the reason, and clear refusals
///     for the parts read from the node itself, without ever querying Proxmox.
/// </summary>
[TestFixture]
public sealed class NodeServiceTests
{
    private static readonly AppUser _User = new("alice", "alice@example.com", [], null, null);

    private IInventoryService _Inventory = null!;
    private IProxmoxClientFactory _Clients = null!;
    private NodeService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        var record = TestData.Datacenter();
        _Inventory = Substitute.For<IInventoryService>();
        _Inventory.GetDatacenterAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        _Inventory.GetOverviewAsync(record.Id, _User, Arg.Any<CancellationToken>()).Returns(new DatacenterOverviewDto
        {
            Datacenter = new DatacenterDto { Id = record.Id, Name = record.Name, ApiUrl = record.ApiUrl, TokenId = record.TokenId },
            Health = new DatacenterHealth { Datacenter = record.ToRef(), Reachable = true, ClusterName = "pve-paris", Quorate = true },
            Nodes = [Node("pve1", "online"), Node("pve2", "offline")]
        });
        _Inventory.GetGuestsAsync(record, Arg.Any<CancellationToken>()).Returns(
        [
            new GuestSummary { DatacenterId = record.Id, DatacenterName = record.Name, VmId = 100, Name = "web", Node = "pve2", Status = "stopped" },
            new GuestSummary { DatacenterId = record.Id, DatacenterName = record.Name, VmId = 101, Name = "db", Node = "pve1", Status = "running" }
        ]);
        // Member node: the overview only keeps its nodes, the cluster counts one more (quorum counts everything).
        _Inventory.GetNodesAsync(record, Arg.Any<CancellationToken>()).Returns([Node("pve1", "online"), Node("pve2", "offline"), Node("pve3", "online")]);
        _Clients = Substitute.For<IProxmoxClientFactory>();
        _Service = new NodeService(Substitute.For<IDatacenterService>(), _Inventory, Substitute.For<IReportsService>(), Substitute.For<ICephService>(), _Clients,
            Substitute.For<ITaskTracker>(), Substitute.For<ISettingsService>(), Substitute.For<INodeConsoleStore>(), Substitute.For<IAuditService>(),
            TimeProvider.System, NullLogger<NodeService>.Instance);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("PartReads_WhenNodeOffline_ShouldRefuseClearlyWithoutCallingProxmox", PartReads_WhenNodeOffline_ShouldRefuseClearlyWithoutCallingProxmox),
            ("GetNodeAsync_WhenNodeOffline_ShouldGiveItsInventoryAndSayWhyWithoutCallingProxmox", GetNodeAsync_WhenNodeOffline_ShouldGiveItsInventoryAndSayWhyWithoutCallingProxmox));

        async Task PartReads_WhenNodeOffline_ShouldRefuseClearlyWithoutCallingProxmox()
        {
            var reads = new Func<Task>[]
            {
                () => _Service.GetRrdAsync("dc1", "pve2", "hour", _User, CancellationToken.None),
                () => _Service.GetNetworkAsync("dc1", "pve2", _User, CancellationToken.None),
                () => _Service.GetDisksAsync("dc1", "pve2", _User, CancellationToken.None),
                () => _Service.GetServicesAsync("dc1", "pve2", _User, CancellationToken.None),
                () => _Service.GetTasksAsync("dc1", "pve2", _User, CancellationToken.None)
            };

            var refusals = new List<ApiException?>();
            foreach (var read in reads)
                refusals.Add(await Assert.ThrowsAsync<ApiException>(() => read()));

            Assert.Multiple(() =>
            {
                Assert.That(refusals.Select(r => r?.StatusCode), Has.All.EqualTo(StatusCodes.Status409Conflict));
                Assert.That(refusals.Select(r => r?.Message), Has.All.Contain("pve2").And.All.Contain("hors ligne"));
            });
            _Clients.DidNotReceiveWithAnyArgs().CreateReader(null!);
        }

        async Task GetNodeAsync_WhenNodeOffline_ShouldGiveItsInventoryAndSayWhyWithoutCallingProxmox()
        {
            var detail = await _Service.GetNodeAsync("dc1", "pve2", _User, false, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(detail.Node.Summary.Online, Is.False);
                Assert.That(detail.Status, Is.Null);
                Assert.That(detail.StatusError, Does.Contain("pve2").And.Contain("hors ligne"));
                Assert.That(detail.Guests.Select(g => g.VmId), Is.EqualTo(new[] { 100 }));
                Assert.That(detail.ClusterNodes, Is.EqualTo(new[] { "pve1", "pve2" }));
                // Cluster plan of the page: each node and its state, the cluster and its quorum, even for an offline node.
                Assert.That(detail.Members.Select(m => (m.Name, m.Online)), Is.EqualTo(new[] { ("pve1", true), ("pve2", false) }));
                Assert.That((detail.ClusterName, detail.Quorate), Is.EqualTo(("pve-paris", (bool?)true)));
                Assert.That((detail.QuorumOnline, detail.QuorumTotal), Is.EqualTo((2, 3)));
            });
            _Clients.DidNotReceiveWithAnyArgs().CreateReader(null!);
        }
    }

    private static NodeSummary Node(string name, string status) =>
        new() { DatacenterId = "dc1", DatacenterName = "Paris dc1", Name = name, Status = status, CpuCores = 32, MemTotal = 64L << 30 };
}
