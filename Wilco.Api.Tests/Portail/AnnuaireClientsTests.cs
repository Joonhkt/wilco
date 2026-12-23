using System.Reflection;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

/// <summary>Portal client directory (Entra External ID) created by Wilco: step plan, settings, call bodies, controller, push.</summary>
[TestFixture]
public sealed class AnnuaireClientsTests
{
    private const string Groupe = "aaaaaaaa-0000-0000-0000-000000000001";

    private static readonly ReglagesAnnuaire _Reglages = new("11111111-1111-1111-1111-111111111111", "rg-wilco", "contoso", "Europe", "BE",
        "portail.example.com", 180, "04b07795-8ddb-461a-bbee-02f9e1bf7b46");

    private static readonly EtatAnnuaire _ToutFait = new()
    {
        TenantId = "22222222-2222-2222-2222-222222222222", ApplicationId = "33333333-3333-3333-3333-333333333333", Faites = Enum.GetValues<EtapeAnnuaire>(),
    };

    private static StatutEtape Statut(IReadOnlyList<EtatEtape> plan, EtapeAnnuaire etape) => plan.Single(e => e.Etape == etape).Statut;

    [Test]
    public void Plan_WhenNothingDone_ShouldStartWithOperatorSignIn()
    {
        var plan = RegleAnnuaire.Plan(new EtatAnnuaire(), false, false, false);

        Assert.That(RegleAnnuaire.Prochaine(plan), Is.EqualTo(EtapeAnnuaire.Connexion));
        Assert.That(plan.Select(e => e.Statut), Is.All.EqualTo(StatutEtape.AFaire));
    }

    [Test]
    public void Plan_WhenSignedInAndTenantProvisioning_ShouldShowTenantInProgress()
    {
        var plan = RegleAnnuaire.Plan(new EtatAnnuaire { LocataireEnCours = true }, true, false, false);

        Assert.That(RegleAnnuaire.Prochaine(plan), Is.EqualTo(EtapeAnnuaire.Locataire));
        Assert.That(Statut(plan, EtapeAnnuaire.Locataire), Is.EqualTo(StatutEtape.EnCours));
    }

    [Test]
    public void Plan_WhenStepFailed_ShouldKeepReasonAndRetryItThenClearOnceDone()
    {
        var etat = new EtatAnnuaire { TenantId = "t", Faites = [EtapeAnnuaire.Locataire] }.Echec(EtapeAnnuaire.Application, "HTTP 400 Bad: x");
        var plan = RegleAnnuaire.Plan(etat with { Faites = [EtapeAnnuaire.Locataire, EtapeAnnuaire.Courriel] }, false, true, false);

        Assert.That(RegleAnnuaire.Prochaine(plan), Is.EqualTo(EtapeAnnuaire.Application));
        Assert.That(plan.Single(e => e.Etape == EtapeAnnuaire.Application).Raison, Is.EqualTo("HTTP 400 Bad: x"));
        Assert.That(etat.Faite(EtapeAnnuaire.Application).Raison, Is.Null);
    }

    [Test]
    public void Plan_WhenSecretLostFromVault_ShouldRedoSecretAndNotBeReady()
    {
        var plan = RegleAnnuaire.Plan(_ToutFait, false, false, secretAuCoffre: false);

        Assert.That(RegleAnnuaire.Prochaine(plan), Is.EqualTo(EtapeAnnuaire.ConnexionLocataire));
        Assert.That(Statut(plan, EtapeAnnuaire.Secret), Is.EqualTo(StatutEtape.AFaire));
        Assert.That(RegleAnnuaire.Pret(plan), Is.False);
        Assert.That(RegleAnnuaire.Pret(RegleAnnuaire.Plan(_ToutFait, false, false, true)), Is.True);
    }

