using System.Net;
using System.Security.Claims;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>Partner portal and sorting by role: scope, filters, order, missing metrics.</summary>
[TestFixture]
public sealed class PartenairesPortailTests
{
    private const string AcmeApp = "AAAAAAAAAAAAAAAAAAAAAA";
    private const string AcmeDb = "AAAAAAAAAAAAAAAAAAAAAB";
    private const string AcmeFw = "AAAAAAAAAAAAAAAAAAAAAC";
    private const string AcmeTest = "AAAAAAAAAAAAAAAAAAAAAD";
    private const string OrvalTmp = "OOOOOOOOOOOOOOOOOOOOOO";
    private const string BetaSecret = "BBBBBBBBBBBBBBBBBBBBBB";
    private const string SoloApp = "SSSSSSSSSSSSSSSSSSSSSS";
    private static readonly DateTimeOffset _Debut = new(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);
    private static readonly SeuilsCapacite _Seuils = new(85, 95, 90, 100, 80, 95);

    private BancPortail _Banc = null!;
    private MagasinPortail _Magasin = null!;
    private Navigateur _Nav = null!;

    private static VueClient[] Vues() =>
    [
        new VueClient("acme", "Acme Industries",
        [
            // Firewall, database then application: the home page must put them back in the order Application, Database, Firewall.
            new ServeurClient(AcmeFw, "acme-fw-01", EtatServeur.Allume, 1, 10, 60, null, EnvironnementServeur.Production, RoleServeur.PareFeu),
            new ServeurClient(AcmeDb, "acme-db-01", EtatServeur.Allume, 1, 10, 60, null, EnvironnementServeur.Production, RoleServeur.BaseDeDonnees,
                new CapaciteServeur(456L << 30, 500L << 30, 48, 83, 74, 96,
                    [new PointCapacite(_Debut.AddHours(-2), 40, 70), new PointCapacite(_Debut.AddHours(-1), 48, 83)],
                    [new PointCapacite(_Debut.AddDays(-3), 74, 96)])),
            new ServeurClient(AcmeApp, "acme-app-01", EtatServeur.Allume, 1, 10, 60, null, EnvironnementServeur.Production, RoleServeur.Application,
                new CapaciteServeur(118L << 30, 200L << 30, 62, 71, 81, 88)),
            new ServeurClient(AcmeTest, "acme-test-01", EtatServeur.Allume, 1, 10, 60, null, EnvironnementServeur.Test, RoleServeur.Application),
        ], [GestePortail.Demarrer, GestePortail.Redemarrer], "delta", "Delta Conseil", _Seuils),
        new VueClient("orval", "Brasserie Orval", [new ServeurClient(OrvalTmp, "orval-vm-tmp", EtatServeur.Allume, 1, 10, 60)], null, "delta", "Delta Conseil", _Seuils),
        new VueClient("beta", "Beta SARL", [new ServeurClient(BetaSecret, "beta-secret-01", EtatServeur.Allume, 1, 10, 60)], null, "zeta", "Zeta"),
        new VueClient("solo", "Solo SA", [new ServeurClient(SoloApp, "solo-app-01", EtatServeur.Allume, 1, 10, 60)]),
    ];

