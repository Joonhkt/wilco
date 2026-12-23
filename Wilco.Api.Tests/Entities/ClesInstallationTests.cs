using System.Security.Cryptography.X509Certificates;
using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "cles" volume (installation without .env): secrets generated only once, never rewritten, never written to a log,
///     readable by the owner only; the interface only gets its subfolder.
/// </summary>
[TestFixture]
public sealed class ClesInstallationTests
{
    private string _Dossier = null!;

    [SetUp]
    public void SetUp() => _Dossier = Directory.CreateTempSubdirectory("wilco-cles-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Dossier, true);

    private string Fichier(string sousDossier, string nom) => Path.Combine(_Dossier, sousDossier, nom);

    private string Lire(string sousDossier, string nom) => File.ReadAllText(Fichier(sousDossier, nom));

    private IEnumerable<string> Secrets() =>
    [
        Lire(ClesInstallation.SousDossierBase, ClesInstallation.FichierBase),
        Lire(ClesInstallation.SousDossierApi, ClesInstallation.FichierMaitre),
        Lire(ClesInstallation.SousDossierWeb, ClesInstallation.FichierSignature),
        Lire(ClesInstallation.SousDossierWeb, ClesInstallation.FichierCookiesMotDePasse),
        Convert.ToBase64String(File.ReadAllBytes(Fichier(ClesInstallation.SousDossierWeb, ClesInstallation.FichierCookies)))
    ];

    [Test]
    public void Generer_WhenVolumeIsEmpty_ShouldCreateEveryKeyInItsSubfolder()
    {
        var produites = ClesInstallation.Generer(_Dossier);

        Assert.That(produites.Select(p => p.Fichier), Is.EquivalentTo(new[]
        {
            "base/postgres", "api/maitre", "web/signature", "web/cookies.motdepasse", "web/cookies.pfx"
        }));
        Assert.That(produites.Select(p => p.Statut), Is.All.EqualTo(StatutCle.Creee));
        Assert.That(Secrets(), Is.All.Not.Empty);
    }

    [Test]
    public void Generer_WhenKeysAreGenerated_ShouldHaveAtLeast256BitsOfEntropyAndBeValid()
    {
        ClesInstallation.Generer(_Dossier);

        Assert.That(Convert.FromHexString(Lire("base", "postgres")), Has.Length.GreaterThanOrEqualTo(32));
        Assert.That(Convert.FromBase64String(Lire("api", "maitre")), Has.Length.EqualTo(32));
        Assert.That(LocalAuth.DecodeSigningKey(Lire("web", "signature")), Has.Length.GreaterThanOrEqualTo(48));
        Assert.That(Convert.FromHexString(Lire("web", "cookies.motdepasse")), Has.Length.GreaterThanOrEqualTo(32));
        using var certificat = X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(Fichier("web", "cookies.pfx")), Lire("web", "cookies.motdepasse"));
        Assert.That(certificat.HasPrivateKey, Is.True);
    }

    [Test]
    public void NouveauxSecrets_WhenDrawnManyTimes_ShouldNeverRepeat()
    {
        var tirages = Enumerable.Range(0, 200)
            .SelectMany(_ => new[] { ClesInstallation.NouveauMotDePasse(), ClesInstallation.NouvelleCleMaitre(), ClesInstallation.NouvelleCleSignature() })
            .ToList();

        Assert.That(tirages.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(tirages.Count));
    }

    [Test]
    public void Generer_WhenRunASecondTime_ShouldKeepEveryFileUnchanged()
    {
        ClesInstallation.Generer(_Dossier);
        var avant = Secrets().ToList();

        var produites = ClesInstallation.Generer(_Dossier);

        Assert.That(produites.Select(p => p.Statut), Is.All.EqualTo(StatutCle.Gardee));
        Assert.That(Secrets(), Is.EqualTo(avant));
    }

    [Test]
    public void Generer_WhenAFileAlreadyExists_ShouldNeverOverwriteIt()
    {
        Directory.CreateDirectory(Path.Combine(_Dossier, "api"));
        var existante = Convert.ToBase64String(new byte[32]);
        File.WriteAllText(Fichier("api", "maitre"), existante);

        var produites = ClesInstallation.Generer(_Dossier);

        Assert.That(Lire("api", "maitre"), Is.EqualTo(existante));
        Assert.That(produites.Single(p => p.Fichier == "api/maitre").Statut, Is.EqualTo(StatutCle.Gardee));
    }

