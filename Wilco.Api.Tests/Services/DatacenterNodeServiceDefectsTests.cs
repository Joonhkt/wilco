using Wilco.Api.Tests.Support;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Services and controllers of the Datacenters and node pages: disarming by token, SSH delay, rights per datacenter.</summary>
[TestFixture]
public sealed class DatacenterNodeServiceDefectsTests
{
    [Test]
    public async Task Disarm_WhenArmedByToken_ShouldRemoveTheTokenArming()
    {
        var repository = Substitute.For<IDatacenterRepository>();
        repository.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(new DatacenterRecord
        {
            Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", TokenSecret = "s", Protection = DatacenterProtection.Production
        });
        var arming = Substitute.For<IArmingService>();
        var service = new DatacenterService(repository, Substitute.For<IPbsServerRepository>(), Substitute.For<IProxmoxClientFactory>(), arming,
            Substitute.For<IAuditService>(), Substitute.For<IHubNotifier>(), Substitute.For<IInventoryService>(), Substitute.For<IAccessContext>(),
            Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IWebLinksStore>(), Substitute.For<ISettingsService>(),
            TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()), new EndpointUrlRules(false),
            new NoClusterIdentityGuard());
        var user = new AppUser("u1", "u1@x", [], null, null) { TokenId = 7 };

        await service.DisarmAsync("dc1", user, CancellationToken.None);

        arming.Received(1).Disarm(user.ArmingId, Arg.Any<DatacenterRecord>());
        arming.DidNotReceive().Disarm(user.Id, Arg.Any<DatacenterRecord>());
    }

    [Test]
    public void Disarm_WhenLaboOrClientsDisarm_ShouldUseTheArmingId()
    {
        var root = RepositoryFiles.RepositoryRoot();
        Assert.Multiple(() =>
        {
            foreach (var file in new[] { "LaboService.cs", "ClientsService.cs", "DatacenterService.cs" })
                Assert.That(File.ReadAllText(Path.Combine(root, "Wilco.Api", "Services", file)), Does.Not.Contain("arming.Disarm(user.Id"), file);
        });
    }

    [Test]
    public void TimedOut_WhenOnlyTheLimitFired_ShouldBeATimeoutNotACancel()
    {
        using var caller = new CancellationTokenSource();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(caller.Token);
        limit.Cancel();
        Assert.That(NodeSshService.TimedOut(caller.Token, limit.Token), Is.True, "délai dépassé : 504");
        caller.Cancel();
        Assert.That(NodeSshService.TimedOut(caller.Token, limit.Token), Is.False, "annulée par la personne : reste une annulation");
    }

    [TestCase(typeof(NodesController), "SetConsoleAsync")]
    [TestCase(typeof(NetworkController), "SaveVlanAsync")]
    public void Route_WhenItWritesOneDatacenter_ShouldCheckTheRightOnThatDatacenter(Type controller, string action)
    {
        var function = controller.GetMethod(action)!.GetCustomAttributes(typeof(FunctionAttribute), true).Cast<FunctionAttribute>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(function.Function, Is.EqualTo(Capabilities.Datacenters));
            Assert.That(function.Check, Is.EqualTo(FunctionCheck.Datacenter));
        });
    }
}
