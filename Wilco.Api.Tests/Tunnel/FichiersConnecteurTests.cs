using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Wilco.Connecteur.Host;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>
///     Renewal of the connector certificate: the key and certificate read at startup always go together, even if the VM is cut off
///     between two writes (before: new key written first, cut = mismatched pair, connector to re-enroll).
/// </summary>
[TestFixture]
public sealed class FichiersConnecteurTests
{
    private string _Dossier = "";

    [SetUp]
    public void SetUp() => _Dossier = Directory.CreateTempSubdirectory("wilco-fichiers-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Dossier, true);

    private static (string Cle, string Certificat) Paire()
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificat = new CertificateRequest("CN=wilco-connecteur", cle, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (cle.ExportPkcs8PrivateKeyPem(), certificat.ExportCertificatePem());
    }

    private (string Cle, string Certificat) Installer()
    {
        var paire = Paire();
        File.WriteAllText(Path.Combine(_Dossier, "ma-cle.pem"), paire.Cle);
        File.WriteAllText(Path.Combine(_Dossier, "mon-certificat.pem"), paire.Certificat);
        return paire;
    }

    private void AssertPaireLisible(string certificatAttendu)
    {
        using var lu = X509Certificate2.CreateFromPemFile(Path.Combine(_Dossier, "mon-certificat.pem"), Path.Combine(_Dossier, "ma-cle.pem"));
        using var attendu = X509Certificate2.CreateFromPem(certificatAttendu);
        Assert.Multiple(() =>
        {
            Assert.That(lu.Thumbprint, Is.EqualTo(attendu.Thumbprint));
            Assert.That(lu.HasPrivateKey, Is.True);
            Assert.That(File.Exists(Path.Combine(_Dossier, "ma-cle.pem" + FichiersConnecteur.SuffixeAttente)), Is.False);
        });
    }

    [Test]
    public void EcrirePaire_WhenTheFilesHaveTheirOwnNames_ShouldReplaceBothUnderThoseNames()
    {
        Installer();
        var neuve = Paire();

        new FichiersConnecteur(_Dossier).EcrirePaire("ma-cle.pem", "mon-certificat.pem", neuve.Cle, neuve.Certificat);

        AssertPaireLisible(neuve.Certificat);
        Assert.That(File.Exists(Path.Combine(_Dossier, FichiersConnecteur.Cle)), Is.False, "clé écrite sous le nom par défaut, pas celui de la configuration");
        if (!OperatingSystem.IsWindows())
            Assert.That(File.GetUnixFileMode(Path.Combine(_Dossier, "ma-cle.pem")), Is.EqualTo(UnixFileMode.UserRead));
    }

    [Test]
    public void ReprendrePaire_WhenStoppedBeforeTheCertificate_ShouldKeepTheOldPair()
    {
        var ancienne = Installer();
        File.WriteAllText(Path.Combine(_Dossier, "ma-cle.pem" + FichiersConnecteur.SuffixeAttente), Paire().Cle);

        var reprise = new FichiersConnecteur(_Dossier).ReprendrePaire("ma-cle.pem", "mon-certificat.pem");

        Assert.That(reprise, Is.False);
        AssertPaireLisible(ancienne.Certificat);
    }

    [Test]
    public void ReprendrePaire_WhenStoppedAfterTheCertificate_ShouldFinishWithTheNewKey()
    {
        Installer();
        var neuve = Paire();
        File.WriteAllText(Path.Combine(_Dossier, "ma-cle.pem" + FichiersConnecteur.SuffixeAttente), neuve.Cle);
        File.WriteAllText(Path.Combine(_Dossier, "mon-certificat.pem"), neuve.Certificat);

        var reprise = new FichiersConnecteur(_Dossier).ReprendrePaire("ma-cle.pem", "mon-certificat.pem");

        Assert.That(reprise, Is.True);
        AssertPaireLisible(neuve.Certificat);
    }

    [Test]
    public void ReprendrePaire_WhenNothingIsPending_ShouldTouchNothing()
    {
        var ancienne = Installer();

        Assert.That(new FichiersConnecteur(_Dossier).ReprendrePaire("ma-cle.pem", "mon-certificat.pem"), Is.False);
        AssertPaireLisible(ancienne.Certificat);
    }
}
