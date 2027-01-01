using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Services;

/// <summary>The team's "Connect to Entra ID": plan of the steps, redirect addresses, service with a fake Microsoft, controller.</summary>
[TestFixture]
public sealed class ConnexionEntraTests
{
    private const string Url = "https://wilco.example.com";

    [Test]
    public void Plan_WhenNothingDoneAndNoToken_ShouldAskSignInFirst()
    {
        var plan = RegleConnexionEntra.Plan(new EtatConnexionEntra(), jeton: false, secretAuFournisseur: false);

        Assert.That(RegleConnexionEntra.Prochaine(plan), Is.EqualTo(EtapeConnexionEntra.Connexion));
    }

    [Test]
    public void Plan_WhenSecretDoneButMissingFromProvider_ShouldRedoSecretAndNeedSignIn()
    {
        var etat = Faites(EtapeConnexionEntra.Locataire, EtapeConnexionEntra.Application, EtapeConnexionEntra.Principal, EtapeConnexionEntra.Consentement,
            EtapeConnexionEntra.Secret, EtapeConnexionEntra.Test);

        var perdu = RegleConnexionEntra.Plan(etat, jeton: false, secretAuFournisseur: false);
        var garde = RegleConnexionEntra.Plan(etat, jeton: false, secretAuFournisseur: true);

        Assert.Multiple(() =>
        {
            Assert.That(perdu.Single(e => e.Etape == EtapeConnexionEntra.Secret).Statut, Is.EqualTo(StatutEtape.AFaire));
            Assert.That(RegleConnexionEntra.Prochaine(perdu), Is.EqualTo(EtapeConnexionEntra.Connexion), "le secret se refait chez Microsoft : connexion d'abord");
            Assert.That(RegleConnexionEntra.Pret(garde), Is.True, "tout fait : aucune connexion demandée");
        });
    }

