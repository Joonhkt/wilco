using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     RPCA P2 break: "Connect" (no. 4455, 4456, 4457) runs root in the proxy VM through the QEMU agent: on top of the action's role, the
///     right for Docker's root actions ("VM command") on the targeted VM, scope of a limited account included; checked before any read.
/// </summary>
[TestFixture]
public sealed class ReverseProxyAccountRightsTests
{
    [TestCase(typeof(ReverseProxyReadAccountController), nameof(ReverseProxyReadAccountController.InstallAsync))]
    [TestCase(typeof(ReverseProxyAccountController), nameof(ReverseProxyAccountController.InstallReadWriteAsync))]
    [TestCase(typeof(ReverseProxyAccountController), nameof(ReverseProxyAccountController.RemoveAsync))]
    public void Action_WhenItRunsRootInTheProxyVm_ShouldNeedTheCommandsGrantOfAKey(Type controller, string action)
    {
        var method = controller.GetMethod(action)!;

        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Roles), Is.Not.Empty, "rôle de l'action gardé");
            Assert.That(method.GetCustomAttribute<NeedsCommandsGrantAttribute>(), Is.Not.Null, "clé d'API : droit « commandes » coché exprès");
        });
    }

    [TestCase(ReverseProxyAccountStep.Read)]
    [TestCase(ReverseProxyAccountStep.ReadWrite)]
    [TestCase(ReverseProxyAccountStep.RemoveWrite)]
    public async Task InstallAsync_WhenIntegrationsWithoutCommandOnTheVm_ShouldBeForbiddenBeforeAnything(ReverseProxyAccountStep step)
    {
        var (service, commands, store) = Create([
            new AccessGrant(Capabilities.IntegrationsManage, ScopeType.All, null, null), new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)
        ]);

        var refusal = await Assert.ThrowsAsync<ApiException>(() => service.InstallAsync("p1", step, Request(), new AppUser("u1", "alice", [], null, null), CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Does.Contain(FunctionCatalog.Find(Capabilities.VmCommand)!.Label));
            Assert.That(store.Reads, Is.Zero, "proxy pas même lu");
            await commands.DidNotReceiveWithAnyArgs().RunAsync(default!, default, default!, default!, default);
        });
    }

    [Test]
    public async Task InstallAsync_WhenTheVmIsOutsideTheLimitedPerimeter_ShouldBeNotFoundBeforeAnything()
    {
        var (service, commands, store) = Create([
            new AccessGrant(Capabilities.IntegrationsManage, ScopeType.All, null, null), new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc1/other", null),
            new AccessGrant(Capabilities.VmCommand, ScopeType.Pool, "dc1/other", null)
        ]);

        var refusal = await Assert.ThrowsAsync<ApiException>(() => service.InstallAsync("p1", ReverseProxyAccountStep.Read, Request(), new AppUser("u1", "alice", [], null, null), CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status404NotFound), "VM hors du périmètre : rien n'est révélé");
            Assert.That(refusal?.Message, Does.Not.Contain("proxy-a"));
            Assert.That(store.Reads, Is.Zero, "proxy pas même lu");
            await commands.DidNotReceiveWithAnyArgs().RunAsync(default!, default, default!, default!, default);
        });
    }

    private static ReverseProxyAccountRequest Request() =>
        new() { Command = "id", DatacenterId = "dc1", VmId = 101, Identity = new GuestIdentity("dc1", 101, "proxy-a", null, "uuid") };

    private static (ReverseProxyAccountService Service, IGuestCommandService Commands, CountingStore Store) Create(IReadOnlyList<AccessGrant> grants)
    {
        var access = Substitute.For<IAccessContext>();
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = grants });
        var inventory = Substitute.For<IInventoryService>();
        inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(TestData.Datacenter("dc1"),
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "dc1", VmId = 101, Type = GuestType.Qemu, Name = "proxy-a", Node = "pve1", Pool = "acme" }));
        var guard = new FunctionGuard(access, inventory, Substitute.For<IAuditService>(), Substitute.For<ICurrentUserAccessor>(), Substitute.For<IPbsScope>(),
            Substitute.For<IPbsServerRepository>());
        var store = new CountingStore();
        var commands = Substitute.For<IGuestCommandService>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(ReverseProxySettings.WriteUser).Returns("wilco");
        var service = new ReverseProxyAccountService(store, Substitute.For<IReverseProxyWriteService>(), Substitute.For<IReverseProxyService>(), null!,
            Substitute.For<IGuestServicesService>(), inventory, Substitute.For<INetworkService>(), Substitute.For<IProxmoxClientFactory>(), commands, null!, null!, settings,
            Substitute.For<IAuditService>(), Substitute.For<IGuestOperationsService>(), guard, NullLogger<ReverseProxyAccountService>.Instance);
        return (service, commands, store);
    }

    /// <summary>Proxy database that counts its reads (internal interface: no substitute).</summary>
    private sealed class CountingStore : IReverseProxyStore
    {
        public int Reads { get; private set; }

        public Task<IReadOnlyList<ReverseProxyDto>> GetAllAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<ReverseProxyTarget>> GetTargetsAsync(CancellationToken ct)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<ReverseProxyTarget>>([]);
        }

        public Task<ReverseProxyDto?> SaveAsync(string? id, ReverseProxyRequest request, string by, CancellationToken ct) => throw new NotSupportedException();

        public Task<ReverseProxyDto?> DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task ForgetSecretAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct) => throw new NotSupportedException();
    }
}
