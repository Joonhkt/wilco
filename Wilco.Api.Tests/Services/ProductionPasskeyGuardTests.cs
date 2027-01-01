using Entities.Constants;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Services;

/// <summary>Passkey arming of production: turned on only with a valid address and an active administrator passkey.</summary>
[TestFixture]
public sealed class ProductionPasskeyGuardTests
{
    private const string Origin = "https://wilco.example.com";

    private IStockPasskeys _Stock = null!;
    private ProductionPasskeyGuard _Guard = null!;

    [SetUp]
    public void SetUp()
    {
        _Stock = Substitute.For<IStockPasskeys>();
        _Stock.ListerAsync(Arg.Any<CancellationToken>()).Returns([]);
        var verificateur = Substitute.For<IVerificateurPasskey>();
        verificateur.Simule.Returns(false);
        _Guard = new ProductionPasskeyGuard(new ServicePasskeys("local", _Stock, verificateur, new DefisPasskey(TimeProvider.System),
            new RegistrePortees(TimeProvider.System), TimeProvider.System, NullLogger.Instance));
    }

    [TestCase("")]
    [TestCase("https://198.51.100.2:8082")]
    public async Task UpdateSetting_WhenProductionPasskeyWithoutOrigin_ShouldRefuse(string origin)
    {
        AdminPasskey(EtatPasskey.Active);

        Assert.That(await _Guard.RefusalAsync(ZoneSettings.ProductionPasskey, "true", origin, CancellationToken.None), Does.StartWith("Enregistrez d'abord l'adresse des passkeys et au moins une pa"));
    }

    [Test]
    public async Task UpdateSetting_WhenProductionPasskeyWithoutAnyPasskey_ShouldRefuse()
    {
        Assert.That(await _Guard.RefusalAsync(ZoneSettings.ProductionPasskey, "true", Origin, CancellationToken.None), Does.StartWith("Enregistrez d'abord l'adresse des passkeys et au moins une pa"));
        AdminPasskey(EtatPasskey.EnAttente);
        Assert.That(await _Guard.RefusalAsync(ZoneSettings.ProductionPasskey, "true", Origin, CancellationToken.None), Does.StartWith("Enregistrez d'abord l'adresse des passkeys et au moins une pa"),
            "une passkey en attente de contresignature ne signe rien");
    }

    [Test]
    public async Task UpdateSetting_WhenProductionPasskeyReady_ShouldSave()
    {
        AdminPasskey(EtatPasskey.Active);

        Assert.That(await _Guard.RefusalAsync(ZoneSettings.ProductionPasskey, "true", Origin, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task SwitchOffRefusal_WhenItWasNotOnOrAnotherSetting_ShouldNotAskForASignature()
    {
        var admin = new Wilco.Api.Auth.AppUser("admin", "admin@example.com", [UserRoles.DevOps], null, null);

        Assert.That(await _Guard.SwitchOffRefusalAsync(ZoneSettings.ProductionPasskey, "false", false, null, admin, CancellationToken.None), Is.Null, "déjà éteint");
        Assert.That(await _Guard.SwitchOffRefusalAsync(ZoneSettings.ConsolePasskey, "false", true, null, admin, CancellationToken.None), Is.Null, "autre réglage : non concerné");
    }

    private void AdminPasskey(EtatPasskey etat) =>
        _Stock.ListerAsync(Arg.Any<CancellationToken>()).Returns([
            new PasskeyConnue("p1", "admin", "Clé", [1], [2], 0, true, etat, DateTimeOffset.UnixEpoch, null, false)
        ]);

    [Test]
    public void OriginRefusal_WhenTheAddressIsEmptiedWhileTheArmingIsOn_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(_Guard.OriginRefusal(ZoneSettings.PasskeyOrigin, "", passkeyOn: true), Is.Not.Null);
            Assert.That(_Guard.OriginRefusal(ZoneSettings.PasskeyOrigin, "pas une adresse", passkeyOn: true), Is.Not.Null);
            Assert.That(_Guard.OriginRefusal(ZoneSettings.PasskeyOrigin, Origin, passkeyOn: true), Is.Null);
            Assert.That(_Guard.OriginRefusal(ZoneSettings.PasskeyOrigin, "", passkeyOn: false), Is.Null, "armement éteint : libre");
        });
    }
}