    [SetUp]
    public async Task Demarrer()
    {
        _Banc = await BancPortail.DemarrerAsync(_Debut, new Dictionary<string, string?>
        {
            ["Portail:Identite:Demo:0"] = "luc@delta|Luc Marchand|partenaire:delta",
            ["Portail:Identite:Demo:1"] = "zoe@gamma|Zoé Martin|partenaire:gamma",
            ["Portail:Identite:Demo:2"] = "marie@solo|Marie Laurent|solo",
            ["Portail:Ecrans:ContactSupport"] = "support@example.com",
        });
        (_Magasin, _Nav) = (_Banc.Magasin, _Banc.Nav);
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut, Vues()), _Debut);
    }

    [TearDown]
    public async Task Arreter()
    {
        await _Banc.DisposeAsync();
    }

    private async Task ConnecterAsync(int compte)
    {
        await _Nav.GetAsync("/signin");
        var reponse = await _Nav.PostAsync("/signin", ("jeton", _Nav.Jeton()), ("compte", compte.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        await _Nav.GetAsync("/");
    }

    [Test]
    public async Task Accueil_WhenPartner_ShouldShowOnlyItsClientsGroupedByRole()
    {
        await ConnecterAsync(0);
        var html = _Nav.Derniere;

        Assert.That(html, Does.Contain("Delta Conseil").And.Contain("Portail partenaire").And.Contain("Acme Industries").And.Contain("Brasserie Orval"));
        Assert.That(html, Does.Not.Contain("beta-secret-01").And.Not.Contain("solo-app-01").And.Not.Contain("Beta SARL"));
        Assert.That(html, Does.Contain("5 serveurs chez 2 clients"));
        var grilles = html[html.IndexOf("class=\"grille\"", StringComparison.Ordinal)..];
        int Ou(string nom) => grilles.IndexOf(nom, StringComparison.Ordinal);
        Assert.That(Ou("acme-app-01"), Is.LessThan(Ou("acme-db-01")));
        Assert.That(Ou("acme-db-01"), Is.LessThan(Ou("acme-fw-01")));
        Assert.That(Ou("acme-fw-01"), Is.LessThan(Ou("acme-test-01")), "Production avant Test");
        Assert.That(html, Does.Contain("Sans environnement"), "un serveur sans environnement n'est jamais caché");
        Assert.That(html, Does.Contain("acme-db-01</b> (Acme Industries) : disque à 91 %.").And.Contain(">Ouvrir</a>"));
        Assert.That(html, Does.Contain("pas encore de mesure").And.Not.Contain(">0 %<"));
    }

    [Test]
    public async Task Accueil_WhenPartnerFilters_ShouldKeepCheckedOnesAndSayWhenNothingMatches()
    {
        await ConnecterAsync(0);

        await _Nav.GetAsync("/?env=production&client=beta");
        Assert.That(_Nav.Derniere, Does.Contain("acme-db-01").And.Not.Contain("acme-test-01").And.Not.Contain("orval-vm-tmp").And.Not.Contain("beta-secret-01"));
        Assert.That(_Nav.Derniere, Does.Contain("3 sur 5 serveurs").And.Contain("Environnement : Production"));

        await _Nav.GetAsync("/?client=orval&env=staging");
        Assert.That(_Nav.Derniere, Does.Contain("Aucun serveur ne correspond").And.Contain("Aucun serveur de Brasserie Orval en Staging.").And.Contain("Effacer les filtres"));
    }

    [Test]
    public async Task Fiche_WhenPartnerOpensAnotherPartnersServer_ShouldBeNotFound()
    {
        await ConnecterAsync(0);

        Assert.That((await _Nav.GetAsync("/serveur/" + BetaSecret)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await _Nav.GetAsync("/serveur/" + SoloApp)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        var fiche = await _Nav.GetAsync("/serveur/" + AcmeDb);
        Assert.That(fiche.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(_Nav.Derniere, Does.Contain("Acme Industries").And.Contain("Production").And.Contain("Base de données").And.Contain("<polyline"));
        Assert.That(_Nav.Derniere, Does.Contain("Dernières 24 h").And.Contain("30 derniers jours").And.Contain("Pointillé : seuil orange de la Santé (RAM 80 %, CPU 90 %)"));
    }

    [Test]
    public async Task Geste_WhenPartnerAsks_ShouldFileItUnderTheServersOwnClient()
    {
        await ConnecterAsync(0);
        await _Nav.GetAsync("/serveur/" + AcmeApp);

        await _Nav.PostAsync("/serveur/" + AcmeApp + "/geste", ("jeton", _Nav.Jeton()), ("geste", RegleEcrans.NomGeste(GestePortail.Redemarrer)));
        await _Nav.GetAsync("/");
        var refuse = await _Nav.PostAsync("/serveur/" + BetaSecret + "/geste", ("jeton", _Nav.Jeton()), ("geste", RegleEcrans.NomGeste(GestePortail.Redemarrer)));

        Assert.That(_Magasin.LireDemandes("acme").Single().Demande.Personne, Is.EqualTo("luc@delta"));
        Assert.That(refuse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_Magasin.LireDemandes("beta"), Is.Empty);
    }

    [Test]
    public async Task Accueil_WhenPartnerHasNoClient_ShouldSaySoWithSupport()
    {
        await ConnecterAsync(1);

        Assert.That(_Nav.Derniere, Does.Contain("Aucun client rattaché").And.Contain("gamma n'a encore aucun client.").And.Not.Contain("wilco").And.Contain("support@example.com"));
        Assert.That(_Nav.Derniere, Does.Not.Contain("acme-").And.Not.Contain("beta-").And.Not.Contain("solo-"));
    }

    [Test]
    public async Task Accueil_WhenClient_ShouldSeeOnlyItselfWithoutFilters()
    {
        await ConnecterAsync(2);

        Assert.That(_Nav.Derniere, Does.Contain("solo-app-01").And.Not.Contain("acme-").And.Not.Contain("beta-").And.Not.Contain("class=\"filtres\""));
        await _Nav.GetAsync("/?client=acme");
        Assert.That(_Nav.Derniere, Does.Not.Contain("acme-"));
        Assert.That((await _Nav.GetAsync("/serveur/" + AcmeApp)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public void Permises_WhenPartnerOrClient_ShouldNeverCrossScopes()
    {
        var vues = Vues();

        Assert.That(RegleVues.Permises(new IdentitePortail("p", "P", "", RolePortail.Exploitation, "delta"), vues).Select(v => v.Client), Is.EqualTo(new[] { "acme", "orval" }));
        Assert.That(RegleVues.Permises(new IdentitePortail("p", "P", "", RolePortail.Exploitation, "zeta"), vues).Select(v => v.Client), Is.EqualTo(new[] { "beta" }));
        Assert.That(RegleVues.Permises(new IdentitePortail("c", "C", "acme"), vues).Select(v => v.Client), Is.EqualTo(new[] { "acme" }));
        Assert.That(RegleVues.Permises(new IdentitePortail("c", "C", ""), vues), Is.Empty);
    }

    [Test]
    public void SessionValable_WhenClientAndPartnerTogether_ShouldRefuse()
    {
        var deux = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "luc@delta"), new Claim(RevendicationsPortail.Client, "acme"), new Claim(RevendicationsPortail.Partenaire, "delta"),
        ], "test"));
        var partenaire = RevendicationsPortail.Principal(new IdentitePortail("luc@delta", "Luc", "", RolePortail.Consultation, "delta"), "test", DateTimeOffset.UtcNow);

        Assert.That(RevendicationsPortail.SessionValable(deux), Is.False);
        Assert.That(RevendicationsPortail.SessionValable(partenaire), Is.True);
        Assert.That(RevendicationsPortail.Lire(partenaire), Is.EqualTo(new IdentitePortail("luc@delta", "Luc", "", RolePortail.Consultation, "delta")));
    }
}
