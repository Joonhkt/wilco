using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

[TestFixture]
public sealed class MagasinPortailTests
{
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private const string ServeurA = "AAAAAAAAAAAAAAAAAAAAAA";
    private const string ServeurB = "BBBBBBBBBBBBBBBBBBBBBB";
    private const string SauvegardeB1 = "CCCCCCCCCCCCCCCCCCCCCC";
    private string _Chemin = "";

    [SetUp]
    public void Creer() => _Chemin = BasesTest.NouvelleBase();

    [TearDown]
    public void Effacer()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_Chemin);
    }

    private static PousseeVues Poussee(params VueClient[] vues) => new(RegleSync.Version, _Maintenant, vues);

    private static VueClient Vue(string client, string serveur) =>
        new(client, client.ToUpperInvariant(), [new ServeurClient(serveur, "srv-" + client, EtatServeur.Allume, 12.5, 40, 3600)]);

    [Test]
    public void LireVue_WhenTwoClientsPushed_ShouldReturnOnlyOwnServers()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA), Vue("beta", ServeurB)), _Maintenant);

        var vue = magasin.LireVue("alpha");

        Assert.That(vue?.Vue.Serveurs.Select(s => s.Id), Is.EqualTo(new[] { ServeurA }));
    }

    [Test]
    public void RemplacerVues_WhenClientMissingFromNextPush_ShouldDropItsView()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA), Vue("beta", ServeurB)), _Maintenant);

        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant.AddSeconds(2));

        Assert.That(magasin.LireVue("beta"), Is.Null);
    }

    [Test]
    public void AgeSecondes_WhenLinkCut_ShouldGrowFromLastReception()
    {
        var magasin = new MagasinPortail(_Chemin);
        Assert.That(magasin.AgeSecondes(_Maintenant), Is.Null);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);

        Assert.That(magasin.AgeSecondes(_Maintenant.AddSeconds(42)), Is.EqualTo(42));
    }

    [Test]
    public void Demander_WhenServerBelongsToAnotherClient_ShouldRefuse()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA), Vue("beta", ServeurB)), _Maintenant);

        var demande = magasin.Demander("alpha", ServeurB, GestePortail.Redemarrer, "jean@alpha", _Maintenant);

        Assert.That(demande, Is.Null);
    }

    [Test]
    public void DemanderUneFois_WhenTheSameGestureIsStillRunning_ShouldWriteNothingAndSaySo()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);

        var premiere = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Redemarrer, "jean@alpha", _Maintenant, null, out var dejaPremiere);
        var enAttente = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Redemarrer, "jean@alpha", _Maintenant, null, out var dejaEnAttente);
        magasin.PrendreATransmettre();
        var transmise = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Redemarrer, "jean@alpha", _Maintenant, null, out var dejaTransmise);
        var autreGeste = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Arreter, "jean@alpha", _Maintenant, null, out var dejaAutre);
        magasin.PrendreATransmettre();
        magasin.AppliquerIssues(new IssuesDemandes([new IssueDemande(premiere!.Id, StatutDemande.Acceptee, null)]));
        var apres = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Redemarrer, "jean@alpha", _Maintenant, null, out var dejaApres);

        Assert.Multiple(() =>
        {
            Assert.That((premiere is not null, dejaPremiere), Is.EqualTo((true, false)));
            Assert.That((enAttente, dejaEnAttente), Is.EqualTo(((DemandePortail?)null, true)), "en attente : pas de seconde demande");
            Assert.That((transmise, dejaTransmise), Is.EqualTo(((DemandePortail?)null, true)), "transmise au cœur, pas encore jugée : pas de seconde demande");
            Assert.That((autreGeste is not null, dejaAutre), Is.EqualTo((true, false)), "un autre geste du même serveur reste permis");
            Assert.That((apres is not null, dejaApres), Is.EqualTo((true, false)), "la première finie, le geste se redemande");
            Assert.That(magasin.LireDemandes("alpha"), Has.Count.EqualTo(3));
        });
    }

    [Test]
    public void DemanderUneFois_WhenTheSameFormArrivesManyTimesAtOnce_ShouldKeepOnlyOneRequest()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var ecrites = 0;
        var refusees = 0;

        Parallel.For(0, 24, _ =>
        {
            if (magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Redemarrer, "jean@alpha", _Maintenant, null, out var deja) is not null)
                Interlocked.Increment(ref ecrites);
            else if (deja)
                Interlocked.Increment(ref refusees);
        });

        Assert.Multiple(() =>
        {
            Assert.That(ecrites, Is.EqualTo(1), "double envoi du formulaire : un seul geste part au cœur");
            Assert.That(refusees, Is.EqualTo(23));
            Assert.That(magasin.LireDemandes("alpha"), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void PrendreATransmettre_WhenCalledTwice_ShouldSendEachRequestOnlyOnce()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var demande = magasin.Demander("alpha", ServeurA, GestePortail.Demarrer, "jean@alpha", _Maintenant);

        var premiere = magasin.PrendreATransmettre();
        var seconde = magasin.PrendreATransmettre();

        Assert.Multiple(() =>
        {
            Assert.That(premiere.Select(d => d.Id), Is.EqualTo(new[] { demande!.Id }));
            Assert.That(seconde, Is.Empty);
            Assert.That(magasin.LireDemandes("alpha").Single().Etat, Is.EqualTo(EtatDemande.Transmise));
        });
    }

    [Test]
    public void PrendreATransmettre_WhenTransmiseOlderThanValidity_ShouldExpireWithoutResend()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var vieille = magasin.Demander("alpha", ServeurA, GestePortail.Demarrer, "jean@alpha", _Maintenant)!;
        magasin.PrendreATransmettre(_Maintenant, TimeSpan.FromMinutes(10));
        var recente = magasin.Demander("alpha", ServeurA, GestePortail.Arreter, "jean@alpha", _Maintenant.AddMinutes(9))!;
        magasin.PrendreATransmettre(_Maintenant.AddMinutes(9), TimeSpan.FromMinutes(10));

        var renvoyees = magasin.PrendreATransmettre(_Maintenant.AddMinutes(11), TimeSpan.FromMinutes(10));

        var etats = magasin.LireDemandes("alpha").ToDictionary(d => d.Demande.Id);
        Assert.Multiple(() =>
        {
            Assert.That(renvoyees, Is.Empty);
            Assert.That(etats[vieille.Id], Is.EqualTo(new DemandeLocale(vieille, EtatDemande.Refusee, CodesDemande.Expiree)));
            Assert.That(etats[recente.Id].Etat, Is.EqualTo(EtatDemande.Transmise));
        });
    }

    // An in-place restore runs in the background at the core well after the validity of the other actions.
    [Test]
    public void PrendreATransmettre_WhenTransmittedRestoreIsOlderThanValidity_ShouldStayPendingAndAcceptLateOutcome()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA) with { Serveurs = [Vue("alpha", ServeurA).Serveurs[0] with
        {
            Sauvegardes = [new SauvegardeClient(SauvegardeB1, _Maintenant.AddDays(-1), 1)]
        }] }), _Maintenant);
        var restauration = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Restaurer, "jean@alpha", _Maintenant,
            new Restauration(SauvegardeB1, ModeRestauration.SurPlace, true, null), out _)!;
        magasin.PrendreATransmettre(_Maintenant, TimeSpan.FromMinutes(10), TimeSpan.FromHours(6));

        magasin.PrendreATransmettre(_Maintenant.AddMinutes(40), TimeSpan.FromMinutes(10), TimeSpan.FromHours(6));
        var pendant = magasin.LireDemandes("alpha").Single();
        var seconde = magasin.DemanderUneFois("alpha", ServeurA, GestePortail.Restaurer, "jean@alpha", _Maintenant.AddMinutes(40),
            new Restauration(SauvegardeB1, ModeRestauration.SurPlace, true, null), out var deja);
        magasin.AppliquerIssues(new IssuesDemandes([new IssueDemande(restauration.Id, StatutDemande.Acceptee, null)]));

        Assert.Multiple(() =>
        {
            Assert.That(pendant.Etat, Is.EqualTo(EtatDemande.Transmise));
            Assert.That((seconde, deja), Is.EqualTo(((DemandePortail?)null, true)), "une seule restauration à la fois");
            Assert.That(magasin.LireDemandes("alpha").Single().Etat, Is.EqualTo(EtatDemande.Acceptee));
        });
    }

    [Test]
    public void PrendreATransmettre_WhenARequestWaitedLongBeforeItsTransmission_ShouldCountFromTheTransmission()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var demande = magasin.Demander("alpha", ServeurA, GestePortail.Demarrer, "jean@alpha", _Maintenant)!;
        // Link cut for 9 min, then delivered.
        magasin.PrendreATransmettre(_Maintenant.AddMinutes(9), TimeSpan.FromMinutes(10));

        magasin.PrendreATransmettre(_Maintenant.AddMinutes(12), TimeSpan.FromMinutes(10));

        Assert.That(magasin.LireDemandes("alpha").Single(d => d.Demande.Id == demande.Id).Etat, Is.EqualTo(EtatDemande.Transmise));
    }

    [Test]
    public void AppliquerIssues_WhenTheOutcomeArrivesAfterThePortalExpiredTheRequest_ShouldShowTheRealOutcome()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var demande = magasin.Demander("alpha", ServeurA, GestePortail.Demarrer, "jean@alpha", _Maintenant)!;
        magasin.PrendreATransmettre(_Maintenant, TimeSpan.FromMinutes(10));
        magasin.PrendreATransmettre(_Maintenant.AddMinutes(11), TimeSpan.FromMinutes(10));

        magasin.AppliquerIssues(new IssuesDemandes([new IssueDemande(demande.Id, StatutDemande.Acceptee, null)]));

        Assert.That(magasin.LireDemandes("alpha").Single().Etat, Is.EqualTo(EtatDemande.Acceptee));
    }

    // A row of an unknown action (rollback to an earlier version) breaks neither the screens nor the link.
    [Test]
    public void LireDemandes_WhenAStoredRowHasAnUnknownGesture_ShouldSkipItAndRefuseItWithoutBreakingTheLink()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var bonne = magasin.Demander("alpha", ServeurA, GestePortail.Demarrer, "jean@alpha", _Maintenant)!;
        using (var cnx = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = _Chemin, Pooling = false }.ToString()))
        {
            cnx.Open();
            using var cmd = cnx.CreateCommand();
            cmd.CommandText = "INSERT INTO demandes (id, client, serveur, geste, personne, emise, etat) VALUES ('x', 'alpha', $s, 'Inconnu', 'p', $e, 'EnAttente'), ('y', 'alpha', $s, 'Demarrer', 'p', $e, 'Perdue')";
            cmd.Parameters.AddWithValue("$s", ServeurA);
            cmd.Parameters.AddWithValue("$e", _Maintenant.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }

        var transmises = magasin.PrendreATransmettre(_Maintenant, TimeSpan.FromMinutes(10));
        var lues = magasin.LireDemandes("alpha");

        Assert.Multiple(() =>
        {
            Assert.That(transmises.Select(d => d.Id), Is.EqualTo(new[] { bonne.Id }));
            Assert.That(lues.Select(d => d.Demande.Id), Is.EqualTo(new[] { bonne.Id }));
        });
    }

    [Test]
    public void Purger_WhenFinishedRequestsAreOld_ShouldDeleteOnlyThose()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA)), _Maintenant);
        var ancienne = magasin.Demander("alpha", ServeurA, GestePortail.Demarrer, "jean@alpha", _Maintenant)!;
        var enCours = magasin.Demander("alpha", ServeurA, GestePortail.Arreter, "jean@alpha", _Maintenant)!;
        magasin.PrendreATransmettre();
        magasin.AppliquerIssues(new IssuesDemandes([new IssueDemande(ancienne.Id, StatutDemande.Acceptee, null)]));

        var supprimees = magasin.Purger(_Maintenant.AddDays(31), TimeSpan.FromDays(30));

        Assert.Multiple(() =>
        {
            Assert.That(supprimees, Is.EqualTo(1));
            Assert.That(magasin.LireDemandes("alpha").Select(d => d.Demande.Id), Is.EqualTo(new[] { enCours.Id }));
        });
    }

    [Test]
    public void AppliquerIssues_WhenCoreRefuses_ShouldKeepCodeForOwnClientOnly()
    {
        var magasin = new MagasinPortail(_Chemin);
        magasin.RemplacerVues(Poussee(Vue("alpha", ServeurA), Vue("beta", ServeurB)), _Maintenant);
        var demande = magasin.Demander("alpha", ServeurA, GestePortail.Arreter, "jean@alpha", _Maintenant)!;
        magasin.PrendreATransmettre();

        magasin.AppliquerIssues(new IssuesDemandes([new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.GesteInterdit)]));

        Assert.Multiple(() =>
        {
            Assert.That(magasin.LireDemandes("alpha").Single(), Is.EqualTo(new DemandeLocale(demande, EtatDemande.Refusee, CodesDemande.GesteInterdit)));
            Assert.That(magasin.LireDemandes("beta"), Is.Empty);
        });
    }
}