    [Test]
    public void Generer_WhenFilesAreWritten_ShouldBeReadableByTheOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Droits Unix seulement.");
            return;
        }

        ClesInstallation.Generer(_Dossier);

        foreach (var sousDossier in new[] { "base", "api", "web" })
        {
            Assert.That(File.GetUnixFileMode(Path.Combine(_Dossier, sousDossier)),
                Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), sousDossier);
            foreach (var fichier in Directory.GetFiles(Path.Combine(_Dossier, sousDossier)))
                Assert.That(File.GetUnixFileMode(fichier), Is.EqualTo(UnixFileMode.UserRead), fichier);
        }
    }

    [Test]
    public void Generer_WhenReported_ShouldNeverContainASecretValue()
    {
        var produites = ClesInstallation.Generer(_Dossier);
        var journal = string.Join("\n", produites.Select(p => p.ToString()));

        foreach (var secret in Secrets())
            Assert.That(journal, Does.Not.Contain(secret));
        Assert.That(journal, Does.Contain("api/maitre"));
    }

    [Test]
    public void PourApi_WhenOnlyTheVolumeHoldsTheKeys_ShouldFillConfigurationFromIt()
    {
        ClesInstallation.Generer(_Dossier);
        var configuration = new Dictionary<string, string?> { ["ConnectionStrings:Wilco"] = "Host=postgres;Database=wilco;Username=wilco;Password=" };

        var valeurs = ClesLecture.PourApi(_Dossier, configuration.GetValueOrDefault);

        Assert.That(valeurs["Encryption:MasterKey"], Is.EqualTo(Lire("api", "maitre")));
        Assert.That(valeurs["Authentication:LocalSigningKey"], Is.EqualTo(Lire("web", "signature")));
        var chaine = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = valeurs["ConnectionStrings:Wilco"] };
        Assert.That(chaine["Password"], Is.EqualTo(Lire("base", "postgres")));
        Assert.That(chaine["Host"], Is.EqualTo("postgres"));
        Assert.That(chaine["Username"], Is.EqualTo("wilco"));
    }

    [Test]
    public void PourApi_WhenTheVolumeIsAbsent_ShouldKeepTheEnvironmentAsFallback()
    {
        var configuration = new Dictionary<string, string?> { ["Encryption:MasterKey"] = "abc" };

        var valeurs = ClesLecture.PourApi(Path.Combine(_Dossier, "absent"), configuration.GetValueOrDefault);

        Assert.That(valeurs, Is.Empty);
    }

    [Test]
    public void PourApi_WhenEnvironmentEqualsTheVolume_ShouldAcceptIt()
    {
        ClesInstallation.Generer(_Dossier);
        var configuration = new Dictionary<string, string?>
        {
            ["Encryption:MasterKey"] = Lire("api", "maitre"),
            ["ConnectionStrings:Wilco"] = "Host=postgres;Password=" + Lire("base", "postgres")
        };

        Assert.DoesNotThrow(() => ClesLecture.PourApi(_Dossier, configuration.GetValueOrDefault));
    }

    [Test]
    public void PourApi_WhenEnvironmentDiffersFromTheVolume_ShouldRefuseWithoutEchoingEitherValue()
    {
        ClesInstallation.Generer(_Dossier);
        var autre = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());

        var erreur = Assert.Throws<InvalidOperationException>(() =>
            ClesLecture.PourApi(_Dossier, new Dictionary<string, string?> { ["Encryption:MasterKey"] = autre }.GetValueOrDefault));

        Assert.That(erreur!.Message, Does.Contain("cles"));
        Assert.That(erreur.Message, Does.Not.Contain(autre));
        Assert.That(erreur.Message, Does.Not.Contain(Lire("api", "maitre")));
    }

    [Test]
    public void PourApi_WhenDatabasePasswordDiffers_ShouldRefuse()
    {
        ClesInstallation.Generer(_Dossier);

        Assert.Throws<InvalidOperationException>(() => ClesLecture.PourApi(_Dossier,
            new Dictionary<string, string?> { ["ConnectionStrings:Wilco"] = "Host=postgres;Password=autre" }.GetValueOrDefault));
    }

    [Test]
    public void PourWeb_WhenReadingTheWebSubfolder_ShouldGiveTheSigningKeyAndCookieCertificateOnly()
    {
        ClesInstallation.Generer(_Dossier);

        var valeurs = ClesLecture.PourWeb(Path.Combine(_Dossier, "web"), _ => null);

        Assert.That(valeurs.Keys, Is.EquivalentTo(new[]
        {
            "Authentication:LocalSigningKey", "DataProtection:CertificatePfx", "DataProtection:CertificatePassword"
        }));
        Assert.That(valeurs.Values, Has.None.EqualTo(Lire("api", "maitre")));
        Assert.That(valeurs.Values, Has.None.EqualTo(Lire("base", "postgres")));
    }

    [Test]
    public void Empreinte_WhenComputed_ShouldNotRevealTheKeyAndBeStable()
    {
        var cle = ClesInstallation.NouvelleCleMaitre();

        var empreinte = EmpreinteCleMaitre.Calculer(cle);

        Assert.That(empreinte, Is.EqualTo(EmpreinteCleMaitre.Calculer(cle)));
        Assert.That(empreinte, Does.StartWith("v1:"));
        Assert.That(empreinte, Does.Not.Contain(cle));
        Assert.That(empreinte, Does.Not.Contain(Convert.ToHexString(Convert.FromBase64String(cle))).IgnoreCase);
    }

    [Test]
    public void Decider_WhenNoFingerprintIsStored_ShouldRecordIt() =>
        Assert.That(EmpreinteCleMaitre.Decider(null, ClesInstallation.NouvelleCleMaitre()), Is.EqualTo(DecisionEmpreinte.Enregistrer));

    [Test]
    public void Decider_WhenTheSameKeyIsUsed_ShouldAccept()
    {
        var cle = ClesInstallation.NouvelleCleMaitre();

        Assert.That(EmpreinteCleMaitre.Decider(EmpreinteCleMaitre.Calculer(cle), cle), Is.EqualTo(DecisionEmpreinte.Conforme));
    }

    [Test]
    public void Decider_WhenAnotherKeyIsUsed_ShouldStop() =>
        Assert.That(EmpreinteCleMaitre.Decider(EmpreinteCleMaitre.Calculer(ClesInstallation.NouvelleCleMaitre()), ClesInstallation.NouvelleCleMaitre()),
            Is.EqualTo(DecisionEmpreinte.Differente));

    [Test]
    public void Decider_WhenTheKeyIsMissingInFrontOfAStoredFingerprint_ShouldStop() =>
        Assert.That(EmpreinteCleMaitre.Decider(EmpreinteCleMaitre.Calculer(ClesInstallation.NouvelleCleMaitre()), null),
            Is.EqualTo(DecisionEmpreinte.Absente));
}
