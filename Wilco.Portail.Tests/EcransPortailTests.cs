using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

internal sealed class HorlogeFixe(DateTimeOffset debut) : TimeProvider
{
    public DateTimeOffset Maintenant { get; set; } = debut;

    public override DateTimeOffset GetUtcNow() => Maintenant;
}

/// <summary>Minimal browser: keeps cookies by hand (the test server is in http, its cookies are "Secure").</summary>
internal sealed class Navigateur(HttpClient http)
{
    private readonly Dictionary<string, string> _Cookies = new();
    public string Derniere { get; private set; } = "";

    public async Task<HttpResponseMessage> GetAsync(string url, bool commeNavigateur = false)
    {
        using var requete = new HttpRequestMessage(HttpMethod.Get, url);
        if (commeNavigateur)
            requete.Headers.Accept.ParseAdd("text/html");
        return await EnvoyerAsync(requete);
    }

    public async Task<HttpResponseMessage> PostAsync(string url, params (string, string)[] champs)
    {
        using var requete = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(champs.Select(c => new KeyValuePair<string, string>(c.Item1, c.Item2))),
        };
        return await EnvoyerAsync(requete);
    }

    /// <summary>Browser cookies at this moment (replaying a cookie stolen or kept after logout).</summary>
    public Dictionary<string, string> CopierCookies() => new(_Cookies);

    public void RemettreCookies(Dictionary<string, string> cookies)
    {
        _Cookies.Clear();
        foreach (var (nom, valeur) in cookies)
            _Cookies[nom] = valeur;
    }

    /// <summary>Token of the last page read (an antiforgery token is bound to the user logged in at the time of reading).</summary>
    public string Jeton() => Regex.Match(Derniere, "name=\"jeton\" value=\"([^\"]+)\"").Groups[1].Value;

    private async Task<HttpResponseMessage> EnvoyerAsync(HttpRequestMessage requete)
    {
        if (_Cookies.Count > 0)
            requete.Headers.Add("Cookie", string.Join("; ", _Cookies.Select(c => c.Key + "=" + c.Value)));
        var reponse = await http.SendAsync(requete);
        if (reponse.Headers.TryGetValues("Set-Cookie", out var poses))
            foreach (var pose in poses)
            {
                var paire = pose.Split(';')[0].Split('=', 2);
                if (paire[1].Length == 0 || pose.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                    _Cookies.Remove(paire[0]);
                else
                    _Cookies[paire[0]] = paire[1];
            }

        Derniere = await reponse.Content.ReadAsStringAsync();
        return reponse;
    }
}

[TestFixture]
public sealed class EcransPortailTests
{
    private const string ServeurA1 = "AAAAAAAAAAAAAAAAAAAAAA";
    private const string ServeurA2 = "CCCCCCCCCCCCCCCCCCCCCC";
    private const string ServeurB1 = "BBBBBBBBBBBBBBBBBBBBBB";
    private static readonly DateTimeOffset _Debut = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private BancPortail _Banc = null!;
    private WebApplication _App = null!;
    private MagasinPortail _Magasin = null!;
    private HorlogeFixe _Horloge = null!;
    private Navigateur _Nav = null!;