[TestFixture]
public sealed class ServeurSyncTests
{
    private static ServeurSync Serveur(out MagasinPortail magasin)
    {
        magasin = new MagasinPortail(BasesTest.NouvelleBase());
        return new ServeurSync(magasin, TimeProvider.System);
    }

    // 2,000 servers (curves and 5 backups each) exceed one message; the view goes out in pages under the portal limit,
    // applied all at once on the last one; a client too big on its own is trimmed and named, never silently lost.
    [Test]
    public void Decouper_WhenTwoThousandServers_ShouldSplitUnderTheLimitAndThePortalApplyAllAtTheLastPage()
    {
        var t = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        ServeurClient Srv(int c, int n) => new(Convert.ToBase64String(SHA256.HashData(BitConverter.GetBytes(c * 10_000 + n)), 0, 16).TrimEnd('=').Replace('+', '-').Replace('/', '_'),
            $"srv-{c}-{n}", EtatServeur.Allume, 12.5, 40.1, 3600,
            [.. Enumerable.Range(0, 5).Select(i => new SauvegardeClient(new string('B', 22), t.AddDays(-i), 41L << 30))], EnvironnementServeur.Production, RoleServeur.Application,
            new CapaciteServeur(10L << 30, 50L << 30, 80, 70, 90, 75, [.. Enumerable.Range(0, 48).Select(i => new PointCapacite(t.AddMinutes(-30 * i), 12.3, 45.6))],
                [.. Enumerable.Range(0, 30).Select(i => new PointCapacite(t.AddDays(-i), 22.3, 55.6))]));
        var vues = Enumerable.Range(0, 40).Select(c => new VueClient($"client{c}", $"Client {c}", [.. Enumerable.Range(0, 50).Select(n => Srv(c, n))])).ToList();
        var poussee = new PousseeVues(RegleSync.Version, t, vues);
        var serveur = Serveur(out var magasin);

        var decoupage = DecoupageSync.Decouper(poussee, RegleSync.TailleMax);
        var gros = DecoupageSync.Decouper(new PousseeVues(RegleSync.Version, t, [new VueClient("gros", "Gros", [.. vues.SelectMany(v => v.Serveurs)])]), RegleSync.TailleMax);
        var avantDerniere = decoupage.Pages.SkipLast(1).Select(p => serveur.Recevoir(SerialisationSync.Lire(SerialisationSync.Ecrire(p))!)).ToList();
        var vueAvant = magasin.LireVue("client0");
        serveur.Recevoir(SerialisationSync.Lire(SerialisationSync.Ecrire(decoupage.Pages[^1]))!);

        Assert.Multiple(() =>
        {
            Assert.That(SerialisationSync.Ecrire(poussee).Length, Is.GreaterThan(RegleSync.TailleMax), "2 000 serveurs ne tiennent pas en un message");
            Assert.That(decoupage.Pages, Has.Count.GreaterThan(1));
            Assert.That(decoupage.Pages.Select(p => SerialisationSync.Ecrire(p).Length), Has.All.LessThanOrEqualTo(RegleSync.TailleMax));
            Assert.That(decoupage.Allegees.Concat(decoupage.Ecartees), Is.Empty);
            Assert.That(avantDerniere, Has.All.Not.Null);
            Assert.That(vueAvant, Is.Null, "rien d'appliqué avant la dernière page");
            Assert.That(Enumerable.Range(0, 40).Sum(c => magasin.LireVue($"client{c}")?.Vue.Serveurs.Count ?? 0), Is.EqualTo(2000));
            Assert.That(gros.Allegees, Is.EqualTo(new[] { "gros" }), "client trop gros seul : allégé et nommé");
            Assert.That(gros.Pages.Single().Vues.Single().Serveurs, Has.Count.EqualTo(2000));
            Assert.That(SerialisationSync.Ecrire(gros.Pages.Single()).Length, Is.LessThanOrEqualTo(RegleSync.TailleMax));
        });
    }

