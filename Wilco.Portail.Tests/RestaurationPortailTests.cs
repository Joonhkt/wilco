using System.Net;
using System.Security.Claims;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>Backups, "Restore" window, per-client isolation, identity provider seam.</summary>
[TestFixture]
public sealed class RestaurationPortailTests
{
    private const string ServeurA = "AAAAAAAAAAAAAAAAAAAAAA";
    private const string ServeurB = "BBBBBBBBBBBBBBBBBBBBBB";
    private const string SauvA1 = "SAUVEGARDEAAAAAAAAAAA1";
    private const string SauvA2 = "SAUVEGARDEAAAAAAAAAAA2";
    private const string SauvB1 = "SAUVEGARDEBBBBBBBBBBB1";
    private static readonly DateTimeOffset _Debut = new(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);

    private BancPortail _Banc = null!;
    private MagasinPortail _Magasin = null!;
    private Navigateur _Nav = null!;

    [SetUp]
    public async Task Demarrer()
    {
        _Banc = await BancPortail.DemarrerAsync(_Debut, new Dictionary<string, string?>
        {
            ["Portail:Identite:Demo:0"] = "marie@acme|Marie Laurent|alpha",
            ["Portail:Identite:Demo:1"] = "paul@beta|Paul Durand|beta",
            ["Portail:Ecrans:Fuseau"] = "UTC",
        });
        (_Magasin, _Nav) = (_Banc.Magasin, _Banc.Nav);
        Pousser([GestePortail.Demarrer, GestePortail.Restaurer]);
    }

    [TearDown]
    public async Task Arreter()
    {
        await _Banc.DisposeAsync();
    }

