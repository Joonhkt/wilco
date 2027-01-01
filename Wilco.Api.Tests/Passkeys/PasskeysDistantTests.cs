using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>
///     Remote connector under "Production arming by passkey": the proof of the scope travels in the order,
///     the connector judges it with ITS trusted passkeys and counts the signed number.
/// </summary>
[TestFixture]
public sealed class PasskeysDistantTests
{
    private const string Alice = "oid-alice";
    private const string Admin = "oid-admin";
    private const string Redemarrer = "1113";
    private StockPasskeysMemoire _Confiance = null!;
    private IConnecteurSettings _Reglages = null!;
    private string _Dossier = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Confiance = new StockPasskeysMemoire();
        await _Confiance.EcrireAsync(Passkey("pk-alice", Alice, false), CancellationToken.None);
        await _Confiance.EcrireAsync(Passkey("pk-admin", Admin, true), CancellationToken.None);
        _Reglages = Substitute.For<IConnecteurSettings>();
        _Reglages.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Dossier = Directory.CreateTempSubdirectory("wilco-passkeys-distant-").FullName;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Dossier, true);

    // Setting off, nothing changes (any non-exempt write refused).
    [Test]
    public async Task VerifierAsync_WhenSwitchOff_ShouldRefuseEvenWithAValidProof()
    {
        _Reglages.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        using var armement = Armement();

        var refus = await armement.VerifierAsync(Ordre(Preuve(Portee())), Reboot(104), CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    // Trusted proof accepted, signed number counted by the connector.
    [Test]
    public async Task VerifierAsync_WhenTrustedProofCoversTheWrite_ShouldAcceptUpToTheSignedCount()
    {
        using var armement = Armement();
        var preuve = Preuve(Portee(nombre: 1));

        var premiere = await armement.VerifierAsync(Ordre(preuve), Reboot(104), CancellationToken.None);
        var memeOperation = await armement.VerifierAsync(Ordre(preuve), Reboot(104), CancellationToken.None);
        var autreVm = await armement.VerifierAsync(Ordre(preuve, numero: "11131.26A-2"), Reboot(105), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(premiere, Is.Null);
            Assert.That(memeOperation, Is.Null, "les appels suivants d'une même opération sur la même VM ne recomptent pas");
            Assert.That(autreVm?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    // Passkey outside the trust list, scope changed after signing, another person.
    [Test]
    public async Task VerifierAsync_WhenProofIsUntrustedTamperedOrForAnotherPerson_ShouldRefuse()
    {
        using var armement = Armement();
        var inconnue = Preuve(Portee(), passkey: "pk-inconnue");
        var signee = Preuve(Portee(nombre: 1));
        var changee = signee with { NombreMax = 100 };

        var refusInconnue = await armement.VerifierAsync(Ordre(inconnue), Reboot(104), CancellationToken.None);
        var refusChangee = await armement.VerifierAsync(Ordre(changee), Reboot(104), CancellationToken.None);
        var refusAutre = await armement.VerifierAsync(Ordre(signee, oid: "oid-bob"), Reboot(104), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refusInconnue?.Code, Is.EqualTo(CodesPasskey.SignatureRefusee));
            Assert.That(refusChangee?.Code, Is.EqualTo(CodesPasskey.SignatureRefusee), "défi recalculé depuis la portée reçue");
            Assert.That(refusAutre?.Code, Is.EqualTo(CodesPasskey.PorteeRefusee));
        });
    }

    // "No job" and a job named "\0" have the same signed bytes: a scope of a person must not become that of a job.
    [Test]
    public async Task VerifierAsync_WhenTheJobIsTheMarkOfNoJob_ShouldRefuseTheScope()
    {
        using var armement = Armement();
        var ordre = Ordre(Preuve(Portee()) with { Job = "\0" });

        var refus = await armement.VerifierAsync(ordre with { Emetteur = ordre.Emetteur with { Job = "\0" } }, Reboot(104), CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesPasskey.PorteeRefusee));
    }

    // Nonce of a free length: its end could pass for the beginning of the scope.
    [TestCase(31)]
    [TestCase(33)]
    public async Task VerifierAsync_WhenTheNonceIsNot32Bytes_ShouldRefuseTheSignature(int octets)
    {
        using var armement = Armement();

        var refus = await armement.VerifierAsync(Ordre(Preuve(Portee(), octets: octets)), Reboot(104), CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesPasskey.SignatureRefusee));
    }

    // Proof from another connector, or write outside the signed actions.
    [Test]
    public async Task VerifierAsync_WhenProofIsForAnotherConnectorOrGesture_ShouldRefuse()
    {
        using var armement = Armement();

        var autreConnecteur = await armement.VerifierAsync(Ordre(Preuve(Portee(connecteur: "prod2"))), Reboot(104), CancellationToken.None);
        var horsGeste = await armement.VerifierAsync(Ordre(Preuve(Portee())), new ProxmoxWrite(HttpMethod.Delete, "/nodes/pve1/qemu/104", null),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(autreConnecteur?.Code, Is.EqualTo(CodesPasskey.PorteeRefusee));
            Assert.That(horsGeste?.Code, Is.EqualTo(CodesVeto.NonArme));
        });
    }

    // A connector restart never resets the number to zero.
    [Test]
    public async Task VerifierAsync_WhenConnectorRestarts_ShouldNeverRestartTheSignedCount()
    {
        var preuve = Preuve(Portee(nombre: 1));
        var avant = Armement(fichier: true);
        var premiere = await avant.VerifierAsync(Ordre(preuve), Reboot(104), CancellationToken.None);
        avant.Dispose();

        using var apres = Armement(fichier: true);
        var rejouee = await apres.VerifierAsync(Ordre(preuve), Reboot(104), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(premiere, Is.Null);
            Assert.That(rejouee?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    // Writes of a token counted under the signed cap; another job refused.
    [Test]
    public async Task VerifierAsync_WhenTokenProof_ShouldCountEachOperationAndRefuseOtherJobs()
    {
        using var armement = Armement();
        var jeton = Preuve(Portee(nombre: 2, job: "jeton:abc", gestes: ["11"]));

        var une = await armement.VerifierAsync(Ordre(jeton, numero: "11131.26A-1"), Reboot(104), CancellationToken.None);
        var deux = await armement.VerifierAsync(Ordre(jeton, numero: "11131.26A-2"), Reboot(105), CancellationToken.None);
        var trois = await armement.VerifierAsync(Ordre(jeton, numero: "11131.26A-3"), Reboot(106), CancellationToken.None);
        var job = await armement.VerifierAsync(Ordre(Preuve(Portee(job: "plan:1"))), Reboot(104), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(une, Is.Null);
            Assert.That(deux, Is.Null);
            Assert.That(trois?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
            Assert.That(job?.Code, Is.EqualTo(CodesVeto.NonArme));
        });
    }

    // An operation number reused by the core does not lift the cap; orders counted by the connector, bounded memory.
    [Test]
    public async Task VerifierAsync_WhenCoreReusesAnOperationNumber_ShouldCapOrdersPerOperationAndForgetEndedScopes()
    {
        _Reglages.GetInteger(ZoneSettings.PasskeyOrdersPerOperation).Returns(2);
        using var armement = Armement();
        var jeton = Preuve(Portee(nombre: 1, job: "jeton:abc", gestes: ["11"]));
        var premier = Ordre(jeton, numero: "11131.26A-1");

        var une = await armement.VerifierAsync(premier, Reboot(104), CancellationToken.None);
        var memeOrdre = await armement.VerifierAsync(premier, Reboot(104), CancellationToken.None);
        var deux = await armement.VerifierAsync(Ordre(jeton, numero: "11131.26A-1"), Reboot(105), CancellationToken.None);
        var trois = await armement.VerifierAsync(Ordre(jeton, numero: "11131.26A-1"), Reboot(106), CancellationToken.None);

        var temps = new Horloge(DateTimeOffset.UtcNow);
        var compteur = new CompteurJeton(new CompteurPorteesMemoire(), temps);
        var portee = Portee(nombre: 5, job: "jeton:abc", gestes: ["11"]);
        await compteur.PrendreAsync(portee, "11131.26A-1", "o1", 2, CancellationToken.None);
        temps.Maintenant = portee.Fin.AddSeconds(1);
        await compteur.PrendreAsync(portee with { Fin = portee.Fin.AddHours(1) }, "11131.26A-2", "o2", 2, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(une, Is.Null);
            Assert.That(memeOrdre, Is.Null);
            Assert.That(deux, Is.Null);
            Assert.That(trois?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
            Assert.That(compteur.Suivies, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task PrendreAsync_WhenOrdersOfOneOperationArriveTogether_ShouldCountOnce()
    {
        var lent = new CompteurLent();
        var compteur = new CompteurJeton(lent, TimeProvider.System);
        var portee = Portee(nombre: 1, job: "jeton:abc", gestes: ["11"]);

        // Bulk action: four orders of the same operation arrive together, before the first take from the counter.
        var ordres = Enumerable.Range(0, 4).Select(i => compteur.PrendreAsync(portee, "11131.26A-1", "o" + i, 10, CancellationToken.None)).ToList();
        lent.Liberer();
        var pris = await Task.WhenAll(ordres);

        Assert.Multiple(() =>
        {
            Assert.That(pris, Is.All.True, "une exécution signée pour toute l'opération");
            Assert.That(lent.Prises, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task VerifierAsync_WhenOptionsDoNotRequireUserVerification_ShouldStillRequireIt()
    {
        var portee = Portee();
        var d = RandomNumberGenerator.GetBytes(32);
        var defi = PorteePasskey.Defi(d, portee);
        var laxistes = new JsonObject { ["challenge"] = ReponsePasskey.B64(defi), ["userVerification"] = "discouraged" }.ToJsonString();
        var reponse = new JsonObject { ["id"] = "pk-alice" }.ToJsonString();
        var preuve = new PreuvePortee(portee, ReponsePasskey.B64(d), laxistes, reponse);
        var stock = new StockPasskeysMemoire();
        await stock.EcrireAsync(Passkey("pk-alice", Alice, false), CancellationToken.None);
        var verificateur = Substitute.For<IVerificateurPasskey>();
        verificateur.Simule.Returns(true);
        verificateur.OptionsAssertion(Arg.Any<byte[]>(), Arg.Any<IEnumerable<PasskeyConnue>>()).Returns("options-du-connecteur");
        verificateur.VerifierAssertionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PasskeyConnue>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<uint?>(1));

        var passkey = await PreuvesPasskey.VerifierAsync(preuve, stock, verificateur, _ => true, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(passkey?.Id, Is.EqualTo("pk-alice"));
            verificateur.Received().OptionsAssertion(Arg.Is<byte[]>(o => o.SequenceEqual(defi)), Arg.Any<IEnumerable<PasskeyConnue>>());
            verificateur.Received(1).VerifierAssertionAsync("options-du-connecteur", reponse, Arg.Any<PasskeyConnue>(), Arg.Any<CancellationToken>());
            verificateur.DidNotReceive().VerifierAssertionAsync(laxistes, Arg.Any<string>(), Arg.Any<PasskeyConnue>(), Arg.Any<CancellationToken>());
        });
    }

    /// <summary>Connector counter that only answers once released: the orders of an operation all arrive during the first take.</summary>
    private sealed class CompteurLent : ICompteurPortees
    {
        private readonly TaskCompletionSource _Porte = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CompteurPorteesMemoire _Memoire = new();
        private int _Prises;

        public int Prises => Volatile.Read(ref _Prises);

        public void Liberer() => _Porte.SetResult();

        public async Task<bool> PrendreAsync(string cle, int max, DateTimeOffset fin, CancellationToken ct)
        {
            Interlocked.Increment(ref _Prises);
            await _Porte.Task;
            return await _Memoire.PrendreAsync(cle, max, fin, ct);
        }
    }

    private sealed class Horloge(DateTimeOffset depart) : TimeProvider
    {
        public DateTimeOffset Maintenant { get; set; } = depart;

        public override DateTimeOffset GetUtcNow() => Maintenant;
    }

    // Rotation of the core key signed by a trusted admin passkey, bound to the new key.
    [Test]
    public async Task RotationSigneeAsync_WhenSwitchOn_ShouldRequireATrustedAdminPasskeyBoundToTheNewKey()
    {
        using var armement = Armement();
        var annonce = new AnnonceCle(AnnonceCle.NatureAttendue, "coeur-neuve", "cle-neuve", "coeur-vieille", DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddHours(24));
        var admin = Preuve(PorteePasskey.Rotation("coeur-neuve", "cle-neuve"), passkey: "pk-admin");

        var sans = await armement.RotationSigneeAsync(annonce, CancellationToken.None);
        var autreCle = await armement.RotationSigneeAsync(annonce with { Preuve = Preuve(PorteePasskey.Rotation("coeur-autre", "cle-autre"), passkey: "pk-admin") },
            CancellationToken.None);
        var pasAdmin = await armement.RotationSigneeAsync(annonce with { Preuve = Preuve(PorteePasskey.Rotation("coeur-neuve", "cle-neuve")) },
            CancellationToken.None);
        var signee = await armement.RotationSigneeAsync(annonce with { Preuve = admin }, CancellationToken.None);
        _Reglages.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        var eteint = await armement.RotationSigneeAsync(annonce, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sans, Is.False);
            Assert.That(autreCle, Is.False);
            Assert.That(pasAdmin, Is.False);
            Assert.That(signee, Is.True);
            Assert.That(eteint, Is.True, "réglage éteint : la signature de l'ancienne clé suffit, comme avant");
        });
    }

    // The keyring guard refuses the announcement, the old key remains alone.
    [Test]
    public void Accepter_WhenGuardRefuses_ShouldNotAddTheNewKey()
    {
        using var vieille = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var neuve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trousseau = new TrousseauCles();
        trousseau.Ajouter("coeur-vieille", vieille.ExportSubjectPublicKeyInfo());
        var maintenant = DateTimeOffset.UtcNow;
        var annonce = new SignataireOrdres("coeur-vieille", vieille).Signer(new AnnonceCle(AnnonceCle.NatureAttendue, "coeur-neuve",
            System.Buffers.Text.Base64Url.EncodeToString(neuve.ExportSubjectPublicKeyInfo()), "coeur-vieille", maintenant, maintenant.AddHours(24)));

        var issue = trousseau.Accepter(annonce, maintenant, out _, _ => false);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Refusee));
            Assert.That(trousseau.Etat("coeur-neuve"), Is.EqualTo(EtatCle.Inconnue));
        });
    }

    // The core only rotates to the key that the admin passkey signed.
    [Test]
    public async Task SignerRotationAsync_WhenAdminSignsThePreparedKey_ShouldAnnounceItWithTheProof()
    {
        var stock = new StockPasskeysMemoire();
        await stock.EcrireAsync(Passkey("pk-admin", Admin, true), CancellationToken.None);
        await stock.EcrireAsync(Passkey("pk-alice", Alice, false), CancellationToken.None);
        var service = new ServicePasskeys("local", stock, new VerificateurSimule(), new DefisPasskey(TimeProvider.System), new RegistrePortees(TimeProvider.System),
            TimeProvider.System, NullLogger.Instance);
        using var cles = Wilco.Api.Tunnel.ClesCoeur.ChargerOuCreer(null, TimeProvider.System);
        var (kid, clePublique) = cles.Preparer();

        var nonAdmin = await service.DefiRotationAsync(Alice, false, kid, clePublique, CancellationToken.None);
        var defi = (await service.DefiRotationAsync(Admin, true, kid, clePublique, CancellationToken.None)).Valeur!;
        var preuve = await service.SignerRotationAsync(defi.Id, Reponse("pk-admin", defi.Options), Admin, true, CancellationToken.None);
        var autre = Preuve(PorteePasskey.Rotation("coeur-autre", "cle-autre"), passkey: "pk-admin");

        Assert.Multiple(() =>
        {
            Assert.That(nonAdmin.Refus, Is.EqualTo(CodesPasskey.AucunePasskey));
            Assert.That(preuve, Is.Not.Null);
            Assert.That(() => cles.Renouveler(TimeSpan.FromHours(24), autre), Throws.InvalidOperationException);
            var annonce = SerialisationContrat.LireAnnonce(System.Buffers.Text.Base64Url.DecodeFromChars(cles.Renouveler(TimeSpan.FromHours(24), preuve!.Contrat()).Charge));
            Assert.That(annonce?.Kid, Is.EqualTo(kid));
            Assert.That(annonce?.Preuve?.Reponse, Is.EqualTo(preuve.Reponse));
        });
    }

    // --- Aides ---

    private ArmementDistant Armement(bool fichier = false) =>
        new("prod1", ["dc-prod"], _Confiance, new VerificateurSimule(), _Reglages,
            fichier ? new CompteurPorteesFichier(Path.Combine(_Dossier, "portees-comptees.json"), TimeProvider.System) : new CompteurPorteesMemoire(),
            TimeProvider.System, NullLogger.Instance);

    private static PorteePasskey Portee(int nombre = 3, string connecteur = "prod1", string? job = null, IReadOnlyList<string>? gestes = null) =>
        new(connecteur, "dc-prod", Alice, gestes ?? [Redemarrer], [], nombre, DateTimeOffset.UtcNow.AddMinutes(30), job);

    /// <summary>Simulated proof: the simulated passkey returns the challenge as is (<see cref="VerificateurSimule" />).</summary>
    internal static PreuvePasskey Preuve(PorteePasskey portee, string passkey = "pk-alice", int octets = 32)
    {
        var d = RandomNumberGenerator.GetBytes(octets);
        var options = new JsonObject { ["simule"] = true, ["challenge"] = ReponsePasskey.B64(PorteePasskey.Defi(d, portee)) }.ToJsonString();
        return new PreuvePortee(portee, ReponsePasskey.B64(d), options, Reponse(passkey, options)).Contrat();
    }

    private static string Reponse(string passkey, string options) =>
        new JsonObject { ["simule"] = true, ["id"] = passkey, ["challenge"] = JsonNode.Parse(options)!["challenge"]!.GetValue<string>() }.ToJsonString();

    internal static PasskeyConnue Passkey(string id, string oid, bool admin) =>
        new(id, oid, id, [], [], 0, admin, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true);

    private static Ordre Ordre(PreuvePasskey preuve, string oid = Alice, string numero = "11131.26A-1")
    {
        var now = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "prod1", "dc-prod",
            new Emetteur(oid, null, NatureEmetteur.Personne, null, numero), null, new Geste(GestesVeto.Armement, []), preuve);
    }

    private static ProxmoxWrite Reboot(int vmid) => new(HttpMethod.Post, $"/nodes/pve1/qemu/{vmid}/status/reboot", null);
}
