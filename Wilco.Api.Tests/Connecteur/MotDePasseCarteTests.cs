using Wilco.Connecteur;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Password of a management card as seen by the order: a reference to the vault, read by the connector; never a value in a text.</summary>
public sealed class MotDePasseCarteTests
{
    private const string Secret = "mot-de-passe-de-la-carte";

    [Test]
    public void Resoudre_WhenTheCardIsSaved_ShouldReadTheVaultAndNeverShowTheValue()
    {
        var coffre = Substitute.For<ICoffreSecrets>();
        var cle = CleSecret.DeLaCarte("dc1", "pve1");
        coffre.Lire(cle).Returns(Secret);
        var reference = MotDePasseCarte.AuCoffre(cle);

        Assert.Multiple(() =>
        {
            Assert.That(reference.Resoudre(coffre), Is.EqualTo(Secret));
            Assert.That(reference.Resoudre(null), Is.Null, "sans coffre, rien");
            Assert.That(reference.ToString(), Is.EqualTo("coffre:Carte/dc1/pve1"));
        });
    }

    [TestCase("https://10.0.0.1/", ExpectedResult = Secret)]
    [TestCase("https://10.0.0.2/", ExpectedResult = null)]
    [TestCase(null, ExpectedResult = Secret, Description = "kept before the address was noted")]
    public string? Resoudre_WhenTheAddressChanged_ShouldNotGiveTheNewPasswordToThePreviousOne(string? noted)
    {
        var coffre = Substitute.For<ICoffreSecrets>();
        coffre.Lire(CleSecret.DeLaCarte("dc1", "pve1")).Returns(Secret);
        coffre.Lire(CleSecret.DeLAdresseDeLaCarte("dc1", "pve1")).Returns(noted);

        return MotDePasseCarte.AuCoffre("dc1", "pve1", "https://10.0.0.1/").Resoudre(coffre);
    }

    [Test]
    public void ToString_WhenThePasswordWasTyped_ShouldHideIt()
    {
        var saisi = MotDePasseCarte.Saisi(Secret);

        Assert.Multiple(() =>
        {
            Assert.That(saisi.ToString(), Does.Not.Contain(Secret));
            Assert.That(saisi.Resoudre(null), Is.EqualTo(Secret), "un essai n'a pas besoin du coffre");
            Assert.That(saisi.Cle, Is.Null);
        });
    }

    [Test]
    public void DeLaCleSsh_WhenWritten_ShouldNameTheMaintenanceKeyWithoutItsValue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CleSecret.DeLaCleSsh().Texte, Is.EqualTo("Maintenance/ssh"));
            Assert.Throws<ArgumentException>(() => CleSecret.DeLaCarte("dc1", "a/b"));
        });
    }

    [Test]
    public async Task GetAsync_WhenThePasswordIsMissingFromTheVault_ShouldRefuseBeforeAnyRequest()
    {
        var http = Substitute.For<IHttpClientFactory>();
        var transport = new RedfishTransport(http, Substitute.For<IConnecteurSettings>(), TimeProvider.System, Substitute.For<ICoffreSecrets>());
        var cible = new RedfishCible("pve1", new Uri("https://bmc.test"), "root", MotDePasseCarte.AuCoffre(CleSecret.DeLaCarte("dc1", "pve1")), null);

        var error = await Assert.ThrowsAsync<RedfishException>(() => transport.GetAsync(cible, new Uri("https://bmc.test/redfish/v1"), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("pve1").And.Contain("coffre"));
            http.DidNotReceiveWithAnyArgs().CreateClient(default!);
        });
    }
}
