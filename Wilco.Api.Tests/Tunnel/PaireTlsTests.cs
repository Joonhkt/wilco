using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.Host;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>
///     Renewed certificate of the connector: written into the state folder (/var/lib/wilco-connecteur/tls), never into
///     the read-only /etc/wilco-connecteur; at startup, that folder first, the configuration as fallback (previous installations intact).
/// </summary>
[TestFixture]
public sealed class PaireTlsTests
{
    private string _Racine = "";
    private string _Etc = "";
    private string _Tls = "";

    [SetUp]
    public void SetUp()
    {
        _Racine = Directory.CreateTempSubdirectory("wilco-pairetls-").FullName;
        _Etc = Directory.CreateDirectory(Path.Combine(_Racine, "etc")).FullName;
        _Tls = Path.Combine(_Racine, "etat", PaireTls.SousDossier);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Racine, true);

    private static (string Cle, string Certificat) Paire(DateTimeOffset debut)
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificat = new CertificateRequest("CN=wilco-connecteur", cle, HashAlgorithmName.SHA256)
            .CreateSelfSigned(debut, debut.AddDays(90));
        return (cle.ExportPkcs8PrivateKeyPem(), certificat.ExportCertificatePem());
    }

    private (string Certificat, string Cle) Enroler(DateTimeOffset debut)
    {
        var paire = Paire(debut);
        File.WriteAllText(Path.Combine(_Etc, "cle.pem"), paire.Cle);
        File.WriteAllText(Path.Combine(_Etc, "certificat.pem"), paire.Certificat);
        return (Path.Combine(_Etc, "certificat.pem"), Path.Combine(_Etc, "cle.pem"));
    }

    private static string Empreinte(string chemin) => X509Certificate2.CreateFromPem(File.ReadAllText(chemin)).Thumbprint;

    [Test]
    public void Choisir_WhenNoRenewalWasEverWritten_ShouldReadTheEnrolmentPair()
    {
        var (certificat, cle) = Enroler(DateTimeOffset.UtcNow.AddDays(-1));

        var choix = PaireTls.Choisir(certificat, cle, _Tls, NullLogger.Instance);

        Assert.That(choix, Is.EqualTo((certificat, cle, false)));
    }

    [Test]
    public void Ecrire_ThenChoisir_WhenTheRenewedPairIsNewer_ShouldReadTheStateFolderFirst()
    {
        var (certificat, cle) = Enroler(DateTimeOffset.UtcNow.AddDays(-80));
        var neuve = Paire(DateTimeOffset.UtcNow.AddMinutes(-5));

        Assert.That(PaireTls.Ecrire(_Tls, neuve.Cle, neuve.Certificat, NullLogger.Instance), Is.True);
        var choix = PaireTls.Choisir(certificat, cle, _Tls, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(choix.Renouvelee, Is.True);
            Assert.That(Path.GetDirectoryName(choix.Certificat), Is.EqualTo(_Tls));
            Assert.That(Empreinte(choix.Certificat), Is.EqualTo(X509Certificate2.CreateFromPem(neuve.Certificat).Thumbprint));
            Assert.That(Empreinte(certificat), Is.Not.EqualTo(Empreinte(choix.Certificat)), "/etc jamais réécrit");
            using var lu = X509Certificate2.CreateFromPemFile(choix.Certificat, choix.Cle);
            Assert.That(lu.HasPrivateKey, Is.True);
            if (!OperatingSystem.IsWindows())
            {
                Assert.That(File.GetUnixFileMode(choix.Cle), Is.EqualTo(UnixFileMode.UserRead));
                Assert.That(File.GetUnixFileMode(_Tls), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            }
        });
    }

    [Test]
    public void Choisir_WhenTheConnectorWasEnrolledAgainAfterARenewal_ShouldReadTheEnrolmentPair()
    {
        var ancienne = Paire(DateTimeOffset.UtcNow.AddDays(-30));
        PaireTls.Ecrire(_Tls, ancienne.Cle, ancienne.Certificat, NullLogger.Instance);
        var (certificat, cle) = Enroler(DateTimeOffset.UtcNow.AddMinutes(-1));

        var choix = PaireTls.Choisir(certificat, cle, _Tls, NullLogger.Instance);

        Assert.That(choix, Is.EqualTo((certificat, cle, false)));
    }

    [Test]
    public void Choisir_WhenTheRenewedPairDoesNotMatch_ShouldFallBackToTheEnrolmentPair()
    {
        var (certificat, cle) = Enroler(DateTimeOffset.UtcNow.AddDays(-80));
        var neuve = Paire(DateTimeOffset.UtcNow);
        PaireTls.Ecrire(_Tls, neuve.Cle, neuve.Certificat, NullLogger.Instance);
        File.Delete(Path.Combine(_Tls, "cle.pem"));
        File.WriteAllText(Path.Combine(_Tls, "cle.pem"), Paire(DateTimeOffset.UtcNow).Cle);

        var choix = PaireTls.Choisir(certificat, cle, _Tls, NullLogger.Instance);

        Assert.That(choix, Is.EqualTo((certificat, cle, false)));
    }

    [Test]
    public void Choisir_WhenARenewalWasCutAfterTheCertificate_ShouldFinishItAndReadIt()
    {
        var (certificat, cle) = Enroler(DateTimeOffset.UtcNow.AddDays(-80));
        var neuve = Paire(DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_Tls);
        File.WriteAllText(Path.Combine(_Tls, "cle.pem" + FichiersConnecteur.SuffixeAttente), neuve.Cle);
        File.WriteAllText(Path.Combine(_Tls, "certificat.pem"), neuve.Certificat);

        var choix = PaireTls.Choisir(certificat, cle, _Tls, NullLogger.Instance);

        Assert.That(choix.Renouvelee, Is.True);
        using var lu = X509Certificate2.CreateFromPemFile(choix.Certificat, choix.Cle);
        Assert.That(lu.Thumbprint, Is.EqualTo(X509Certificate2.CreateFromPem(neuve.Certificat).Thumbprint));
    }

    [Test]
    public void Ecrire_WhenTheFolderCannotBeWritten_ShouldLogAClearErrorAndNotThrow()
    {
        // A file in place of the state folder: certain write refusal, even as root (chmod would not be enough).
        var bloque = Path.Combine(_Racine, "bloque");
        File.WriteAllText(bloque, "");
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var neuve = Paire(DateTimeOffset.UtcNow);

        var ecrit = PaireTls.Ecrire(Path.Combine(bloque, PaireTls.SousDossier), neuve.Cle, neuve.Certificat, logger);

        Assert.That(ecrit, Is.False);
        logger.Received(1).Log(LogLevel.Error, Arg.Any<EventId>(), Arg.Any<object>(), Arg.Any<Exception?>(), Arg.Any<Func<object, Exception?, string>>());
    }

    [Test]
    public void Dossier_ShouldBeTheTlsFolderOfTheStateFolder() =>
        Assert.That(PaireTls.Dossier(new OptionsHote()), Is.EqualTo("/var/lib/wilco-connecteur/tls"));
}
