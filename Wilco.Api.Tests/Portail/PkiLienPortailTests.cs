using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Wilco.Api.Portail;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.Tests.Portail;

/// <summary>Automatic issuing of the /sync link certificates: two separate folders, crossed fingerprints, reissue at one third.</summary>
[TestFixture]
public sealed class PkiLienPortailTests
{
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Duree = TimeSpan.FromDays(365);
    private string _Racine = null!;
    private OptionsPkiPortail _Options = null!;
    private AcInterne _Ac = null!;

    [SetUp]
    public void SetUp()
    {
        _Racine = Path.Combine(Path.GetTempPath(), "wilco-pki-" + Guid.NewGuid().ToString("N"));
        _Options = new OptionsPkiPortail(Path.Combine(_Racine, "coeur"), Path.Combine(_Racine, "portail"), ["portail", "localhost"]);
        _Ac = AcInterne.Creer(_Maintenant);
    }

    [TearDown]
    public void TearDown()
    {
        _Ac.Dispose();
        if (Directory.Exists(_Racine))
            Directory.Delete(_Racine, true);
    }

    private string Coeur(string nom) => Path.Combine(_Options.DossierCoeur!, nom);

    private string Portail(string nom) => Path.Combine(_Options.DossierPortail!, nom);

    [Test]
    public void Preparer_WhenFoldersAreEmpty_ShouldIssueBothCertificatesAndCrossFingerprints()
    {
        Assert.That(PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant), Is.True);