    // A client that is too big loses its curves then its backups except the most recent: those removed add to those already hidden.
    [TestCase(null, 4)]
    [TestCase(2, 6)]
    public void Decouper_WhenBackupsAreTrimmed_ShouldAddThemToTheHiddenCount(int? deja, int attendu)
    {
        var t = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        ServeurClient Srv(int sauvegardes) => new("AAAAAAAAAAAAAAAAAAAAAA", "srv", EtatServeur.Allume, 12.5, 40.1, 3600,
            [.. Enumerable.Range(0, sauvegardes).Select(i => new SauvegardeClient(new string('B', 22), t.AddDays(-i), 41L << 30))], SauvegardesMasquees: deja);
        PousseeVues Poussee(int sauvegardes) => new(RegleSync.Version, t, [new VueClient("alpha", "Alpha", [Srv(sauvegardes)])]);
        var tailleMax = SerialisationSync.Ecrire(Poussee(1)).Length + 100;

        var decoupage = DecoupageSync.Decouper(Poussee(5), tailleMax);

        var serveur = decoupage.Pages.Single().Vues.Single().Serveurs.Single();
        Assert.Multiple(() =>
        {
            Assert.That(decoupage.Allegees, Is.EqualTo(new[] { "alpha" }));
            Assert.That(serveur.Sauvegardes, Has.Count.EqualTo(1));
            Assert.That(serveur.SauvegardesMasquees, Is.EqualTo(attendu));
        });
    }

