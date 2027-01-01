using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Host;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Enrollment of connectors: internal CA, single-use token, binding code, certificate, renewal, revocation.</summary>
[TestFixture]
public sealed class EnrolementTests
{
    private sealed class Horloge(DateTimeOffset debut) : TimeProvider
    {
        public DateTimeOffset Maintenant { get; set; } = debut;

        public override DateTimeOffset GetUtcNow() => Maintenant;
    }

    private sealed class CoffreMemoire : ICoffreSecrets
    {
        public Dictionary<string, string> Secrets { get; } = [];

        public string? Lire(CleSecret cle) => Secrets.GetValueOrDefault(cle.Texte);

        public void Ecrire(CleSecret cle, string valeur) => Secrets[cle.Texte] = valeur;

        public bool Effacer(CleSecret cle) => Secrets.Remove(cle.Texte);
    }

    private Horloge _Horloge = null!;
    private AcInterne _Ac = null!;
    private string _Dossier = null!;
    private ServiceEnrolement _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Horloge = new Horloge(DateTimeOffset.UtcNow);
        _Ac = AcInterne.Creer(_Horloge.GetUtcNow());
        _Dossier = Directory.CreateTempSubdirectory("wilco-enrolement-").FullName;
        _Service = Nouveau();
    }

    [TearDown]
    public void TearDown()
    {
        _Ac.Dispose();
        Directory.Delete(_Dossier, true);
    }

    private ServiceEnrolement Nouveau() =>
        new(_Ac, Path.Combine(_Dossier, "connecteurs.json"), _Horloge, NullLogger<ServiceEnrolement>.Instance);

    private static (ECDsa Cle, string Csr) Demande()
    {
        var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (cle, new CertificateRequest("CN=wilco-connecteur", cle, HashAlgorithmName.SHA256).CreateSigningRequestPem());
    }

    /// <summary>Enrollment taken up to the binding: (id, VM key, certificate).</summary>
    private (string Id, ECDsa Cle, X509Certificate2 Certificat) Lie(string dc = "dc1")
    {
        var (e, jeton) = _Service.Creer("Prod 3", [dc], "admin@x")!.Value;
        var (cle, csr) = Demande();
        Assert.That(_Service.Demander(jeton, csr), Is.Not.Null);
        var lie = _Service.Lier(e.Id, "admin@x")!;
        return (lie.Id, cle, X509Certificate2.CreateFromPem(lie.Certificat!));
    }

    // Removing a bound connector cuts a production: without arming on its datacenter, refusal (production locked) and nothing is revoked.
    [Test]
    public async Task Remove_WhenNotArmedOnDatacenter_ShouldThrowLocked()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("dc1", DatacenterProtection.Production));
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(new AppUser("oid-admin", "admin@x", [], null, null));
        var controleur = new ConnecteursController(_Service, null!, null!, null!, null!, datacenters, Substitute.For<IArmingService>(),
            Substitute.For<ISettingsService>(), Substitute.For<IAuditService>(), null!, users);

        var erreur = await Assert.ThrowsAsync<ApiException>(() => controleur.RemoveAsync(id, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(_Service.Trouver(id)!.Etat, Is.EqualTo(EtatEnrolement.Lie));
        });
    }

    // Tab closed without "Cancel"; recreating replaces the pending binding (old token unusable), an expired binding
    // no longer counts, and only a bound production refuses the datacenter.
    [Test]
    public void Creer_WhenLinkPendingOnDatacenter_ShouldReplaceItAndRevokeOldToken()
    {
        var (ancien, jetonAncien) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        var (expire, _) = _Service.Creer("Prod 2", ["dc2"], "admin@x")!.Value;
        _Horloge.Maintenant += TimeSpan.FromMinutes(30);
        var (expireBis, _) = _Service.Creer("Prod 4", ["dc3"], "admin@x")!.Value;
        _Horloge.Maintenant += TimeSpan.FromMinutes(31);

        var nouveau = _Service.Creer("Prod 3", ["dc1", "dc2", "dc3"], "admin@x", out var remplaces);

        Assert.Multiple(() =>
        {
            Assert.That(nouveau, Is.Not.Null);
            Assert.That(remplaces.Select(r => r.Id), Is.EqualTo(new[] { expireBis.Id }), "dc1 et dc2 expirés : seul dc3 était encore en attente");
            Assert.That(_Service.Demander(jetonAncien, Demande().Csr), Is.Null);
            Assert.That(_Service.Trouver(ancien.Id)!.Etat, Is.EqualTo(EtatEnrolement.Annule));
            Assert.That(_Service.Trouver(expire.Id)!.Etat, Is.EqualTo(EtatEnrolement.Annule));
        });
    }

    [Test]
    public async Task AddAsync_WhenDatacenterLinked_ShouldNameTheProdAndCancelPendingAudited()
    {
        var (_, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        var (attente, _) = _Service.Creer("Prod 5", ["dc2"], "admin@x")!.Value;
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter("dc1"), TestData.Datacenter("dc2")]);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(new AppUser("oid-admin", "admin@x", [], null, null));
        var audit = Substitute.For<IAuditService>();
        var controleur = new ConnecteursController(_Service, null!, null!, null!, null!, datacenters, Substitute.For<IArmingService>(),
            Substitute.For<ISettingsService>(), audit, null!, users);

        var erreur = await Assert.ThrowsAsync<ApiException>(() => controleur.AddAsync(new AjouterProdRequest { Nom = "X", Datacenters = ["dc1"] }, "https://wilco.example", CancellationToken.None));
        await controleur.RemoveAsync(attente.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.Message, Does.Contain("Paris dc1").And.Contain("Prod 3"));
            Assert.That(_Service.Trouver(attente.Id)!.Etat, Is.EqualTo(EtatEnrolement.Annule));
        });
        await audit.Received(1).LogAsync(Arg.Any<AppUser>(), AuditActions.Delete, AuditEntityTypes.Security, attente.Id,
            Arg.Is<AuditContext>(c => c.Detail!.Parts[0].Key == "AuditText_Connecteur_Cancelled"));
    }

    [Test]
    public void Demander_WhenTokenUsedTwice_ShouldRefuseSecond()
    {
        var (_, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        using var a = Demande().Cle;

        Assert.That(_Service.Demander(jeton, Demande().Csr), Is.Not.Null);
        Assert.That(_Service.Demander(jeton, Demande().Csr), Is.Null);
    }

    [Test]
    public void Demander_WhenTokenOlderThanOneHour_ShouldRefuse()
    {
        var (e, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        _Horloge.Maintenant += TimeSpan.FromMinutes(61);

        Assert.That(_Service.Demander(jeton, Demande().Csr), Is.Null);
        Assert.That(_Service.Trouver(e.Id)!.Etat, Is.EqualTo(EtatEnrolement.Annule));
    }

    [Test]
    public void Demander_WhenTokenUnknown_ShouldRefuse()
    {
        _Service.Creer("Prod", ["dc1"], "admin@x");

        Assert.That(_Service.Demander("faux-jeton", Demande().Csr), Is.Null);
    }

    [Test]
    public void Demander_WhenCsrSignatureTampered_ShouldRefuseAndKeepToken()
    {
        var (_, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        var csr = Demande().Csr;
        var trafiquee = csr.Replace(csr.Split('\n')[2][..8], "AAAAAAAA", StringComparison.Ordinal);

        Assert.That(_Service.Demander(jeton, trafiquee), Is.Null);
        Assert.That(_Service.Demander(jeton, Demande().Csr), Is.Not.Null);
    }

    [Test]
    public void Demander_WhenRsaKey_ShouldRefuse()
    {
        var (_, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        using var rsa = RSA.Create(2048);
        var csr = new CertificateRequest("CN=x", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();

        Assert.That(_Service.Demander(jeton, csr), Is.Null);
    }

    [Test]
    public void Demander_ShouldShowTheSameCodeAsTheVm()
    {
        var (e, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        var (cle, csr) = Demande();
        using var _ = cle;

        var reponse = _Service.Demander(jeton, csr)!;
        using var acRecue = X509Certificate2.CreateFromPem(reponse.Ac);

        Assert.That(Liaison.MemeEmpreinte(_Ac.Empreinte.ToLowerInvariant().Replace(":", "", StringComparison.Ordinal), acRecue), Is.True);
        Assert.That(_Service.Trouver(e.Id)!.Code, Is.EqualTo(Liaison.Code(cle.ExportSubjectPublicKeyInfo(), acRecue.RawData)).And.Match("^([A-HJ-NP-Z2-9]{4}-){2}[A-HJ-NP-Z2-9]{4}$"));
    }

    [Test]
    public void Code_WhenAnotherKeyIsSubstituted_ShouldDiffer()
    {
        using var vm = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var intrus = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.That(Liaison.Code(vm.ExportSubjectPublicKeyInfo(), _Ac.Certificat.RawData),
            Is.Not.EqualTo(Liaison.Code(intrus.ExportSubjectPublicKeyInfo(), _Ac.Certificat.RawData)));
    }

    [Test]
    public void Lier_ShouldIssueA30DayCertificateBoundToTunnelPath()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        var identite = CertificatsTunnel.Identite(certificat)!;

        Assert.That(CertificatsTunnel.Valider(certificat, _Ac.Certificat, _Horloge.GetUtcNow()), Is.True);
        Assert.That(identite, Is.EqualTo(new IdentiteCertificat(RoleCertificat.Connecteur, id)));
        Assert.That(CertificatsTunnel.CheminAutorise(identite.Role, CertificatsTunnel.CheminTunnel), Is.True);
        Assert.That(CertificatsTunnel.CheminAutorise(identite.Role, CertificatsTunnel.CheminSync), Is.False);
        Assert.That(certificat.NotAfter.ToUniversalTime() - _Horloge.GetUtcNow(), Is.EqualTo(TimeSpan.FromDays(30)).Within(TimeSpan.FromMinutes(1)));
        Assert.That(certificat.PublicKey.ExportSubjectPublicKeyInfo(), Is.EqualTo(cle.ExportSubjectPublicKeyInfo()));
    }

    // Values given by "own_id" of the Rust version (crates/contract/src/tunnel/link_code.rs), with the inputs of its tests.
    [TestCase("prod-3-a1b2c3", "key", "prod-3-a1b2c3-958d6b3229552c28")]
    [TestCase("prod-3", "key of the connector before", "prod-3-32c69f9b715a36c5")]
    [TestCase("ppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppppp", "key", "pppppppppppppppppppppppppppppppppppppppppppppp-958d6b3229552c28")]
    public void Numero_WhenSameKeyAsTheRustVersion_ShouldGiveTheSameNumber(string debut, string cle, string attendu)
    {
        var numero = Liaison.Numero(debut, System.Text.Encoding.ASCII.GetBytes(cle));

        Assert.Multiple(() =>
        {
            Assert.That(numero, Is.EqualTo(attendu));
            Assert.That(CertificatsTunnel.IdValide(numero), Is.True);
            Assert.That(Liaison.PorteLaMarque(numero, System.Text.Encoding.ASCII.GetBytes(cle)), Is.True);
            Assert.That(Liaison.PorteLaMarque(numero, "another"u8), Is.False);
            Assert.That(Liaison.PorteLaMarque(debut, System.Text.Encoding.ASCII.GetBytes(cle)), Is.False);
        });
    }

    [Test]
    public void Code_WhenSameKeyAsTheRustVersion_ShouldGiveTheSameCode() =>
        Assert.That(Liaison.Code("key"u8, "ca"u8), Is.EqualTo("ZKEZ-YBT6-UHFX"));

    // The longest name too: the window follows its enrollment by the start of the number.
    [TestCase("Prod 3")]
    [TestCase("Production de la filiale du nord-ouest, second site")]
    public void Lier_WhenRequestReceived_ShouldReplaceTheNumberByTheOneOfTheKey(string nom)
    {
        var (e, jeton) = _Service.Creer(nom, ["dc1"], "admin@x")!.Value;
        var (cle, csr) = Demande();
        using var _ = cle;
        _Service.Demander(jeton, csr);

        var lie = _Service.Lier(e.Id, "admin@x")!;
        var relu = Nouveau();

        Assert.Multiple(() =>
        {
            Assert.That(lie.Id, Is.EqualTo(Liaison.Numero(e.Id, cle.ExportSubjectPublicKeyInfo())).And.StartsWith(e.Id + "-"));
            Assert.That(Liaison.PorteLaMarque(lie.Id, cle.ExportSubjectPublicKeyInfo()), Is.True);
            Assert.That(_Service.Trouver(e.Id), Is.Null, "l'ancien numéro ne désigne plus rien");
            Assert.That(relu.Tous.Select(x => x.Id), Is.EqualTo(new[] { lie.Id }), "le fichier dit la même chose");
            Assert.That(relu.ConnecteurDe("dc1"), Is.EqualTo(lie.Id));
        });
    }

    // Linked by an older core: its number has no mark, it is kept at each renewal.
    [Test]
    public void Renouveler_WhenLinkedBeforeTheMark_ShouldKeepItsNumber()
    {
        const string id = "prod-3-a1b2c3";
        var (cle, csr) = Demande();
        using var _ = cle;
        using var certificat = _Ac.Emettre(csr, id, _Horloge.GetUtcNow())!;
        var ancien = new EnrolementConnecteur(id, "Prod 3", ["dc1"], EtatEnrolement.Lie, _Horloge.GetUtcNow(), _Horloge.GetUtcNow(), "admin@x",
            Certificat: certificat.ExportCertificatePem(), Serie: certificat.SerialNumber, FinCertificat: certificat.NotAfter.ToUniversalTime());
        File.WriteAllText(Path.Combine(_Dossier, "connecteurs.json"),
            System.Text.Json.JsonSerializer.Serialize(new[] { ancien }, System.Text.Json.JsonSerializerOptions.Web));
        var service = Nouveau();

        Assert.That(service.Admis(CertificatsTunnel.Identite(certificat)!, certificat), Is.True);
        _Horloge.Maintenant += TimeSpan.FromDays(25);
        using var nouveau = X509Certificate2.CreateFromPem(service.Renouveler(id, certificat.SerialNumber, Demande().Csr)!);

        Assert.That(CertificatsTunnel.Identite(nouveau)!.Id, Is.EqualTo(id));
        Assert.That(service.Admis(CertificatsTunnel.Identite(nouveau)!, nouveau), Is.True);
    }

    // The old number of a connector, given again by the core to a VM installed again: refused by the VM, which writes nothing.
    [Test]
    public async Task ExecuterAsync_WhenTheNumberWasNotMadeForItsKey_ShouldStopAndWriteNothing()
    {
        using var cleCoeur = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string? csr = null;
        var relais = new RelaisEnrolement(chemin => System.Text.Json.JsonSerializer.Serialize(chemin.EndsWith("demande", StringComparison.Ordinal)
            ? new { data = (object)new { retrait = "r", ac = _Ac.Certificat.ExportCertificatePem() } }
            : new
            {
                data = (object)new
                {
                    etat = "pret", certificat = _Ac.Emettre(csr, Liaison.Numero("prod-3", "key of the connector before"u8), _Horloge.GetUtcNow())!.ExportCertificatePem(),
                    tunnel = "wss://127.0.0.1:1/tunnel", kidCoeur = "k1", cleCoeur = Convert.ToBase64String(cleCoeur.ExportSubjectPublicKeyInfo())
                }
            }), corps => csr ??= System.Text.Json.JsonDocument.Parse(corps).RootElement.GetProperty("demande").GetString());
        using var sortie = new StringWriter();
        using var erreurs = new StringWriter();
        var dossier = Path.Combine(_Dossier, "vm");

        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", _Ac.Empreinte, "--dossier", dossier],
            sortie, erreurs, CancellationToken.None, relais, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(4), erreurs.ToString());
            Assert.That(erreurs.ToString(), Does.Contain("Mettez Wilco à jour"));
            Assert.That(Directory.Exists(dossier), Is.False);
        });
    }

    [Test]
    public void Lier_WhenNoRequestYet_ShouldRefuse()
    {
        var (e, _) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;

        Assert.That(_Service.Lier(e.Id, "admin@x"), Is.Null);
    }

    // Kept by a core from before the long code: six digits are guessed in minutes, this enrollment is made again.
    [Test]
    public void Lier_WhenTheWaitingCodeHasSixDigits_ShouldRefuse()
    {
        var (e, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        _Service.Demander(jeton, Demande().Csr);
        var fichier = Path.Combine(_Dossier, "connecteurs.json");
        File.WriteAllText(fichier, File.ReadAllText(fichier).Replace(_Service.Trouver(e.Id)!.Code!, "123456", StringComparison.Ordinal));
        var relu = Nouveau();

        Assert.That((relu.Trouver(e.Id)!.Code, relu.Lier(e.Id, "admin@x")), Is.EqualTo(("123456", (EnrolementConnecteur?)null)));
    }

    [Test]
    public void Certificat_WhenSignedByAnotherAc_ShouldNotOpenTunnel()
    {
        var (_, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        using var autre = AcInterne.Creer(_Horloge.GetUtcNow());

        Assert.That(CertificatsTunnel.Valider(certificat, autre.Certificat, _Horloge.GetUtcNow()), Is.False);
        Assert.That(CertificatsTunnel.Valider(certificat, _Ac.Certificat, _Horloge.GetUtcNow() + TimeSpan.FromDays(31)), Is.False);
    }

    [Test]
    public void Retirer_ShouldGiveCertificateUntilSecondRetraitAfterLinking()
    {
        var (e, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        var retrait = _Service.Demander(jeton, Demande().Csr)!.Retrait;

        Assert.That(_Service.Retirer(retrait).Etat, Is.EqualTo(ReponseRetrait.Attente));
        _Service.Lier(e.Id, "admin@x");
        Assert.That(_Service.Retirer(retrait).Certificat, Does.StartWith("-----BEGIN CERTIFICATE-----"));
        Assert.That(_Service.Retirer(retrait).Etat, Is.EqualTo(ReponseRetrait.Pret));
        Assert.That(_Service.Retirer(retrait).Etat, Is.EqualTo(ReponseRetrait.Refuse));
    }

    [Test]
    public void Retirer_WhenWriteFailsAfterPret_ShouldAllowOneMoreRetrait()
    {
        var (e, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        var retrait = _Service.Demander(jeton, Demande().Csr)!.Retrait;
        _Service.Lier(e.Id, "admin@x");
        Assert.That(_Service.Retirer(retrait).Etat, Is.EqualTo(ReponseRetrait.Pret));

        var repris = _Service.Retirer(retrait);

        Assert.That(repris.Certificat, Does.StartWith("-----BEGIN CERTIFICATE-----"));
    }

    [Test]
    public async Task ExecuterAsync_WhenNetworkFailsWhileWaitingForLink_ShouldRetry()
    {
        var appels = 0;
        var relais = new RelaisEnrolement(chemin =>
        {
            if (chemin.EndsWith("demande", StringComparison.Ordinal))
                return System.Text.Json.JsonSerializer.Serialize(new { data = new { retrait = "r", ac = _Ac.Certificat.ExportCertificatePem() } });
            return ++appels == 1
                ? throw new HttpRequestException("coupure")
                : System.Text.Json.JsonSerializer.Serialize(new { data = new { etat = "refuse" } });
        });
        using var sortie = new StringWriter();
        using var erreurs = new StringWriter();

        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", _Ac.Empreinte], sortie, erreurs,
            CancellationToken.None, relais, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(3));
            Assert.That(appels, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenFirstRequestFailsThenSucceeds_ShouldRetryAndEnrol()
    {
        var demandes = 0;
        var relais = new RelaisEnrolement(chemin =>
        {
            if (chemin.EndsWith("demande", StringComparison.Ordinal))
                return ++demandes switch
                {
                    1 => throw new HttpRequestException("coupure"),
                    2 => throw new TaskCanceledException("délai"),
                    _ => System.Text.Json.JsonSerializer.Serialize(new { data = new { retrait = "r", ac = _Ac.Certificat.ExportCertificatePem() } })
                };
            return System.Text.Json.JsonSerializer.Serialize(new { data = new { etat = "refuse" } });
        });
        using var sortie = new StringWriter();
        using var erreurs = new StringWriter();

        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", _Ac.Empreinte], sortie, erreurs,
            CancellationToken.None, relais, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(demandes, Is.EqualTo(3), "deux échecs puis la demande");
            Assert.That(sortie.ToString(), Does.Contain("Code de liaison"), "la demande a abouti");
            Assert.That(code, Is.EqualTo(3), "puis le refus du retrait");
            Assert.That(erreurs.ToString(), Does.Contain("wilco injoignable (coupure) : nouvel essai.").And.Contain("délai dépassé"));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenCoreUnreachableUntilDeadline_ShouldReturnTimeoutCode()
    {
        var relais = new RelaisEnrolement(_ => throw new HttpRequestException("coupure"));
        using var sortie = new StringWriter();
        using var erreurs = new StringWriter();

        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", _Ac.Empreinte], sortie, erreurs,
            CancellationToken.None, relais, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(100));

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(5));
            Assert.That(erreurs.ToString(), Does.Not.Contain("   at "), "jamais de pile d'exception");
        });
    }

    [TestCase(false, "relancez la commande avec --empreinte-tls <empreinte SHA-256>")]
    [TestCase(true, "Certificat de wilco différent de l'empreinte de la commande (--empreinte-tls)")]
    public async Task ExecuterAsync_WhenTlsRefused_ShouldStopAndSayWhatToDo(bool pinned, string message)
    {
        var appels = 0;
        var relais = new RelaisEnrolement(_ =>
        {
            appels++;
            throw new HttpRequestException("SSL", new System.Security.Authentication.AuthenticationException("certificat refusé"));
        });
        using var sortie = new StringWriter();
        using var erreurs = new StringWriter();

        string[] tls = pinned ? ["--empreinte-tls", _Ac.Empreinte] : [];
        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", _Ac.Empreinte, .. tls], sortie, erreurs,
            CancellationToken.None, relais, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(4));
            Assert.That(appels, Is.EqualTo(1), "aucun nouvel essai");
            Assert.That(erreurs.ToString(), Does.Contain(message));
        });
    }

    [TestCase(System.Net.HttpStatusCode.ServiceUnavailable)]
    [TestCase(System.Net.HttpStatusCode.TooManyRequests)]
    [TestCase(System.Net.HttpStatusCode.InternalServerError)]
    public async Task ExecuterAsync_WhenCoreOverloadedOrDown_ShouldRetryInsteadOfRefusing(System.Net.HttpStatusCode statut)
    {
        var demandes = 0;
        var relais = new RelaisEnrolement(chemin =>
        {
            if (chemin.EndsWith("demande", StringComparison.Ordinal))
                return ++demandes == 1
                    ? throw new StatutEnrolement(statut)
                    : System.Text.Json.JsonSerializer.Serialize(new { data = new { retrait = "r", ac = _Ac.Certificat.ExportCertificatePem() } });
            return System.Text.Json.JsonSerializer.Serialize(new { data = new { etat = "refuse" } });
        });
        using var sortie = new StringWriter();
        using var erreurs = new StringWriter();

        var code = await Enroleur.ExecuterAsync(["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", _Ac.Empreinte], sortie, erreurs,
            CancellationToken.None, relais, TimeSpan.Zero, TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(demandes, Is.EqualTo(2), "nouvel essai après la surcharge ou la panne");
            Assert.That(sortie.ToString(), Does.Contain("Code de liaison"));
            Assert.That(erreurs.ToString(), Does.Contain("nouvel essai"));
        });
    }

    /// <summary>HTTP error response returned by the relay (instead of a 200 response).</summary>
    private sealed class StatutEnrolement(System.Net.HttpStatusCode statut) : Exception
    {
        public System.Net.HttpStatusCode Statut { get; } = statut;
    }

    private sealed class RelaisEnrolement(Func<string, string> reponse, Action<string>? recu = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            recu?.Invoke(await request.Content!.ReadAsStringAsync(cancellationToken));
            try
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(reponse(request.RequestUri!.AbsolutePath), System.Text.Encoding.UTF8, "application/json")
                };
            }
            catch (StatutEnrolement statut)
            {
                return new HttpResponseMessage(statut.Statut) { Content = new StringContent("{}") };
            }
        }
    }

    [Test]
    public void ChargerOuCreer_WhenVaultMissingButStateExists_ShouldThrowRestore()
    {
        var fichier = Path.Combine(_Dossier, "connecteurs.json");
        Lie();
        Assert.That(ServiceEnrolement.ConnecteursLies(fichier), Is.True);
        var vide = new CoffreMemoire();

        Assert.Multiple(() =>
        {
            Assert.That(() => AcInterne.ChargerOuCreer(vide, _Horloge.GetUtcNow(), creationInterdite: true),
                Throws.InvalidOperationException.With.Message.Contains("connecteur-data"));
            Assert.That(() => ClesCoeur.ChargerOuCreer(vide, _Horloge, creationInterdite: true),
                Throws.InvalidOperationException.With.Message.Contains("connecteur-data"));
            Assert.That(vide.Secrets, Is.Empty);
            Assert.That(ServiceEnrolement.ConnecteursLies(Path.Combine(_Dossier, "absent.json")), Is.False);
        });
    }

    [Test]
    public void Retirer_WhenSecondAskAfterGuard_ShouldRefuse()
    {
        var (e, jeton) = _Service.Creer("Prod", ["dc1"], "admin@x")!.Value;
        var retrait = _Service.Demander(jeton, Demande().Csr)!.Retrait;
        _Service.Lier(e.Id, "admin@x");
        Assert.That(_Service.Retirer(retrait).Etat, Is.EqualTo(ReponseRetrait.Pret));
        _Horloge.Maintenant += ServiceEnrolement.GardeRetrait + TimeSpan.FromSeconds(1);

        Assert.That(_Service.Retirer(retrait).Etat, Is.EqualTo(ReponseRetrait.Refuse));
    }

    [Test]
    public void Admis_WhenRevoked_ShouldRefuseAndUnrouteDatacenter()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        var identite = CertificatsTunnel.Identite(certificat)!;
        Assert.That(_Service.Admis(identite, certificat), Is.True);
        Assert.That(_Service.ConnecteurDe("dc1"), Is.EqualTo(id));

        _Service.Revoquer(id);

        Assert.That(_Service.Admis(identite, certificat), Is.False);
        Assert.That(_Service.ConnecteurDe("dc1"), Is.Null);
    }

    [Test]
    public void Renouveler_WhenMoreThanTenDaysLeft_ShouldRefuse()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;

        Assert.That(_Service.Renouveler(id, certificat.SerialNumber, Demande().Csr), Is.Null);
    }

    [Test]
    public void Renouveler_WhenNearEnd_ShouldIssueNewAndRetireOld()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        _Horloge.Maintenant += TimeSpan.FromDays(25);

        var pem = _Service.Renouveler(id, certificat.SerialNumber, Demande().Csr);
        using var nouveau = X509Certificate2.CreateFromPem(pem!);

        Assert.That(_Service.Admis(CertificatsTunnel.Identite(nouveau)!, nouveau), Is.True);
        Assert.That(_Service.Admis(CertificatsTunnel.Identite(certificat)!, certificat), Is.False);
        Assert.That(_Service.Renouveler(id, certificat.SerialNumber, Demande().Csr), Is.Null);
    }

    [Test]
    public void Renouveler_WhenConnectorNeverReconnectsWithNewSerial_ShouldStillAdmitOldOne()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        _Horloge.Maintenant += TimeSpan.FromDays(25);
        var perdu = _Service.Renouveler(id, certificat.SerialNumber, Demande().Csr);
        Assert.That(perdu, Is.Not.Null);
        using var jamaisEcrit = X509Certificate2.CreateFromPem(perdu!);

        Assert.That(_Service.Admis(CertificatsTunnel.Identite(certificat)!, certificat), Is.True);
        var pem = _Service.Renouveler(id, certificat.SerialNumber, Demande().Csr);
        using var nouveau = X509Certificate2.CreateFromPem(pem!);

        Assert.Multiple(() =>
        {
            Assert.That(_Service.Admis(CertificatsTunnel.Identite(jamaisEcrit)!, jamaisEcrit), Is.False);
            Assert.That(_Service.Admis(CertificatsTunnel.Identite(nouveau)!, nouveau), Is.True);
            Assert.That(_Service.Admis(CertificatsTunnel.Identite(certificat)!, certificat), Is.False);
        });
    }

    // A certificate is issued and a serial kept for each renewal: a connector that asks in a loop gets three an hour.
    [Test]
    public void Renouveler_WhenAskedInALoop_ShouldGiveThreeAnHour()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        _Horloge.Maintenant += TimeSpan.FromDays(25);

        var donnes = Enumerable.Range(0, 5).Count(_ => _Service.Renouveler(id, certificat.SerialNumber, Demande().Csr) is not null);
        _Horloge.Maintenant += TimeSpan.FromMinutes(61);

        Assert.Multiple(() =>
        {
            Assert.That(donnes, Is.EqualTo(3));
            Assert.That(_Service.Renouveler(id, certificat.SerialNumber, Demande().Csr), Is.Not.Null, "une heure plus tard");
        });
    }

    // Checked as an enrollment to cancel, linked in the meantime: the removal of a production needs its own check.
    [Test]
    public void Revoquer_WhenLinkedMeanwhileWithoutTheCheckOfALink_ShouldChangeNothing()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;

        Assert.That(_Service.Revoquer(id, lieAdmis: false), Is.Null);
        Assert.That(_Service.Trouver(id)!.Etat, Is.EqualTo(EtatEnrolement.Lie));
        Assert.That(_Service.Revoquer(id)!.Etat, Is.EqualTo(EtatEnrolement.Revoque));
    }

    // Folder in the place of the temporary file: nothing can be written any more.
    private void BloquerEcriture() => Directory.CreateDirectory(Path.Combine(_Dossier, "connecteurs.json.tmp"));

    [Test]
    public void Revoquer_WhenTheFileCannotBeWritten_ShouldSayItAndChangeNothing()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        BloquerEcriture();

        var erreur = Assert.Throws<ApiException>(() => _Service.Revoquer(id));

        Assert.Multiple(() =>
        {
            Assert.That(erreur!.StatusCode, Is.EqualTo(500));
            Assert.That(_Service.Trouver(id)!.Etat, Is.EqualTo(EtatEnrolement.Lie), "la mémoire ne dit rien de plus que le fichier");
            Assert.That(Nouveau().Trouver(id)!.Etat, Is.EqualTo(EtatEnrolement.Lie));
        });
    }

    // Through the tunnel nobody reads an error: the renewal is refused, asked again later, and the tunnel stays open.
    [Test]
    public void Renouveler_WhenTheFileCannotBeWritten_ShouldRefuseAndKeepTheCertificate()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        _Horloge.Maintenant += TimeSpan.FromDays(25);
        BloquerEcriture();

        Assert.That(_Service.Renouveler(id, certificat.SerialNumber, Demande().Csr), Is.Null);
        Assert.That(_Service.Trouver(id)!.Serie, Is.EqualTo(certificat.SerialNumber));
    }

    [Test]
    public void Admis_WhenTheFileCannotBeWritten_ShouldStillAdmitTheNewCertificate()
    {
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;
        _Horloge.Maintenant += TimeSpan.FromDays(25);
        using var nouveau = X509Certificate2.CreateFromPem(_Service.Renouveler(id, certificat.SerialNumber, Demande().Csr)!);
        BloquerEcriture();

        Assert.That(_Service.Admis(CertificatsTunnel.Identite(nouveau)!, nouveau), Is.True);
    }

    [Test]
    public void Service_WhenItWritesItsFile_ShouldKeepItToItsOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("droits Unix");
            return;
        }

        _Service.Creer("Prod", ["dc2"], "admin@x");

        Assert.That(File.GetUnixFileMode(Path.Combine(_Dossier, "connecteurs.json")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    // The address goes into a line to paste as root: host and port only.
    [TestCase("https://x;reboot;@wilco.example:8443/page?a=b", "--coeur https://wilco.example:8443 ")]
    [TestCase("https://wilco.example/page", "--coeur https://wilco.example ")]
    [TestCase("https://[2001:db8::1]:8443", "--coeur https://[2001:db8::1]:8443 ")]
    [TestCase("http://x$(reboot)", "--coeur https://api.example ")]
    public async Task AddAsync_WhenThePageGivesItsAddress_ShouldOnlyPutTheHostAndPortInTheCommands(string page, string attendu)
    {
        var commandes = await AjouterAsync(page, Substitute.For<ISettingsService>());

        Assert.Multiple(() =>
        {
            Assert.That(commandes.Commande, Does.Contain(attendu).And.Not.Contain("reboot"));
            Assert.That(commandes.CommandeLxc, Does.Contain(attendu).And.Not.Contain("reboot"));
        });
    }

    // Without it, a connector that knows the option waits for passkeys that nobody has, and refuses every change in production.
    [TestCase(false, null, true, true)]
    [TestCase(true, null, false, false)]
    // The install script refuses an option that it does not know.
    [TestCase(false, "https://example.com/wilco-connecteur-lxc.sh", true, false)]
    public async Task AddAsync_WhenProductionIsArmedWithoutPasskey_ShouldAskTheConnectorToTakeTheWordOfTheCore(bool passkey, string? script, bool docker, bool lxc)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(passkey);
        settings.GetText(ZoneSettings.ConnecteurLxcScript).Returns(script ?? "");

        var commandes = await AjouterAsync("https://wilco.example", settings);

        Assert.Multiple(() =>
        {
            Assert.That(commandes.Commande.EndsWith(" --proof core", StringComparison.Ordinal), Is.EqualTo(docker), commandes.Commande);
            Assert.That(commandes.CommandeLxc.EndsWith(" --proof core", StringComparison.Ordinal), Is.EqualTo(lxc), commandes.CommandeLxc);
        });
    }

    // Our own connector never knew the option: the same line enrols it as before.
    [Test]
    public void Lire_WhenAnOptionIsUnknown_ShouldIgnoreIt()
    {
        string[] args = ["--coeur", "https://wilco.exemple", "--jeton", "j", "--empreinte-ac", "AA"];

        Assert.That(Enroleur.Lire([.. args, "--proof", "core"]), Is.EqualTo(Enroleur.Lire(args)));
    }

    private async Task<AjouterProdDto> AjouterAsync(string page, ISettingsService settings)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter("dc1")]);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(new AppUser("oid-admin", "admin@x", [], null, null));
        var contexte = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        contexte.Request.Host = new Microsoft.AspNetCore.Http.HostString("api.example");
        var controleur = new ConnecteursController(_Service, null!, null!, null!, null!, datacenters, Substitute.For<IArmingService>(),
            settings, Substitute.For<IAuditService>(), Microsoft.Extensions.Options.Options.Create(new Wilco.Api.Configuration.WilcoOptions()), users)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = contexte }
        };

        var reponse = await controleur.AddAsync(new AjouterProdRequest { Nom = "X", Datacenters = ["dc1"] }, page, CancellationToken.None);

        return ((reponse.Result as Microsoft.AspNetCore.Mvc.OkObjectResult)!.Value as ApiResponse<AjouterProdDto>)!.Data!;
    }

    [Test]
    public void Creer_WhenDatacenterAlreadyServed_ShouldRefuse()
    {
        Lie("dc1");

        Assert.That(_Service.Creer("Autre", ["dc1"], "admin@x"), Is.Null);
        Assert.That(_Service.Creer("Autre", [], "admin@x"), Is.Null);
    }

    [Test]
    public void Service_WhenReloaded_ShouldKeepStateWithoutSecrets()
    {
        var (_, jeton) = _Service.Creer("Prod", ["dc2"], "admin@x")!.Value;
        var (id, cle, certificat) = Lie();
        using var _ = cle;
        using var __ = certificat;

        var relu = Nouveau();
        var fichier = ReadSource(Path.Combine(_Dossier, "connecteurs.json"));

        Assert.That(relu.ConnecteurDe("dc1"), Is.EqualTo(id));
        Assert.That(fichier, Does.Not.Contain(jeton).And.Not.Contain("PRIVATE KEY"));
    }

    [Test]
    public void ChargerOuCreer_ShouldKeepTheCaKeyInTheVaultOnly()
    {
        var coffre = new CoffreMemoire();
        using var premiere = AcInterne.ChargerOuCreer(coffre, _Horloge.GetUtcNow());
        using var seconde = AcInterne.ChargerOuCreer(coffre, _Horloge.GetUtcNow());

        Assert.That(seconde.Empreinte, Is.EqualTo(premiere.Empreinte));
        Assert.That(coffre.Secrets.Keys, Does.Contain("Coeur/ac-interne-cle"));
        Assert.That(premiere.ToString(), Does.Not.Contain("PRIVATE"));
    }

    [Test]
    public void EmettreCoeur_ShouldCarryTheCoreRoleAndHostName()
    {
        using var coeur = _Ac.EmettreCoeur(["wilco.exemple"], _Horloge.GetUtcNow());

        Assert.That(coeur.HasPrivateKey, Is.True);
        Assert.That(CertificatsTunnel.Identite(coeur)!.Role, Is.EqualTo(RoleCertificat.Coeur));
        Assert.That(coeur.MatchesHostname("wilco.exemple"), Is.True);
        Assert.That(CertificatsTunnel.Valider(coeur, _Ac.Certificat, _Horloge.GetUtcNow()), Is.True);
    }

    [TestCase("http://wilco.exemple")]
    [TestCase("pas-une-adresse")]
    public void Lire_WhenCoreAddressIsNotHttps_ShouldRefuse(string adresse)
    {
        var (arguments, erreur) = Enroleur.Lire(["--coeur", adresse, "--jeton", "j", "--empreinte-ac", "AA"]);

        Assert.That(arguments, Is.Null);
        Assert.That(erreur, Is.Not.Null);
    }

    [Test]
    public void Lire_ShouldNeverPrintTheToken()
    {
        var (arguments, _) = Enroleur.Lire(["--coeur", "https://wilco.exemple", "--jeton", "secret-jeton", "--empreinte-ac", "AA"]);

        Assert.That(arguments!.ToString(), Does.Not.Contain("secret-jeton"));
    }

    // "--jeton - " reads the token on input (absent from the node's process list).
    [Test]
    public void Lire_WhenTheTokenIsADash_ShouldReadItFromTheInput()
    {
        var (arguments, _) = Enroleur.Lire(["--coeur", "https://wilco.exemple", "--jeton", "-", "--empreinte-ac", "AA"], new StringReader("jeton-lu\n"));
        var (vide, erreur) = Enroleur.Lire(["--coeur", "https://wilco.exemple", "--jeton", "-", "--empreinte-ac", "AA"], new StringReader(""));

        Assert.Multiple(() =>
        {
            Assert.That(arguments!.Jeton, Is.EqualTo("jeton-lu"));
            Assert.That(vide, Is.Null);
            Assert.That(erreur, Is.Not.Null);
        });
    }
}