        using var coeur = X509CertificateLoader.LoadCertificateFromFile(Coeur("coeur.crt"));
        using var portail = X509CertificateLoader.LoadCertificateFromFile(Portail("portail.crt"));
        Assert.That(File.ReadAllText(Portail(OptionsPkiPortail.FichierEmpreinteCoeur)), Is.EqualTo(Liaison.Empreinte(coeur)));
        Assert.That(File.ReadAllText(Coeur(OptionsPkiPortail.FichierEmpreintePortail)), Is.EqualTo(Liaison.Empreinte(portail)));
        Assert.That(CertificatsTunnel.Valider(coeur, _Ac.Certificat, _Maintenant), Is.True);
        Assert.That(CertificatsTunnel.Valider(portail, _Ac.Certificat, _Maintenant), Is.True);
    }

    [Test]
    public void Preparer_WhenFoldersAreIssued_ShouldKeepTheKeyOfTheCoreOutOfThePortalFolder()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);

        Assert.That(File.Exists(Coeur("coeur.key")), Is.True);
        Assert.That(File.Exists(Portail("portail.key")), Is.True);
        Assert.That(Directory.GetFiles(_Options.DossierPortail!).Select(Path.GetFileName),
            Is.EquivalentTo(new[] { "portail.crt", "portail.key", OptionsPkiPortail.FichierEmpreinteCoeur }));
        if (!OperatingSystem.IsWindows())
            Assert.That(File.GetUnixFileMode(Coeur("coeur.key")) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead), Is.EqualTo((UnixFileMode)0));
    }

    [Test]
    public void Preparer_WhenIssued_ShouldGiveThePortalNoRoleOnAnyPath()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);

        using var coeur = X509CertificateLoader.LoadCertificateFromFile(Coeur("coeur.crt"));
        using var portail = X509CertificateLoader.LoadCertificateFromFile(Portail("portail.crt"));
        Assert.That(CertificatsTunnel.Identite(coeur)?.Role, Is.EqualTo(RoleCertificat.Coeur));
        Assert.That(CertificatsTunnel.Identite(portail), Is.Null, "le certificat du portail n'ouvre aucun chemin");
    }

    [Test]
    public void Preparer_WhenCalledAgainWithCertificatesInGoodShape_ShouldChangeNothing()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);
        var avant = File.ReadAllText(Coeur("coeur.crt")) + File.ReadAllText(Portail("portail.crt"));

        Assert.That(PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant.AddDays(30)), Is.False);
        Assert.That(File.ReadAllText(Coeur("coeur.crt")) + File.ReadAllText(Portail("portail.crt")), Is.EqualTo(avant));
    }

    [Test]
    public void Preparer_WhenLessThanAThirdOfTheLifetimeIsLeft_ShouldReissueAndUpdateFingerprints()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);
        var ancienne = File.ReadAllText(Portail(OptionsPkiPortail.FichierEmpreinteCoeur));

        Assert.That(PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant.AddDays(250)), Is.True);
        Assert.That(File.ReadAllText(Portail(OptionsPkiPortail.FichierEmpreinteCoeur)), Is.Not.EqualTo(ancienne));
    }

    [Test]
    public void Preparer_WhenFingerprintFileWasLost_ShouldWriteItBackWithoutReissuing()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);
        var empreinte = File.ReadAllText(Coeur(OptionsPkiPortail.FichierEmpreintePortail));
        File.Delete(Coeur(OptionsPkiPortail.FichierEmpreintePortail));

        Assert.That(PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant), Is.False);
        Assert.That(File.ReadAllText(Coeur(OptionsPkiPortail.FichierEmpreintePortail)), Is.EqualTo(empreinte));
    }

    [Test]
    public void Preparer_WhenCertificatesComeFromAnotherAuthority_ShouldReissueThem()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);
        using var autre = AcInterne.Creer(_Maintenant);

        Assert.That(PkiLienPortail.Preparer(autre, _Options, _Duree, _Maintenant), Is.True);
    }

    [Test]
    public void Preparer_WhenFoldersAreNotGiven_ShouldWriteNothing()
    {
        Assert.That(PkiLienPortail.Preparer(_Ac, new OptionsPkiPortail(null, null, []), _Duree, _Maintenant), Is.False);
        Assert.That(Directory.Exists(_Racine), Is.False);
    }

    [Test]
    public void LireOptionsLien_WhenFingerprintIsOnlyInTheFile_ShouldPinIt()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portail:Adresse"] = "wss://portail:7424/sync", ["Portail:Certificat"] = Coeur("coeur.crt"), ["Portail:Cle"] = Coeur("coeur.key"),
            ["Portail:Pki:DossierCoeur"] = _Options.DossierCoeur
        }).Build();

        var options = OptionsLienPortail.Lire(configuration);

        Assert.That(options?.EmpreintesPortail, Is.EqualTo(new[] { File.ReadAllText(Coeur(OptionsPkiPortail.FichierEmpreintePortail)) }));
    }

    [Test]
    public void LireOptionsLien_WhenFingerprintIsGivenByHand_ShouldPreferIt()
    {
        PkiLienPortail.Preparer(_Ac, _Options, _Duree, _Maintenant);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portail:Adresse"] = "wss://portail:7424/sync", ["Portail:Certificat"] = "c", ["Portail:Cle"] = "k",
            ["Portail:EmpreintesPortail"] = "AA:BB", ["Portail:Pki:DossierCoeur"] = _Options.DossierCoeur
        }).Build();

        Assert.That(OptionsLienPortail.Lire(configuration)?.EmpreintesPortail, Is.EqualTo(new[] { "AA:BB" }));
    }

    [Test]
    public void LireOptionsLien_WhenKeepAliveGiven_ShouldReadItAndFallBackOtherwise()
    {
        var basique = new Dictionary<string, string?>
        {
            ["Portail:Adresse"] = "wss://portail:7424/sync", ["Portail:Certificat"] = "c", ["Portail:Cle"] = "k", ["Portail:EmpreintesPortail"] = "AA:BB",
        };
        var defaut = OptionsLienPortail.Lire(new ConfigurationBuilder().AddInMemoryCollection(basique).Build());
        basique["Portail:KeepAliveTimeoutSecondes"] = "15";
        basique["Portail:KeepAliveSecondes"] = "zéro";
        var regle = OptionsLienPortail.Lire(new ConfigurationBuilder().AddInMemoryCollection(basique).Build());

        Assert.Multiple(() =>
        {
            Assert.That(defaut?.KeepAliveTimeoutSecondes, Is.EqualTo(60));
            Assert.That(regle?.KeepAliveTimeoutSecondes, Is.EqualTo(15));
            Assert.That(regle?.KeepAliveSecondes, Is.EqualTo(20));
        });
    }

    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Ecrire_WhenSecret_ShouldCreateWith0600FromStart()
    {
        Directory.CreateDirectory(_Racine);
        var cible = Path.Combine(_Racine, "cible-voisine.txt");
        File.WriteAllText(cible, "intact");
        var chemin = Path.Combine(_Racine, "portail.key");
        // A link placed instead of the .tmp must not cause the key to be written elsewhere.
        File.CreateSymbolicLink(chemin + ".tmp", cible);

        PkiLienPortail.Ecrire(chemin, "clé secrète", secret: true);

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(cible), Is.EqualTo("intact"));
            Assert.That(File.ReadAllText(chemin), Is.EqualTo("clé secrète"));
            Assert.That(File.GetUnixFileMode(chemin), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(File.Exists(chemin + ".tmp"), Is.False);
        });
    }
}
