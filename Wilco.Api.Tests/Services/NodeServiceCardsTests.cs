using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Cards of the Datacenters page: the second opening serves the snapshot without rereading, under
///     the caller's datacenter; a modification (generation) rereads; a partial view is never taken from the snapshot.
/// </summary>
[TestFixture]
public sealed class NodeServiceCardsTests
{
    private static readonly AppUser _User = new("alice", "alice@example.com", [], null, null);

    private DatacenterRecord _Record = null!;
    private IInventoryService _Inventory = null!;
    private IAccessContext _Access = null!;
    private NodeService _Service = null!;

    private void SetUp()
    {
        _Record = TestData.Datacenter();
        _Inventory = Substitute.For<IInventoryService>();
        _Inventory.GetDatacenterAsync(_Record.Id, Arg.Any<CancellationToken>()).Returns(_Record);
        _Inventory.GetOverviewAsync(_Record.Id, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new DatacenterOverviewDto
        {
            Datacenter = new DatacenterDto { Id = _Record.Id, Name = "vu par le système", ApiUrl = _Record.ApiUrl, TokenId = _Record.TokenId },
            Health = new DatacenterHealth { Datacenter = _Record.ToRef(), Reachable = true, ClusterName = "pve-paris", Quorate = true },
            Nodes = [new NodeSummary { DatacenterId = _Record.Id, DatacenterName = _Record.Name, Name = "pve1", Status = "offline" }]
        });
        _Inventory.GetGuestsAsync(_Record, Arg.Any<CancellationToken>()).Returns([]);
        var datacenters = Substitute.For<IDatacenterService>();
        datacenters.GetAllAsync(_User, Arg.Any<CancellationToken>()).Returns([new DatacenterDto { Id = _Record.Id, Name = "vu par alice", ApiUrl = _Record.ApiUrl, TokenId = _Record.TokenId }]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.ResourcesCacheSeconds).Returns(600);
        _Access = Substitute.For<IAccessContext>();
        _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        _Service = new NodeService(datacenters, _Inventory, Substitute.For<IReportsService>(), Substitute.For<ICephService>(),
            Substitute.For<IProxmoxClientFactory>(), Substitute.For<ITaskTracker>(), settings, Substitute.For<INodeConsoleStore>(),
            Substitute.For<IAuditService>(), TimeProvider.System, NullLogger<NodeService>.Instance, access: _Access);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("Rules_ShouldKeepOnlyForTheWholeDatacenterKeyByGenerationAndFlagFromHalfASecond", Rules_ShouldKeepOnlyForTheWholeDatacenterKeyByGenerationAndFlagFromHalfASecond),
            ("GetAllAsync_WhenOpenedAgain_ShouldServeTheSnapshotUnderTheCallersDatacenter", GetAllAsync_WhenOpenedAgain_ShouldServeTheSnapshotUnderTheCallersDatacenter),
            ("GetAllAsync_WhenTheInventoryChanged_ShouldReadAgain", GetAllAsync_WhenTheInventoryChanged_ShouldReadAgain),
            ("GetAllAsync_WhenTheCallerSeesPartOfTheDatacenter_ShouldNeverUseTheSnapshot", GetAllAsync_WhenTheCallerSeesPartOfTheDatacenter_ShouldNeverUseTheSnapshot));

        Task Rules_ShouldKeepOnlyForTheWholeDatacenterKeyByGenerationAndFlagFromHalfASecond()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSnapshotRules.Kept(AccessScope.Everything, "dc1"), Is.True);
                Assert.That(DatacenterSnapshotRules.Kept(AccessScope.Nothing, "dc1"), Is.False);
                Assert.That(DatacenterSnapshotRules.View(false, 3), Is.Not.EqualTo(DatacenterSnapshotRules.View(false, 4)));
                Assert.That(DatacenterSnapshotRules.View(true, 3), Is.Not.EqualTo(DatacenterSnapshotRules.View(false, 3)));
                Assert.That(DatacenterSnapshotRules.Slow(TimeSpan.FromMilliseconds(499)), Is.False);
                Assert.That(DatacenterSnapshotRules.Slow(TimeSpan.FromMilliseconds(500)), Is.True);
            });
            return Task.CompletedTask;
        }

        async Task GetAllAsync_WhenOpenedAgain_ShouldServeTheSnapshotUnderTheCallersDatacenter()
        {
            await _Service.GetAllAsync(_User, false, CancellationToken.None);
            var second = await _Service.GetAllAsync(_User, false, CancellationToken.None);

            Assert.That(second.Single().Datacenter.Name, Is.EqualTo("vu par alice"), "armement et adresses de l'appelant, jamais ceux de la lecture");
            await _Inventory.Received(1).GetOverviewAsync(_Record.Id, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await _Inventory.DidNotReceive().GetOverviewAsync(_Record.Id, _User, Arg.Any<CancellationToken>());
        }

        async Task GetAllAsync_WhenTheInventoryChanged_ShouldReadAgain()
        {
            await _Service.GetAllAsync(_User, false, CancellationToken.None);
            _Inventory.Generation(_Record.Id).Returns(1);
            await _Service.GetAllAsync(_User, false, CancellationToken.None);

            await _Inventory.Received(2).GetOverviewAsync(_Record.Id, Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task GetAllAsync_WhenTheCallerSeesPartOfTheDatacenter_ShouldNeverUseTheSnapshot()
        {
            await _Service.GetAllAsync(_User, false, CancellationToken.None);
            _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Nothing);
            await _Service.GetAllAsync(_User, false, CancellationToken.None);
            await _Service.GetAllAsync(_User, false, CancellationToken.None);

            await _Inventory.Received(2).GetOverviewAsync(_Record.Id, _User, Arg.Any<CancellationToken>());
        }
    }
}
