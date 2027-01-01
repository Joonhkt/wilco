using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Rollback of identities: after "Stop only", the block says "Stopped" and lists the kept accounts; after "Stop and delete", nothing.</summary>
[TestFixture]
public sealed class ProxmoxIdentityStoppedTests
{
    private static readonly AppUser _User = new("jules", "jules@example.net", [], null, null);

    private static ProvisioningReport Report() => new(0, 0, 0, 0, 0, 0, [], true,
    [
        new ProvisionedAccount("paul@wilco", "u1", "wilco-operateur", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), "ready"),
        new ProvisionedAccount("zoe@wilco", "u2", "wilco-operateur", new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), "renew"),
        new ProvisionedAccount("max@wilco", "u3", "wilco-operateur", 0, "removed")
    ]);

    private static (ProxmoxIdentityService Service, ICoffreSecrets Coffre) Build(ICoffreSecrets? vault = null, IArmingService? arming = null)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("dc1", DatacenterProtection.Production));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(60);
        var coffre = vault ?? Substitute.For<ICoffreSecrets>();
        if (vault is null)
            coffre.Lire(Arg.Any<CleSecret>()).Returns("provision");
        // Like the real vault: once erased, the token is no longer read.
        if (vault is null)
            coffre.When(c => c.Effacer(Arg.Any<CleSecret>())).Do(_ => coffre.Lire(Arg.Any<CleSecret>()).Returns((string?)null));
        var service = new ProxmoxIdentityService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, datacenters, new Local(), coffre,
            Substitute.For<IAuditService>(), settings, TimeProvider.System, NullLoggerFactory.Instance, arming: arming);
        return (service, coffre);
    }

    [Test]
    public async Task StopAsync_WhenTheArmingEndsWhileWaitingForTheTurn_ShouldRefuseAndEraseNothing()
    {
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true, false);
        var (service, coffre) = Build(arming: arming);
        using var _ = service;

        await Assert.ThatAsync(async () => await service.StopAsync("dc1", new IdentityStopRequest { Mode = "stop" }, _User, CancellationToken.None),
            Throws.InstanceOf<ApiException>());

        coffre.DidNotReceive().Effacer(Arg.Any<CleSecret>());
    }

    [Test]
    public async Task PbsStopAsync_WhenTheArmingEndsWhileWaitingForTheTurn_ShouldRefuseAndEraseNothing()
    {
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true, false);
        var servers = Substitute.For<IPbsServerRepository>();
        servers.GetAsync("pbs1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("pbs1", DatacenterProtection.Production) with { Kind = EndpointKind.Pbs });
        var coffre = Substitute.For<ICoffreSecrets>();
        coffre.Lire(Arg.Any<CleSecret>()).Returns("provision");
        using var service = new PbsIdentityService(null!, servers, null!, null!, new Local(), coffre, Substitute.For<IAuditService>(),
            Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<PbsIdentityService>.Instance, arming: arming);

        await Assert.ThatAsync(async () => await service.StopAsync("pbs1", new IdentityStopRequest { Mode = "stop" }, _User, CancellationToken.None),
            Throws.InstanceOf<ApiException>());

        coffre.DidNotReceive().Effacer(Arg.Any<CleSecret>());
    }

    [Test]
    public async Task GetAsync_WhenStoppedKeepingAccounts_ShouldBeStoppedWithTheKeptAccountsAndTheirExpiry()
    {
        var (service, coffre) = Build();
        using var _ = service;
        service.Remember("dc1", true, Report(), null, new Dictionary<string, ProxmoxWishBuilder.PersonInfo>());

        await service.StopAsync("dc1", new IdentityStopRequest { Mode = "stop" }, _User, CancellationToken.None);
        var block = await service.GetAsync("dc1", _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(coffre.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(ICoffreSecrets.Effacer)), Is.EqualTo(1), "le niveau 1 efface toujours le jeton de création");
            Assert.That(block.State, Is.EqualTo(IdentityBlockState.Stopped));
            Assert.That(block.Accounts.Select(a => a.UserId), Is.EquivalentTo(new[] { "paul@wilco", "zoe@wilco" }), "le compte déjà retiré n'est pas gardé");
            Assert.That(block.Accounts.All(a => a.TokenEnd is not null), Is.True);
        });
    }

    [Test]
    public async Task GetAsync_WhenAPassWithoutTokenFollowsTheStop_ShouldStayStoppedUntilAPassRunsAgain()
    {
        var (service, _) = Build();
        using var _ = service;
        service.Remember("dc1", true, Report(), null, new Dictionary<string, ProxmoxWishBuilder.PersonInfo>());
        await service.StopAsync("dc1", new IdentityStopRequest { Mode = "stop" }, _User, CancellationToken.None);

        // Pass without a token (remote connector): the kept accounts stay shown.
        service.Remember("dc1", false, null, null, new Dictionary<string, ProxmoxWishBuilder.PersonInfo>());
        var stillStopped = await service.GetAsync("dc1", _User, CancellationToken.None);
        // Token pasted back, a pass runs: no more "Stopped".
        service.Remember("dc1", true, Report(), null, new Dictionary<string, ProxmoxWishBuilder.PersonInfo>());
        var back = await service.GetAsync("dc1", _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(stillStopped.State, Is.EqualTo(IdentityBlockState.Stopped));
            Assert.That(back.State, Is.Not.EqualTo(IdentityBlockState.Stopped));
        });
    }

    // Tokens erased because the address of the datacenter changed: the block says it, and the stop goes back to the shared token.
    [Test]
    public async Task GetAsync_WhenTheTokensWereErasedWithTheAddress_ShouldAskForTheTokenAgainUntilTheStop()
    {
        var vault = new AdressesDatacenterTests.CoffreMemoire();
        vault.Ecrire(CleSecret.DuProvisionnement("dc1"), "provision");
        var (service, _) = Build(vault);
        using var _ = service;
        AdressesJetons.Changer(vault, "dc1", ["https://10.0.0.1:8006"], ["https://10.9.0.1:8006"], 1, marquer: true);

        var erased = await service.GetAsync("dc1", _User, CancellationToken.None);
        await service.StopAsync("dc1", new IdentityStopRequest { Mode = "stop" }, _User, CancellationToken.None);
        var stopped = await service.GetAsync("dc1", _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(erased.State, Is.EqualTo(IdentityBlockState.ReadFailed));
            Assert.That(erased.Error, Is.EqualTo(Messages.Identities_Error_TokenAgain));
            Assert.That(stopped.Error, Is.Null);
            Assert.That(AdressesJetons.IdentitesActives(vault, "dc1"), Is.False);
        });
    }

    private sealed class Local : IProvisioningAccessFactory
    {
        public IProxmoxAccess OpenProvisioning(DatacenterRecord datacenter, string tokenSecret, TimeSpan timeout) => throw new InvalidOperationException();

        public bool IsRemote(DatacenterRecord datacenter) => false;

        public Task<BilanProvisionnement> ProvisionRemoteAsync(DatacenterRecord datacenter, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
            CancellationToken ct, string? mode = null) => throw new InvalidOperationException();
    }
}
