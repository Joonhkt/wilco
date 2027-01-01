using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class InfraScopeTasksTests
{
    [Test]
    public async Task Split_WhenAVmOfTheDatacenterIsOutsideTheScope_ShouldRefuseItLikeAMissingVmWithoutItsName()
    {
        // Account limited to one VM: a foreign VM of the same datacenter, requested in a bulk action, was refused as "not found"
        // but with its name (oracle: an absent VM comes back without a name).
        var datacenter = new DatacenterRecord { Id = "dc1", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var grant = new AccessGrant(Capabilities.VmPower, ScopeType.Vm, "dc1/101", "mine");
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.VmPower).Returns(AccessScope.Of([grant], Capabilities.VmPower));
        access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Of([grant with { Capability = Capabilities.Infrastructure }], Capabilities.Infrastructure));
        var inventory = Substitute.For<IInventoryService>();
        inventory.FindGuestAsync("dc1", 100, Arg.Any<CancellationToken>())
            .Returns(new GuestContext(datacenter, new GuestSummary { VmId = 100, Name = "foreign-secret", Node = "pve1", DatacenterId = "dc1", DatacenterName = "DC" }));
        inventory.FindGuestAsync("dc1", 9999, Arg.Any<CancellationToken>())
            .Returns<GuestContext>(_ => throw global::Wilco.Api.Exceptions.ApiException.NotFound("VM/CT 9999 introuvable dans « DC »."));
        var scope = new InfraScope(access, inventory, Substitute.For<IDatacenterRepository>(), new GuestCreationCache(TimeProvider.System),
            Substitute.For<IProxmoxClientFactory>(), Substitute.For<IAuditRepository>(), Substitute.For<ISettingsService>(), TimeProvider.System);

        var (allowed, refused) = await scope.SplitAsync(Capabilities.VmPower,
            [new GuestTarget { DatacenterId = "dc1", VmId = 100 }, new GuestTarget { DatacenterId = "dc1", VmId = 9999 }], CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(allowed, Is.Empty);
            Assert.That(refused.Select(r => r.Error?.Code), Is.All.EqualTo(ApiErrorCodes.NotFound));
            Assert.That(refused.Select(r => r.Name), Is.All.Null, "le nom d'une VM hors périmètre ne sort jamais");
        });
    }

    [Test]
    public void EnsureFunction_WhenFunctionHeldOnAnotherDatacenterOnly_ShouldRefuse()
    {
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.VmHa).Returns(AccessScope.Of([new AccessGrant(Capabilities.VmHa, ScopeType.Datacenter, "dc2", "DC2")], Capabilities.VmHa));
        var scope = new InfraScope(access, Substitute.For<IInventoryService>(), Substitute.For<IDatacenterRepository>(), new GuestCreationCache(TimeProvider.System),
            Substitute.For<IProxmoxClientFactory>(), Substitute.For<IAuditRepository>(), Substitute.For<ISettingsService>(), TimeProvider.System);
        var dc1 = new DatacenterRecord { Id = "dc1", Name = "DC1", ApiUrl = "https://203.0.113.10:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var dc2 = dc1 with { Id = "dc2", Name = "DC2" };

        var refused = Assert.Throws<global::Wilco.Api.Exceptions.ApiException>(() => scope.EnsureFunction(Capabilities.VmHa, dc1));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden), "le rôle détenu sur dc2 ne vaut pas sur dc1");
            Assert.DoesNotThrow(() => scope.EnsureFunction(Capabilities.VmHa, dc2));
        });
    }

    [Test]
    public async Task FilterTasks_WhenTheVmIdWasReusedByAVmOfThePool_ShouldHideTheTasksOfTheFormerVm()
    {
        var datacenter = new DatacenterRecord { Id = "dc1", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc1/acme", "acme")],
            Capabilities.Infrastructure));
        access.Scope(Capabilities.Pbs).Returns(AccessScope.Of([], Capabilities.Pbs));
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetGuestsAsync(datacenter, Arg.Any<CancellationToken>()).Returns([
            new GuestSummary { VmId = 108, Name = "neuve", Node = "pve1", Pool = "acme", DatacenterId = "dc1", DatacenterName = "DC" }
        ]);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([datacenter]);
        var born = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
        var creations = new GuestCreationCache(TimeProvider.System);
        creations.Fill("dc1", 108, born, born);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds).Returns(120);
        var scope = new InfraScope(access, inventory, datacenters, creations, Substitute.For<IProxmoxClientFactory>(), Substitute.For<IAuditRepository>(),
            settings, TimeProvider.System);

        TaskDto Task(string upid, DateTimeOffset at) =>
            new() { Upid = upid, DatacenterId = "dc1", DatacenterName = "DC", Node = "pve1", TargetId = "108", StartedAt = at };
        var seen = await scope.FilterTasksAsync([Task("before", born.AddHours(-2)), Task("birth", born), Task("after", born.AddMinutes(5))], CancellationToken.None);

        Assert.That(seen.Select(t => t.Upid), Is.EqualTo(new[] { "birth", "after" }), "les tâches de l'ancienne VM du n° 108 sont cachées");
    }

    [Test]
    public async Task FilterTasks_WhenTheDatacenterIsGone_ShouldNotPassItsTasksForThoseOfABackupServer()
    {
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Of([], Capabilities.Infrastructure));
        access.Scope(Capabilities.Pbs).Returns(AccessScope.Of([new AccessGrant(Capabilities.Pbs, ScopeType.All, null, null)], Capabilities.Pbs));
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        var scope = new InfraScope(access, Substitute.For<IInventoryService>(), datacenters, new GuestCreationCache(TimeProvider.System),
            Substitute.For<IProxmoxClientFactory>(), Substitute.For<IAuditRepository>(), Substitute.For<ISettingsService>(), TimeProvider.System);

        TaskDto Task(string upid, EndpointKind kind) =>
            new() { Upid = upid, DatacenterId = upid, DatacenterName = upid, Node = "n1", EndpointKind = kind, StartedAt = DateTimeOffset.UtcNow };
        var seen = await scope.FilterTasksAsync([Task("removed-datacenter", EndpointKind.Pve), Task("backup-server", EndpointKind.Pbs)], CancellationToken.None);

        Assert.That(seen.Select(t => t.Upid), Is.EqualTo(new[] { "backup-server" }));
    }

    [Test]
    public async Task FilterTasks_WhenTheTaskIsTheCreationOfTheVisibleVm_ShouldKeepIt()
    {
        // MCP: the birth recorded in the log (time to the millisecond) follows the start of the creation task (UPID, to the second);
        // the creation of the limited account's VM passed for the task of a previous VM.
        var datacenter = new DatacenterRecord { Id = "dc1", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc1/acme", "acme")],
            Capabilities.Infrastructure));
        access.Scope(Capabilities.Pbs).Returns(AccessScope.Of([], Capabilities.Pbs));
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetGuestsAsync(datacenter, Arg.Any<CancellationToken>()).Returns([
            new GuestSummary { VmId = 108, Name = "neuve", Node = "pve1", Pool = "acme", DatacenterId = "dc1", DatacenterName = "DC" }
        ]);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([datacenter]);
        var started = new DateTimeOffset(2026, 11, 17, 20, 19, 26, TimeSpan.Zero);
        var creations = new GuestCreationCache(TimeProvider.System);
        creations.Fill("dc1", 108, started.AddMilliseconds(400), started);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds).Returns(60);
        var scope = new InfraScope(access, inventory, datacenters, creations, Substitute.For<IProxmoxClientFactory>(), Substitute.For<IAuditRepository>(),
            settings, TimeProvider.System);

        TaskDto Task(string upid, string type, DateTimeOffset at, TaskState state = TaskState.Ok) =>
            new() { Upid = upid, DatacenterId = "dc1", DatacenterName = "DC", Node = "pve1", TargetId = "108", Type = type, StartedAt = at, State = state };
        var seen = await scope.FilterTasksAsync([Task("creation", "qmcreate", started), Task("former", "qmstart", started.AddHours(-1)),
            Task("former-creation", "qmcreate", started.AddHours(-2)), Task("failed", "qmcreate", started.AddSeconds(-1), TaskState.Error)], CancellationToken.None);

        Assert.That(seen.Select(t => t.Upid), Is.EqualTo(new[] { "creation" }), "sa création gardée, les tâches de la VM d'avant cachées");
    }
}