    [Test]
    public void Recevoir_WhenRequestsMessageComesFromCore_ShouldRefuse()
    {
        var serveur = Serveur(out _);

        Assert.That(serveur.Recevoir(new DemandesPortail([])), Is.Null);
    }

    [Test]
    public void Recevoir_WhenPushHasUnknownVersionOrClearVmNumber_ShouldRefuse()
    {
        var serveur = Serveur(out _);
        var vue = new VueClient("alpha", "Alpha", [new ServeurClient("101", "srv", EtatServeur.Allume, null, null, null)]);

        Assert.Multiple(() =>
        {
            Assert.That(serveur.Recevoir(new PousseeVues(RegleSync.Version + 1, DateTimeOffset.UtcNow, [])), Is.Null);
            Assert.That(serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, [vue])), Is.Null);
        });
    }

    [Test]
    public void Recevoir_WhenIssuesWithUnknownVersion_ShouldRefuse()
    {
        var serveur = Serveur(out _);

        Assert.Multiple(() =>
        {
            Assert.That(serveur.Recevoir(new IssuesDemandes([], RegleSync.Version + 1)), Is.Null);
            Assert.That(serveur.Recevoir(new IssuesDemandes([])), Is.Not.Null);
        });
    }

    [Test]
    public void Recevoir_WhenEmptyIssues_ShouldRefreshAgeOfData()
    {
        var serveur = Serveur(out var magasin);
        var vue = new VueClient("alpha", "Alpha", [new ServeurClient("AAAAAAAAAAAAAAAAAAAAAA", "srv", EtatServeur.Eteint, null, null, null)]);
        serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, [vue]));
        magasin.NoterConfirmation(DateTimeOffset.UtcNow.AddHours(-1));

        serveur.Recevoir(new IssuesDemandes([]));

        Assert.That(magasin.AgeSecondes(DateTimeOffset.UtcNow), Is.LessThan(5));
    }

    [Test]
    public void Recevoir_WhenPushArrives_ShouldAnswerWithPendingRequests()
    {
        var serveur = Serveur(out var magasin);
        var vue = new VueClient("alpha", "Alpha", [new ServeurClient("AAAAAAAAAAAAAAAAAAAAAA", "srv", EtatServeur.Eteint, null, null, null)]);
        serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, [vue]));
        var demande = magasin.Demander("alpha", "AAAAAAAAAAAAAAAAAAAAAA", GestePortail.Demarrer, "jean", DateTimeOffset.UtcNow);

        var reponse = serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, [vue]));

        Assert.That(reponse?.Demandes, Is.EqualTo(new[] { demande }));
    }
}