    [Test]
    public void Manquants_WhenSettingsEmptyOrValid_ShouldNameOnlyBadKeys()
    {
        Assert.That(RegleAnnuaire.Manquants(new ReglagesAnnuaire("", "", "", "Europe", "", "", 180, "")), Has.Count.EqualTo(6));
        Assert.That(RegleAnnuaire.Manquants(_Reglages), Is.Empty);
        Assert.That(RegleAnnuaire.Manquants(_Reglages with { Nom = "Wilco-Clients" }), Is.EqualTo(new[] { "securite.portail.annuaire.nom" }));
    }

    [Test]
    public void CorpsApplication_WhenBuilt_ShouldUseEnglishCallbacksSingleTenantNoImplicitToken()
    {
        var corps = RegleAnnuaire.CorpsApplication("portail.example.com").ToJsonString();

        Assert.That(corps, Does.Contain("https://portail.example.com/signin-oidc").And.Contain("https://portail.example.com/signout-callback-oidc")
            .And.Contain("\"signInAudience\":\"AzureADMyOrg\"").And.Contain("\"enableAccessTokenIssuance\":false"));
        Assert.That(RegleAnnuaire.CorpsApplication("portail.example.com", ["https://labo.example.com/signin-oidc"])["web"]!["redirectUris"]!.AsArray()
                .Select(a => a!.GetValue<string>()),
            Is.EqualTo(new[] { "https://labo.example.com/signin-oidc", "https://portail.example.com/signin-oidc", "https://portail.example.com/signout-callback-oidc" }),
            "adresses déjà inscrites gardées, jamais retirées");
        Assert.That(RegleAnnuaire.CorpsGroupes().ToJsonString(), Does.Contain("SecurityGroup"));
        Assert.That(RegleAnnuaire.UrlLocataire(_Reglages), Does.Contain("/ciamDirectories/contoso?api-version=" + RegleAnnuaire.VersionApiCiam));
        Assert.That(RegleAnnuaire.Autorite("contoso", "t1"), Is.EqualTo("https://contoso.ciamlogin.com/t1/v2.0"));
    }

    [Test]
    public void LireAcces_WhenMixedLines_ShouldKeepOnlyWellFormedOnes()
    {
        var acces = RegleAnnuaire.LireAcces($"{Groupe}=alpha:exploitation ; {Groupe}=beta:Consultation:infogerant\nnot-a-guid=alpha:exploitation;{Groupe}=gamma:admin");

        Assert.That(acces, Is.EqualTo(new[]
        {
            new AccesAnnuaire(Groupe, "alpha", RolePortail.Exploitation), new AccesAnnuaire(Groupe, "beta", RolePortail.Consultation, "infogerant"),
        }));
    }

    [Test]
    public void Controller_WhenInspected_ShouldUseNamedRoleSetStrictLimitAndRefuseApiTokens()
    {
        var type = typeof(PortailAnnuaireController);
        var actions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        Assert.Multiple(() =>
        {
            Assert.That(type.GetCustomAttribute<AuthorizeAttribute>()?.Roles, Is.EqualTo(UserRoles.ManageSettings));
            Assert.That(type.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo("strict"));
            Assert.That(actions, Has.Length.EqualTo(5));
            Assert.That(actions.All(a => a.GetCustomAttribute<NotByTokenAttribute>() is not null), Is.True);
        });
    }

