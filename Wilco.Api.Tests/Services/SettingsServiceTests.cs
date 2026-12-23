using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Settings of the secured area: never through an API token.</summary>
[TestFixture]
public sealed class SettingsServiceTests
{
    private static SettingsService Service() =>
        new(null!, new ConfigurationBuilder().Build(), Substitute.For<IAuditService>(), TimeProvider.System, NoPasskeyGuard(),
            NullLogger<SettingsService>.Instance);

    /// <summary>Guard of passkey arming without any registered passkey.</summary>
    private static ProductionPasskeyGuard NoPasskeyGuard()
    {
        var stock = Substitute.For<Wilco.Connecteur.Zone.Passkeys.IStockPasskeys>();
        stock.ListerAsync(Arg.Any<CancellationToken>()).Returns([]);
        return new ProductionPasskeyGuard(new Wilco.Connecteur.Zone.Passkeys.ServicePasskeys("local", stock,
            Substitute.For<Wilco.Connecteur.Zone.Passkeys.IVerificateurPasskey>(), new Wilco.Connecteur.Zone.Passkeys.DefisPasskey(TimeProvider.System),
            new Wilco.Connecteur.Zone.Passkeys.RegistrePortees(TimeProvider.System), TimeProvider.System, NullLogger.Instance));
    }

    // Passkey arming of production turned on without an address or a passkey: refused (400) before any write (no database here).
    [Test]
    public void SetAsync_WhenProductionPasskeyNotReady_ShouldRefuseBeforeWriting() =>
        Assert.That(() => Service().SetAsync(ZoneSettings.ProductionPasskey.Key, "true", new AppUser("oid-admin", "admin@x", [], null, null), CancellationToken.None),
            Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(400));

    private static readonly AppUser ByToken = new("oid-admin", "admin@x", [], null, null) { TokenId = 7 };

    // The production passkey is not turned off by an API token (nor by a return to default); refusal before any write.
    [Test]
    public void SetAsync_WhenPasskeyKeyByToken_ShouldRefuse()
    {
        var service = Service();

        Assert.Multiple(() =>
        {
            Assert.That(() => service.SetAsync(ZoneSettings.ProductionPasskey.Key, "false", ByToken, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(403));
            Assert.That(() => service.ResetAsync(ZoneSettings.ConsoleDailyPasskey.Key, ByToken, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(403));
        });
    }

    [Test]
    public async Task AnnulationApresEcritureOublieQuandMemeLesSecrets()
    {
        string? forgotten = null;
        CancellationToken received = default;
        var provider = new ServiceCollection().AddSingleton(new AddressBoundSecret(LokiSettings.Url, "identifiant de Loki", ct =>
        {
            (forgotten, received) = ("oublié", ct);
            return Task.CompletedTask;
        })).BuildServiceProvider();
        var service = new SettingsService(null!, new ConfigurationBuilder().Build(), Substitute.For<IAuditService>(), TimeProvider.System, NoPasskeyGuard(),
            NullLogger<SettingsService>.Instance, provider);

        await service.ForgetBoundSecretsAsync(LokiSettings.Url, "https://loki.example.com:3100", "https://ailleurs.example.net:3100");

        Assert.Multiple(() =>
        {
            Assert.That(forgotten, Is.EqualTo("oublié"), "le secret lié à l'ancienne adresse est effacé");
            Assert.That(received.CanBeCanceled, Is.False, "l'effacement ne suit pas l'annulation de la requête");
        });
    }

    // Datacenters of the report mail: an unknown identifier is refused (400, it is named) before any write.
    [Test]
    public async Task SetAsync_WhenReportMailDatacenterUnknown_ShouldRefuseNamingIt()
    {
        var repository = Substitute.For<Wilco.Api.Data.IDatacenterRepository>();
        repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new Wilco.Api.Data.DatacenterRecord { Id = "dc1", Name = "A", ApiUrl = "", TokenId = "", TokenSecret = "" }]);
        var provider = new ServiceCollection().AddSingleton(repository).BuildServiceProvider();
        var service = new SettingsService(null!, new ConfigurationBuilder().Build(), Substitute.For<IAuditService>(), TimeProvider.System, NoPasskeyGuard(),
            NullLogger<SettingsService>.Instance, provider);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => service.SetAsync(RapportMailSettings.Datacenters.Key, "dc1,inconnu-9", new AppUser("oid-admin", "admin@x", [], null, null), CancellationToken.None));

        Assert.That(thrown!.Message, Does.Contain("inconnu-9"));
    }
}