[TestFixture]
public sealed class ControleCertificatTests
{
    private static X509Certificate2 Certificat(DateTimeOffset debut, DateTimeOffset fin)
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest("CN=wilco-coeur", cle, HashAlgorithmName.SHA256).CreateSelfSigned(debut, fin);
    }

    private static string Empreinte(X509Certificate2 c) => Convert.ToHexString(c.GetCertHash(HashAlgorithmName.SHA256));

    [Test]
    public void Autorise_WhenCoreCertificateOnSyncPath_ShouldAccept()
    {
        var maintenant = DateTimeOffset.UtcNow;
        using var coeur = Certificat(maintenant.AddDays(-1), maintenant.AddDays(30));

        Assert.That(ControleCertificat.Autorise("/sync", coeur, [Empreinte(coeur)], maintenant), Is.True);
    }

    [Test]
    public void Autorise_WhenOtherPathUnknownOrExpiredCertificate_ShouldRefuse()
    {
        var maintenant = DateTimeOffset.UtcNow;
        using var coeur = Certificat(maintenant.AddDays(-1), maintenant.AddDays(30));
        using var autre = Certificat(maintenant.AddDays(-1), maintenant.AddDays(30));
        using var expire = Certificat(maintenant.AddDays(-30), maintenant.AddDays(-1));
        string[] pins = [Empreinte(coeur), Empreinte(expire)];

        Assert.Multiple(() =>
        {
            Assert.That(ControleCertificat.Autorise("/tunnel", coeur, pins, maintenant), Is.False);
            Assert.That(ControleCertificat.Autorise("/sync", autre, pins, maintenant), Is.False);
            Assert.That(ControleCertificat.Autorise("/sync", expire, pins, maintenant), Is.False);
            Assert.That(ControleCertificat.Autorise("/sync", null, pins, maintenant), Is.False);
        });
    }
}