    [Test]
    public void Plan_WhenOnlyTestLeft_ShouldRunTestWithoutSignIn()
    {
        var etat = Faites(EtapeConnexionEntra.Locataire, EtapeConnexionEntra.Application, EtapeConnexionEntra.Principal, EtapeConnexionEntra.Consentement,
            EtapeConnexionEntra.Secret).Echec(EtapeConnexionEntra.Test, "invalid_client");

        var plan = RegleConnexionEntra.Plan(etat, jeton: false, secretAuFournisseur: true);

        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.Prochaine(plan), Is.EqualTo(EtapeConnexionEntra.Test));
            Assert.That(plan.Single(e => e.Etape == EtapeConnexionEntra.Test).Raison, Is.EqualTo("invalid_client"));
        });
    }

    [TestCase(null, ProblemeAdresse.Absente)]
    [TestCase("pas une adresse", ProblemeAdresse.Absente)]
    [TestCase("http://wilco.lan", ProblemeAdresse.HttpsRequis)]
    public void Probleme_WhenAddressUnusable_ShouldSaySo(string? adresse, ProblemeAdresse attendu) =>
        Assert.That(RegleConnexionEntra.Probleme(adresse), Is.EqualTo(attendu));

    [Test]
    public void AdressesRetour_WhenHttpsOrLocalhost_ShouldGiveEnglishCallbacks()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.AdressesRetour(Url + "/"),
                Is.EqualTo(new[] { Url + SignInRules.ReturnPath, Url + "/signin-oidc", Url + "/signout-callback-oidc" }));
            Assert.That(RegleConnexionEntra.Probleme("http://localhost:5000"), Is.Null, "localhost passe (développement)");
            Assert.That(SignInRules.ReturnPath, Is.EqualTo("/signin/callback"), "règle : adresse de retour en anglais");
            var inscrites = RegleConnexionEntra.AdressesInscrites(JsonNode.Parse($$$"""{"web":{"redirectUris":["{{{Url}}}/connexion/retour","{{{Url}}}/signin-oidc"]}}"""));
            Assert.That(RegleConnexionEntra.AdressesRetour(Url, inscrites), Does.Contain(Url + SignInRules.LegacyReturnPath).And.Contain(Url + SignInRules.ReturnPath),
                "ancienne adresse déjà inscrite : gardée une version (retour servi)");
            Assert.That(RegleConnexionEntra.AdressesRetour(Url, []), Does.Not.Contain(Url + SignInRules.LegacyReturnPath), "jamais ajoutée");
        });
    }

    [Test]
    public void RolesManquants_WhenOneAlreadyGranted_ShouldReturnOnlyTheOther()
    {
        var graphe = JsonNode.Parse("""{"id":"g","appRoles":[{"id":"r1","value":"User.Read.All"},{"id":"r2","value":"GroupMember.Read.All"},{"id":"r3","value":"Mail.Send"}]}""");
        var voulus = RegleConnexionEntra.RolesGraph(graphe, SignInRules.GraphPermissions);
        var attributions = JsonNode.Parse("""{"value":[{"resourceId":"g","appRoleId":"r1"},{"resourceId":"autre","appRoleId":"r2"}]}""");

        Assert.Multiple(() =>
        {
            Assert.That(voulus, Is.EqualTo(new[] { "r1", "r2" }));
            Assert.That(RegleConnexionEntra.RolesManquants(voulus, attributions, "g"), Is.EqualTo(new[] { "r2" }));
        });
    }

    [Test]
    public async Task RunAsync_WhenSignedInAndAppAlreadyTagged_ShouldReuseItGrantMissingRoleStoreSecretAndTest()
    {
        var microsoft = new FauxMicrosoft();
        var (service, methods, signIn, temps) = Service(microsoft);

        var avant = await service.StartSignInAsync(CancellationToken.None);
        // The operator enters the code; the next attempt waits for the interval asked by Microsoft.
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        var etat = await service.RunAsync(AppUser.System, false, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(avant.SignIn?.UserCode, Is.EqualTo("ABCD"));
            Assert.That(etat.Ready, Is.True, string.Join(", ", etat.Steps.Select(s => $"{s.Step} {s.Status} {s.Reason}")));
            Assert.That(microsoft.Appels.Any(a => a.StartsWith("POST https://graph.microsoft.com/v1.0/applications ", StringComparison.Ordinal)), Is.False,
                "application étiquetée retrouvée : rien de créé deux fois");
            Assert.That(microsoft.Appels.Count(a => a.Contains("/appRoleAssignments ", StringComparison.Ordinal) && a.StartsWith("POST", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(microsoft.Appels.Single(a => a.Contains("/appRoleAssignments ", StringComparison.Ordinal) && a.StartsWith("POST", StringComparison.Ordinal)), Does.Contain("r-grp"));
            Assert.That(microsoft.Appels.Single(a => a.StartsWith("PATCH", StringComparison.Ordinal)), Does.Contain(Url + "/signin-oidc").And.Contain(Url + SignInRules.ReturnPath));
            Assert.That(JsonSerializer.Serialize(etat), Does.Not.Contain("s3cr3t").And.Not.Contain("jeton-graph"), "ni secret ni jeton hors de l'API");
            Assert.That(etat.Tenant, Is.EqualTo("contoso.onmicrosoft.com"));
        });
        await methods.Received(1).AddProviderAsync(Arg.Is<SignInProviderRequest>(r => r.Secret == "s3cr3t" && r.ClientId == "app1" && r.Tenant == "contoso.onmicrosoft.com"
                                                                                    && r.Kind == SignInProviderKind.Entra
                                                                                    && r.EnglishReturnPath == true), AppUser.System, Arg.Any<CancellationToken>());
        await signIn.Received(1).TestProviderAsync(Arg.Is<SignInProviderTestRequest>(t => t.ProviderId == "p1" && t.Provider.Secret == null), AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenNotSignedIn_ShouldCallNothingAtMicrosoft()
    {
        var microsoft = new FauxMicrosoft();
        var (service, methods, _, _) = Service(microsoft);

        var etat = await service.RunAsync(AppUser.System, false, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(etat.Steps[0], Is.EqualTo(new ClientDirectoryStepDto { Step = "Connexion", Status = "AFaire" }));
            Assert.That(microsoft.Appels, Is.Empty);
        });
        await methods.DidNotReceiveWithAnyArgs().AddProviderAsync(default!, default!, default);
    }

    [Test]
    public async Task RunAsync_WhenPublicUrlIsHttp_ShouldRefuseBeforeMicrosoft()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, _, _) = Service(microsoft, "http://wilco.lan");

        var ex = await Assert.ThrowsAsync<ApiException>(() => service.RunAsync(AppUser.System, false, null, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("HTTPS"));
            Assert.That(microsoft.Appels, Is.Empty);
        });
    }

    [Test]
    public async Task Run_WhenOperatorNotArmed_ShouldRefuseAuditAndNotTouchMicrosoft()
    {
        var entra = Substitute.For<IEntraAppProvisioner>();
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" }]);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(AppUser.System);
        var audit = Substitute.For<IAuditService>();
        var controleur = new ConnexionEntraController(entra, Substitute.For<IEntraAppDisconnect>(), datacenters, Substitute.For<IArmingService>(), audit, users);

        await Assert.ThrowsAsync<ApiException>(() => controleur.RunAsync(false, null, null, CancellationToken.None));
        await Assert.ThrowsAsync<ApiException>(() => controleur.SignInAsync(CancellationToken.None));

        Assert.That(entra.ReceivedCalls(), Is.Empty);
        await audit.Received(2).LogAsync(AppUser.System, AuditActions.Create, AuditEntityTypes.Integration, "connexion-entra",
            Arg.Is<AuditContext>(c => c.Success == false));
    }

    [TestCase(false, "déconnecté", "disconnected")]
    [TestCase(true, "déconnecté ; 2 compte(s) Entra retiré(s), 1 en attente d'un autre admin", "disconnected; 2 Entra account(s) removed, 1 waiting for another admin")]
    public async Task Disconnect_WhenDone_ShouldAuditADetailReadableInBothLanguages(bool people, string french, string english)
    {
        var disconnect = Substitute.For<IEntraAppDisconnect>();
        disconnect.DisconnectAsync(AppUser.System, people, Arg.Any<CancellationToken>()).Returns(new EntraAppDisconnectDto { Removed = 2, Pending = 1 });
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" }]);
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(AppUser.System.Id, Arg.Any<DatacenterRecord>()).Returns(true);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(AppUser.System);
        var audit = Substitute.For<IAuditService>();
        var controleur = new ConnexionEntraController(Substitute.For<IEntraAppProvisioner>(), disconnect, datacenters, arming, audit, users);

        await controleur.DisconnectAsync(people, CancellationToken.None);

        await audit.Received(1).LogAsync(AppUser.System, AuditActions.SignInMethod, AuditEntityTypes.Integration, "connexion-entra",
            Arg.Is<AuditContext>(c => c.Success && c.CurrentDetail!.Render(Languages.French) == french && c.CurrentDetail!.Render(Languages.English) == english));
    }

    [TestCase("https://wilco.example.com/signin/callback", "https://wilco.example.com", null, "https://wilco.example.com/signin/callback")]
    [TestCase("http://wilco.example.com/signin/callback", "https://wilco.example.com/", null, "https://wilco.example.com/signin/callback")]
    [TestCase("https://198.51.100.2:8082/signin/callback", "https://labo.example.com", "https://labo.example.com", null)]
    [TestCase("https://198.51.100.2:8082/x/signin/callback", null, null, "https://198.51.100.2:8082/x/signin/callback")]
    [TestCase("https://wilco.example.com/x/signin/callback", "https://wilco.example.com", null, "https://wilco.example.com/x/signin/callback")]
    public void RetourEnvoye_WhenPublicAddressSetOrNot_ShouldSendTheRegisteredAddress(string demande, string? publique, string? relancer, string? adresse) =>
        Assert.That(RegleConnexionEntra.RetourEnvoye(demande, publique), Is.EqualTo((relancer, adresse)));

    [Test]
    public void RetourEnvoye_WhenAlreadyRestartedOnOtherHost_ShouldNotLoop() =>
        Assert.That(RegleConnexionEntra.RetourEnvoye("https://198.51.100.2:8082/signin/callback", "https://labo.example.com", dejaRenvoye: true),
            Is.EqualTo(((string?)null, (string?)"https://labo.example.com/signin/callback")));

    [Test]
    public void Plan_WhenAllDoneAndRelaunched_ShouldRedoApplicationThenTest()
    {
        // "Retry": the application and the trial have to be redone (EntraAppProvisioner removes them from the steps done).
        var etat = Faites(EtapeConnexionEntra.Locataire, EtapeConnexionEntra.Principal, EtapeConnexionEntra.Consentement, EtapeConnexionEntra.Secret);

        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.Prochaine(RegleConnexionEntra.Plan(etat, jeton: false, secretAuFournisseur: true)), Is.EqualTo(EtapeConnexionEntra.Connexion),
                "jeton absent : connexion d'abord");
            Assert.That(RegleConnexionEntra.Prochaine(RegleConnexionEntra.Plan(etat, jeton: true, secretAuFournisseur: true)), Is.EqualTo(EtapeConnexionEntra.Application));
            Assert.That(RegleConnexionEntra.Plan(etat.Faite(EtapeConnexionEntra.Application), jeton: true, secretAuFournisseur: true)
                .Where(e => e.Statut != StatutEtape.Faite).Select(e => e.Etape), Is.EqualTo(new[] { EtapeConnexionEntra.Test }));
        });
    }

    [Test]
    public async Task RunAsync_WhenAllDoneAndRelaunched_ShouldPatchAddressesAndNameAgainThenTest()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, signIn, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        var avant = microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal));

        var rien = await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        var relance = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(rien.Ready, Is.True);
            Assert.That(microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal)), Is.EqualTo(avant + 1), "seul « Relancer » réapplique");
            Assert.That(microsoft.Appels.Last(a => a.StartsWith("PATCH", StringComparison.Ordinal)), Does.Contain("\"displayName\":\"" + RegleConnexionEntra.NomApplication(null) + "\""));
            Assert.That(relance.ExpectedName, Is.EqualTo(RegleConnexionEntra.NomApplication(null)));
            Assert.That(relance.Ready, Is.True, string.Join(", ", relance.Steps.Select(s => $"{s.Step} {s.Status} {s.Reason}")));
            Assert.That(relance.MissingRedirectUris, Is.Empty);
        });
        await signIn.Received(2).TestProviderAsync(Arg.Any<SignInProviderTestRequest>(), AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenMicrosoftRefusesTheReplacement_ShouldNotSayTheOtherInstallationIsRemoved()
    {
        var microsoft = new FauxMicrosoft();
        var service = await ConnecteAsync(microsoft);
        microsoft.Inscrites = ["https://labo.example.com/signin/callback", Url + "/signin/callback"];
        await service.RunAsync(AppUser.System, true, null, CancellationToken.None);
        microsoft.EcritureRefusee = true;

        var etat = await service.RunAsync(AppUser.System, true, new ChoixPartageEntra(ReponsePartageEntra.Remplacer, "https://labo.example.com"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(etat.Ready, Is.False);
            Assert.That(etat.RemovedInstallations, Is.Empty);
        });
    }

    [Test]
    public async Task RunAsync_WhenTheMessageOfMicrosoftIsLong_ShouldKeepAShortReason()
    {
        var microsoft = new FauxMicrosoft();
        var service = await ConnecteAsync(microsoft);
        (microsoft.LectureEnEchec, microsoft.Panne) = (true, new string('x', 5000));

        var etat = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);

        Assert.That(etat.Steps.Single(s => s.Reason is not null).Reason, Has.Length.LessThan(400).And.Contain("ServiceUnavailable: xxx"));
    }

    [Test]
    public async Task RunAsync_WhenTheListOfApplicationsIsNotOne_ShouldNotCreateAnother()
    {
        var microsoft = new FauxMicrosoft { ListeSansValeur = true };
        var service = await ConnecteAsync(microsoft);

        var etat = await service.StateAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(etat.Ready, Is.False);
            Assert.That(microsoft.EtiquettesCreees, Is.Null, "no application created");
        });
    }

    [Test]
    public void Reading_WhenMicrosoftAnswersOtherTypes_ShouldReadNothingInsteadOfFailing()
    {
        var odd = JsonNode.Parse("""{"value":[{"id":5,"verifiedDomains":[{"isInitial":"yes","name":3}]}],"appRoles":[{"id":1,"value":2}]}""");

        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.Locataire(odd), Is.EqualTo(((string?)null, (string?)null)));
            Assert.That(RegleConnexionEntra.RolesGraph(odd, SignInRules.GraphPermissions), Is.Empty);
            Assert.That(RegleConnexionEntra.RolesManquants(["r1"], JsonNode.Parse("""{"value":[{"resourceId":1,"appRoleId":2}]}"""), "g"), Is.EqualTo(new[] { "r1" }));
        });
    }

    [Test]
    public async Task StateAsync_WhenTheStateChangesWhileItIsRead_ShouldNotWriteTheOldOneBack()
    {
        var store = new EtatEnMemoire();
        var microsoft = new FauxMicrosoft();
        var (service, _, _, temps) = Service(microsoft, store: store);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddMinutes(1);
        store.ApresLecture = etat => etat with { Domaine = "nouveau.example.com" };

        await service.StateAsync(CancellationToken.None);

        Assert.That((await store.ReadAsync(CancellationToken.None)).Domaine, Is.EqualTo("nouveau.example.com"));
    }

    [Test]
    public async Task StateAsync_WhenTheCodeWasReplacedMeanwhile_ShouldNotTakeItsToken()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        // The operator asks for another code while the answer for the first one is on its way.
        microsoft.AvantJeton = () => service.StartSignInAsync(CancellationToken.None);

        var etat = await service.StateAsync(CancellationToken.None);

        Assert.That((etat.SignedIn, etat.SignIn is not null), Is.EqualTo((false, true)));
    }

    /// <summary>Service signed in to the fake Microsoft, its steps run once.</summary>
    private static async Task<EntraAppProvisioner> ConnecteAsync(FauxMicrosoft microsoft)
    {
        var (service, _, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        return service;
    }

    [Test]
    public void AdressesFusionnees_WhenOthersRegistered_ShouldKeepThemAndAddOnlyTheMissing()
    {
        // Two instances share the application (same tenant, same tag): one never removes the addresses of the other.
        string[] inscrites = ["https://labo.example.com/signin/callback", "https://wilco.example.com/SIGNIN-OIDC", "https://a-la-main.example.com/x"];
        var attendues = RegleConnexionEntra.AdressesRetour(Url);

        var fusion = RegleConnexionEntra.AdressesFusionnees(inscrites, attendues);

        Assert.Multiple(() =>
        {
            Assert.That(fusion.Take(3), Is.EqualTo(inscrites), "inscrites gardées, dans leur ordre");
            Assert.That(fusion.Skip(3), Is.EqualTo(new[] { Url + "/signin/callback", Url + "/signout-callback-oidc" }), "seules les manquantes ajoutées (casse ignorée)");
            Assert.That(RegleConnexionEntra.AdressesFusionnees(fusion, attendues), Is.EqualTo(fusion), "idempotent");
            Assert.That(RegleConnexionEntra.AdressesFusionnees(null, attendues), Is.EqualTo(attendues), "application neuve");
            Assert.That(RegleConnexionEntra.AdressesFusionnees(inscrites, []), Is.EqualTo(inscrites), "sans adresse publique : rien retiré");
        });
    }

    [Test]
    public async Task RunAsync_WhenRelaunchedOnAppSharedWithAnotherInstance_ShouldAskFirstThenKeepItsAddressesOnShare()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        microsoft.Inscrites = ["https://labo.example.com/signin/callback", "https://labo.example.com/signin-oidc", Url + "/signin/callback"];
        var patchs = microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal));

        var question = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);
        var ecritsAvantReponse = microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal)) - patchs;
        var partage = await service.RunAsync(AppUser.System, true, new ChoixPartageEntra(ReponsePartageEntra.Partager), CancellationToken.None);
        var ensuite = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(question.SharedWith, Is.EqualTo(new[] { "https://labo.example.com" }), "la question nomme l'autre installation");
            Assert.That(ecritsAvantReponse, Is.Zero, "rien d'écrit chez Microsoft avant la réponse");
            Assert.That(question.Ready, Is.False);
            Assert.That(microsoft.Inscrites, Is.EqualTo(new[]
            {
                "https://labo.example.com/signin/callback", "https://labo.example.com/signin-oidc", Url + "/signin/callback", Url + "/signin-oidc",
                Url + "/signout-callback-oidc",
            }), "Partager : adresses de l'autre installation gardées, les nôtres ajoutées une fois");
            Assert.That(partage.SharedWith, Is.Empty);
            Assert.That(partage.MissingRedirectUris, Is.Empty);
            Assert.That(partage.Ready, Is.True);
            Assert.That(ensuite.SharedWith, Is.Empty, "partage accepté : plus de question pour cette installation");
            Assert.That(ensuite.OtherInstallations, Is.EqualTo(new[] { "https://labo.example.com" }), "la Santé le voit toujours");
        });
    }

    [Test]
    public async Task RunAsync_WhenReplaceAnswered_ShouldRemoveOnlyTheOtherInstallationAddressesAfterRetyping()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        microsoft.Inscrites = ["https://labo.example.com/signin/callback", "https://outil.example.com/auth", Url + "/signin/callback"];
        await service.RunAsync(AppUser.System, true, null, CancellationToken.None);
        var patchs = microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal));

        ApiException? refus = null;
        try
        {
            await service.RunAsync(AppUser.System, true, new ChoixPartageEntra(ReponsePartageEntra.Remplacer, "https://autre.example.com"), CancellationToken.None);
        }
        catch (ApiException ex)
        {
            refus = ex;
        }

        var refusSansEcriture = microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal)) == patchs;
        var remplace = await service.RunAsync(AppUser.System, true, new ChoixPartageEntra(ReponsePartageEntra.Remplacer, "HTTPS://labo.example.com/"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus, Is.Not.Null, "adresse mal ressaisie : refusé");
            Assert.That(refusSansEcriture, Is.True);
            Assert.That(microsoft.Inscrites, Is.EqualTo(new[] { "https://outil.example.com/auth", Url + "/signin/callback", Url + "/signin-oidc", Url + "/signout-callback-oidc" }),
                "celles de l'autre installation retirées, l'adresse ajoutée à la main gardée");
            Assert.That(remplace.RemovedInstallations, Is.EqualTo(new[] { "https://labo.example.com" }));
            Assert.That(remplace.Ready, Is.True);
        });
    }

    [Test]
    public async Task RunAsync_WhenTagSetOnInstallationUsingTheCommonApp_ShouldCreateItsOwnAndNeverTouchTheCommonOne()
    {
        var microsoft = new FauxMicrosoft();
        var (service, methods, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        microsoft.Inscrites = ["https://prod.example.com/signin/callback", Url + "/signin/callback"];
        var appelsAvant = microsoft.Appels.Count;

        var etiquetee = await service.SetTagAsync(" Lab ", CancellationToken.None);
        var relance = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);
        var apres = microsoft.Appels.Skip(appelsAvant).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(etiquetee.InstallationTag, Is.EqualTo("lab"));
            Assert.That(etiquetee.Ready, Is.False, "l'application est à refaire");
            Assert.That(microsoft.EtiquettesCreees, Is.EqualTo(new[] { "WilcoTeamSignIn-lab" }), "application créée avec l'étiquette de l'installation");
            Assert.That(apres.Where(a => a.Contains("/applications/obj1", StringComparison.Ordinal)).All(a => a.StartsWith("GET", StringComparison.Ordinal)), Is.True,
                "l'application commune est lue, jamais écrite (ni adresse, ni nom, ni secret)");
            Assert.That(apres.Any(a => a.Contains("$filter=tags", StringComparison.Ordinal) && a.Contains("eq 'WilcoTeamSignIn-lab')", StringComparison.Ordinal)), Is.True,
                "recherche par l'étiquette exacte");
            Assert.That(microsoft.Inscrites, Is.EqualTo(new[] { "https://prod.example.com/signin/callback", Url + "/signin/callback" }), "celles de l'autre gardées");
            Assert.That(microsoft.InscritesCreee, Is.EqualTo(new[] { Url + "/signin/callback", Url + "/signin-oidc", Url + "/signout-callback-oidc" }),
                "nouvelle application : nos adresses seules");
            Assert.That(relance.ClientId, Is.EqualTo("app2"));
            Assert.That(relance.NewApplication, Is.True, "le consentement admin se donne une fois");
            Assert.That(relance.Ready, Is.True, string.Join(", ", relance.Steps.Select(s => $"{s.Step} {s.Status} {s.Reason}")));
            Assert.That(apres.Any(a => a.Contains("/appRoleAssignments", StringComparison.Ordinal) && a.StartsWith("POST", StringComparison.Ordinal)), Is.True,
                "consentement donné à la nouvelle application");
        });
        await methods.Received(1).AddProviderAsync(Arg.Any<SignInProviderRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        await methods.Received(1).UpdateProviderAsync("p1", Arg.Is<SignInProviderRequest>(r => r.ClientId == "app2" && r.Secret == "s3cr3t"), Arg.Any<AppUser>(),
            Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenNoTagAndStoredAppCarriesTheCommonTag_ShouldKeepIt()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);

        var relance = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(relance.ClientId, Is.EqualTo("app1"), "prod sans étiquette : son application gardée");
            Assert.That(microsoft.EtiquettesCreees, Is.Null, "rien de créé");
            Assert.That(relance.NewApplication, Is.False);
        });
    }

    [TestCase("la b")]
    [TestCase("lab')")]
    [TestCase("a23456789012345678901")]
    public async Task SetTagAsync_WhenTagInvalid_ShouldRefuseAndKeepTheOld(string tag)
    {
        var (service, _, _, _) = Service(new FauxMicrosoft());
        ApiException? refus = null;
        try
        {
            await service.SetTagAsync(tag, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            refus = ex;
        }

        var etat = await service.StateAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(refus, Is.Not.Null);
            Assert.That(etat.InstallationTag, Is.Null);
        });
    }

    [Test]
    public async Task RunAsync_WhenAppCannotBeRead_ShouldNotRewriteItsAddresses()
    {
        var microsoft = new FauxMicrosoft();
        var (service, _, _, temps) = Service(microsoft);
        await service.StartSignInAsync(CancellationToken.None);
        temps.Maintenant = temps.Maintenant.AddSeconds(10);
        await service.RunAsync(AppUser.System, false, null, CancellationToken.None);
        var avant = microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal));
        microsoft.LectureEnEchec = true;

        var relance = await service.RunAsync(AppUser.System, true, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(microsoft.Appels.Count(a => a.StartsWith("PATCH", StringComparison.Ordinal)), Is.EqualTo(avant), "lecture refusée : rien écrit à l'aveugle");
            Assert.That(relance.Steps.Single(s => s.Step == nameof(EtapeConnexionEntra.Application)).Status, Is.EqualTo(nameof(StatutEtape.Erreur)));
        });
    }

    [Test]
    public void AdressesEnTrop_WhenAnUnknownAddressIsRegistered_ShouldFlagOnlyIt()
    {
        var attendues = RegleConnexionEntra.AdressesRetour(Url);

        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.AdressesEnTrop(attendues, null), Is.Empty, "jamais lues : rien à dire");
            Assert.That(RegleConnexionEntra.AdressesEnTrop(attendues, [.. attendues, "https://ancien.example/signin-oidc"]), Is.EqualTo(new[] { "https://ancien.example/signin-oidc" }));
            Assert.That(RegleConnexionEntra.AdressesEnTrop(attendues, attendues.Select(a => a.ToUpperInvariant()).ToList()), Is.Empty, "la casse ne compte pas");
        });
    }

    [Test]
    public void AdressesManquantes_WhenOneMissingOrNeverRead_ShouldListOnlyTheMissing()
    {
        var attendues = RegleConnexionEntra.AdressesRetour(Url);

        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.AdressesManquantes(attendues, null), Is.Empty, "jamais lues : rien à dire");
            Assert.That(RegleConnexionEntra.AdressesManquantes(attendues, [Url.ToUpperInvariant() + "/signin-oidc", Url + "/signout-callback-oidc"]),
                Is.EqualTo(new[] { Url + SignInRules.ReturnPath }));
            Assert.That(RegleConnexionEntra.NomAChanger("Ancien nom", "wilco: X"), Is.EqualTo("Ancien nom"));
            Assert.That(RegleConnexionEntra.NomAChanger("wilco: X", "wilco: X"), Is.Null);
            Assert.That(RegleConnexionEntra.NomAChanger(null, "wilco: X"), Is.Null);
        });
    }

    [TestCase("Authentification wilco", "wilco: Authentification wilco")]
    [TestCase("  Équipe  ", "wilco: Équipe")]
    public void NomApplication_WhenNameGivenAtConfiguration_ShouldPrefixItWithWilco(string configure, string attendu) =>
        Assert.That(RegleConnexionEntra.NomApplication(configure), Is.EqualTo(attendu));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("Microsoft")]
    public void NomApplication_WhenNoNameGiven_ShouldUseTheBrand(string? configure) =>
        Assert.That(RegleConnexionEntra.NomApplication(configure), Is.EqualTo("wilco: " + global::Entities.Localization.AppIdentity.Name));

    [TestCase(HttpStatusCode.Found, "https://wilco.example.com/signin/callback?error=login_required&state=probe", null, SondeRetour.Inscrite)]
    [TestCase(HttpStatusCode.OK, null, "<form method=\"POST\" name=\"hiddenform\" action=\"https://wilco.example.com/signin/callback\"><input name=\"error\"/>", SondeRetour.Inscrite)]
    [TestCase(HttpStatusCode.OK, null, "<html>AADSTS50011: The redirect URI 'https://wilco.example.com/signin/callback' does not match</html>", SondeRetour.NonInscrite)]
    [TestCase(HttpStatusCode.BadRequest, null, "<html>AADSTS700016: Application not found</html>", SondeRetour.Inconnue)]
    // Real response from Microsoft: address not registered and no session → error page kept at Microsoft
    // (AADSTS50058, without a return form); registered address → the same error comes back to the address through the form.
    [TestCase(HttpStatusCode.OK, null, "<script>$Config={\"strServiceExceptionMessage\":\"AADSTS50058: A silent sign-in request was sent but no user is signed in.\",\"iErrorCode\":50058}</script>", SondeRetour.NonInscrite)]
    [TestCase(HttpStatusCode.OK, null, "<form method=\"POST\" name=\"hiddenform\" action=\"https://wilco.example.com/signin/callback\"><input name=\"error_description\" value=\"AADSTS50058: A silent sign-in request was sent\"/>", SondeRetour.Inscrite)]
    [TestCase(HttpStatusCode.OK, null, "<form action=\"https://evil.example.com/signin/callback\">", SondeRetour.Inconnue)]
    public void LireSonde_WhenMicrosoftAnswers_ShouldTellIfTheAddressIsRegistered(HttpStatusCode statut, string? destination, string? page, SondeRetour attendu) =>
        Assert.That(RegleConnexionEntra.LireSonde(statut, destination, page, Url + SignInRules.ReturnPath), Is.EqualTo(attendu));

    [Test]
    public void AdresseSonde_WhenBuilt_ShouldAskNoSessionAndNoRedirect()
    {
        var adresse = RegleConnexionEntra.AdresseSonde("https://login.microsoftonline.com/t/oauth2/v2.0/authorize", "app1", Url + SignInRules.ReturnPath);

        Assert.That(adresse, Does.Contain("prompt=none").And.Contain("response_mode=form_post").And.Contain("client_id=app1")
            .And.Contain("redirect_uri=" + Uri.EscapeDataString(Url + SignInRules.ReturnPath)));
    }

    [Test]
    public void AttenteAvantNouvelEssai_WhenSecretNotYetKnown_ShouldRetryAtMostSixtySeconds()
    {
        var propagation = new SignInTestResultDto { Checks = [new SignInCheckDto("Secret", false, "secret refusé par Entra ID AADSTS7000215")] };
        var autre = new SignInTestResultDto { Checks = [new SignInCheckDto("Secret", false, "secret refusé par Entra ID AADSTS7000222")] };
        var total = TimeSpan.Zero;
        for (var essais = 1; RegleConnexionEntra.AttenteAvantNouvelEssai(essais, propagation) is { } attente; essais++)
            total += attente;

        Assert.Multiple(() =>
        {
            Assert.That(total, Is.EqualTo(TimeSpan.FromSeconds(60)));
            Assert.That(RegleConnexionEntra.AttenteAvantNouvelEssai(1, autre), Is.Null, "secret expiré : pas une propagation");
            Assert.That(RegleConnexionEntra.AttenteAvantNouvelEssai(1, new SignInTestResultDto { Ok = true }), Is.Null);
        });
    }

    [Test]
    public void ComptesARetirer_WhenPeopleFromSeveralSources_ShouldKeepOnlyThisProvider()
    {
        ExternalPersonDto[] personnes =
        [
            new() { Id = "e1", DisplayName = "Ana", Source = "p1" }, new() { Id = "e2", DisplayName = "Bob", Source = "p2" },
            new() { Id = "d1", DisplayName = "Cid", Source = SignInRules.DirectorySource }, new() { Id = "e3", DisplayName = "Dan", Source = "p1" },
        ];

        Assert.Multiple(() =>
        {
            Assert.That(RegleConnexionEntra.ComptesARetirer(personnes, "p1"), Is.EqualTo(new[] { "e1", "e3" }));
            Assert.That(RegleConnexionEntra.ComptesARetirer(personnes, null), Is.Empty);
            Assert.That(RegleConnexionEntra.PeutDeconnecter(0, 0), Is.False, "plus aucune entrée admin");
            Assert.That(RegleConnexionEntra.PeutDeconnecter(0, 1), Is.True);
        });
    }

    [Test]
    public async Task EntraSharedApp_WhenAppHoldsAnotherInstallationAddresses_ShouldWarnOnceWithTheTagLink()
    {
        var store = new EtatEnMemoire();
        await store.WriteAsync(new EtatConnexionEntra
        {
            ApplicationObjet = "obj1", AdressesAzure = ["https://prod.example.com/signin/callback", Url + "/signin/callback", "https://outil.example.com/auth"],
        }, CancellationToken.None);
        var dc1 = new DatacenterRecord { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var dc2 = dc1 with { Id = "dc2", Name = "Lyon" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc1, dc2]);
        var sante = new EntraSharedAppHealthContribution(store, PublicAddressFixture.FromEnvironment(Url), datacenters);
        var points = new List<(string Check, string? Detail, string? Target)>();
        HealthService.AddFinding add = (alert, _, _, _, detail, target, _, _) => points.Add((alert.Check, detail?.Invoke(), target));

        await sante.CheckDatacenterAsync(dc1, add, CancellationToken.None);
        await sante.CheckDatacenterAsync(dc2, add, CancellationToken.None);
        await store.WriteAsync(new EtatConnexionEntra { ApplicationObjet = "obj1", AdressesAzure = [Url + "/signin/callback"] }, CancellationToken.None);
        await sante.CheckDatacenterAsync(dc1, add, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(points, Has.Count.EqualTo(1), "un seul point, premier bloc, rien quand l'application est à nous seuls");
            Assert.That(points[0].Check, Is.EqualTo(HealthSolutionRules.EntraAppShared));
            Assert.That(points[0].Detail, Does.Contain("https://prod.example.com").And.Not.Contain("outil"));
            Assert.That(points[0].Target, Is.EqualTo(HealthSolutionRules.EntraTagLink));
            Assert.That(HealthSolutionRules.For(HealthSolutionRules.EntraAppShared)?.Label, Is.EqualTo("Régler"));
            Assert.That(HealthSolutionRules.GoTarget(HealthSolutionRules.EntraAppShared, points[0].Target, null, [])?.Url, Is.EqualTo(HealthSolutionRules.EntraTagLink));
        });
    }

    private static EtatConnexionEntra Faites(params EtapeConnexionEntra[] etapes) =>
        etapes.Aggregate(new EtatConnexionEntra { TenantId = "t", ApplicationId = "a", ApplicationObjet = "o" }, (e, x) => e.Faite(x));

    private static (EntraAppProvisioner Service, ISignInMethodStore Methods, ISignInService SignIn, Horloge Temps) Service(FauxMicrosoft microsoft, string url = Url,
        EtatEnMemoire? store = null)
    {
        var temps = new Horloge();
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(PortailSettings.DirectorySignInClient).Returns("04b07795-8ddb-461a-bbee-02f9e1bf7b46");
        settings.GetInteger(ConnexionSettings.EntraAppSecretDays).Returns(365);
        var fournisseurs = new List<SignInProviderDto>();
        var methods = Substitute.For<ISignInMethodStore>();
        methods.GetAsync(Arg.Any<CancellationToken>()).Returns(_ => new SignInMethodsDto { Providers = [.. fournisseurs] });
        methods.AddProviderAsync(Arg.Any<SignInProviderRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            var r = c.Arg<SignInProviderRequest>();
            var dto = new SignInProviderDto { Id = "p1", Kind = r.Kind, ButtonName = r.ButtonName, Tenant = r.Tenant, ClientId = r.ClientId, HasSecret = r.Secret is not null };
            fournisseurs.Add(dto);
            return dto;
        });
        methods.UpdateProviderAsync(Arg.Any<string>(), Arg.Any<SignInProviderRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            var r = c.Arg<SignInProviderRequest>();
            var index = fournisseurs.FindIndex(f => f.Id == c.Arg<string>());
            var dto = fournisseurs[index] with { ClientId = r.ClientId, Tenant = r.Tenant, HasSecret = r.Secret is not null || fournisseurs[index].HasSecret };
            fournisseurs[index] = dto;
            return dto;
        });
        var signIn = Substitute.For<ISignInService>();
        signIn.TestProviderAsync(Arg.Any<SignInProviderTestRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new SignInTestResultDto { Ok = true });
        var service = new EntraAppProvisioner(store ?? new EtatEnMemoire(), methods, signIn, settings, PublicAddressFixture.FromEnvironment(url), microsoft, temps,
            NullLogger<EntraAppProvisioner>.Instance);
        return (service, methods, signIn, temps);
    }

    private sealed class Horloge : TimeProvider
    {
        public DateTimeOffset Maintenant { get; set; } = new(2026, 11, 5, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Maintenant;
    }

    private sealed class EtatEnMemoire : IEntraAppStateStore
    {
        private EtatConnexionEntra _Etat = new();

        /// <summary>Change made by another step just after the next reading.</summary>
        public Func<EtatConnexionEntra, EtatConnexionEntra>? ApresLecture { get; set; }

        public Task<EtatConnexionEntra> ReadAsync(CancellationToken ct)
        {
            var lu = _Etat;
            if (ApresLecture is { } change)
                (_Etat, ApresLecture) = (change(_Etat), null);
            return Task.FromResult(lu);
        }

        public Task WriteAsync(EtatConnexionEntra etat, CancellationToken ct)
        {
            _Etat = etat;
            return Task.CompletedTask;
        }
    }

    /// <summary>Fake Microsoft (sign-in and Graph): the tagged application already exists, one of the two Graph roles is already granted.</summary>
    private sealed class FauxMicrosoft : IEntraTransport
    {
        public List<string> Appels { get; } = [];

        /// <summary>Redirect addresses of the application on the fake (rewritten by a PATCH that carries some).</summary>
        public IReadOnlyList<string> Inscrites { get; set; } = ["https://wilco.example.com/signin-oidc"];

        /// <summary>Reading the application refused (503 error from Microsoft).</summary>
        public bool LectureEnEchec { get; set; }

        /// <summary>Message of that error.</summary>
        public string Panne { get; set; } = "indisponible";

        /// <summary>Change of an application refused.</summary>
        public bool EcritureRefusee { get; set; }

        /// <summary>Search of the application answered without its list.</summary>
        public bool ListeSansValeur { get; set; }

        /// <summary>Run once, before the answer to a request for a token.</summary>
        public Func<Task>? AvantJeton { get; set; }

        /// <summary>Tags of the existing application (obj1): the shared one.</summary>
        public IReadOnlyList<string> Etiquettes { get; set; } = [RegleConnexionEntra.Etiquette];

        /// <summary>Application created by the service (obj2): tags set at creation, redirect addresses.</summary>
        public IReadOnlyList<string>? EtiquettesCreees { get; private set; }

        public IReadOnlyList<string> InscritesCreee { get; private set; } = [];

        public async Task<EntraReponse> PostFormAsync(string url, IReadOnlyList<KeyValuePair<string, string>> fields, CancellationToken ct)
        {
            if (url.EndsWith("/devicecode", StringComparison.Ordinal))
                return Json("""{"device_code":"dc","user_code":"ABCD","verification_uri":"https://microsoft.com/devicelogin","expires_in":900,"interval":5}""");
            if (AvantJeton is { } avant)
            {
                AvantJeton = null;
                await avant();
            }

            return Json("""{"access_token":"jeton-graph","expires_in":3600}""");
        }

        public Task<EntraReponse> SendAsync(HttpMethod method, string url, string? bearer, JsonObject? body, CancellationToken ct)
        {
            var adresse = Uri.UnescapeDataString(url);
            var methode = method.Method;
            Appels.Add($"{methode} {adresse} {body?.ToJsonString()}");
            if (methode == "PATCH" && body?["web"]?["redirectUris"] is JsonArray uris)
            {
                if (adresse.EndsWith("/applications/obj2", StringComparison.Ordinal))
                    InscritesCreee = [.. uris.Select(u => u!.GetValue<string>())];
                else
                    Inscrites = [.. uris.Select(u => u!.GetValue<string>())];
            }

            if (methode == "POST" && adresse.EndsWith("/applications", StringComparison.Ordinal))
                EtiquettesCreees = [.. (body?["tags"] as JsonArray ?? []).Select(t => t!.GetValue<string>())];
            static string Liste(IEnumerable<string> l) => new JsonArray([.. l.Select(i => (JsonNode?)JsonValue.Create(i))]).ToJsonString();
            var web = new JsonObject { ["redirectUris"] = JsonNode.Parse(Liste(Inscrites)) }.ToJsonString();
            var etiquettes = Liste(Etiquettes);
            return Task.FromResult((methode, adresse) switch
            {
                ("GET", _) when LectureEnEchec && adresse.Contains("/applications/obj1?", StringComparison.Ordinal) =>
                    Json($$$"""{"error":{"code":"ServiceUnavailable","message":"{{{Panne}}}"}}""", HttpStatusCode.ServiceUnavailable),
                ("PATCH", _) when EcritureRefusee => Json("""{"error":{"code":"ServiceUnavailable","message":"indisponible"}}""", HttpStatusCode.ServiceUnavailable),
                ("GET", _) when ListeSansValeur && adresse.Contains("/applications?$filter=tags", StringComparison.Ordinal) => Json("{}"),
                ("GET", _) when adresse.Contains("/organization", StringComparison.Ordinal) =>
                    Json("""{"value":[{"id":"tid","verifiedDomains":[{"name":"contoso.com","isDefault":true},{"name":"contoso.onmicrosoft.com","isInitial":true}]}]}"""),
                ("GET", _) when adresse.Contains("/applications/obj1?", StringComparison.Ordinal) =>
                    Json($$"""{"id":"obj1","displayName":"Ancien nom","tags":{{etiquettes}},"web":{{web}}}"""),
                ("GET", _) when adresse.Contains("/applications/obj2?", StringComparison.Ordinal) =>
                    Json($$$"""{"id":"obj2","displayName":"wilco","tags":{{{Liste(EtiquettesCreees ?? [])}}},"web":{"redirectUris":{{{Liste(InscritesCreee)}}}}}"""),
                ("GET", _) when adresse.Contains("/applications?$filter=tags", StringComparison.Ordinal) =>
                    Etiquettes.Any(e => adresse.Contains($"eq '{e}')", StringComparison.Ordinal))
                        ? Json($$"""{"value":[{"id":"obj1","appId":"app1","tags":{{etiquettes}}}]}""")
                        : Json("""{"value":[]}"""),
                ("POST", _) when adresse.EndsWith("/applications", StringComparison.Ordinal) => Json("""{"id":"obj2","appId":"app2"}""", HttpStatusCode.Created),
                ("GET", _) when adresse.Contains("appId eq '00000003", StringComparison.Ordinal) =>
                    Json("""{"value":[{"id":"graphsp","appRoles":[{"id":"r-user","value":"User.Read.All"},{"id":"r-grp","value":"GroupMember.Read.All"}]}]}"""),
                ("GET", _) when adresse.Contains("appId eq 'app", StringComparison.Ordinal) => Json("""{"value":[]}"""),
                ("POST", _) when adresse.EndsWith("/servicePrincipals", StringComparison.Ordinal) => Json("""{"id":"sp1"}"""),
                ("GET", _) when adresse.Contains("/oauth2PermissionGrants", StringComparison.Ordinal) => Json("""{"value":[{"id":"g1"}]}"""),
                ("GET", _) when adresse.EndsWith("/appRoleAssignments", StringComparison.Ordinal) => Json("""{"value":[{"resourceId":"graphsp","appRoleId":"r-user"}]}"""),
                ("POST", _) when adresse.EndsWith("/addPassword", StringComparison.Ordinal) => Json("""{"keyId":"k1","secretText":"s3cr3t","endDateTime":"2027-11-05T08:00:00Z"}"""),
                ("PATCH", _) => new EntraReponse(HttpStatusCode.NoContent, null),
                ("POST", _) => Json("{}", HttpStatusCode.Created),
                _ => Json("""{"error":{"code":"NotFound","message":"inconnu du faux"}}""", HttpStatusCode.NotFound),
            });
        }

        public Task<EntraPage> PageAsync(string url, CancellationToken ct) => Task.FromResult(new EntraPage(HttpStatusCode.OK, null, null));

        private static EntraReponse Json(string texte, HttpStatusCode statut = HttpStatusCode.OK) => new(statut, JsonNode.Parse(texte));
    }
}