    private void Pousser(IReadOnlyList<GestePortail> gestes) => _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
    [
        new VueClient("alpha", "Alpha SA",
        [
            new ServeurClient(ServeurA, "alpha-web-01", EtatServeur.Allume, 23, 61, 86400,
            [
                new SauvegardeClient(SauvA1, new DateTimeOffset(2026, 11, 3, 2, 14, 0, TimeSpan.Zero), 41L << 30),
                new SauvegardeClient(SauvA2, new DateTimeOffset(2026, 11, 2, 2, 12, 0, TimeSpan.Zero), 40L << 30),
            ]),
        ], gestes),
        new VueClient("beta", "Beta SARL", [new ServeurClient(ServeurB, "beta-secret-01", EtatServeur.Allume, 5, 50, 3600, [new SauvegardeClient(SauvB1, _Debut, 1L << 30)])], gestes),
    ]), _Debut);

    private async Task ConnecterAsync()
    {
        await _Nav.GetAsync("/signin");
        await _Nav.PostAsync("/signin", ("jeton", _Nav.Jeton()), ("compte", "0"));
        await _Nav.GetAsync("/");
    }

    private async Task<HttpResponseMessage> RestaurerAsync(string serveur, params (string, string)[] champs)
    {
        await _Nav.GetAsync("/serveur/" + ServeurA);
        return await _Nav.PostAsync($"/serveur/{serveur}/restaurer", [("jeton", _Nav.Jeton()), .. champs]);
    }

    [Test]
    public async Task Accueil_WhenBackupsPushed_ShouldShowLastBackupAndUpdateTime()
    {
        await ConnecterAsync();

        Assert.That(_Nav.Derniere, Does.Contain("hier, 02:14").And.Contain("mis à jour à 10:00").And.Contain(">ML<"));
    }

    [Test]
    public async Task Fiche_WhenRestoreAllowed_ShouldListBackupsWithRestoreButton()
    {
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA);

        Assert.That(_Nav.Derniere, Does.Contain("Mardi 03/11 à 02:14").And.Contain("41 Go").And.Contain($"/serveur/{ServeurA}/restaurer/{SauvA1}")
            .And.Contain($"/serveur/{ServeurA}/restaurer/{SauvA2}"));
        Assert.That(_Nav.Derniere, Does.Not.Contain(SauvB1));
    }

    [Test]
    public async Task Fiche_WhenCoreDoesNotAllowRestore_ShouldShowNoRestoreButton()
    {
        Pousser([GestePortail.Demarrer]);
        await ConnecterAsync();

        await _Nav.GetAsync("/serveur/" + ServeurA);
        var reponse = await _Nav.GetAsync($"/serveur/{ServeurA}/restaurer/{SauvA1}");

        Assert.That(_Nav.Derniere, Does.Not.Contain("/restaurer/"));
        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Restaurer_WhenServerStateUnknown_ShouldRedirectWithStateMessage()
    {
        _Magasin.RemplacerVues(new PousseeVues(RegleSync.Version, _Debut,
        [
            new VueClient("alpha", "Alpha SA", [new ServeurClient(ServeurA, "alpha-web-01", EtatServeur.Inconnu, null, null, null, [new SauvegardeClient(SauvA1, _Debut.AddDays(-1), 1L << 30)])],
                [GestePortail.Restaurer]),
        ]), _Debut);
        await ConnecterAsync();

        var lecture = await _Nav.GetAsync($"/serveur/{ServeurA}/restaurer/{SauvA1}");
        var envoi = await RestaurerAsync(ServeurA, ("sauvegarde", SauvA1), ("mode", "acote"));

        Assert.Multiple(() =>
        {
            Assert.That(lecture.Headers.Location?.OriginalString, Does.EndWith($"/serveur/{ServeurA}?m=etat"));
            Assert.That(envoi.Headers.Location?.OriginalString, Does.EndWith("?m=etat"));
            Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty, "rien n'est mis en file");
        });
    }

    [Test]
    public async Task Restaurer_WhenPageRead_ShouldDefaultToSideBySideWithOnePlaceOption()
    {
        await ConnecterAsync();

        await _Nav.GetAsync($"/serveur/{ServeurA}/restaurer/{SauvA1}");

        Assert.That(_Nav.Derniere, Does.Contain("Restaurer alpha-web-01").And.Contain("À côté (conseillé)").And.Contain("alpha-web-01-restauration")
            .And.Contain("Sur place").And.Contain("Recopiez le nom du serveur pour confirmer"));
        Assert.That(_Nav.Derniere, Does.Not.Contain("Démarrer la copie").And.Not.Contain("type=\"checkbox\""), "une copie ne démarre pas à côté de son serveur");
    }

    [TestCase(ServeurB, SauvB1)]
    [TestCase(ServeurA, SauvB1)]
    [TestCase(ServeurA, "SAUVEGARDEINCONNUE0000")]
    public async Task Restaurer_WhenServerOrBackupOfAnotherClient_ShouldBeNotFound(string serveur, string sauvegarde)
    {
        await ConnecterAsync();

        var reponse = await _Nav.GetAsync($"/serveur/{serveur}/restaurer/{sauvegarde}");

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_Nav.Derniere, Does.Not.Contain("beta-secret-01"));
    }

    [Test]
    public async Task Restaurer_WhenSideBySide_ShouldQueueRequestForSessionClientWithoutName()
    {
        await ConnecterAsync();

        var reponse = await RestaurerAsync(ServeurA, ("sauvegarde", SauvA2), ("mode", "acote"), ("demarrer", "1"), ("confirmation", "ignore"), ("client", "beta"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        var demande = _Magasin.LireDemandes("alpha").Single().Demande;
        Assert.That(demande, Has.Property("Geste").EqualTo(GestePortail.Restaurer).And.Property("Client").EqualTo("alpha").And.Property("Personne").EqualTo("marie@acme"));
        Assert.That(demande.Restauration, Is.EqualTo(new Restauration(SauvA2, ModeRestauration.ACote, true)));
        Assert.That(_Magasin.LireDemandes("beta"), Is.Empty);
        Assert.That(_Magasin.PrendreATransmettre().Single().Restauration, Is.EqualTo(demande.Restauration));
    }

    [Test]
    public async Task Restaurer_WhenInPlaceWithWrongName_ShouldNotQueue()
    {
        await ConnecterAsync();

        var reponse = await RestaurerAsync(ServeurA, ("sauvegarde", SauvA1), ("mode", "surplace"), ("confirmation", "alpha-web-02"));

        Assert.That(reponse.Headers.Location?.ToString(), Does.EndWith("?m=confirmation"));
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Restaurer_WhenInPlaceWithRightName_ShouldQueueWithTheName()
    {
        await ConnecterAsync();

        await RestaurerAsync(ServeurA, ("sauvegarde", SauvA1), ("mode", "surplace"), ("confirmation", "alpha-web-01"), ("demarrer", "1"));

        Assert.That(_Magasin.LireDemandes("alpha").Single().Demande.Restauration,
            Is.EqualTo(new Restauration(SauvA1, ModeRestauration.SurPlace, false, "alpha-web-01")));
    }

    [TestCase(SauvB1, "acote")]
    [TestCase("SAUVEGARDEINCONNUE0000", "acote")]
    [TestCase(SauvA1, "n-importe-quoi")]
    public async Task Restaurer_WhenBackupNotOfThisServerOrModeUnknown_ShouldNotQueue(string sauvegarde, string mode)
    {
        await ConnecterAsync();

        await RestaurerAsync(ServeurA, ("sauvegarde", sauvegarde), ("mode", mode));

        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
        Assert.That(_Magasin.LireDemandes("beta"), Is.Empty);
    }

    [Test]
    public async Task Restaurer_WhenServerOfAnotherClient_ShouldNotQueueAndBeNotFound()
    {
        await ConnecterAsync();

        var reponse = await RestaurerAsync(ServeurB, ("sauvegarde", SauvB1), ("mode", "acote"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(_Magasin.LireDemandes("beta"), Is.Empty);
    }

    [Test]
    public async Task Restaurer_WhenCoreDoesNotAllowIt_ShouldRefuseWithoutQueuing()
    {
        Pousser([GestePortail.Demarrer]);
        await ConnecterAsync();

        var reponse = await RestaurerAsync(ServeurA, ("sauvegarde", SauvA1), ("mode", "acote"));

        Assert.That(reponse.Headers.Location?.ToString(), Does.EndWith("?m=interdit"));
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public async Task Restaurer_WhenOneAlreadyPending_ShouldNotQueueTwice()
    {
        await ConnecterAsync();
        await RestaurerAsync(ServeurA, ("sauvegarde", SauvA1), ("mode", "acote"));

        var reponse = await RestaurerAsync(ServeurA, ("sauvegarde", SauvA2), ("mode", "acote"));

        Assert.That(reponse.Headers.Location?.ToString(), Does.EndWith("?m=deja"));
        Assert.That(_Magasin.LireDemandes("alpha"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Restaurer_WhenTokenMissing_ShouldBeRefused()
    {
        await ConnecterAsync();

        var reponse = await _Nav.PostAsync($"/serveur/{ServeurA}/restaurer", ("sauvegarde", SauvA1), ("mode", "acote"));

        Assert.That(reponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_Magasin.LireDemandes("alpha"), Is.Empty);
    }

    [Test]
    public void EstBienFormee_WhenRestorationParametersMisplaced_ShouldBeRefused()
    {
        DemandePortail Demande(GestePortail geste, Restauration? r) =>
            new(Guid.NewGuid().ToString("D"), "alpha", ServeurA, geste, "marie@acme", _Debut, r);
        var ok = new Restauration(SauvA1, ModeRestauration.ACote, false);

        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Restaurer, ok)), Is.True);
        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Restaurer, null)), Is.False);
        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Demarrer, ok)), Is.False);
        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Restaurer, ok with { Sauvegarde = "vm/100/volume" })), Is.False);
        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Restaurer, ok with { Confirmation = "x" })), Is.False);
        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Restaurer, ok with { Mode = ModeRestauration.SurPlace, Confirmation = "a b; rm" })), Is.False);
        Assert.That(RegleSync.EstBienFormee(Demande(GestePortail.Restaurer, ok with { Mode = ModeRestauration.SurPlace, Confirmation = "alpha-web-01" })), Is.True);
    }

    [Test]
    public void Message_WhenRestorationRoundTrips_ShouldKeepEveryField()
    {
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", ServeurA, GestePortail.Restaurer, "marie@acme", _Debut,
            new Restauration(SauvA1, ModeRestauration.SurPlace, false, "alpha-web-01"));

        var lu = SerialisationSync.Lire(SerialisationSync.Ecrire(new DemandesPortail([demande])));

        Assert.That(lu, Is.EqualTo(new DemandesPortail([demande])).Using<MessageSync>((a, b) => ((DemandesPortail)a).Demandes[0] == ((DemandesPortail)b).Demandes[0]));
    }

    [Test]
    public void Depuis_WhenExternalClaimsValid_ShouldGiveIdentityWithClientFromClaim()
    {
        var id = RevendicationsPortail.Depuis(
            [new Claim("sub", "0b1c-guid"), new Claim("name", "Marie Laurent"), new Claim("extension_client", "alpha"), new Claim("client", "beta")], new OptionsRevendications());

        Assert.That(id, Is.EqualTo(new IdentitePortail("0b1c-guid", "Marie Laurent", "alpha")));
    }

    [TestCase("roles", "Wilco.Clients")]
    [TestCase("roles", "DevOps")]
    [TestCase("role", "anything")]
    [TestCase("groups", "00000000-0000-0000-0000-000000000000")]
    [TestCase("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", "Support")]
    public void Depuis_WhenAnyRoleClaimPresent_ShouldRefuseTheStaffNeverGetsIn(string type, string valeur)
    {
        var id = RevendicationsPortail.Depuis([new Claim("sub", "x"), new Claim("extension_client", "alpha"), new Claim(type, valeur)], new OptionsRevendications());

        Assert.That(id, Is.Null);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("Alpha")]
    [TestCase("a b")]
    [TestCase("../beta")]
    public void Depuis_WhenClientClaimMissingOrMalformed_ShouldRefuse(string? client)
    {
        List<Claim> claims = [new("sub", "x")];
        if (client is not null)
            claims.Add(new Claim("extension_client", client));

        Assert.That(RevendicationsPortail.Depuis(claims, new OptionsRevendications()), Is.Null);
    }

    [Test]
    public void Depuis_WhenTwoDifferentClientClaims_ShouldRefuse() =>
        Assert.That(RevendicationsPortail.Depuis([new Claim("sub", "x"), new Claim("extension_client", "alpha"), new Claim("extension_client", "beta")],
            new OptionsRevendications()), Is.Null);

    [Test]
    public void SessionValable_WhenForgedWithRoleOrWithoutClient_ShouldBeRefused()
    {
        var bonne = RevendicationsPortail.Principal(new IdentitePortail("marie@acme", "Marie", "alpha"), "Cookies", DateTimeOffset.UtcNow);
        var avecRole = new ClaimsPrincipal(new ClaimsIdentity([.. bonne.Claims, new Claim(ClaimTypes.Role, "Wilco.Clients")], "Cookies"));
        var sansClient = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "marie@acme")], "Cookies"));

        Assert.That(RevendicationsPortail.SessionValable(bonne), Is.True);
        Assert.That(RevendicationsPortail.SessionValable(avecRole), Is.False);
        Assert.That(RevendicationsPortail.SessionValable(sansClient), Is.False);
    }

    [Test]
    public void Formats_WhenBackupsShown_ShouldFollowThePlanche()
    {
        var utc = TimeZoneInfo.Utc;
        var maintenant = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);

        Assert.That(RegleEcrans.JourRelatif(maintenant.AddHours(-3), maintenant, utc), Is.EqualTo("aujourd'hui, 07:00"));
        Assert.That(RegleEcrans.JourRelatif(maintenant.AddDays(-1).AddHours(-7), maintenant, utc), Is.EqualTo("hier, 03:00"));
        Assert.That(RegleEcrans.JourRelatif(maintenant.AddDays(-9), maintenant, utc), Is.EqualTo("il y a 9 jours"));
        Assert.That(RegleEcrans.JourComplet(new DateTimeOffset(2025, 10, 29, 2, 40, 0, TimeSpan.Zero), utc), Is.EqualTo("Mercredi 29/10 à 02:40"));
        Assert.That(RegleEcrans.DerniereSauvegarde([], maintenant, utc), Is.EqualTo("aucune"));
        Assert.That(RegleEcrans.DerniereSauvegarde([], maintenant, utc, 0), Is.EqualTo("aucune"));
        Assert.That(RegleEcrans.DerniereSauvegarde([], maintenant, utc, 2), Is.EqualTo("non montrée"), "des sauvegardes cachées ne sont pas « aucune »");
        Assert.That(RegleEcrans.Taille(41L << 30), Is.EqualTo("41 Go"));
        Assert.That(RegleEcrans.Taille(300L << 20), Is.EqualTo("300 Mo"));
        Assert.That(RegleEcrans.Taille(null), Is.EqualTo("–"));
        Assert.That(RegleEcrans.Initiales("Marie Laurent"), Is.EqualTo("ML"));
        Assert.That(RegleEcrans.Fuseau("Nulle/Part"), Is.EqualTo(utc));
    }
}