[TestFixture]
public sealed class ArchitecturePortailTests
{
    private static readonly IReadOnlyList<string> _References =
        typeof(MagasinPortail).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToList();

    [Test]
    public void ReferencedAssemblies_WhenPortalBuilt_ShouldReferenceOnlyContratsAmongWilco()
    {
        Assert.Multiple(() =>
        {
            Assert.That(_References.Where(n => n.StartsWith("Wilco", StringComparison.Ordinal) || n == "Entities"), Is.EqualTo(new[] { "Wilco.Contrats" }));
            Assert.That(_References, Has.None.Contains("Npgsql").And.None.Contains("EntityFramework"));
        });
    }

    [Test]
    public void ReferencedAssemblies_WhenPortalBuilt_ShouldHaveNoOutgoingClient()
    {
        Assert.That(_References, Has.None.EqualTo("System.Net.WebSockets.Client").And.None.EqualTo("System.Net.Sockets"));
    }

    /// <summary>The only HTTP types named by the portal: the handler that forbids redirects to the directory sign-in. No client, no request.</summary>
    [Test]
    public void ReferencedTypes_WhenPortalBuilt_ShouldNameNoHttpClient()
    {
        using var fichier = File.OpenRead(typeof(MagasinPortail).Assembly.Location);
        using var pe = new System.Reflection.PortableExecutable.PEReader(fichier);
        var lecteur = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);

