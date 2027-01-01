using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sign-in through OpenID Connect and through the directory, API in Local mode: secrets never returned, people who came through a
///     provider listed with their groups, rights taken from the database only (linked groups), "Test an account".
/// </summary>
[TestFixture]
public sealed class SignInIntegrationTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private const string SupportKey = "ldap:cn=support,ou=groupes,dc=example,dc=local";
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Methods_WhenProviderAdded_ShouldNeverSendTheSecretBack()
    {
        AsAdmin();
        var added = await _Client.PostAsJsonAsync("/api/signin-methods/providers", new SignInProviderRequest
        {
            Kind = SignInProviderKind.Keycloak, ButtonName = "Keycloak", Issuer = "https://sso.example.com/realms/labo", ClientId = "wilco", Secret = "TopSecret-123"
        });
        var methods = await _Client.GetStringAsync("/api/signin-methods");
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.SignInMethod}");
        AsWeb();
        var options = await _Client.GetFromJsonAsync<ApiResponse<SignInOptionsDto>>("/api/auth/options", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(methods, Does.Contain("\"hasSecret\":true").And.Not.Contain("TopSecret-123"));
            Assert.That(audit, Does.Contain("Keycloak").And.Not.Contain("TopSecret-123"));
            Assert.That(options!.Data!.Buttons.Select(b => b.Name), Does.Contain("Keycloak"));
        });
    }

    [Test]
    public async Task Provider_WhenSavedAsTestedOrUsedToSignIn_ShouldNoLongerSayNotTested()
    {
        // "SSO Maison works" in the wizard, then "Not tested" once saved, even after a sign-in.
        var tested = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO Maison", Issuer = "https://sso.maison.test/", ClientId = "wilco-maison", Secret = "Maison-Secret-1"
        };
        var other = tested with { ButtonName = "SSO Autre", ClientId = "wilco-autre" };
        var store = _Factory.Services.GetRequiredService<SignInMethodStore>();
        // Successful wizard test (provider not yet saved): the same setting as POST providers/test.
        await store.RecordProviderTestAsync(await store.DraftAsync(null, tested, CancellationToken.None), null, true, false, CancellationToken.None);
        AsAdmin();
        var saved = (await (await _Client.PostAsJsonAsync("/api/signin-methods/providers", tested)).Content
            .ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var untested = (await (await _Client.PostAsJsonAsync("/api/signin-methods/providers", other)).Content
            .ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        await store.RecordProviderSignInAsync(untested.Id, CancellationToken.None);
        var methods = (await _Client.GetFromJsonAsync<ApiResponse<SignInMethodsDto>>("/api/signin-methods", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(saved.LastTestOk, Is.True, "enregistré tel que testé : « Marche »");
            Assert.That(untested.LastTestOk, Is.Null, "un autre réglage reste « Pas testé »");
            Assert.That(methods.Providers.Single(p => p.Id == untested.Id).LastTestOk, Is.True, "une vraie connexion le dit marcher");
        });
    }

    [Test]
    public async Task Provider_WhenEntraSecretExpiryEntered_ShouldWarnThenFlagExpiredAndKeepConfigurationWhenReplaced()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Entra, ButtonName = "Microsoft", Tenant = "contoso.onmicrosoft.com", ClientId = "3f2a8c51-6b0e-4d7a-9e12-0c55a7e391c4",
            Secret = "Ancien-Secret-1", SecretExpiresOn = today.AddDays(10), GroupsClaim = "groups"
        };
        AsAdmin();
        var added = (await (await _Client.PostAsJsonAsync("/api/signin-methods/providers", request)).Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var second = (await (await _Client.PostAsJsonAsync("/api/signin-methods/providers", request with { ClientId = "3f2a8c51-6b0e-4d7a-9e12-0c55a7e391c5", SecretExpiresOn = today.AddDays(200) }))
            .Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var other = (await (await _Client.PostAsJsonAsync("/api/signin-methods/providers", new SignInProviderRequest
        {
            Kind = SignInProviderKind.Keycloak, ButtonName = "Keycloak", Issuer = "https://sso.example.com/realms/exp", ClientId = "exp", Secret = "Autre-1", SecretExpiresOn = today.AddDays(3)
        })).Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;

        // "Replace the secret": new secret and new date, all the rest of the setting taken as is.
        var replaced = (await (await _Client.PutAsJsonAsync($"/api/signin-methods/providers/{added.Id}", request with { Secret = "Nouveau-Secret-2", SecretExpiresOn = today.AddDays(-1) }))
            .Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var untouched = (await (await _Client.PutAsJsonAsync($"/api/signin-methods/providers/{second.Id}", request with { ClientId = second.ClientId, Secret = null, SecretExpiresOn = second.SecretExpiresOn }))
            .Content.ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.SignInMethod}");

        Assert.Multiple(() =>
        {
            Assert.That(added.SecretExpiry, Is.EqualTo(SecretExpiryState.Soon), "10 jours : sous les 30 d'office");
            Assert.That(added.SecretDaysLeft, Is.EqualTo(10));
            Assert.That(second.SecretExpiry, Is.EqualTo(SecretExpiryState.Valid));
            Assert.That(other.SecretExpiresOn, Is.Null, "la date ne vaut que pour Entra ID");
            Assert.That(replaced.SecretExpiry, Is.EqualTo(SecretExpiryState.Expired));
            Assert.That(replaced, Has.Property(nameof(SignInProviderDto.Tenant)).EqualTo("contoso.onmicrosoft.com").And.Property(nameof(SignInProviderDto.ClientId)).EqualTo(request.ClientId)
                .And.Property(nameof(SignInProviderDto.GroupsClaim)).EqualTo("groups").And.Property(nameof(SignInProviderDto.HasSecret)).EqualTo(true));
            Assert.That(untouched.SecretExpiresOn, Is.EqualTo(second.SecretExpiresOn), "secret gardé : la date aussi");
            Assert.That(audit, Does.Contain("expiration du secret").And.Not.Contain("Nouveau-Secret-2"));
        });
    }

    [Test]
    public async Task ReturnPath_WhenProviderOldNewOrSwitched_ShouldSendTheRegisteredAddress()
    {
        // A provider registered with the old address keeps /connexion/retour (registered on its side) until "Switch to the English address".
        AsAdmin();
        var request = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO Retour", Issuer = "https://sso.retour.test", ClientId = "wilco-retour", Secret = "Retour-Secret-1"
        };
        var added = (await (await _Client.PostAsJsonAsync("/api/signin-methods/providers", request)).Content
            .ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        await using (var db = await Db())
        {
            var row = await db.SignInProviders.SingleAsync(p => p.Id == added.Id);
            row.ReturnPath = SignInRules.LegacyReturnPath; // like an existing row after the migration
            await db.SaveChangesAsync();
        }

        var store = _Factory.Services.GetRequiredService<SignInMethodStore>();
        var old = await store.ProviderAsync(added.Id, CancellationToken.None);
        var kept = (await (await _Client.PutAsJsonAsync($"/api/signin-methods/providers/{added.Id}", request with { Secret = null })).Content
            .ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var switched = (await (await _Client.PutAsJsonAsync($"/api/signin-methods/providers/{added.Id}", request with { Secret = null, EnglishReturnPath = true })).Content
            .ReadFromJsonAsync<ApiResponse<SignInProviderDto>>(ApiFactory.Json))!.Data!;
        var now = await store.ProviderAsync(added.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(added.ReturnPath, Is.EqualTo(SignInRules.ReturnPath), "nouveau fournisseur : /signin/callback");
            Assert.That(SignInRules.RedirectFor("https://w.example.com" + SignInRules.ReturnPath, old!.ReturnPath), Is.EqualTo("https://w.example.com/connexion/retour"),
                "ancien fournisseur : l'adresse inscrite chez lui dans la demande d'autorisation");
            Assert.That(kept.ReturnPath, Is.EqualTo(SignInRules.LegacyReturnPath), "modifié sans le demander : l'ancienne reste");
            Assert.That(switched.ReturnPath, Is.EqualTo(SignInRules.ReturnPath), "passage à l'adresse anglaise");
            Assert.That(now!.ReturnPath, Is.EqualTo(SignInRules.ReturnPath));
        });
    }

    [Test]
    public async Task Secret_WhenStored_ShouldBeEncryptedInTheBase()
    {
        AsAdmin();
        await _Client.PostAsJsonAsync("/api/signin-methods/providers", new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO", Issuer = "https://sso.example.com", ClientId = "wilco-2", Secret = "Chiffre-Moi"
        });

        await using var db = await Db();
        var stored = await db.SignInProviders.AsNoTracking().Where(p => p.ClientId == "wilco-2").Select(p => p.Secret).SingleAsync();

        Assert.That(stored, Does.StartWith("ENC:").And.Not.Contain("Chiffre-Moi"));
    }

    [Test]
    public async Task ExternalPerson_WhenGroupLinked_ShouldGetItsRightsFromTheBaseOnly()
    {
        await SeedPersonAsync("ldap:linked", "jdupont", "Jean Dupont", [SupportKey]);
        AsAdmin();
        var link = await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = SupportKey, Name = "Support", Source = SignInRules.DirectorySource, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        });

        // The token says "DevOps": ignored, the person comes from the directory (database rights only).
        Authorize(Token("ldap:linked", "jdupont", [UserRoles.DevOps], SignInRules.DirectorySource));
        var access = await _Client.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json);
        var create = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Interdit"));

        Assert.Multiple(() =>
        {
            Assert.That(link.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(access!.Data!.Spaces, Does.Contain(Spaces.Infrastructure));
            Assert.That(access.Data.Profiles, Is.EqualTo(new[] { Profiles.LectureInfra }));
            Assert.That(access.Data.Roles, Does.Not.Contain(UserRoles.DevOps));
            Assert.That(access.Data.DisplayName, Is.EqualTo("Jean Dupont"));
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    /// <summary>
    ///     Linking a group is creating it and giving it a role. Role refused (here, Blocked on the group of the person linking), the group
    ///     stayed created without a role: nothing must remain.
    /// </summary>
    [Test]
    public async Task LinkGroup_WhenTheRoleIsRefused_ShouldCreateNothing()
    {
        const string own = "ldap:cn=chefs,ou=groupes,dc=example,dc=local";
        await SeedPersonAsync("ldap:chef", "chef", "Chef Annuaire", [own], ["Chefs"]);
        AsAdmin();
        await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = "ldap:chef", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All
        });

        Authorize(Token("ldap:chef", "chef", [], SignInRules.DirectorySource));
        var refused = await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = own, Name = "Chefs", Source = SignInRules.DirectorySource, Profile = Profiles.Bloque, ScopeType = ScopeType.All
        });
        AsAdmin();
        await using var db = await Db();
        var groups = await db.Groups.AsNoTracking().Where(g => g.Name == "Chefs").CountAsync();
        await using var audit = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var created = await audit.AuditLog.AsNoTracking().CountAsync(a => a.Action == AuditActions.GroupCreate && a.EntityName == "Chefs");
        var linked = await LinkAsync(own, "Chefs", Profiles.LectureInfra);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "se bloquer soi-même");
            Assert.That(groups, Is.Zero, "aucun groupe sans rôle");
            Assert.That(created, Is.Zero, "aucune création tracée");
            Assert.That(linked.Name, Is.EqualTo("Chefs"), "relié ensuite, sous son nom (pas « Chefs (AD) »)");
        });
    }

    [Test]
    public async Task ExternalPerson_WhenOneLinkedGroupIsBlocked_ShouldLoseEverythingAndPreviewShouldSayIt()
    {
        const string readers = "ldap:cn=lecteurs,ou=groupes,dc=example,dc=local";
        const string barred = "ldap:cn=partis,ou=groupes,dc=example,dc=local";
        await SeedPersonAsync("ldap:barred", "nbarre", "Nina Barre", [readers, barred], ["Lecteurs", "Partis"]);
        AsAdmin();
        await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = readers, Name = "Lecteurs", Source = SignInRules.DirectorySource, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        });
        var link = await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = barred, Name = "Partis", Source = SignInRules.DirectorySource, Profile = Profiles.Bloque, ScopeType = ScopeType.All
        });
        var preview = (await (await _Client.PostAsJsonAsync("/api/rights/preview-account", new AccountPreviewRequest { Login = "nbarre" }))
            .Content.ReadFromJsonAsync<ApiResponse<AccountPreviewDto>>(ApiFactory.Json))!.Data!;

        // The token says "DevOps" and a group gives Infra read: Blocked wins.
        Authorize(Token("ldap:barred", "nbarre", [UserRoles.DevOps], SignInRules.DirectorySource));
        var access = await _Client.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json);
        var datacenters = await _Client.GetAsync("/api/datacenters");

        Assert.Multiple(() =>
        {
            Assert.That(link.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(preview.Blocked, Is.True, "« Tester un compte » le montre bloqué");
            Assert.That(preview.Spaces, Is.Empty);
            Assert.That(preview.Grants.Select(g => g.Profile), Is.EquivalentTo(new[] { Profiles.LectureInfra, Profiles.Bloque }));
            Assert.That(access!.Data!.Blocked, Is.True);
            Assert.That(access.Data.Grants, Is.Empty);
            Assert.That(access.Data.Roles, Is.Empty);
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task ExternalPerson_WhenNoGroupLinked_ShouldHaveNoRightButBeListedWithHerGroups()
    {
        await SeedPersonAsync("oidc:kc:julie", "julie.martin@example.com", "Julie Martin", ["oidc:kc:Tous"], ["Tous"]);
        Authorize(Token("oidc:kc:julie", "julie.martin@example.com", [], "kc"));
        var access = await _Client.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/me/access", ApiFactory.Json);
        AsAdmin();
        var people = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<ExternalPersonDto>>>("/api/rights/people", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(access!.Data!.Grants, Is.Empty);
            var julie = people!.Data!.Single(p => p.Id == "oidc:kc:julie");
            Assert.That(julie.Groups.Select(g => (g.Name, g.LinkedGroupId)), Is.EqualTo(new[] { ("Tous", (string?)null) }));
            Assert.That(julie.SourceKind, Is.EqualTo(ExternalSourceKind.OpenId));
        });
    }

    [Test]
    public async Task Grant_WhenGivenToAnExternalPerson_ShouldBeAccepted()
    {
        await SeedPersonAsync("ldap:direct", "mdubois", "Marc Dubois", []);
        AsAdmin();

        var grant = await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = "ldap:direct", Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        });
        var access = await _Client.GetFromJsonAsync<ApiResponse<EffectiveAccessDto>>("/api/rights/access/ldap:direct", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.OK), "personne venue de l'annuaire : « Donner un rôle » de sa fiche");
            Assert.That(access!.Data!.Profiles, Is.EqualTo(new[] { Profiles.LectureInfra }));
        });
    }

    [Test]
    public async Task Preview_WhenPersonAlreadyCame_ShouldShowWhatHerLinkedGroupsGive()
    {
        const string key = "ldap:cn=operateurs,ou=groupes,dc=example,dc=local";
        await SeedPersonAsync("ldap:preview", "lroux", "Léa Roux", [key], ["Opérateurs"]);
        AsAdmin();
        await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = key, Name = "Opérateurs", Source = SignInRules.DirectorySource, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        });

        var response = await _Client.PostAsJsonAsync("/api/rights/preview-account", new AccountPreviewRequest { Login = "LRoux" });
        var preview = (await response.Content.ReadFromJsonAsync<ApiResponse<AccountPreviewDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(preview.Found, Is.True, preview.Problem);
            Assert.That(preview.AlreadyCame, Is.True);
            Assert.That(preview.Groups, Is.EqualTo(new[] { "Opérateurs" }));
            Assert.That(preview.Grants.Select(g => (g.Profile, g.ByGroup)), Is.EqualTo(new[] { (Profiles.LectureInfra, "Opérateurs") }));
            Assert.That(preview.Spaces, Does.Contain(Spaces.Infrastructure));
        });
    }

    [Test]
    public async Task Preview_WhenLocalAccount_ShouldShowItsRights()
    {
        // "bruno.petit", in People, gave "Account not found".
        AsAdmin();
        var local = (await (await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "bruno.apercu", DisplayName = "Bruno Apercu" }))
            .Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))!.Data!.User;
        await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = local.Id, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        });

        var response = await _Client.PostAsJsonAsync("/api/rights/preview-account", new AccountPreviewRequest { Login = "Bruno.Apercu" });
        var preview = (await response.Content.ReadFromJsonAsync<ApiResponse<AccountPreviewDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(preview is { Found: true, AlreadyCame: true, DisplayName: "Bruno Apercu" }, Is.True, preview.Problem);
            Assert.That(preview.Grants.Select(g => g.Profile), Is.EqualTo(new[] { Profiles.LectureInfra }));
            Assert.That(preview.Spaces, Does.Contain(Spaces.Infrastructure));
        });
    }

    [Test]
    public async Task Preview_WhenNobodyKnowsTheAccount_ShouldSaySo()
    {
        AsAdmin();
        var response = await _Client.PostAsJsonAsync("/api/rights/preview-account", new AccountPreviewRequest { Login = "personne@example.com" });
        var preview = (await response.Content.ReadFromJsonAsync<ApiResponse<AccountPreviewDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(preview.Found, Is.False);
            Assert.That(preview.Problem, Is.Not.Empty);
        });
    }

    [Test]
    public async Task LinkedGroup_WhenRoleChanged_ShouldReplaceTheOldOne()
    {
        const string key = "oidc:kc:labo-dev";
        AsAdmin();
        var linked = (await (await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = key, Name = "labo-dev", Source = "kc", Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        })).Content.ReadFromJsonAsync<ApiResponse<LinkedGroupDto>>(ApiFactory.Json))!.Data!;

        var changed = await _Client.PutAsJsonAsync($"/api/rights/linked-groups/{linked.GroupId}", new LinkGroupRequest
        {
            Key = key, Name = "labo-dev", Source = "kc", Profile = Profiles.SupportClient, ScopeType = ScopeType.All
        });
        var after = (await changed.Content.ReadFromJsonAsync<ApiResponse<LinkedGroupDto>>(ApiFactory.Json))!.Data!;

        Assert.That(after.Assignments.Select(a => a.Profile), Is.EqualTo(new[] { Profiles.SupportClient }));
    }

    [Test]
    public async Task LinkedGroupPreview_WhenRoleChanged_ShouldSayWhatEachPersonLosesAndChangeNothing()
    {
        const string key = "oidc:kc:apercu-ops";
        const string other = "oidc:kc:apercu-support";
        await SeedPersonAsync("oidc:kc:ana-apercu", "ana.apercu", "Ana Apercu", [key, other]);
        AsAdmin();
        var linked = await LinkAsync(key, "apercu-ops", Profiles.LectureInfra);
        await LinkAsync(other, "apercu-support", Profiles.SupportClient);
        var url = $"/api/rights/linked-groups/{linked.GroupId}/preview";

        var role = await PreviewAsync(url, Profiles.SupportClient);
        var blocked = await PreviewAsync(url, Profiles.Bloque);
        // Admin infra is only granted on "all" or a datacenter: refused from the preview, as on save.
        var refused = await _Client.PostAsJsonAsync(url, new LinkGroupRequest
        {
            Key = key, Name = "apercu-ops", Source = "kc", Profile = Profiles.AdminInfra, ScopeType = ScopeType.Pool, ScopeId = "paris/acme"
        });
        var still = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LinkedGroupDto>>>("/api/rights/linked-groups", ApiFactory.Json))!.Data!
            .Single(g => g.GroupId == linked.GroupId);

        Assert.Multiple(() =>
        {
            Assert.That(role.People.Select(p => (p.DisplayName, p.Kind)), Is.EqualTo(new[] { ("Ana Apercu", RightsChangeKind.Loses) }));
            Assert.That(role.People.Single().Roles, Is.EqualTo(new[] { Profiles.LectureInfra }), "Support client lui reste par l'autre groupe");
            Assert.That(blocked.People.Single().Kind, Is.EqualTo(RightsChangeKind.Blocked));
            Assert.That(blocked.People.Single().Roles, Is.EquivalentTo(new[] { Profiles.LectureInfra, Profiles.SupportClient }));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(still.Assignments.Select(a => a.Profile), Is.EqualTo(new[] { Profiles.LectureInfra }), "l'aperçu ne change rien");
        });
    }

    [Test]
    public async Task LinkPreview_WhenPersonHasDirectRightsOrIsBlocked_ShouldUseTheFullEffectiveRights()
    {
        // The "Link a group" preview only read the linked groups; Paul, blocked directly,
        // "obtained Client support" there. Same computation as "Test an account": direct rights, other groups, Blocked wins.
        const string key = "oidc:kc:relier-support";
        await SeedPersonAsync("oidc:kc:paul-relier", "paul.relier", "Paul Relier", [key]);
        await SeedPersonAsync("oidc:kc:ines-relier", "ines.relier", "Inès Relier", [key]);
        AsAdmin();
        await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = "oidc:kc:paul-relier", Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        });

        var same = await LinkPreviewAsync(key, Profiles.LectureInfra);
        var gains = await LinkPreviewAsync(key, Profiles.SupportClient);
        await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = "oidc:kc:paul-relier", Profile = Profiles.Bloque, ScopeType = ScopeType.All
        });
        var blocked = await LinkPreviewAsync(key, Profiles.SupportClient);
        var linked = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LinkedGroupDto>>>("/api/rights/linked-groups", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(same.People.Select(p => (p.DisplayName, p.Kind)), Is.EquivalentTo(new[]
            {
                ("Paul Relier", RightsChangeKind.Same), ("Inès Relier", RightsChangeKind.Gains)
            }), "Lecture infra donnée en direct : rien ne change pour Paul");
            Assert.That(gains.People.Single(p => p.DisplayName == "Paul Relier").Roles, Is.EqualTo(new[] { Profiles.SupportClient }));
            Assert.That(blocked.People.Select(p => (p.DisplayName, p.Kind)), Is.EquivalentTo(new[]
            {
                ("Paul Relier", RightsChangeKind.AlreadyBlocked), ("Inès Relier", RightsChangeKind.Gains)
            }), "bloqué en direct : il n'obtient rien");
            Assert.That(linked.Select(g => g.Key), Does.Not.Contain(key), "l'aperçu ne relie rien");
        });
    }

    [Test]
    public async Task ProviderTest_WhenNothingAtTheIssuer_ShouldPointAtTheAddressOnly()
    {
        AsAdmin();
        var response = await _Client.PostAsJsonAsync("/api/signin-methods/providers/test", new SignInProviderTestRequest
        {
            Provider = new SignInProviderRequest
            {
                Kind = SignInProviderKind.Keycloak, ButtonName = "Keycloak", Issuer = "https://127.0.0.1:1/realms/labo", ClientId = "wilco", Secret = "s"
            }
        });
        var test = (await response.Content.ReadFromJsonAsync<ApiResponse<SignInTestResultDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(test.Ok, Is.False);
            Assert.That(test.AddressMissing, Is.True);
            Assert.That(test.Checks.Select(c => c.Ok), Is.EqualTo(new[] { false }), "ni le secret ni les groupes n'ont pu être vérifiés");
        });
    }

    [Test]
    public async Task LinkedGroup_WhenLocalMemberAndPersonCame_ShouldGiveTheSameTotalAndSourceInBothTabs()
    {
        const string key = "ldap:cn=equipe-it,ou=groupes,dc=example,dc=local";
        await SeedPersonAsync("ldap:equipe-it", "mfaure", "Marc Faure", [key], ["Équipe IT"]);
        AsAdmin();
        var linked = (await (await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = key, Name = "Équipe IT", Source = SignInRules.DirectorySource, Profile = Profiles.LectureInfra, ScopeType = ScopeType.All
        })).Content.ReadFromJsonAsync<ApiResponse<LinkedGroupDto>>(ApiFactory.Json))!.Data!;
        var local = (await (await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "it.local", DisplayName = "IT Local" }))
            .Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))!.Data!.User;
        await _Client.PutAsJsonAsync($"/api/rights/groups/{linked.GroupId}/members", new GroupMembersRequest { UserIds = [local.Id] });

        var tab = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<LinkedGroupDto>>>("/api/rights/linked-groups", ApiFactory.Json))!.Data!
            .Single(g => g.GroupId == linked.GroupId);
        var group = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<GroupDto>>>("/api/rights/groups", ApiFactory.Json))!.Data!
            .Single(g => g.Id == linked.GroupId);

        Assert.Multiple(() =>
        {
            Assert.That((tab.PeopleCount, tab.MemberCount), Is.EqualTo((1, 1)));
            Assert.That((group.PeopleCount, group.MemberIds.Count), Is.EqualTo((1, 1)));
            Assert.That(group.SourceLabel, Is.EqualTo(tab.SourceLabel).And.Not.Empty);
        });
    }

    [Test]
    public async Task DirectoryLogin_WhenNoDirectory_ShouldRefuse()
    {
        AsWeb();
        var response = await _Client.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "jdupont", Password = "x" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task SsoStart_WhenProviderUnknown_ShouldBeNotFound()
    {
        AsWeb();
        var response = await _Client.PostAsJsonAsync("/api/auth/sso/start", new SsoStartRequest { ProviderId = "inconnu", RedirectUri = "https://wilco.example.com/connexion/retour" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task SsoComplete_WhenStateUnknown_ShouldBeUnauthorized()
    {
        AsWeb();
        var response = await _Client.PostAsJsonAsync("/api/auth/sso/complete", new SsoCompleteRequest { State = "rejoue", Code = "code" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task SsoEndpoints_WhenCalledByAPerson_ShouldBeForbidden()
    {
        AsAdmin();
        var response = await _Client.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "jdupont", Password = "x" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "seule l'interface vérifie un mot de passe de l'annuaire");
    }

    // ------------------------------------------------------------------------------------------- Outils

    private async Task SeedPersonAsync(string id, string login, string name, IReadOnlyList<string> keys, IReadOnlyList<string>? names = null)
    {
        await using var db = await Db();
        // Their source is in use, but without a readable secret: people of a removed source would be refused, and nothing asks this one.
        if (!await db.Directories.AnyAsync())
            db.Directories.Add(new DirectoryRow { Server = "ldap.example.test" });
        if (!await db.SignInProviders.AnyAsync(p => p.Id == "kc"))
            db.SignInProviders.Add(new SignInProviderRow { Id = "kc", Kind = SignInProviderKind.Keycloak, ButtonName = "Seeded", ClientId = "seeded" });
        db.ExternalPeople.Add(new ExternalPersonRow
        {
            Id = id, Source = id.StartsWith("ldap:", StringComparison.Ordinal) ? SignInRules.DirectorySource : "kc", Login = login, DisplayName = name,
            GroupKeys = [.. keys], GroupNames = [.. names ?? keys.Select(SignInRules.CommonName)], FirstLoginAt = DateTimeOffset.UtcNow,
            LastLoginAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<LinkedGroupDto> LinkAsync(string key, string name, string profile) =>
        (await (await _Client.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = key, Name = name, Source = "kc", Profile = profile, ScopeType = ScopeType.All
        })).Content.ReadFromJsonAsync<ApiResponse<LinkedGroupDto>>(ApiFactory.Json))!.Data!;

    private async Task<LinkedGroupChangeDto> PreviewAsync(string url, string profile) =>
        (await (await _Client.PostAsJsonAsync(url, new LinkGroupRequest { Key = "k", Name = "n", Source = "kc", Profile = profile, ScopeType = ScopeType.All }))
            .Content.ReadFromJsonAsync<ApiResponse<LinkedGroupChangeDto>>(ApiFactory.Json))!.Data!;

    private async Task<LinkedGroupChangeDto> LinkPreviewAsync(string key, string profile)
    {
        var response = await _Client.PostAsJsonAsync("/api/rights/linked-groups/preview", new LinkGroupRequest
        {
            Key = key, Name = SignInRules.CommonName(key), Source = "kc", Profile = profile, ScopeType = ScopeType.All
        });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<LinkedGroupChangeDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private Task<WilcoDbContext> Db() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private void AsAdmin() => Authorize(Token("local:admin", "admin", [UserRoles.DevOps]));

    private void AsWeb() => Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));

    private void Authorize(string token) => _Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>Same token as the interface (LocalApiTokens): with the source for a person who came through OpenID or the directory.</summary>
    private static string Token(string subject, string name, string[] roles, string? source = null)
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles };
        if (source is not null)
            claims[SignInRules.SourceClaim] = source;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = claims,
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }
}
