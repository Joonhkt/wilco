using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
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

    private static (ProxmoxIdentityService Service, ICoffreSecrets Coffre) Build()
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("dc1", DatacenterProtection.Production));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(60);
        var coffre = Substitute.For<ICoffreSecrets>();
        coffre.Lire(Arg.Any<CleSecret>()).Returns("provision");
        // Like the real vault: once erased, the token is no longer read.
        coffre.When(c => c.Effacer(Arg.Any<CleSecret>())).Do(_ => coffre.Lire(Arg.Any<CleSecret>()).Returns((string?)null));
        var service = new ProxmoxIdentityService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, datacenters, new Local(), coffre,
            Substitute.For<IAuditService>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        return (service, coffre);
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

    private sealed class Local : IProvisioningAccessFactory
    {
        public IProxmoxAccess OpenProvisioning(DatacenterRecord datacenter, string tokenSecret, TimeSpan timeout) => throw new InvalidOperationException();

        public bool IsRemote(DatacenterRecord datacenter) => false;

        public Task<BilanProvisionnement> ProvisionRemoteAsync(DatacenterRecord datacenter, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
            CancellationToken ct, string? mode = null) => throw new InvalidOperationException();
    }
}
