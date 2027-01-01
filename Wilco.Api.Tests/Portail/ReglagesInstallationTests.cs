using Entities.Settings;
using Microsoft.Extensions.Configuration;
using Wilco.Api.Portail;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;

namespace Wilco.Api.Tests.Portail;

/// <summary>Installation settings: portal screens pushed, portal on another host, tunnel read before the host starts.</summary>
[TestFixture]
public sealed class ReglagesInstallationTests
{
    private static ISettingsService Reglages(params (SettingDefinition Definition, string Valeur)[] valeurs)
    {
        var service = Substitute.For<ISettingsService>();
        service.GetText(Arg.Any<SettingDefinition>()).Returns(call => valeurs.FirstOrDefault(v => v.Definition.Key == call.Arg<SettingDefinition>().Key).Valeur ?? "");
        service.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => long.Parse(valeurs.FirstOrDefault(v => v.Definition.Key == call.Arg<SettingDefinition>().Key).Valeur
                                                                                     ?? call.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        return service;
    }

    private static IConfiguration Configuration(params (string Cle, string Valeur)[] valeurs) =>
        new ConfigurationBuilder().AddInMemoryCollection(valeurs.ToDictionary(v => v.Cle, v => (string?)v.Valeur)).Build();

    [Test]
    public void ReglagesEcrans_WhenSettingsAreSet_ShouldPushThresholdStaleAgeAndSupportLink()
    {
        var reglages = Reglages((PortailSettings.ScreenAlertPercent, "85"), (PortailSettings.ScreenStaleSeconds, "90"), (IdentitySettings.SupportUrl, " https://aide.example.com "));

        var poussees = SynchroPortail.ReglagesEcrans(reglages);

        Assert.Multiple(() =>
        {
            Assert.That(poussees.SeuilAlertePourcent, Is.EqualTo(85));
            Assert.That(poussees.DonneesAnciennesSecondes, Is.EqualTo(90));
            Assert.That(poussees.ContactSupport, Is.EqualTo("https://aide.example.com"));
            Assert.That(poussees.EstValide(), Is.True);
        });
    }

    [Test]
    public void ReglagesEcrans_WhenNothingIsSet_ShouldPushTheDefaultsWithoutContact()
    {
        var poussees = SynchroPortail.ReglagesEcrans(Reglages());

        Assert.Multiple(() =>
        {
            Assert.That(poussees.SeuilAlertePourcent, Is.EqualTo(90));
            Assert.That(poussees.DonneesAnciennesSecondes, Is.EqualTo(30));
            Assert.That(poussees.ContactSupport, Is.Null);
        });
    }

    [Test]
    public void Lire_WhenRemoteAddressAndFingerprintAreSet_ShouldPreferThemToTheConfiguration()
    {
        var configuration = Configuration(("Portail:Adresse", "wss://portail:7424/sync"), ("Portail:Certificat", "c"), ("Portail:Cle", "k"),
            ("Portail:EmpreintesPortail", "AA:BB"));
        var reglages = Reglages((PortailSettings.RemoteAddress, "wss://portail.example.com:7424/sync"), (PortailSettings.RemoteFingerprint, "CC:DD, EE:FF"));

        var options = OptionsLienPortail.Lire(configuration, reglages);

        Assert.Multiple(() =>
        {
            Assert.That(options?.Adresse.Host, Is.EqualTo("portail.example.com"));
            Assert.That(options?.EmpreintesPortail, Is.EqualTo(new[] { "CC:DD", "EE:FF" }));
        });
    }

    [Test]
    public void Lire_WhenRemoteSettingsAreEmpty_ShouldKeepTheStackPortal()
    {
        var configuration = Configuration(("Portail:Adresse", "wss://portail:7424/sync"), ("Portail:Certificat", "c"), ("Portail:Cle", "k"),
            ("Portail:EmpreintesPortail", "AA:BB"));

        var options = OptionsLienPortail.Lire(configuration, Reglages());

        Assert.Multiple(() =>
        {
            Assert.That(options?.Adresse.Host, Is.EqualTo("portail"));
            Assert.That(options?.EmpreintesPortail, Is.EqualTo(new[] { "AA:BB" }));
        });
    }

    [Test]
    public void Lire_WhenRemoteAddressIsNotWss_ShouldGiveNoLink()
    {
        var configuration = Configuration(("Portail:Adresse", "wss://portail:7424/sync"), ("Portail:Certificat", "c"), ("Portail:Cle", "k"),
            ("Portail:EmpreintesPortail", "AA:BB"));

        Assert.That(OptionsLienPortail.Lire(configuration, Reglages((PortailSettings.RemoteAddress, "http://portail.example.com/sync"))), Is.Null);
    }

    [Test]
    public void AvecReglages_WhenSettingsOpenTheTunnel_ShouldOpenItAndNameTheCertificateAfterTheAddress()
    {
        var fermees = new OptionsTunnel();

        var ouvertes = fermees.AvecReglages(true, " wss://wilco.example.com:7424/tunnel ");

        Assert.Multiple(() =>
        {
            Assert.That(fermees.Ports, Is.Empty);
            Assert.That(ouvertes.Ports, Is.EqualTo(new[] { 7424 }));
            Assert.That(ouvertes.Noms(), Is.EqualTo(new[] { "wilco.example.com", "localhost" }));
        });
    }

    [Test]
    public void AvecReglages_WhenSettingsAreClosedAndEmpty_ShouldKeepTheConfiguration()
    {
        var configuree = new OptionsTunnel { Ouvrir = true, Adresse = "wss://config.example.com:7424/tunnel" };

        var options = configuree.AvecReglages(false, "");

        Assert.Multiple(() =>
        {
            Assert.That(options.Ouvrir, Is.True, "une configuration qui ouvre garde la main");
            Assert.That(options.Adresse, Is.EqualTo("wss://config.example.com:7424/tunnel"));
        });
    }

    [Test]
    public void Lire_WhenTheDatabaseIsUnreachable_ShouldLeaveTheTunnelClosedWithoutStoppingTheApi()
    {
        var configuration = Configuration(("ConnectionStrings:Wilco", "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1"));

        var (ouvert, adresse) = ReglagesTunnelDemarrage.Lire(configuration);

        Assert.Multiple(() =>
        {
            Assert.That(ouvert, Is.False);
            Assert.That(adresse, Is.Null);
        });
    }
}