    [SetUp]
    public async Task Demarrer()
    {
        _Banc = await BancPortail.DemarrerAsync(_Debut, new Dictionary<string, string?>
        {
            ["Portail:Identite:Demo:0"] = "marie@acme|Marie Laurent|alpha",
            ["Portail:Identite:Demo:1"] = "paul@beta|Paul Durand|beta",
            ["Portail:Identite:Demo:2"] = "ligne cassée",
        }, builder =>
            builder.Services.PostConfigure<OpenIdConnectOptions>(EcransPortail.SchemaAnnuaire, o => o.ConfigurationManager =
                new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
                {
                    AuthorizationEndpoint = "https://contoso.ciamlogin.com/authorize", EndSessionEndpoint = "https://contoso.ciamlogin.com/logout",
                })));
        (_App, _Magasin, _Nav, _Horloge) = (_Banc.App, _Banc.Magasin, _Banc.Nav, _Banc.Horloge);
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
        [
            new VueClient("alpha", "Alpha SA",
            [
                new ServeurClient(ServeurA1, "alpha-app-01", EtatServeur.Allume, 23, 61, 12 * 86400),
                new ServeurClient(ServeurA2, "alpha-bi-01", EtatServeur.Eteint, null, null, null),
            ]),
            new VueClient("beta", "Beta SARL", [new ServeurClient(ServeurB1, "beta-secret-01", EtatServeur.Allume, 5, 95, 3600)]),
        ]), _Debut);
    }

    [TearDown]
    public async Task Arreter()
    {
        await _Banc.DisposeAsync();
    }

    private async Task ConnecterAsync(int compte = 0)
    {
        await _Nav.GetAsync("/signin");
        var jeton = _Nav.Jeton();
        var reponse = await _Nav.PostAsync("/signin", ("jeton", jeton), ("compte", compte.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        await _Nav.GetAsync("/");
    }

    [Test]
    public async Task Accueil_WhenNotLoggedIn_ShouldRedirectToConnexion()
    {
        var reponse = await _Nav.GetAsync("/");

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(reponse.Headers.Location?.OriginalString, Is.EqualTo("/signin"));
    }

    [Test]
    public async Task Connexion_WhenPageRead_ShouldListOnlyValidDemoAccounts()
    {
        await _Nav.GetAsync("/signin");

        Assert.That(_Nav.Derniere, Does.Contain("Marie Laurent").And.Contain("Paul Durand").And.Not.Contain("ligne cassée"));
    }

    [Test]
    public async Task Connexion_WhenPostedWithoutToken_ShouldBeRefused()
    {
        var reponse = await _Nav.PostAsync("/signin", ("compte", "0"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Connexion_WhenUnknownAccountIndex_ShouldNotOpenSession()
    {
        await _Nav.GetAsync("/signin");
        await _Nav.PostAsync("/signin", ("jeton", _Nav.Jeton()), ("compte", "99"));

        var reponse = await _Nav.GetAsync("/");

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
    }

    [Test]
    public async Task Accueil_WhenLoggedIn_ShouldShowOnlyOwnClientServers()
    {
        await ConnecterAsync();

        Assert.That(_Nav.Derniere, Does.Contain("alpha-app-01").And.Contain("alpha-bi-01").And.Contain("Alpha SA"));
        Assert.That(_Nav.Derniere, Does.Not.Contain("beta-secret-01").And.Not.Contain("Beta SARL").And.Not.Contain(ServeurB1));
    }

    [Test]
    public async Task Fiche_WhenServerBelongsToAnotherClient_ShouldBeNotFound()
    {
        await ConnecterAsync();

        var reponse = await _Nav.GetAsync("/serveur/" + ServeurB1);

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_Nav.Derniere, Does.Not.Contain("beta-secret-01"));
    }

    [Test]
    public async Task Fiche_WhenOwnServer_ShouldShowMeasuresAndGestures()
    {
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        Assert.That(_Nav.Derniere, Does.Contain("23 %").And.Contain("61 %").And.Contain("Allumé depuis 12 jours"));
        Assert.That(_Nav.Derniere, Does.Match("<button class=\"bouton vert\" type=\"submit\" disabled>Démarrer"));
        Assert.That(_Nav.Derniere, Does.Match("<button class=\"bouton rouge\" type=\"submit\">Arrêter"));
    }

    [Test]
    public async Task Fiche_WhenOwnServer_ShouldLayItsThreeFiguresSideBySide()
    {
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        // The "mesures" class (column block of the home cards) must not land on the grid of the three figures.
        Assert.That(_Nav.Derniere, Does.Contain("<div class=\"grille chiffres\"><div class=\"carte mesure\">").And.Not.Contain("grille mesures"));
    }

    [Test]
    public async Task Accueil_WhenServerStopped_ShouldOfferStartInItsAlert()
    {
        await ConnecterAsync();

        Assert.That(_Nav.Derniere, Does.Contain("<b>alpha-bi-01</b> est arrêté").And.Contain("1 point à voir"));
        Assert.That(_Nav.Derniere, Does.Contain($"/serveur/{ServeurA2}/geste"));
    }

    [Test]
    public async Task Geste_WhenAllowed_ShouldQueueRequestForSessionClientAndPerson()
    {
        await ConnecterAsync();
        await _Nav.GetAsync("/serveur/" + ServeurA2);

        var reponse = await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"),
            ("client", "beta"), ("personne", "pirate@x"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        var demandes = _Magasin.LireDemandes("alpha");
        Assert.That(demandes, Has.Count.EqualTo(1));
        Assert.That(demandes[0].Demande, Has.Property("Personne").EqualTo("marie@acme").And.Property("Serveur").EqualTo(ServeurA2)
            .And.Property("Geste").EqualTo(GestePortail.Demarrer));
        Assert.That(demandes[0].Etat, Is.EqualTo(EtatDemande.EnAttente));
        Assert.That(_Magasin.LireDemandes("beta"), Is.Empty);
    }

    [Test]
    public async Task Geste_WhenServerOfAnotherClient_ShouldNotQueueAndBeNotFound()
    {
        await ConnecterAsync();

        var reponse = await _Nav.PostAsync($"/serveur/{ServeurB1}/geste", ("jeton", _Nav.Jeton()), ("geste", "arreter"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_Magasin.LireDemandes("beta"), Is.Empty);
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Geste_WhenTokenMissing_ShouldBeRefusedAndNotQueue()
    {
        await ConnecterAsync();

        var reponse = await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("geste", "demarrer"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Geste_WhenNotLoggedIn_ShouldRedirectAndNotQueue()
    {
        var reponse = await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("geste", "demarrer"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [TestCase("supprimer")]
    [TestCase("Demarrer")]
    [TestCase("")]
    public async Task Geste_WhenNameOutsideClosedList_ShouldNotQueue(string nom)
    {
        await ConnecterAsync();

        await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", nom));

        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Geste_WhenImpossibleInCurrentState_ShouldNotQueue()
    {
        await ConnecterAsync();

        await _Nav.PostAsync($"/serveur/{ServeurA1}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"));
        await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "arreter"));

        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Geste_WhenSameRequestStillPending_ShouldNotQueueTwice()
    {
        await ConnecterAsync();

        await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"));
        await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"));

        Assert.That(_Magasin.LireDemandes("alpha"), Has.Count.EqualTo(1));
    }

    // The pages of a logged-in person are limited per minute (one session does not freeze the others).
    [Test]
    public async Task Accueil_WhenOnePersonReadsTooManyPagesInAMinute_ShouldBeLimited()
    {
        await ConnecterAsync();
        HttpStatusCode dernier = default;

        for (var i = 0; i < 125; i++)
            dernier = (await _Nav.GetAsync("/")).StatusCode;

        Assert.That(dernier, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    [Test]
    public void Durcir_WhenApplied_ShouldHideTheServerAndBoundTheBody()
    {
        var kestrel = new Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions();

        KestrelPortail.Durcir(kestrel);

        Assert.Multiple(() =>
        {
            Assert.That(kestrel.AddServerHeader, Is.False);
            Assert.That(kestrel.Limits.MaxRequestBodySize, Is.EqualTo(64 * 1024));
            Assert.That(kestrel.Limits.RequestHeadersTimeout, Is.EqualTo(TimeSpan.FromSeconds(15)));
        });
    }

    [Test]
    public async Task Geste_WhenTooManyInAMinute_ShouldBeLimited()
    {
        await ConnecterAsync();
        HttpStatusCode dernier = default;

        for (var i = 0; i < 25; i++)
            dernier = (await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"))).StatusCode;

        Assert.That(dernier, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    [TestCase("/nimporte", HttpStatusCode.NotFound, "Cette page n'existe pas.")]
    [TestCase("/signin", HttpStatusCode.TooManyRequests, "Trop de demandes en peu de temps.")]
    public async Task Refus_WhenABrowserGetsABareStatus_ShouldShowAPageNotABlankOne(string adresse, HttpStatusCode attendu, string phrase)
    {
        var http = _App.GetTestClient();
        http.BaseAddress = new Uri("https://localhost");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        HttpResponseMessage reponse = null!;

        // Beyond the login limit (10 per minute) for /signin; a single read is enough for an unknown address.
        for (var i = 0; i < (attendu == HttpStatusCode.TooManyRequests ? 11 : 1); i++)
            reponse = await http.GetAsync(adresse);

        Assert.That(reponse.StatusCode, Is.EqualTo(attendu));
        Assert.That(await reponse.Content.ReadAsStringAsync(), Does.Contain(phrase).And.Contain("href=\"/signin\">Se connecter<").And.Not.Contain("Retour à vos serveurs"),
            "un visiteur déconnecté va à la connexion, pas à une page qui le renvoie à la connexion");
    }

    [TestCase("/nimporte")]
    [TestCase("/signout")]
    public async Task Refus_WhenASignedInBrowserGetsABareStatus_ShouldOfferTheWayBackToItsServers(string adresse)
    {
        await ConnecterAsync();

        await _Nav.GetAsync(adresse, commeNavigateur: true);

        Assert.That(_Nav.Derniere, Does.Contain("href=\"/\">Retour à vos serveurs<").And.Not.Contain("Se connecter"));
    }

    [Test]
    public async Task Refus_WhenASignedOutBrowserGetsTheSignOutPageByGet_ShouldOfferTheSignIn()
    {
        var reponse = await _Nav.GetAsync("/signout", commeNavigateur: true);

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        Assert.That(_Nav.Derniere, Does.Contain("href=\"/signin\">Se connecter<").And.Not.Contain("Retour à vos serveurs"));
    }

    [Test]
    public async Task Refus_WhenTheCallerIsNotABrowser_ShouldStayBare()
    {
        var reponse = await _Nav.GetAsync("/nimporte");

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_Nav.Derniere, Is.Empty);
    }

    [Test]
    public async Task Fiche_WhenARequestIsListed_ShouldShowItsTimeInThePortalTimeZone()
    {
        _Magasin.Demander("alpha", ServeurA1, GestePortail.Redemarrer, "marie@acme", _Debut);
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        // 10:00 UTC on 3 November = 11:00 in Paris (default time zone of the portal), like the other times of the page.
        Assert.That(_Nav.Derniere, Does.Contain("03/11 11:00</span>").And.Not.Contain("UTC"));
    }

    [Test]
    public async Task Fiche_WhenTheServerHasOneBackup_ShouldNotCountItInThePlural()
    {
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
            [new VueClient("alpha", "Alpha SA", [new ServeurClient(ServeurA1, "alpha-app-01", EtatServeur.Allume, 23, 61, 60, [new SauvegardeClient(ServeurB1, _Debut, 1)])])]), _Debut);
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        Assert.That(_Nav.Derniere, Does.Contain("<p class=\"discret\">La dernière</p>").And.Not.Contain("1 dernières"));
    }

    [TestCase(EtatServeur.Eteint, "Serveur éteint")]
    [TestCase(EtatServeur.Inconnu, "Pas de mesure")]
    [TestCase(EtatServeur.Allume, "Pas de mesure")]
    public async Task Fiche_WhenAFigureIsMissing_ShouldSayOffOnlyForAStoppedServer(EtatServeur etat, string attendu)
    {
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
            [new VueClient("alpha", "Alpha SA", [new ServeurClient(ServeurA1, "alpha-app-01", etat, null, null, null)])]), _Debut);
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        Assert.That(_Nav.Derniere, Does.Contain($"<b class=\"valeur\">–</b><span class=\"discret\">{attendu}</span>"));
        Assert.That(_Nav.Derniere.Contains("Serveur éteint", StringComparison.Ordinal), Is.EqualTo(etat == EtatServeur.Eteint));
    }

    [Test]
    public async Task Restaurer_WhenTheDayIsInsideASentence_ShouldNotCapitalizeIt()
    {
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
            [new VueClient("alpha", "Alpha SA", [new ServeurClient(ServeurA1, "alpha-app-01", EtatServeur.Allume, 23, 61, 60, [new SauvegardeClient(ServeurB1, _Debut, 1)])],
                [GestePortail.Restaurer])]), _Debut);
        await ConnecterAsync();

        await _Nav.GetAsync($"/serveur/{ServeurA1}/restaurer/{ServeurB1}");

        Assert.That(_Nav.Derniere, Does.Contain("Sauvegarde du <b>mardi 03/11 à 11:00</b>").And.Contain("depuis le mardi 03/11 à 11:00 sera perdu"));
    }

    [Test]
    public async Task Fiche_WhenRequestsHaveIssues_ShouldShowFollowUpStates()
    {
        await ConnecterAsync();
        var refusee = _Magasin.Demander("alpha", ServeurA1, GestePortail.Arreter, "marie@acme", _Debut)!;
        var faite = _Magasin.Demander("alpha", ServeurA1, GestePortail.Redemarrer, "marie@acme", _Debut)!;
        _Magasin.Demander("alpha", ServeurA1, GestePortail.Demarrer, "marie@acme", _Debut);
        _Magasin.PrendreATransmettre();
        _Magasin.AppliquerIssues(new IssuesDemandes(
        [
            new IssueDemande(refusee.Id, StatutDemande.Refusee, CodesDemande.GesteInterdit),
            new IssueDemande(faite.Id, StatutDemande.Acceptee, null),
        ]));
        _Magasin.Demander("alpha", ServeurA1, GestePortail.Demarrer, "marie@acme", _Debut.AddSeconds(1));

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        Assert.That(_Nav.Derniere, Does.Contain(">Fait<").And.Contain(">Refusé<").And.Contain(">En attente<")
            .And.Contain("Ce geste n&#x27;est pas permis pour votre compte."));
    }

    // The "Restart the service" button only appears if the core allows this action to this client.
    [Test]
    public async Task Fiche_WhenCoreAllowsServiceRestart_ShouldShowItsButtonOnly()
    {
        await ConnecterAsync();
        await _Nav.GetAsync("/serveur/" + ServeurA1);
        Assert.That(_Nav.Derniere, Does.Not.Contain("Redémarrer le service"));

        PousserGestes([GestePortail.Redemarrer, GestePortail.RedemarrerService]);
        await _Nav.GetAsync("/serveur/" + ServeurA1);

        Assert.That(_Nav.Derniere, Does.Contain("value=\"redemarrer-service\"").And.Contain(">Redémarrer le service<").And.Not.Contain(">Arrêter<"));
    }

    [Test]
    public async Task Geste_WhenCoreDoesNotAllowIt_ShouldRefuseWithoutQueuing()
    {
        await ConnecterAsync();
        PousserGestes([GestePortail.Demarrer]);
        await _Nav.GetAsync("/serveur/" + ServeurA1);

        var reponse = await _Nav.PostAsync($"/serveur/{ServeurA1}/geste", ("jeton", _Nav.Jeton()), ("geste", "redemarrer-service"));

        Assert.That(reponse.Headers.Location?.ToString(), Does.EndWith("?m=interdit"));
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Fiche_WhenServiceRestartFailed_ShouldShowTheReason()
    {
        await ConnecterAsync();
        PousserGestes([GestePortail.RedemarrerService]);
        var demande = _Magasin.Demander("alpha", ServeurA1, GestePortail.RedemarrerService, "marie@acme", _Debut)!;
        _Magasin.PrendreATransmettre();
        _Magasin.AppliquerIssues(new IssuesDemandes([new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.Echec)]));

        await _Nav.GetAsync("/serveur/" + ServeurA1);

        Assert.That(_Nav.Derniere, Does.Contain(">Refusé<").And.Contain("Le geste n&#x27;a pas abouti."));
    }

    private void PousserGestes(IReadOnlyList<GestePortail> gestes) =>
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
        [
            new VueClient("alpha", "Alpha SA",
            [
                new ServeurClient(ServeurA1, "alpha-app-01", EtatServeur.Allume, 23, 61, 12 * 86400),
                new ServeurClient(ServeurA2, "alpha-bi-01", EtatServeur.Eteint, null, null, null),
            ], gestes),
        ]), _Debut);

    [Test]
    public async Task Accueil_WhenLinkCut_ShouldShowAgeOfData()
    {
        _Horloge.Maintenant = _Debut.AddSeconds(95);
        await ConnecterAsync();

        Assert.That(_Nav.Derniere, Does.Contain("Données d'il y a 95 s"));
    }

    [Test]
    public async Task Accueil_WhenDataFresh_ShouldShowNoBanner()
    {
        _Horloge.Maintenant = _Debut.AddSeconds(5);
        await ConnecterAsync();

        Assert.That(_Nav.Derniere, Does.Not.Contain("Données d'il y a").And.Not.Contain("Aucune donnée reçue"));
    }

    [Test]
    public void Accueil_WhenNothingEverReceived_ShouldSayNoData()
    {
        var neuf = new MagasinPortail(Path.Combine(_Banc.Dossier, "vide.db"));
        Assert.That(neuf.AgeSecondes(_Debut), Is.Null);
        Assert.That(PagesPortail.Accueil(Contexte(null), null, [], null), Does.Contain("Aucune donnée reçue pour l'instant"));
    }

    [Test]
    public void Fiche_WhenMoreThanFiveBackupsArePushed_ShouldShowThemAll()
    {
        var sauvegardes = Enumerable.Range(0, 8).Select(i => new SauvegardeClient($"BBBBBBBBBBBBBBBBBBBBB{i}", _Debut.AddDays(-i), 1000)).ToList();
        var serveur = new ServeurClient(ServeurA1, "alpha-app-01", EtatServeur.Allume, 1, 1, 1, sauvegardes);

        var html = PagesPortail.Fiche(Contexte(10), serveur, [], null);

        Assert.That(html, Does.Contain("8 dernières"));
        Assert.That(System.Text.RegularExpressions.Regex.Count(html, "<li><span>"), Is.GreaterThanOrEqualTo(8));
    }

    [Test]
    public void Accueil_WhenServerNameHasMarkup_ShouldEncodeIt()
    {
        var vue = new VueClient("alpha", "<i>Alpha</i>", [new ServeurClient(ServeurA1, "<script>alert(1)</script>", EtatServeur.Allume, 1, 1, 1)]);

        var html = PagesPortail.Accueil(Contexte(10), vue, [], null);

        Assert.That(html, Does.Not.Contain("<script>").And.Not.Contain("<i>Alpha</i>"));
        Assert.That(html, Does.Contain("&lt;script&gt;"));
    }

    // A partner who filters on one client keeps the names of the servers of their other clients in their latest requests.
    [Test]
    public void Accueil_WhenFilterHidesTheServerOfARequest_ShouldKeepItsName()
    {
        var vues = new[]
        {
            new VueClient("alpha", "Alpha SA", [new ServeurClient(ServeurA1, "srv-alpha", EtatServeur.Allume, 1, 1, 1)], Partenaire: "p1"),
            new VueClient("beta", "Beta SA", [new ServeurClient(ServeurB1, "srv-beta", EtatServeur.Allume, 1, 1, 1)], Partenaire: "p1"),
        };
        var ctx = Contexte(10) with { Identite = new IdentitePortail("paul@p1", "Paul", "alpha", Partenaire: "p1") };
        var demande = new DemandeLocale(new DemandePortail(Guid.NewGuid().ToString("D"), "beta", ServeurB1, GestePortail.Demarrer, "paul@p1", _Debut), EtatDemande.Acceptee, null);

        var html = PagesPortail.Accueil(ctx, vues, new FiltrePortail(["alpha"], []), [demande], null);

        Assert.That(html, Does.Contain("srv-beta").And.Not.Contain("serveur retiré"));
    }

    [Test]
    public async Task Accueil_WhenServed_ShouldCarrySecurityHeadersAndNoCache()
    {
        await ConnecterAsync();

        var reponse = await _Nav.GetAsync("/");

        Assert.That(reponse.Headers.GetValues("Content-Security-Policy").Single(), Does.Contain("default-src 'none'").And.Contain("frame-ancestors 'none'"));
        Assert.That(reponse.Headers.GetValues("X-Content-Type-Options").Single(), Is.EqualTo("nosniff"));
        Assert.That(reponse.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(_Nav.Derniere, Does.Not.Contain("<script").And.Not.Contain("style=\""));
    }

    [Test]
    public async Task Styles_WhenTheScreenIsAPhone_ShouldLetTheFigureGridsShrinkAndKeepButtonsOnOneLine()
    {
        await _Nav.GetAsync("/portail.css");

        // "1fr" alone keeps the width of the longest text: the page overflowed at 390 px. A two-line button stuck out of its pill.
        Assert.That(_Nav.Derniere, Does.Contain(".mgrid { display: grid; grid-template-columns: 78px minmax(0, 1fr) minmax(0, 1fr);")
            .And.Contain(".grille.chiffres { grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr)); }")
            .And.Match(@"\.bouton \{[^}]*white-space: nowrap;").And.Match(@"\.haut \{[^}]*flex-wrap: wrap;"));
    }

    [Test]
    public async Task Styles_WhenAServerNameHasNoBreakPoint_ShouldWrapItInsideTheCard()
    {
        await _Nav.GetAsync("/portail.css");

        // An 80-character name without spaces stuck out of the card and made the page scroll sideways (479 px at 390 px); never "…".
        Assert.That(_Nav.Derniere, Does.Match(@"main \{[^}]*overflow-wrap: anywhere;").And.Not.Contain("text-overflow"));
    }

    [Test]
    public async Task Styles_WhenAsked_ShouldServeThemeAndPortalSheetsWithoutLogin()
    {
        var theme = await _Nav.GetAsync("/theme.css");
        var portail = await _Nav.GetAsync("/portail.css");

        Assert.That(theme.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/css"));
        Assert.That(_Nav.Derniere, Is.Not.Empty);
        Assert.That(portail.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(_Nav.Derniere, Does.Contain("var(--"));

        // Active theme of the core: empty stylesheet and no logo as long as the core has pushed nothing.
        var actif = await _Nav.GetAsync("/theme-actif.css");
        var logo = await _Nav.GetAsync("/theme-logo");
        Assert.That(actif.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(actif.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/css"));
        Assert.That(logo.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await _Nav.GetAsync("/theme-police/0")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "aucune police tant que le cœur n'en a pas poussé");
        Assert.That(logo.Headers.GetValues("Content-Security-Policy").Single(), Does.Contain("font-src 'self'"));
    }

    [Test]
    public async Task Deconnexion_WhenPosted_ShouldEndSession()
    {
        await ConnecterAsync();

        await _Nav.PostAsync("/signout", ("jeton", _Nav.Jeton()));
        var reponse = await _Nav.GetAsync("/");

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
    }

    [Test]
    public async Task Deconnexion_WhenTheOldCookieIsReplayed_ShouldNotReopenTheSession()
    {
        await ConnecterAsync();
        var gardes = _Nav.CopierCookies();

        await _Nav.PostAsync("/signout", ("jeton", _Nav.Jeton()));
        _Nav.RemettreCookies(gardes);
        var reponse = await _Nav.GetAsync("/");

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), "cookie d'avant la déconnexion rejoué : la session reste fermée");
        Assert.That(reponse.Headers.Location?.ToString(), Is.EqualTo("/signin"));
    }

    [Test]
    public async Task Session_WhenSecondClientLogsIn_ShouldNeverSeeFirstClient()
    {
        await ConnecterAsync(1);

        Assert.That(_Nav.Derniere, Does.Contain("beta-secret-01").And.Not.Contain("alpha-app-01"));
        Assert.That(_Nav.Derniere, Does.Contain("1 point à voir"));
    }

    [Test]
    public async Task Fiche_WhenMemoryOverThreshold_ShouldFlagToWatch()
    {
        await ConnecterAsync(1);

        await _Nav.GetAsync("/serveur/" + ServeurB1);

        Assert.That(_Nav.Derniere, Does.Contain("À voir : mémoire à 95 %"));
    }

    [Test]
    public async Task Connexion_WhenOldAddress_ShouldRedirectPermanentlyToEnglishOne()
    {
        var page = await _Nav.GetAsync("/connexion");
        var sortie = await _Nav.PostAsync("/deconnexion", ("jeton", "x"));

        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.MovedPermanently));
        Assert.That(page.Headers.Location?.OriginalString, Is.EqualTo("/signin"));
        Assert.That(sortie.StatusCode, Is.EqualTo(HttpStatusCode.PermanentRedirect));
        Assert.That(sortie.Headers.Location?.OriginalString, Is.EqualTo("/signout"));
    }

    [Test]
    public async Task Signin_WhenDirectoryPushed_ShouldChallengeExternalIdWithCodeAndPkce()
    {
        _App.Services.GetRequiredService<AnnuairePortail>().Remplacer(new ConfigAnnuaire(
            "https://contoso.ciamlogin.com/11111111-1111-1111-1111-111111111111/v2.0", "22222222-2222-2222-2222-222222222222", "secret-de-test", []));

        var reponse = await _Nav.GetAsync("/signin");
        var vers = reponse.Headers.Location?.OriginalString ?? "";

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(vers, Does.StartWith("https://contoso.ciamlogin.com/authorize?").And.Contain("client_id=22222222-2222-2222-2222-222222222222")
            .And.Contain("response_type=code").And.Contain("code_challenge_method=S256").And.Contain("redirect_uri=https%3A%2F%2Flocalhost%2Fsignin-oidc")
            .And.Not.Contain("secret-de-test"));
    }

    [Test]
    public async Task SigninChoose_WhenNoDirectoryReturn_ShouldGoBackToSignin()
    {
        var reponse = await _Nav.GetAsync("/signin/choose");

        Assert.That(reponse.Headers.Location?.OriginalString, Is.EqualTo("/signin"));
    }

    [Test]
    public async Task Demander_WhenPreviousExpired_ShouldAccept()
    {
        await ConnecterAsync();
        await _Nav.GetAsync("/serveur/" + ServeurA2);
        await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"));
        _Magasin.PrendreATransmettre();
        await _Nav.GetAsync("/serveur/" + ServeurA2);
        var bloquee = await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"));
        Assert.That(bloquee.Headers.Location?.OriginalString, Does.EndWith("?m=deja"));

        _Magasin.PrendreATransmettre(_Debut.AddMinutes(11), TimeSpan.FromMinutes(10));
        await _Nav.GetAsync("/serveur/" + ServeurA2);
        var reponse = await _Nav.PostAsync($"/serveur/{ServeurA2}/geste", ("jeton", _Nav.Jeton()), ("geste", "demarrer"));

        Assert.That(reponse.Headers.Location?.OriginalString, Does.EndWith("?m=demande"));
    }

    private static ContextePage Contexte(long? age) => new(new IdentitePortail("marie@acme", "Marie", "alpha"), "Alpha SA", age,
        ReglagesPortail.Lire(new ConfigurationBuilder().Build()), new JetonFormulaire("jeton", "x"), _Debut);
}

[TestFixture]
public sealed class EchecAnnuairePortailTests
{
    [Test]
    public void EchecOidcSansRefusAfficheMessageNeutre()
    {
        Assert.Multiple(() =>
        {
            Assert.That(EcransPortail.CodeEchecAnnuaire(new InvalidOperationException(EcransPortail.RaisonRefus)), Is.EqualTo("refus"), "personne refusée par le portail");
            Assert.That(EcransPortail.CodeEchecAnnuaire(new Microsoft.IdentityModel.Tokens.SecurityTokenException("jeton refusé")), Is.EqualTo("refus"));
            Assert.That(EcransPortail.CodeEchecAnnuaire(new InvalidOperationException("Correlation failed.")), Is.EqualTo("echec"), "connexion expirée");
            Assert.That(EcransPortail.CodeEchecAnnuaire(new InvalidOperationException("Message contains error: 'access_denied'")), Is.EqualTo("echec"), "annulée chez l'annuaire");
            Assert.That(EcransPortail.CodeEchecAnnuaire(null), Is.EqualTo("echec"));
            Assert.That(EcransPortail.RedirectionEchecAnnuaire(new InvalidOperationException("Correlation failed.")), Is.EqualTo("/signin?m=echec"));
            Assert.That(EcransPortail.RedirectionEchecAnnuaire(new InvalidOperationException(EcransPortail.RaisonRefus)), Is.EqualTo("/signin?m=refus"));
        });
    }
}

[TestFixture]
public sealed class RegleEcransTests
{
    private static ServeurClient Serveur(EtatServeur etat, double? cpu = 10, double? memoire = 10) => new("AAAAAAAAAAAAAAAAAAAAAA", "s", etat, cpu, memoire, 60);

    [Test]
    public void Sante_WhenRunningBelowThreshold_ShouldBeFine() =>
        Assert.That(RegleEcrans.Sante(Serveur(EtatServeur.Allume, 89, 89), 90), Is.EqualTo(new SanteServeur(NiveauSante.Bien, "Tout va bien")));

    [TestCase(90, 10, "À voir : processeur à 90 %")]
    [TestCase(10, 91.4, "À voir : mémoire à 91 %")]
    public void Sante_WhenLoadAtThreshold_ShouldFlagToWatch(double cpu, double memoire, string attendu) =>
        Assert.That(RegleEcrans.Sante(Serveur(EtatServeur.Allume, cpu, memoire), 90).Texte, Is.EqualTo(attendu));

    [TestCase(EtatServeur.Eteint, "À voir : arrêté")]
    [TestCase(EtatServeur.Suspendu, "À voir : suspendu")]
    [TestCase(EtatServeur.Inconnu, "À voir : état inconnu")]
    public void Sante_WhenNotRunning_ShouldFlagToWatch(EtatServeur etat, string attendu) =>
        Assert.That(RegleEcrans.Sante(Serveur(etat, null, null), 90).Texte, Is.EqualTo(attendu));

    [Test]
    public void GestePossible_WhenGrid_ShouldFollowState()
    {
        Assert.That(RegleEcrans.GestePossible(GestePortail.Demarrer, EtatServeur.Eteint), Is.True);
        Assert.That(RegleEcrans.GestePossible(GestePortail.Demarrer, EtatServeur.Allume), Is.False);
        Assert.That(RegleEcrans.GestePossible(GestePortail.Arreter, EtatServeur.Allume), Is.True);
        Assert.That(RegleEcrans.GestePossible(GestePortail.Redemarrer, EtatServeur.Eteint), Is.False);
        Assert.That(RegleEcrans.GestePossible(GestePortail.Redemarrer, EtatServeur.Inconnu), Is.False);
    }

    [TestCase(0L, "0 s")]
    [TestCase(119L, "119 s")]
    [TestCase(120L, "2 min")]
    [TestCase(7200L, "2 h")]
    public void Age_WhenFormatted_ShouldUseSecondsMinutesHours(long secondes, string attendu) =>
        Assert.That(RegleEcrans.Age(secondes), Is.EqualTo(attendu));

    [TestCase(30L, "1 minute")]
    [TestCase(7200L, "2 heures")]
    [TestCase(86400L, "1 jour")]
    [TestCase(1036800L, "12 jours")]
    public void Duree_WhenFormatted_ShouldPluralize(long secondes, string attendu) =>
        Assert.That(RegleEcrans.Duree(secondes), Is.EqualTo(attendu));

    [Test]
    public void GesteDeNom_WhenNameOutsideList_ShouldBeNull()
    {
        Assert.That(RegleEcrans.GesteDeNom("redemarrer"), Is.EqualTo(GestePortail.Redemarrer));
        Assert.That(RegleEcrans.GesteDeNom("../etc"), Is.Null);
        Assert.That(RegleEcrans.GesteDeNom(null), Is.Null);
    }

    [Test]
    public void RaisonRefus_WhenEveryCode_ShouldGiveAReadableSentence()
    {
        foreach (var code in new[] { CodesDemande.Format, CodesDemande.ClientInconnu, CodesDemande.ServeurInconnu, CodesDemande.GesteInterdit,
                     CodesDemande.Expiree, CodesDemande.DejaVue, CodesDemande.Indisponible, "autre", null })
            Assert.That(RegleEcrans.RaisonRefus(code), Does.EndWith(".").And.Not.Contain("-"));
        foreach (var code in new[] { CodesDemande.CopieDemarree, CodesDemande.AvantDemarrage, CodesDemande.TropDeDemandes })
            Assert.That(RegleEcrans.RaisonRefus(code), Does.EndWith(".").And.Not.EqualTo(RegleEcrans.RaisonRefus(null)), code);
    }

    [TestCase(7424, "/sync", true)]
    [TestCase(7424, "/", false)]
    [TestCase(7424, "/connexion", false)]
    [TestCase(8443, "/sync", false)]
    [TestCase(8443, "/", true)]
    [TestCase(8443, "/serveur/x", true)]
    public void IsolationPorts_WhenPathAndPort_ShouldKeepSyncAndScreensApart(int port, string chemin, bool attendu) =>
        Assert.That(IsolationPorts.Autorise(port, chemin, 7424), Is.EqualTo(attendu));

    [Test]
    public void FournisseurDemo_WhenLinesMalformed_ShouldKeepValidOnes()
    {
        var f = new FournisseurDemo(["a@b|Alice|acme", "pas assez", "x|Y|Majuscule", "z y|Nom|acme", "|Nom|acme", null, "c@d| |acme"]);

        Assert.That(f.Proposer().Select(i => i.Personne), Is.EqualTo(new[] { "a@b" }));
    }

    [Test]
    public void ReglagesPortail_WhenValuesInvalid_ShouldFallBackToDefaults()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ecrans:Port"] = "0", ["Ecrans:SeuilAlerte"] = "abc", ["Session:Minutes"] = "-3",
        }).Build();

        var r = ReglagesPortail.Lire(config);

        Assert.That((r.PortEcrans, r.SeuilAlertePourcent, r.SessionMinutes, r.DonneesAnciennesSecondes), Is.EqualTo((8443, 90, 60, 30)));
    }
}
