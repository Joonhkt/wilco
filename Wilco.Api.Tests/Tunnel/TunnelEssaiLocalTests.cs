using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Host;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Tunnel;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Entities.Settings;
using Wilco.Contrats;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>
///     Local trial core ↔ connector host: a real Kestrel listener in mTLS (free loopback port), the host's tunnel client, and
///     the host's local connector on the fake Proxmox. Invariants 11 (certificates), 15 (never replayed), 16 (chained log).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class TunnelEssaiLocalTests
{
    /// <summary>Safety limit of the waits (outright failure if the tunnel never answers): generous, because the suite often runs on a loaded
    /// machine.</summary>
    private static readonly TimeSpan _LimiteDeSecurite = TimeSpan.FromSeconds(60);

    private const string Kid = "coeur-test";
    private const string Jeton = "wilco@pve!test";
    private const string Secret = "11111111-2222-3333-4444-555555555555";

    private X509Certificate2 _Ac = null!;
    private X509Certificate2 _CertCoeur = null!;
    private X509Certificate2 _CertConnecteur = null!;
    private ECDsa _CleCoeur = null!;
    private SignataireOrdres _Signataire = null!;
    private WebApplication _FakePve = null!;
    private WebApplication _Coeur = null!;
    private RegistreConnecteurs _Registre = null!;
    private string _Url = "";
    private string _Chemin = "";
    private int _Ecritures;
    private readonly List<CancellationTokenSource> _Sessions = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Ac = CertificatsDeTest.Ac();
        _CertCoeur = CertificatsDeTest.Emettre(_Ac, "urn:wilco:coeur");
        _CertConnecteur = CertificatsDeTest.Emettre(_Ac, "urn:wilco:connecteur:prod1");
        _CleCoeur = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _Signataire = new SignataireOrdres(Kid, _CleCoeur);

        _FakePve = FakePveApp.Build(new FakePveOptions { ClusterName = "pve-tunnel", TokenId = Jeton, TokenSecret = Secret },
            configure: b => b.WebHost.UseTestServer());
        await _FakePve.StartAsync();
        _Chemin = await CheminEcritureAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(EcouteurTunnel.Https(_CertCoeur, _Ac, TimeProvider.System))));
        _Coeur = builder.Build();
        _Coeur.UseWebSockets();
        _Registre = new RegistreConnecteurs(TimeProvider.System, NullLoggerFactory.Instance);
        _Coeur.Run(c => EcouteurTunnel.TraiterAsync(c, _Registre, _Ac, TimeProvider.System, Trame.TailleMaxDefaut, NullLogger.Instance));
        await _Coeur.StartAsync();
        _Url = $"wss://localhost:{new Uri(_Coeur.Urls.First()).Port}/tunnel";
    }

    [TearDown]
    public async Task TearDown()
    {
        foreach (var session in _Sessions)
            await session.CancelAsync();
        _Sessions.Clear();
        await AttendreAsync(() => _Registre.Tous.All(c => !c.Connecte));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _Coeur.DisposeAsync();
        await _FakePve.DisposeAsync();
        _CleCoeur.Dispose();
        _Ac.Dispose();
        _CertCoeur.Dispose();
        _CertConnecteur.Dispose();
    }

    [Test]
    public async Task ExecuterAsync_WhenOrderSentThroughTunnel_ShouldRunOnFakePveAndJournalIt()
    {
        var hote = Hote(Accepte());
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        var avant = _Ecritures;

        var resultat = await distant.ExecuterAsync(Signer(Ordre()), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(resultat.Upid, Does.StartWith("UPID:"));
            Assert.That(_Ecritures - avant, Is.EqualTo(1));
            Assert.That(hote.Lignes.Single().Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(hote.Lignes.Single().Ordre, Is.EqualTo(resultat.Ordre));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenRedfishActionSentThroughTunnel_ShouldRunItWithThePasswordOfTheVmOnly()
    {
        var carte = new CarteRedfish();
        var hote = Hote(Accepte(), cibles: CiblesVm(), http: carte);
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        var enveloppe = Signer(Ordre(GesteRedfish(ActionRedfish)));

        var resultat = await distant.ExecuterAsync(enveloppe, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(SortiesGestes.LireEnvoi(resultat.Donnees).Status, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(carte.Corps, Is.EqualTo(new[] { ActionRedfish }));
            Assert.That(carte.Authentification.Single(), Is.EqualTo(Convert.ToBase64String(Encoding.UTF8.GetBytes("root:MDP-REDFISH"))));
            Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(enveloppe.Charge.Replace('-', '+').Replace('_', '/').PadRight(
                (enveloppe.Charge.Length + 3) / 4 * 4, '='))), Does.Not.Contain("MDP-REDFISH"), "le mot de passe de la carte n'est jamais dans l'ordre");
            Assert.That(hote.Lignes.Single().Corps, Is.EqualTo("geste"));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenRedfishBodyDoesNotMatchTheSignedFingerprint_ShouldRefuseWithoutCallingTheCard()
    {
        var carte = new CarteRedfish();
        Ouvrir(Hote(Accepte(), cibles: CiblesVm(), http: carte));
        var distant = await ConnecteAsync("prod1");
        var geste = GesteRedfish(ActionRedfish) with { Contenu = """{"ResetType":"ForceOff"}""" };

        var resultat = await distant.ExecuterAsync(Signer(Ordre(geste)), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
            Assert.That(carte.Corps, Is.Empty);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenGestureTargetUnknownToTheVm_ShouldRefuseAsNotAvailableRemotelyAndJournalIt()
    {
        var hote = Hote(Accepte(), cibles: CiblesVm());
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");

        var ipmi = await distant.ExecuterAsync(Signer(Ordre(new Geste(GestesBmc.IpmiDemarrer, Catalogue.Ipmi("10.9.9.9", 623)))), null, CancellationToken.None);
        var commande = await distant.ExecuterAsync(Signer(Ordre(new CommandeNoeud("check", "pve9", []))), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ipmi.Code, Is.EqualTo(nameof(CodeRefus.NonDisponibleADistance)));
            Assert.That(commande.Code, Is.EqualTo(nameof(CodeRefus.NonDisponibleADistance)));
            Assert.That(hote.Lignes.Select(l => l.Statut), Is.EqualTo(new[] { StatutResultat.Refuse, StatutResultat.Refuse }));
            Assert.That(JournalOrdres.VerifierChaine(hote.Lignes), Is.True);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenHostArmingRefusesAnIpmiGesture_ShouldNotReachTheCard()
    {
        Ouvrir(Hote(Distant(), cibles: CiblesVm()));
        var distant = await ConnecteAsync("prod1");

        var resultat = await distant.ExecuterAsync(Signer(Ordre(new Geste(GestesBmc.IpmiCouper, Catalogue.Ipmi("10.0.1.1", 623)))), null,
            CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task ExecuterAsync_WhenPasskeyProofTravelsWithTheOrder_ShouldWriteOnceThenRefusePastTheSignedCount()
    {
        var confiance = new StockPasskeysMemoire();
        await confiance.EcrireAsync(Passkeys.PasskeysDistantTests.Passkey("pk-alice", "oid-1", false), CancellationToken.None);
        Ouvrir(Hote(Distant(confiance, passkey: true)));
        var distant = await ConnecteAsync("prod1");
        var preuve = Passkeys.PasskeysDistantTests.Preuve(new PorteePasskey("prod1", "dc1", "oid-1", ["11"], [], 1, DateTimeOffset.UtcNow.AddMinutes(30),
            null));
        var avant = _Ecritures;

        var sansPreuve = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = Emetteur("11131.26A-1") }), null, CancellationToken.None);
        var signee = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = Emetteur("11131.26A-1"), Preuve = preuve }), null, CancellationToken.None);
        var depassee = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = Emetteur("11131.26A-2"), Preuve = preuve }), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sansPreuve.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(signee.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(depassee.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
            Assert.That(_Ecritures - avant, Is.EqualTo(1));
        });

        // Action of the number = that of the path (start 1111 or stop 1114): the connector bounds the write by the announced action.
        Emetteur Emetteur(string numero) => new("oid-1", "jules@exemple.test", NatureEmetteur.Personne, null,
            (_Chemin.EndsWith("/start", StringComparison.Ordinal) ? "1111" : "1114") + numero[4..]);
    }

    [TestCase("both", false)]
    [TestCase(Approbations.Passkey, true)]
    [TestCase(Approbations.Coeur, true)]
    public async Task TraiterAsync_WhenTheConnectorSaysWhatItAsks_ShouldOnlyServeAKnownApproval(string approbation, bool admise)
    {
        using var socket = new ClientWebSocket();
        socket.Options.ClientCertificates = [_CertConnecteur];
        socket.Options.RemoteCertificateValidationCallback = (_, coeur, _, _) => CertificatsTunnel.Valider((X509Certificate2)coeur!, _Ac, DateTimeOffset.UtcNow);
        await socket.ConnectAsync(new Uri(_Url), CancellationToken.None);
        await using var lien = new LienTrames(socket);

        await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.Bonjour, SerialisationContrat.Ecrire(TunnelPaire.Bonjour with { Approbation = approbation })),
            CancellationToken.None);

        if (admise)
        {
            Assert.That((await ConnecteAsync("prod1")).Bonjour?.Approbation, Is.EqualTo(approbation));
            return;
        }

        Assert.That(await lien.RecevoirAsync(CancellationToken.None).WaitAsync(_LimiteDeSecurite), Is.Null);
        Assert.That(socket.CloseStatusDescription, Is.EqualTo("Approbation inconnue"));
    }

    // Revocation kept at the core with the tunnel cut, sent at reconnection before any order; a revocation of another key, refused.
    [Test]
    public async Task ServirAsync_WhenScopeRevokedWhileTunnelDown_ShouldRevokeItBeforeAnyOrder()
    {
        var confiance = new StockPasskeysMemoire();
        await confiance.EcrireAsync(Passkeys.PasskeysDistantTests.Passkey("pk-alice", "oid-1", false), CancellationToken.None);
        var portee = new PorteePasskey("prod1", "dc1", "oid-1", ["11"], [], 5, DateTimeOffset.UtcNow.AddMinutes(30), null);
        var revoquee = Passkeys.PasskeysDistantTests.Preuve(portee);
        var gardee = Passkeys.PasskeysDistantTests.Preuve(portee with { NombreMax = 4 });
        using var autreCle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _Registre.Obtenir("prod1").Revoquer([Passkeys.RevocationsDistantTests.Revoquee(revoquee)], lot => Signer(Revocation(lot)));
        Ouvrir(Hote(Distant(confiance, passkey: true)));
        var distant = await ConnecteAsync("prod1");
        var avant = _Ecritures;

        var refusee = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = EmetteurPasskey("11131.26A-1"), Preuve = revoquee }), null,
            CancellationToken.None);
        var fausse = await distant.ExecuterAsync(new SignataireOrdres(Kid, autreCle).Signer(Revocation([Passkeys.RevocationsDistantTests.Revoquee(gardee)])),
            null, CancellationToken.None);
        var acceptee = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = EmetteurPasskey("11131.26A-1"), Preuve = gardee }), null,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refusee.Code, Is.EqualTo(CodesPasskey.PorteeRevoquee));
            Assert.That(fausse.Statut, Is.EqualTo(StatutResultat.Refuse));
            Assert.That(acceptee.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(_Ecritures - avant, Is.EqualTo(1));
        });
    }

    // Revocation kept in the database, core restarted (new register, same database, signature set at startup): sent at
    // reconnection before any order; a revocation past its end for more than a week is purged.
    [Test]
    public async Task ServirAsync_WhenCoreRestartedWithRevocationsInTheDatabase_ShouldStillRevokeBeforeAnyOrder()
    {
        var confiance = new StockPasskeysMemoire();
        await confiance.EcrireAsync(Passkeys.PasskeysDistantTests.Passkey("pk-alice", "oid-1", false), CancellationToken.None);
        var portee = new PorteePasskey("prod1", "dc1", "oid-1", ["11"], [], 5, DateTimeOffset.UtcNow.AddMinutes(30), null);
        var revoquee = Passkeys.PasskeysDistantTests.Preuve(portee with { NombreMax = 3 });
        var base_ = new Wilco.Api.Data.PasskeyRemoteRevocationMemory(TimeProvider.System);
        await base_.KeepAsync("prod1", [new PorteeRevoquee(new string('b', 64), DateTimeOffset.UtcNow.AddDays(-8))], CancellationToken.None);
        var avant = new RegistreConnecteurs(TimeProvider.System, NullLoggerFactory.Instance, base_);
        avant.Obtenir("prod1").Revoquer([Passkeys.RevocationsDistantTests.Revoquee(revoquee)], lot => Signer(Revocation(lot)));
        Assert.That(await base_.PendingAsync("prod1", CancellationToken.None), Has.Count.EqualTo(1), "gardée en base avant tout envoi");
        var registre = _Registre;
        _Registre = new RegistreConnecteurs(TimeProvider.System, NullLoggerFactory.Instance, base_) { SignerRevocation = (_, lot) => Signer(Revocation(lot)) };
        try
        {
            Ouvrir(Hote(Distant(confiance, passkey: true)));
            var distant = await ConnecteAsync("prod1");

            var refusee = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = EmetteurPasskey("11131.26A-1"), Preuve = revoquee }), null,
                CancellationToken.None);

            Assert.Multiple(async () =>
            {
                Assert.That(refusee.Code, Is.EqualTo(CodesPasskey.PorteeRevoquee));
                Assert.That((await base_.PendingAsync("prod1", CancellationToken.None)).Select(r => r.Id), Is.EqualTo(distant.Revoquees),
                    "passée sa fin : purgée");
            });
        }
        finally
        {
            foreach (var session in _Sessions)
                await session.CancelAsync();
            _Sessions.Clear();
            await AttendreAsync(() => _Registre.Tous.All(c => !c.Connecte));
            _Registre = registre;
        }
    }

    // Scope of a scheduled job through the tunnel: one launch accepted, the next one beyond the signed number refused.
    [Test]
    public async Task ExecuterAsync_WhenProgrammedJobProofTravels_ShouldCountRunsOnTheConnector()
    {
        var confiance = new StockPasskeysMemoire();
        await confiance.EcrireAsync(Passkeys.PasskeysDistantTests.Passkey("pk-alice", "oid-1", false), CancellationToken.None);
        Ouvrir(Hote(Distant(confiance, passkey: true)));
        var distant = await ConnecteAsync("prod1");
        var preuve = Passkeys.PasskeysDistantTests.Preuve(new PorteePasskey("prod1", "dc1", "oid-1", ["11"], [], 1, DateTimeOffset.UtcNow.AddMinutes(30),
            "plan:abc"));

        var premier = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = EmetteurPasskey("11131.26A-1") with { Job = "job-1" }, Preuve = preuve }),
            null, CancellationToken.None);
        var second = await distant.ExecuterAsync(Signer(Ordre() with { Emetteur = EmetteurPasskey("11131.26A-2") with { Job = "job-2" }, Preuve = preuve }),
            null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(premier.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(second.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    /// <summary>Issuer of a write under passkey: the action of the number follows the path (start 1111 or stop 1114).</summary>
    private Emetteur EmetteurPasskey(string numero) => new("oid-1", "jules@exemple.test", NatureEmetteur.Personne, null,
        (_Chemin.EndsWith("/start", StringComparison.Ordinal) ? "1111" : "1114") + numero[4..]);

    private static Ordre Revocation(IReadOnlyList<PorteeRevoquee> portees)
    {
        var maintenant = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(60), "prod1", null,
            new Emetteur(null, null, NatureEmetteur.Systeme, null, null), null, new RevoquerPortees(portees));
    }

    [Test]
    public async Task ExecuterAsync_WhenRefusedByVetoOrForged_ShouldJournalEveryRefusalInTheChain()
    {
        var hote = Hote(Distant());
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        using var autreCle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var avant = _Ecritures;

        var nonArme = await distant.ExecuterAsync(Signer(Ordre()), null, CancellationToken.None);
        var forge = await distant.ExecuterAsync(new SignataireOrdres(Kid, autreCle).Signer(Ordre()), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(nonArme.Code, Is.EqualTo(CodesVeto.NonArme), "l'hôte ne vérifie pas encore une portée : toute écriture non dispensée est refusée");
            Assert.That(forge.Statut, Is.EqualTo(StatutResultat.Refuse));
            Assert.That(forge.Code, Is.EqualTo(nameof(CodeRefus.SignatureFausse)));
            Assert.That(_Ecritures - avant, Is.Zero);
            Assert.That(hote.Lignes.Select(l => l.Statut), Is.EqualTo(new[] { StatutResultat.Refuse, StatutResultat.Refuse }));
            Assert.That(JournalOrdres.VerifierChaine(hote.Lignes), Is.True);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenTunnelCutDuringOrder_ShouldReportUnknownOutcomeAndNeverReplayIt()
    {
        var appele = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var libere = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            appele.TrySetResult();
            await libere.Task;
            return (RefusArmement?)null;
        });
        var hote = Hote(armement);
        var premiere = Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        var avant = _Ecritures;
        var enveloppe = Signer(Ordre());

        var envoi = distant.ExecuterAsync(enveloppe, null, CancellationToken.None);
        await appele.Task.WaitAsync(_LimiteDeSecurite);
        await premiere.CancelAsync();
        var pendantLaCoupure = await envoi.WaitAsync(_LimiteDeSecurite);
        var id = pendantLaCoupure.Ordre;
        var etatCoupe = distant.EtatOrdre(id);
        libere.SetResult();
        await AttendreAsync(() => hote.Journal.Issue(id) is not null);
        Ouvrir(hote);
        await AttendreAsync(() => distant.IssueDe(id) is not null);

        Assert.Multiple(() =>
        {
            Assert.That(pendantLaCoupure.Code, Is.EqualTo(CodesTunnel.IssueInconnue));
            Assert.That(etatCoupe, Is.EqualTo(EtatOrdreEnVol.IssueInconnue));
            Assert.That(distant.IssueDe(id)?.Statut, Is.EqualTo(StatutResultat.Ok), "issue redemandée au retour");
            Assert.That(distant.EtatOrdre(id), Is.EqualTo(EtatOrdreEnVol.Termine));
            Assert.That(_Ecritures - avant, Is.EqualTo(1), "exécuté une seule fois, jamais rejoué");
            Assert.That(hote.Lignes.Count(l => l.Ordre == id), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenNoTunnel_ShouldNotSendAndSayConnectorAbsent()
    {
        var resultat = await _Registre.Obtenir("absent").ExecuterAsync(Signer(Ordre("absent")), null, CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(CodesTunnel.Absent));
    }

    [Test]
    public async Task SessionAsync_WhenCertificateFromAnotherCaOrExpired_ShouldNotOpenTunnel()
    {
        using var autreAc = CertificatsDeTest.Ac();
        using var etranger = CertificatsDeTest.Emettre(autreAc, "urn:wilco:connecteur:prod1");
        using var expire = CertificatsDeTest.Emettre(_Ac, "urn:wilco:connecteur:prod1", DateTimeOffset.UtcNow.AddDays(-30),
            DateTimeOffset.UtcNow.AddMinutes(-1));

        foreach (var certificat in new[] { etranger, expire })
        {
            var hote = Hote(Accepte(), certificat);
            Assert.That(async () => await hote.Client.SessionAsync(CancellationToken.None), Throws.Exception);
        }

        Assert.That(_Registre.Tous.Any(c => c.Connecte), Is.False);
    }

    [Test]
    public async Task Session_WhenCertificateExpiresDuringSession_ShouldCloseAndRenew()
    {
        using var court = CertificatsDeTest.Emettre(_Ac, "urn:wilco:connecteur:prod-court", DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddSeconds(6));
        var hote = Hote(Accepte(), court, "prod-court");

        var session = hote.Client.SessionAsync(CancellationToken.None);
        var distant = await ConnecteAsync("prod-court");

        Assert.That(await session.WaitAsync(_LimiteDeSecurite), Is.True);
        await AttendreAsync(() => !distant.Connecte);
    }

    [Test]
    public void Echeance_WhenInLastTenDays_ShouldRenewAndRecheckWithinAnHour()
    {
        var maintenant = DateTimeOffset.UtcNow;

        Assert.Multiple(() =>
        {
            Assert.That(ClientTunnel.Echeance(maintenant.AddDays(5), maintenant), Is.EqualTo((false, true, ClientTunnel.VerificationCertificat)));
            Assert.That(ClientTunnel.Echeance(maintenant.AddDays(20), maintenant), Is.EqualTo((false, false, ClientTunnel.VerificationCertificat)));
            Assert.That(ClientTunnel.Echeance(maintenant.AddMinutes(10), maintenant), Is.EqualTo((false, true, TimeSpan.FromMinutes(10))));
            Assert.That(ClientTunnel.Echeance(maintenant, maintenant), Is.EqualTo((true, false, TimeSpan.Zero)));
        });
    }

    [Test]
    public async Task Session_WhenCoreClosesRightAfterHello_ShouldGrowTheWait()
    {
        var hote = Hote(Accepte(), id: "prod2");

        var tenue = await hote.Client.SessionAsync(CancellationToken.None).WaitAsync(_LimiteDeSecurite);

        Assert.That(tenue, Is.False, "fermée par le cœur juste après le bonjour : un échec, l'attente avant l'essai suivant croît");
    }

    [Test]
    public void RenewCertificate_WhenWriteFails_ShouldKeepTheOldCertificate()
    {
        // A file in place of the vault: the tls folder cannot be created there (disk full, permissions).
        var fichier = Path.GetTempFileName();
        var dossier = Directory.CreateTempSubdirectory("wilco-tls-");
        try
        {
            using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var demande = new CertificateRequest("CN=urn:wilco:connecteur:prod1", cle, HashAlgorithmName.SHA256);
            using var signe = demande.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(30));
            // Returned by the core as PEM: without the private key, born on the VM.
            using var nouveau = X509Certificate2.CreateFromPem(signe.ExportCertificatePem());
            var bloque = Hote(Accepte(), dossierCoffre: fichier);
            var libre = Hote(Accepte(), dossierCoffre: dossier.FullName);

            var adopte = bloque.Client.Adopter(nouveau, cle);
            var adopteLibre = libre.Client.Adopter(nouveau, cle);

            Assert.Multiple(() =>
            {
                Assert.That(adopte, Is.False);
                Assert.That(bloque.Client.Certificat.Thumbprint, Is.EqualTo(_CertConnecteur.Thumbprint), "l'ancien, encore admis, reste celui des sessions");
                Assert.That(adopteLibre, Is.True);
                Assert.That(libre.Client.Certificat.Thumbprint, Is.EqualTo(nouveau.Thumbprint), "écrit : la paire neuve sert à la session suivante");
            });
        }
        finally
        {
            File.Delete(fichier);
            dossier.Delete(true);
        }
    }

    [Test]
    public async Task SessionAsync_WhenHelloFromAnotherConnectorThanCertificate_ShouldBeClosed()
    {
        var hote = Hote(Accepte(), id: "prod2");

        await hote.Client.SessionAsync(CancellationToken.None).WaitAsync(_LimiteDeSecurite);

        Assert.That(_Registre.Tous.Any(c => c.Connecte), Is.False);
    }

    [Test]
    public async Task SessionAsync_WhenServerCertificateIsNotTheCore_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientTunnel.ValiderCoeur(_CertCoeur, System.Net.Security.SslPolicyErrors.None, _Ac, TimeProvider.System), Is.True);
            Assert.That(ClientTunnel.ValiderCoeur(_CertConnecteur, System.Net.Security.SslPolicyErrors.None, _Ac, TimeProvider.System), Is.False);
            Assert.That(ClientTunnel.ValiderCoeur(_CertCoeur, System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch, _Ac,
                TimeProvider.System), Is.False);
        });
        await Task.CompletedTask;
    }

    [Test]
    public void Bonjour_WhenBuilt_ShouldCarryCertificateFingerprintButNeverThePrivateKey()
    {
        var journal = new JournalOrdres(TimeProvider.System);

        var bonjour = ClientTunnel.Bonjour("prod1", _CertConnecteur, journal);
        var json = Encoding.UTF8.GetString(SerialisationContrat.Ecrire(bonjour));
        var cle = Convert.ToBase64String(_CertConnecteur.GetECDsaPrivateKey()!.ExportPkcs8PrivateKey());

        Assert.Multiple(() =>
        {
            Assert.That(bonjour.EmpreinteCertificat, Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(_CertConnecteur.RawData))));
            Assert.That(bonjour.DerniereTeteAudit, Is.EqualTo(LigneJournal.Origine));
            Assert.That(json, Does.Not.Contain(cle[..40]));
        });
    }

    private sealed record HoteDeTest(ClientTunnel Client, JournalOrdres Journal, List<LigneJournal> Lignes);

    private HoteDeTest Hote(IArmementZone armement, X509Certificate2? certificat = null, string id = "prod1", Func<HttpMessageHandler>? handler = null,
        Func<WebSocket>? socket = null, ICiblesZone? cibles = null, IHttpClientFactory? http = null, ICoffreSecrets? coffre = null,
        string? dossierCoffre = null, TrousseauHote? cles = null)
    {
        var reglages = new ReglagesHote(new Dictionary<string, string?>());
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>())
            .Returns(_ => handler?.Invoke() ?? new Compteur(_FakePve.GetTestServer().CreateHandler(), () => Interlocked.Increment(ref _Ecritures)));
        handlers.ConnectWebSocketAsync(Arg.Any<ProxmoxConnection>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(_ => socket is null ? throw new WebSocketException("Proxmox injoignable") : Task.FromResult(socket()));
        var trousseau = cles?.Trousseau ?? new TrousseauCles();
        if (cles is null)
            trousseau.Ajouter(Kid, _CleCoeur.ExportSubjectPublicKeyInfo());
        var connecteur = new ConnecteurLocal(id, trousseau, handlers, armement, reglages, TimeProvider.System, NullLogger.Instance, http: http, cibles: cibles,
            coffre: coffre);
        var datacenter = new DatacenterHote { Id = "dc1", Nom = "Prod 1", Url = "http://fake-pve.test:8006", JetonId = Jeton };
        connecteur.Ouvrir(datacenter.Connexion(Secret));
        var lignes = new List<LigneJournal>();
        var journal = new JournalOrdres(TimeProvider.System, l =>
        {
            lock (lignes)
                lignes.Add(l);
        });
        var service = new ServiceOrdres(connecteur, journal, NullLogger.Instance);
        var options = dossierCoffre is null ? new OptionsHote { Id = id, Coeur = _Url } : new OptionsHote { Id = id, Coeur = _Url, Coffre = dossierCoffre };
        return new HoteDeTest(new ClientTunnel(options, certificat ?? _CertConnecteur, _Ac, service, journal, TimeProvider.System,
            NullLogger<ClientTunnel>.Instance, sansCle: cles?.SansCle ?? CancellationToken.None), journal, lignes);
    }

    private CancellationTokenSource Ouvrir(HoteDeTest hote)
    {
        var session = new CancellationTokenSource();
        _Sessions.Add(session);
        _ = Task.Run(() => hote.Client.SessionAsync(session.Token));
        return session;
    }

    private async Task<ConnecteurDistant> ConnecteAsync(string id)
    {
        var distant = _Registre.Obtenir(id);
        await AttendreAsync(() => distant.Connecte);
        return distant;
    }

    /// <summary>Arming of the remote connector (host): passkey setting off by default (any non-exempt write refused).</summary>
    private static ArmementDistant Distant(StockPasskeysMemoire? confiance = null, bool passkey = false) =>
        new("prod1", ["dc1"], confiance ?? new StockPasskeysMemoire(), new VerificateurSimule(),
            new ReglagesHote(new Dictionary<string, string?> { [ZoneSettings.ProductionPasskey.Key] = passkey ? "true" : "false" }),
            new CompteurPorteesMemoire(), TimeProvider.System, NullLogger.Instance);

    private static IArmementZone Accepte()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns((RefusArmement?)null);
        return armement;
    }

    private Ordre Ordre(string connecteur = "prod1")
    {
        var maintenant = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(60), connecteur, "dc1",
            new Emetteur("oid-1", "jules@exemple.test", NatureEmetteur.Personne, null, null), "portee-1",
            new Ecriture(CibleEcriture.Pve, "POST", _Chemin, [], 30));
    }

    private EnveloppeSignee Signer(Ordre ordre) => _Signataire.Signer(ordre);

    private Ordre Ordre(CorpsOrdre corps) => Ordre() with { Corps = corps };

    private const string ActionRedfish = """{"ResetType":"GracefulRestart"}""";

    private static readonly Uri _RacineRedfish = new("https://10.0.1.2");

    private static Geste GesteRedfish(string json)
    {
        var uri = new Uri(_RacineRedfish, "/redfish/v1/Systems/1/Actions/ComputerSystem.Reset");
        return new Geste(GestesBmc.RedfishAction, Catalogue.Redfish(_RacineRedfish, uri, json), json);
    }

    /// <summary>Targets of the VM: an IPMI card on pve1, a Redfish card on pve2; passwords "read" on the VM.</summary>
    private static CiblesHote CiblesVm() => new([
        new DatacenterHote
        {
            Id = "dc1",
            Noeuds =
            [
                new NoeudHote { Nom = "pve1", Adresse = "10.0.0.1", Carte = new CarteHote { Adresse = "10.0.1.1", Utilisateur = "admin", FichierMotDePasse = "ipmi" } },
                new NoeudHote
                {
                    Nom = "pve2", Adresse = "10.0.0.2",
                    Carte = new CarteHote { Nature = "redfish", Adresse = _RacineRedfish.ToString(), Utilisateur = "root", FichierMotDePasse = "redfish" }
                }
            ]
        }
    ], fichier => fichier == "redfish" ? "MDP-REDFISH" : fichier == "ipmi" ? "MDP-IPMI" : null);

    /// <summary>Fake Redfish card: keeps the body and authentication of each action, answers 204.</summary>
    private sealed class CarteRedfish : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Corps { get; } = [];

        public List<string> Authentification { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Corps.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            Authentification.Add(request.Headers.Authorization?.Parameter ?? "");
            return new HttpResponseMessage(HttpStatusCode.NoContent) { Content = new StringContent("") };
        }
    }

    /// <summary>Real write of the fake Proxmox: start a stopped VM, otherwise stop a running VM.</summary>
    private async Task<string> CheminEcritureAsync()
    {
        using var client = _FakePve.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"PVEAPIToken={Jeton}={Secret}");
        using var document = JsonDocument.Parse(await client.GetStringAsync("/api2/json/cluster/resources?type=vm"));
        var vm = document.RootElement.GetProperty("data").EnumerateArray().First(v => v.GetProperty("type").GetString() == "qemu");
        var action = vm.GetProperty("status").GetString() == "running" ? "stop" : "start";
        return $"/nodes/{vm.GetProperty("node").GetString()}/qemu/{vm.GetProperty("vmid").GetInt32()}/status/{action}";
    }

    private static async Task AttendreAsync(Func<bool> condition)
    {
        var fin = DateTime.UtcNow.Add(_LimiteDeSecurite);
        while (!condition())
        {
            if (DateTime.UtcNow > fin)
                Assert.Fail($"Condition non atteinte en {_LimiteDeSecurite.TotalSeconds:0} s.");
            await Task.Delay(20);
        }
    }

    private const string CibleConsole = "nodes/pve1/qemu/100/vncwebsocket?port=5900&vncticket=SECRET";

    private static Ordre OrdreFlux(CorpsOrdre corps, string connecteur = "prod1")
    {
        var maintenant = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(60), connecteur, "dc1",
            new Emetteur("oid-1", "jules@exemple.test", NatureEmetteur.Personne, null, null), "portee-1", corps);
    }

    [Test]
    public async Task OuvrirFluxAsync_WhenConsoleThroughTunnel_ShouldCarryBothDirectionsOnAChannelAndCloseWithTheMessage()
    {
        var amont = new SocketEcho();
        Ouvrir(Hote(Accepte(), socket: () => amont));
        var distant = await ConnecteAsync("prod1");
        var canal = distant.ReserverCanal();

        await using var flux = await distant.OuvrirFluxAsync(Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Vnc, CibleConsole, canal))), CancellationToken.None);
        var socket = flux.Socket!;
        await socket.SendAsync(Encoding.UTF8.GetBytes("RFB 003.008"), WebSocketMessageType.Binary, true, CancellationToken.None);
        var tampon = new byte[64];
        var recu = await socket.ReceiveAsync(tampon.AsMemory(), CancellationToken.None);
        await amont.FermerParProxmoxAsync();
        var fin = await socket.ReceiveAsync(tampon.AsMemory(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(flux.Resultat.Statut, Is.EqualTo(StatutResultat.Ok), flux.Resultat.Code);
            Assert.That(Encoding.UTF8.GetString(tampon, 0, recu.Count), Is.EqualTo("RFB 003.008"));
            Assert.That(fin.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That(socket.CloseStatus, Is.EqualTo(WebSocketCloseStatus.NormalClosure), "Proxmox a fermé normalement");
        });
    }

    [Test]
    public async Task OuvrirFluxAsync_WhenTargetIsNotASessionOrSignatureIsForged_ShouldRefuseAndNeverOpenTheUpstreamSocket()
    {
        var ouvertures = 0;
        var hote = Hote(Accepte(), socket: () =>
        {
            ouvertures++;
            return new SocketEcho();
        });
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        using var autreCle = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await using var libre = await distant.OuvrirFluxAsync(Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Vnc, "nodes/pve1/qemu/100/status/stop", distant.ReserverCanal()))),
            CancellationToken.None);
        await using var forge = await distant.OuvrirFluxAsync(new SignataireOrdres(Kid, autreCle).Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Vnc, CibleConsole, distant.ReserverCanal()))),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(libre.Resultat.Code, Is.EqualTo(CodesVeto.FluxRefuse));
            Assert.That(forge.Resultat.Code, Is.EqualTo(nameof(CodeRefus.SignatureFausse)));
            Assert.That(ouvertures, Is.Zero);
            Assert.That(hote.Lignes.Select(l => l.Statut), Is.EqualTo(new[] { StatutResultat.Refuse, StatutResultat.Refuse }));
        });
    }

    [Test]
    public async Task OuvrirFluxAsync_WhenUpstreamIsUnreachable_ShouldRaiseWebSocketExceptionLikeALocalConnection()
    {
        Ouvrir(Hote(Accepte()));
        var distant = await ConnecteAsync("prod1");

        Assert.That(async () => await distant.OuvrirFluxAsync(Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Vnc, CibleConsole, distant.ReserverCanal()))),
            CancellationToken.None), Throws.InstanceOf<WebSocketException>().With.Message.Contains("injoignable"));
    }

    [Test]
    public async Task OuvrirFluxAsync_WhenTunnelCutDuringConsole_ShouldCloseTheSocketWithAMessage()
    {
        var amont = new SocketEcho();
        var session = Ouvrir(Hote(Accepte(), socket: () => amont));
        var distant = await ConnecteAsync("prod1");
        await using var flux = await distant.OuvrirFluxAsync(Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Vnc, CibleConsole, distant.ReserverCanal()))),
            CancellationToken.None);

        await session.CancelAsync();
        var fin = await flux.Socket!.ReceiveAsync(new byte[8].AsMemory(), CancellationToken.None).AsTask().WaitAsync(_LimiteDeSecurite);

        Assert.Multiple(() =>
        {
            Assert.That(fin.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That(flux.Socket!.CloseStatusDescription, Is.Not.Empty);
        });
    }

    // revoquer-coeur runs in another process: it only writes a file, which the running service reads.
    [Test]
    public async Task ExecuteAsync_WhenTheLastCoreKeyIsRevoked_ShouldCloseTheConsoleAndNeverReconnect()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-cles-");
        try
        {
            var (configuration, etat) = (dossier.CreateSubdirectory("etc").FullName, Path.Combine(dossier.FullName, "etat"));
            var cle = Convert.ToBase64String(_CleCoeur.ExportSubjectPublicKeyInfo());
            var cles = TrousseauHote.Charger(configuration, etat, Kid, cle, TimeProvider.System, NullLogger.Instance);
            var amont = new SocketEcho();
            using var client = Hote(Accepte(), socket: () => amont, cles: cles).Client;
            await client.StartAsync(CancellationToken.None);
            try
            {
                var distant = await ConnecteAsync("prod1");
                await using var flux = await distant.OuvrirFluxAsync(Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Vnc, CibleConsole, distant.ReserverCanal()))),
                    CancellationToken.None);
                cles.AppliquerRevocations();
                var avant = (client.Connecte, amont.State);

                TrousseauHote.Revoquer(configuration, etat, Kid, cle, TextWriter.Null, NullLogger.Instance);
                cles.AppliquerRevocations();
                var fin = await flux.Socket!.ReceiveAsync(new byte[8].AsMemory(), CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(15));
                await client.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(15));

                Assert.Multiple(() =>
                {
                    Assert.That(avant, Is.EqualTo((true, WebSocketState.Open)), "rien de révoqué : rien ne se coupe");
                    Assert.That(fin.MessageType, Is.EqualTo(WebSocketMessageType.Close));
                    Assert.That(amont.State, Is.EqualTo(WebSocketState.Closed), "la console est fermée aussi côté Proxmox");
                    Assert.That(client.Connecte, Is.False);
                });
            }
            finally
            {
                await client.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            dossier.Delete(true);
        }
    }

    [Test]
    public async Task ExecuterAsync_WhenUploadThroughTunnel_ShouldDeliverTheMultipartBodyWithSignedTypeAndLength()
    {
        var stub = new StubProxmox();
        Ouvrir(Hote(Accepte(), handler: () => stub));
        var distant = await ConnecteAsync("prod1");
        var octets = Enumerable.Range(0, CanalFlux.TailleSegment * 3 + 7).Select(i => (byte)(i % 251)).ToArray();
        using var contenu = new ByteArrayContent(octets);
        contenu.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("multipart/form-data") { Parameters = { new("boundary", "wilcoabc") } };
        var canal = distant.ReserverCanal();
        var corps = new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve1/storage/local/upload", [], 30,
            new ContenuEnvoye(canal, contenu.Headers.ContentType.ToString(), octets.Length));

        var resultat = await distant.ExecuterAsync(Signer(OrdreFlux(corps)), () => contenu, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(stub.Corps, Is.EqualTo(octets));
            Assert.That(stub.TypeContenu, Is.EqualTo("multipart/form-data; boundary=wilcoabc"));
            Assert.That(stub.Longueur, Is.EqualTo(octets.Length));
        });
    }

    [Test]
    public async Task OuvrirFluxAsync_WhenDownloadThroughTunnel_ShouldStreamTheBodyWithItsHeaders()
    {
        var octets = Enumerable.Range(0, CanalFlux.TailleSegment * 5 + 3).Select(i => (byte)(i % 199)).ToArray();
        var stub = new StubProxmox { Reponse = octets };
        Ouvrir(Hote(Accepte(), handler: () => stub));
        var distant = await ConnecteAsync("prod1");

        await using var flux = await distant.OuvrirFluxAsync(Signer(OrdreFlux(new OuvrirFlux(NatureFlux.Telechargement,
            "nodes/pve1/storage/pbs/file-restore/download?volume=v&filepath=ZXRj&tar=0", distant.ReserverCanal(), 30))), CancellationToken.None);
        using var tout = new MemoryStream();
        await flux.Telechargement!.Content.CopyToAsync(tout);

        Assert.Multiple(() =>
        {
            Assert.That(flux.Resultat.Statut, Is.EqualTo(StatutResultat.Ok), flux.Resultat.Code);
            Assert.That(tout.ToArray(), Is.EqualTo(octets));
            Assert.That(flux.Telechargement.ContentType, Is.EqualTo("application/zip"));
            Assert.That(flux.Telechargement.Length, Is.EqualTo(octets.Length));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenRedfishReadThroughTunnel_ShouldReadTheCardWithTheVmPasswordOnly()
    {
        var carte = new CarteRedfish();
        var hote = Hote(Accepte(), cibles: CiblesVm(), http: carte);
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        var enveloppe = Signer(Ordre(new LectureCarte(NatureLectureCarte.Redfish, "https://10.0.1.2", "/redfish/v1/Systems/1")));

        var resultat = await distant.ExecuterAsync(enveloppe, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(SortiesGestes.LireEnvoi(resultat.Donnees).Status, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(carte.Corps, Is.EqualTo(new[] { "" }), "une lecture, sans corps");
            Assert.That(carte.Authentification.Single(), Is.EqualTo(Convert.ToBase64String(Encoding.UTF8.GetBytes("root:MDP-REDFISH"))));
            Assert.That(Charge(enveloppe), Does.Not.Contain("MDP-REDFISH"), "le mot de passe de la carte n'est jamais dans l'ordre");
            Assert.That(hote.Lignes.Single().Corps, Is.EqualTo("lectureCarte"));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenRedfishReadLeavesTheCardRoot_ShouldRefuseWithoutCallingAnyone()
    {
        var carte = new CarteRedfish();
        Ouvrir(Hote(Accepte(), cibles: CiblesVm(), http: carte));
        var distant = await ConnecteAsync("prod1");

        var resultat = await distant.ExecuterAsync(Signer(Ordre(new LectureCarte(NatureLectureCarte.Redfish, "https://10.0.1.2", "https://autre.test/redfish/v1"))),
            null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Code, Is.EqualTo(CodesVeto.CheminRefuse));
            Assert.That(carte.Corps, Is.Empty);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenCardReadTargetsAnUnknownCard_ShouldRefuseAsNotAvailableRemotely()
    {
        Ouvrir(Hote(Accepte(), cibles: CiblesVm()));
        var distant = await ConnecteAsync("prod1");

        var alimentation = await distant.ExecuterAsync(Signer(Ordre(new LectureCarte(NatureLectureCarte.IpmiAlimentation, "10.9.9.9:623"))), null,
            CancellationToken.None);
        var journal = await distant.ExecuterAsync(Signer(Ordre(new LectureCarte(NatureLectureCarte.IpmiJournal, "10.0.1.1:623", Nombre: 0))), null,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(alimentation.Code, Is.EqualTo(nameof(CodeRefus.NonDisponibleADistance)));
            Assert.That(journal.Code, Is.EqualTo(CodesVeto.HorsCatalogue), "nombre hors bornes");
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenJoinInputLengthDiffersFromTheSignedOne_ShouldRefuseBeforeAnySsh()
    {
        var hote = Hote(Accepte(), cibles: CiblesSsh());
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        var corps = new CommandeNoeud("join", "pve1", ["10.0.0.2"], DelaiSecondes: 60, Entree: new ContenuEnvoye(distant.ReserverCanal(), "text/plain; charset=utf-8", 64));
        var enveloppe = Signer(Ordre(corps));

        var resultat = await distant.ExecuterAsync(enveloppe, () => new StringContent("MDP-ROOT"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
            Assert.That(Charge(enveloppe), Does.Not.Contain("MDP-ROOT"), "le mot de passe root voyage sur le canal, jamais dans l'ordre");
        });
    }

    /// <summary>The key of the VM is not readable as a key: a command let through stops there, before any connection.</summary>
    [TestCase("pkg-update", null, "first-contact")]
    [TestCase("check", null, "erreur-connecteur")]
    [TestCase("pkg-update", "SHA256:connue", "erreur-connecteur")]
    public async Task ExecuterAsync_WhenTheNodeWasNeverSeen_ShouldOnlyLetAReadThrough(string commande, string? empreinte, string attendu)
    {
        Ouvrir(Hote(Accepte(), cibles: CiblesSsh(empreinte)));
        var distant = await ConnecteAsync("prod1");

        var resultat = await distant.ExecuterAsync(Signer(Ordre(new CommandeNoeud(commande, "pve1", []))), null, CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(attendu));
    }

    [Test]
    public async Task ExecuterAsync_WhenTheNodeShowsAnotherHostKey_ShouldSayWhichOne()
    {
        var cibles = Substitute.For<ICiblesZone>();
        cibles.Ssh("dc1", "pve1").Returns(_ => throw new NodeShellHostKeyException("SHA256:vue"));
        Ouvrir(Hote(Accepte(), cibles: cibles));
        var distant = await ConnecteAsync("prod1");

        var resultat = await distant.ExecuterAsync(Signer(Ordre(new CommandeNoeud("check", "pve1", []))), null, CancellationToken.None);

        Assert.That((resultat.Statut, resultat.Code, resultat.Details), Is.EqualTo((StatutResultat.Erreur, "other-host-key", "SHA256:vue")));
    }

    [Test]
    public async Task ExecuterAsync_WhenInputSentToACommandThatReadsNone_ShouldRefuseBeforeAnySsh()
    {
        Ouvrir(Hote(Accepte(), cibles: CiblesSsh()));
        var distant = await ConnecteAsync("prod1");
        var corps = new CommandeNoeud("check", "pve1", [], DelaiSecondes: 60, Entree: new ContenuEnvoye(distant.ReserverCanal(), "text/plain; charset=utf-8", 8));

        var resultat = await distant.ExecuterAsync(Signer(Ordre(corps)), () => new StringContent("MDP-ROOT"), CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
    }

    /// <summary>Not armed: refused after the input is read, before any SSH.</summary>
    [TestCase("self-update", 300_000, CodesVeto.NonArme)]
    [TestCase("net-apply", 300_000, CodesVeto.HorsCatalogue)]
    [TestCase("self-update", 1_048_577, CodesVeto.HorsCatalogue)]
    public async Task ExecuterAsync_WhenInputIsLarge_ShouldTakeItForTheScriptOnly(string commande, int octets, string code)
    {
        Ouvrir(Hote(Distant(), cibles: CiblesSsh()));
        var distant = await ConnecteAsync("prod1");
        IReadOnlyList<string> arguments = commande == "net-apply" ? ["120"] : [];
        var corps = new CommandeNoeud(commande, "pve1", arguments, null, 60, new ContenuEnvoye(distant.ReserverCanal(), "text/plain; charset=utf-8", octets));

        var resultat = await distant.ExecuterAsync(Signer(Ordre(corps)), () => new StringContent(new string('a', octets)), CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(code));
    }

    [Test]
    public async Task ExecuterAsync_WhenProvisioningWithoutTokenInTheVmVault_ShouldAnswerInactiveWithoutReading()
    {
        var proxmox = new Compteur(_FakePve.GetTestServer().CreateHandler(), () => { });
        var appels = 0;
        Ouvrir(Hote(Accepte(), cibles: CiblesVm(), coffre: new CoffreMemoire(), handler: () => new Espion(proxmox, _ => appels++)));
        var distant = await ConnecteAsync("prod1");

        var resultat = await distant.ExecuterAsync(Signer(OrdreSysteme(Provisionnement())), null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(Wilco.Connecteur.Identite.ProvisionnementDistant.LireBilan(resultat.Donnees).Actif, Is.False);
            Assert.That(appels, Is.Zero);
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenProvisioningWithTheVmToken_ShouldRunInTheConnectorAndNeverReturnASecret()
    {
        var coffre = new CoffreMemoire();
        coffre.Ecrire(CleSecret.DuProvisionnement("dc1"), "SECRET-PROVISION");
        var jetons = new List<string>();
        // The fake Proxmox only knows the app's token: the spy notes the token it receives and replaces it.
        var proxmox = _FakePve.GetTestServer().CreateHandler();
        var hote = Hote(Accepte(), cibles: CiblesVm(), coffre: coffre, handler: () => new Espion(proxmox, requete =>
        {
            lock (jetons)
                jetons.Add(requete.Headers.TryGetValues("Authorization", out var valeurs) ? string.Join(",", valeurs) : "");
            requete.Headers.Remove("Authorization");
            requete.Headers.TryAddWithoutValidation("Authorization", $"PVEAPIToken={Jeton}={Secret}");
        }));
        Ouvrir(hote);
        var distant = await ConnecteAsync("prod1");
        var enveloppe = Signer(OrdreSysteme(Provisionnement()));

        var resultat = await distant.ExecuterAsync(enveloppe, null, CancellationToken.None);

        var bilan = Wilco.Connecteur.Identite.ProvisionnementDistant.LireBilan(resultat.Donnees);
        Assert.Multiple(() =>
        {
            Assert.That(resultat.Statut, Is.EqualTo(StatutResultat.Ok), resultat.Code);
            Assert.That(bilan.Actif, Is.True);
            Assert.That(bilan.Rapport, Is.Not.Null);
            Assert.That(jetons, Is.Not.Empty);
            Assert.That(jetons, Has.All.EqualTo("PVEAPIToken=wilco-provision@pve!provision=SECRET-PROVISION"), "jeton de provisionnement du coffre de la VM");
            Assert.That(resultat.Donnees!.Value.GetRawText(), Does.Not.Contain("SECRET-PROVISION"));
            Assert.That(Charge(enveloppe), Does.Not.Contain("SECRET-PROVISION"));
            Assert.That(hote.Lignes.Single().Corps, Is.EqualTo("provisionnerZone"));
        });
    }

    [Test]
    public async Task ExecuterAsync_WhenProvisioningAskedByAPerson_ShouldRefuseIt()
    {
        var coffre = new CoffreMemoire();
        coffre.Ecrire(CleSecret.DuProvisionnement("dc1"), "SECRET-PROVISION");
        Ouvrir(Hote(Accepte(), cibles: CiblesVm(), coffre: coffre));
        var distant = await ConnecteAsync("prod1");

        var resultat = await distant.ExecuterAsync(Signer(Ordre(Provisionnement())), null, CancellationToken.None);

        Assert.That(resultat.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
    }

    private static ProvisionnerZone Provisionnement() =>
        new([new SouhaitIdentite("Local", "u1", "jules", "operateur", true, "local:u1")], 90, 60);

    private Ordre OrdreSysteme(CorpsOrdre corps) =>
        Ordre() with { Corps = corps, Portee = null, Emetteur = new Emetteur(null, null, NatureEmetteur.Systeme, null, null) };

    private static string Charge(EnveloppeSignee enveloppe) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(enveloppe.Charge.Replace('-', '+').Replace('_', '/').PadRight((enveloppe.Charge.Length + 3) / 4 * 4, '=')));

    /// <summary>Targets of the VM with the maintenance SSH key read on the VM (no SSH connection is attempted by these tests).</summary>
    private static CiblesHote CiblesSsh(string? empreinte = null) => new([
        new DatacenterHote { Id = "dc1", FichierCleSsh = "cle", Noeuds = [new NoeudHote { Nom = "pve1", Adresse = "10.0.0.1", EmpreinteSsh = empreinte }] }
    ], fichier => fichier == "cle" ? "CLE-SSH" : null);

    /// <summary>In-memory vault of the VM.</summary>
    private sealed class CoffreMemoire : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Secrets = new(StringComparer.Ordinal);

        public string? Lire(CleSecret cle)
        {
            lock (_Secrets)
                return _Secrets.GetValueOrDefault(cle.Texte);
        }

        public void Ecrire(CleSecret cle, string valeur)
        {
            lock (_Secrets)
                _Secrets[cle.Texte] = valeur;
        }

        public bool Effacer(CleSecret cle)
        {
            lock (_Secrets)
                return _Secrets.Remove(cle.Texte);
        }
    }

    /// <summary>Sees (and may alter) every request to the fake Proxmox.</summary>
    private sealed class Espion(HttpMessageHandler interne, Action<HttpRequestMessage> voir) : DelegatingHandler(interne)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            voir(request);
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Minimal fake Proxmox: records the received body, returns the UPID or, for a GET, the requested content.</summary>
    private sealed class StubProxmox : HttpMessageHandler
    {
        public byte[]? Reponse { get; init; }
        public byte[]? Corps { get; private set; }
        public string? TypeContenu { get; private set; }
        public long? Longueur { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                var telechargement = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Reponse ?? []) };
                telechargement.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
                return telechargement;
            }

            TypeContenu = request.Content!.Headers.ContentType?.ToString();
            Longueur = request.Content.Headers.ContentLength;
            Corps = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":\"UPID:pve1:0001:0002:0003:imgcopy::root@pam:\"}") };
        }
    }

    /// <summary>Upstream console socket: echoes what it is sent; closed by "Proxmox" on demand.</summary>
    private sealed class SocketEcho : WebSocket
    {
        private readonly System.Threading.Channels.Channel<byte[]?> _Messages = System.Threading.Channels.Channel.CreateUnbounded<byte[]?>();
        private WebSocketState _Etat = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _Etat;
        public override string? SubProtocol => "binary";

        public async Task FermerParProxmoxAsync()
        {
            _Etat = WebSocketState.CloseReceived;
            _Messages.Writer.TryWrite(null);
            await Task.CompletedTask;
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            _Messages.Writer.TryWrite(buffer.ToArray());
            return Task.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            var message = await _Messages.Reader.ReadAsync(cancellationToken);
            if (message is null)
                return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, "fin");
            message.AsSpan().CopyTo(buffer.AsSpan());
            return new WebSocketReceiveResult(message.Length, WebSocketMessageType.Binary, true);
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _Etat = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            CloseAsync(closeStatus, statusDescription, cancellationToken);

        public override void Abort() => _Etat = WebSocketState.Aborted;

        public override void Dispose() => _Etat = WebSocketState.Closed;
    }

    /// <summary>Counts the writes received by the fake Proxmox.</summary>
    private sealed class Compteur(HttpMessageHandler interne, Action ecriture) : DelegatingHandler(interne)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get)
                ecriture();
            return base.SendAsync(request, cancellationToken);
        }
    }
}