        var types = lecteur.TypeReferences.Select(lecteur.GetTypeReference)
            .Where(t => lecteur.GetString(t.Namespace) == "System.Net.Http").Select(t => lecteur.GetString(t.Name));

        Assert.That(types, Is.EquivalentTo(new[] { "HttpMessageHandler", "SocketsHttpHandler" }));
    }

    [Test]
    public void Lire_WhenRequestCarriesFreeField_ShouldRefuse()
    {
        const string json = """
            {"type":"demandes","demandes":[{"id":"6f1c1b1e-0000-4000-8000-000000000001","client":"alpha","serveur":"AAAAAAAAAAAAAAAAAAAAAA",
            "geste":"Demarrer","personne":"jean","emise":"2026-11-02T12:00:00Z","commande":"rm -rf /"}]}
            """;

        Assert.That(SerialisationSync.Lire(Encoding.UTF8.GetBytes(json)), Is.Null);
    }
}

/// <summary>Sources of the /sync link reloaded on the fly: core fingerprint and certificate reissued without restart.</summary>
[TestFixture]
public sealed class SourcesLienTests
{
    private string _Dossier = null!;

    [SetUp]
    public void SetUp() => _Dossier = Directory.CreateTempSubdirectory("wilco-portail-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Dossier, true);

    [Test]
    public void Courantes_WhenFileChanges_ShouldReturnTheNewFingerprint()
    {
        var fichier = Path.Combine(_Dossier, "coeur.empreinte");
        File.WriteAllText(fichier, "AA:BB");
        var source = new SourceEmpreintes([], fichier);
        Assert.That(source.Courantes(), Is.EqualTo(new[] { "AA:BB" }));

        File.WriteAllText(fichier, "CC:DD");
        File.SetLastWriteTimeUtc(fichier, DateTime.UtcNow.AddMinutes(1));

        Assert.That(source.Courantes(), Is.EqualTo(new[] { "CC:DD" }));
    }

    [Test]
    public void Possible_WhenNeitherFixedValueNorFileIsGiven_ShouldBeFalse() =>
        Assert.That(new SourceEmpreintes([], null).Possible, Is.False);

    [Test]
    public void Courantes_WhenFileDoesNotExistYet_ShouldReturnOnlyTheFixedValues() =>
        Assert.That(new SourceEmpreintes(["EE"], Path.Combine(_Dossier, "absent")).Courantes(), Is.EqualTo(new[] { "EE" }));

    // File removed, its fingerprints no longer count.
    [Test]
    public void Courantes_WhenTheFileIsRemoved_ShouldStopTrustingItsFingerprints()
    {
        var fichier = Path.Combine(_Dossier, "coeur.empreinte");
        File.WriteAllText(fichier, "AA:BB");
        var source = new SourceEmpreintes(["EE"], fichier);
        Assert.That(source.Courantes(), Is.EqualTo(new[] { "EE", "AA:BB" }));

        File.Delete(fichier);

        Assert.That(source.Courantes(), Is.EqualTo(new[] { "EE" }));
    }

    private static (string Certificat, string Cle) Paire(string nom)
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificat = new CertificateRequest("CN=" + nom, cle, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (certificat.ExportCertificatePem(), cle.ExportPkcs8PrivateKeyPem());
    }

    // Key and certificate not yet paired (reissue in progress) → the old certificate still serves, without exception.
    [Test]
    public void Courant_WhenTheNewCertificateDoesNotMatchTheKeyYet_ShouldKeepTheOldOne()
    {
        var (certificat, cle) = (Path.Combine(_Dossier, "lien.crt"), Path.Combine(_Dossier, "lien.key"));
        var ancienne = Paire("ancien");
        File.WriteAllText(certificat, ancienne.Certificat);
        File.WriteAllText(cle, ancienne.Cle);
        var rechargeable = new CertificatRechargeable(certificat, cle);
        var avant = rechargeable.Courant().Thumbprint;

        File.WriteAllText(certificat, Paire("nouveau").Certificat);
        File.SetLastWriteTimeUtc(certificat, DateTime.UtcNow.AddMinutes(1));

        Assert.That(rechargeable.Courant().Thumbprint, Is.EqualTo(avant));
    }
}

[TestFixture]
public sealed class ConnexionUniqueTests
{
    [Test]
    public async Task OccuperAsync_WhenOldConnectionFrozen_ShouldCancelItAndAdmitNew()
    {
        using var unique = new ConnexionUnique(TimeSpan.FromSeconds(5));
        var ancienne = await unique.OccuperAsync(CancellationToken.None);
        Assert.That(ancienne, Is.Not.Null);

        var nouvelle = unique.OccuperAsync(CancellationToken.None);
        Assert.That(ancienne!.Remplacee.IsCancellationRequested, Is.True);
        ancienne.Dispose();

        using var occupation = await nouvelle;
        Assert.That(occupation, Is.Not.Null);
    }