    [Test]
    public async Task Run_WhenOperatorNotArmed_ShouldRefuseWithoutTouchingAzure()
    {
        var annuaire = Substitute.For<IClientDirectoryProvisioner>();
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" }]);
        var arming = Substitute.For<IArmingService>();
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(AppUser.System);
        var controleur = new PortailAnnuaireController(annuaire, datacenters, arming, Substitute.For<IAuditService>(), users);

        await Assert.ThrowsAsync<ApiException>(() => controleur.RunAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ApiException>(() => controleur.RotateSecretAsync(CancellationToken.None));
        Assert.That(annuaire.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public void State_WhenSerialized_ShouldNeverCarryTheSecret()
    {
        var proprietes = typeof(ClientDirectoryStateDto).GetProperties().Select(p => p.Name).Where(n => n.Contains("Secret", StringComparison.OrdinalIgnoreCase));
        var config = new ConfigAnnuaire("https://contoso.ciamlogin.com/t/v2.0", "33333333-3333-3333-3333-333333333333", "S3cr3t-valeur", []);

        Assert.That(proprietes, Is.EquivalentTo(new[] { nameof(ClientDirectoryStateDto.HasClientSecret), nameof(ClientDirectoryStateDto.SecretExpiresAt), nameof(ClientDirectoryStateDto.OldSecretRemovalAt) }));
        Assert.That(JsonSerializer.Serialize(new ClientDirectoryStateDto { HasClientSecret = true }), Does.Not.Contain("S3cr3t"));
        Assert.That(config.ToString(), Does.Not.Contain("S3cr3t"));
    }

    [Test]
    public void Push_WhenDirectoryConfigChanges_ShouldResendAndCarryItToThePortal()
    {
        var filtre = new FiltrePoussee();
        var config = new ConfigAnnuaire("https://contoso.ciamlogin.com/22222222-2222-2222-2222-222222222222/v2.0", "33333333-3333-3333-3333-333333333333",
            "secret", [new AccesAnnuaire(Groupe, "alpha", RolePortail.Exploitation)]);
        var sans = new PousseeVues(RegleSync.Version, DateTimeOffset.UnixEpoch, []);

        filtre.Choisir(sans);
        var avec = filtre.Choisir(sans with { Annuaire = config });
        var relu = SerialisationSync.Lire(SerialisationSync.Ecrire(avec)) as PousseeVues;

        Assert.That(avec, Is.TypeOf<PousseeVues>());
        Assert.That(relu?.Annuaire?.ClientId, Is.EqualTo(config.ClientId));
        Assert.That(relu?.Annuaire?.Acces.Single().Role, Is.EqualTo(RolePortail.Exploitation));
        Assert.That(relu?.Annuaire?.EstBienFormee(), Is.True);
    }

    [Test]
    public async Task AssurerGroupe_WhenGroupExistsOrMissing_ShouldCreateItOnlyOnceInARealRegion()
    {
        var appels = new List<(HttpMethod Methode, string Url, string? Corps)>();
        var existe = false;
        Task<(int, System.Text.Json.Nodes.JsonNode?)> Faux(HttpMethod m, string url, System.Text.Json.Nodes.JsonObject? corps)
        {
            appels.Add((m, url, corps?.ToJsonString()));
            if (m == HttpMethod.Put)
                existe = true;
            return Task.FromResult<(int, System.Text.Json.Nodes.JsonNode?)>((m == HttpMethod.Get && !existe ? 404 : 200, null));
        }

        var cree = await RegleAnnuaire.AssurerGroupeAsync(_Reglages, Faux);
        var recree = await RegleAnnuaire.AssurerGroupeAsync(_Reglages, Faux);

        Assert.Multiple(() =>
        {
            Assert.That((cree, recree), Is.EqualTo((true, false)));
            Assert.That(appels.Count(a => a.Methode == HttpMethod.Put), Is.EqualTo(1));
            Assert.That(appels[1].Url, Does.Contain("/subscriptions/11111111-1111-1111-1111-111111111111/resourcegroups/rg-wilco?api-version="));
            Assert.That(appels[1].Corps, Is.EqualTo("{\"location\":\"westeurope\"}"));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => RegleAnnuaire.AssurerGroupeAsync(_Reglages,
            (_, _, _) => Task.FromResult<(int, System.Text.Json.Nodes.JsonNode?)>((403, null))));
    }

    [Test]
    public void LireAbonnements_WhenArmListsSeveral_ShouldKeepActiveOnesSortedByName()
    {
        var corps = System.Text.Json.Nodes.JsonNode.Parse("""
            {"value":[{"subscriptionId":"s2","displayName":"wilco Prod","state":"Enabled"},
                      {"subscriptionId":"s3","displayName":"Ancien","state":"Disabled"},
                      {"subscriptionId":"s1","displayName":"Labo","state":"Warned"}]}
            """);

        Assert.That(RegleAnnuaire.LireAbonnements(corps).Select(a => (a.Id, a.Name)), Is.EqualTo(new[] { ("s1", "Labo"), ("s2", "wilco Prod") }));
    }

    [Test]
    public void Renouvellement_WhenNameTakenOrOldSecretKept_ShouldFlagAndWaitItsHour()
    {
        var maintenant = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        var etat = new EtatAnnuaire { AncienneCle = "k1", AncienRetrait = maintenant.AddHours(24) };
        var pris = new EtatAnnuaire().Echec(EtapeAnnuaire.Locataire, "pris", nomPris: true);

        Assert.Multiple(() =>
        {
            Assert.That(RegleAnnuaire.EstNomPris(409, null) && RegleAnnuaire.EstNomPris(400, "DomainNameNotAvailable") && !RegleAnnuaire.EstNomPris(400, "InvalidRequest"));
            Assert.That(RegleAnnuaire.AncienARetirer(etat, maintenant), Is.False);
            Assert.That(RegleAnnuaire.AncienARetirer(etat, maintenant.AddHours(24)), Is.True);
            Assert.That((pris.NomPris, pris.Faite(EtapeAnnuaire.Locataire).NomPris), Is.EqualTo((true, false)));
        });
    }

    [Test]
    public void ClientDirectoryRules_WhenStepsMoveOrNameTaken_ShouldGroupRowsPickViewAndProposeValidNames()
    {
        ClientDirectoryStepDto Step(string step, string status, string? reason = null, bool rights = false) => new() { Step = step, Status = status, Reason = reason, Rights = rights };
        var running = new ClientDirectoryStateDto
        {
            SignedIn = true, TenantId = "t",
            Steps = [Step("Connexion", "Faite"), Step("Locataire", "Faite"), Step("ConnexionLocataire", "Faite"), Step("Courriel", "Faite"), Step("Application", "Faite"), Step("Groupes", "Erreur", "délai dépassé"), Step("Principal", "AFaire"), Step("Secret", "AFaire"), Step("Parcours", "AFaire")],
        };
        var rows = ClientDirectoryRules.Rows(running, running: true);
        var taken = new ClientDirectoryStateDto { NameTaken = true, Steps = [Step("Locataire", "Erreur", "pris")] };

        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => r.Status), Is.EqualTo(new[] { "Faite", "EnCours", "AFaire", "Erreur", "AFaire", "AFaire" }));
            Assert.That(rows[3].Reason, Is.EqualTo("délai dépassé"));
            Assert.That(ClientDirectoryRules.View(running, started: false), Is.EqualTo(ClientDirectoryView.Steps));
            Assert.That(ClientDirectoryRules.View(taken, started: true), Is.EqualTo(ClientDirectoryView.Form));
            Assert.That(ClientDirectoryRules.View(new ClientDirectoryStateDto { Steps = [Step("Connexion", "AFaire")] }, started: false), Is.EqualTo(ClientDirectoryView.Form));
            Assert.That(ClientDirectoryRules.NeedsSignIn(running with { SignedInTenant = false }), Is.True);
            Assert.That(ClientDirectoryRules.Suggestions("clientswilco", "FR"), Is.EqualTo(new[] { "clientswilcofr", "portailclientswilco", "clientswilco2" }));
            Assert.That(ClientDirectoryRules.Suggestions("abcdefghijklmnopqrstuvwxyz", "BE").All(ClientDirectoryRules.NameValid));
            Assert.That(ClientDirectoryRules.HostOf(" https://Portail.example.com/ "), Is.EqualTo("portail.example.com"));
            Assert.That(ClientDirectoryRules.ConsentRefused("HTTP 400 access_denied: user declined"), Is.True);
        });
    }
}