    [Test]
    public async Task OccuperAsync_WhenOldConnectionNeverReleases_ShouldGiveUpAfterDelay()
    {
        using var unique = new ConnexionUnique(TimeSpan.FromMilliseconds(100));
        using var ancienne = await unique.OccuperAsync(CancellationToken.None);

        Assert.That(await unique.OccuperAsync(CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task OccuperAsync_WhenTheThirdGivesUpWhileTheSecondWaits_ShouldGiveThePlaceToTheSecond()
    {
        using var unique = new ConnexionUnique(TimeSpan.FromSeconds(5));
        var premiere = await unique.OccuperAsync(CancellationToken.None);
        var deuxieme = unique.OccuperAsync(CancellationToken.None);
        using var abandon = new CancellationTokenSource();
        var troisieme = unique.OccuperAsync(abandon.Token);

        await abandon.CancelAsync();
        Assert.That(await troisieme, Is.Null);
        premiere!.Dispose();
        using var occupation = await deuxieme;

        Assert.That(occupation, Is.Not.Null, "la précédente, encore là, prend la place");
    }

    [Test]
    public async Task OccuperAsync_WhenAThirdArrivesWhileTheSecondWaits_ShouldGiveThePlaceToTheThird()
    {
        using var unique = new ConnexionUnique(TimeSpan.FromSeconds(5));
        var premiere = await unique.OccuperAsync(CancellationToken.None);
        var deuxieme = unique.OccuperAsync(CancellationToken.None);
        var troisieme = unique.OccuperAsync(CancellationToken.None);

        premiere!.Dispose();
        using var occupation = await troisieme;

        Assert.Multiple(() =>
        {
            Assert.That(occupation, Is.Not.Null, "la plus récente gagne");
            Assert.That(deuxieme.IsCompleted && deuxieme.Result is null, Is.True, "la deuxième, dépassée, renonce");
        });
    }
}

[TestFixture]
public sealed class ChargeurEcransTests
{
    [Test]
    public void Charger_WhenKeyUnreadable_ShouldReturnNoCertificateInsteadOfThrowing()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "ecrans-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        try
        {
            var cert = Path.Combine(dossier, "ecrans.crt");
            var cle = Path.Combine(dossier, "ecrans.key");
            File.WriteAllText(cert, "pas un certificat");
            File.WriteAllText(cle, "pas une clé");

            var charge = ChargeurEcrans.Charger(cert, cle);
            var absent = ChargeurEcrans.Charger(cert, Path.Combine(dossier, "absente.key"));

            Assert.Multiple(() =>
            {
                Assert.That(charge.Certificat, Is.Null);
                Assert.That(charge.Erreur, Is.Not.Null);
                Assert.That(absent.Certificat, Is.Null);
            });
        }
        finally
        {
            Directory.Delete(dossier, true);
        }
    }
}
