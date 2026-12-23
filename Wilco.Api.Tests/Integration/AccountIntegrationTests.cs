using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Self-service accounts, in Local mode as in production (tokens signed by the shared key): temporary password at
///     creation and reset, forced change (no right until then except "My account"), change by the person,
///     reserved identifiers, safeguard on one's own administration right.
/// </summary>
[TestFixture]
public sealed class AccountIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;

    /// <summary>Administrator of the server configuration ("local:admin", DevOps role), like LOCAL_ADMIN_USER.</summary>
    private HttpClient _Admin = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = "admin, secours"
        });
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task CreateUser_WhenCreated_ShouldReturnTemporaryPasswordOnceAndNeverAgain()
    {
        var created = await CreateAsync("nina.roux", "Nina Roux");

        var listing = await TextsAsync(_Admin, "/api/rights/users");
        var users = await GetAsync<IReadOnlyList<UserDto>>(_Admin, "/api/rights/users");
        var audit = await TextsAsync(_Admin, "/api/audit?action=UserCreate");

        Assert.Multiple(() =>
        {
            Assert.That(created.Password, Has.Length.EqualTo(16));
            Assert.That(PasswordPolicy.Validate(created.Password, "nina.roux"), Is.Null, "le provisoire respecte la politique");
            Assert.That(created.User is { MustChangePassword: true, HasPassword: true, PasswordChangedAt: null }, Is.True);
            Assert.That(listing.Any(t => t.Contains(created.Password, StringComparison.Ordinal)), Is.False, "jamais relu ensuite");
            Assert.That(users.Single(u => u.Id == created.User.Id).MustChangePassword, Is.True);
            Assert.That(audit.Any(t => t.Contains("nina.roux", StringComparison.Ordinal)), Is.True);
            Assert.That(audit.Any(t => t.Contains(created.Password, StringComparison.Ordinal)), Is.False, "audité sans le mot de passe");
        });
    }

    [Test]
    public async Task MustChangePassword_WhenAccountCallsTheApi_ShouldHaveNoRightButMyAccount()
    {
        var created = await CreateAsync("paul.henry", "Paul Henry");
        await GrantAsync(created.User.Id, Profiles.Developpeur, ScopeType.Labo);
        await GrantAsync(created.User.Id, Profiles.SupportClient);
        var paul = UserClient(created.User);

        var access = await GetAsync<EffectiveAccessDto>(paul, "/api/me/access");
        var account = await GetAsync<MyAccountDto>(paul, "/api/me/account");
        var labo = await paul.GetAsync("/api/labo/accueil");
        var datacenters = await paul.GetAsync("/api/datacenters");
        var rename = await paul.PutAsJsonAsync("/api/me/account", new MyAccountUpdateRequest { DisplayName = "Paul H." });
        var preview = await GetAsync<EffectiveAccessDto>(_Admin, $"/api/rights/access/user:{created.User.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(access is { Active: true, MustChangePassword: true }, Is.True);
            Assert.That(access.Grants, Is.Empty);
            Assert.That(access.Roles, Is.Empty);
            Assert.That(account is { Kind: AccountKind.Local, Login: "paul.henry", MustChangePassword: true }, Is.True);
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(rename.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "rien d'autre que le changement de mot de passe");
            Assert.That(preview.MustChangePassword, Is.True, "l'admin voit ce qui vaudra après le changement");
            Assert.That(preview.Spaces, Is.EqualTo(new[] { Spaces.Labo, Spaces.Clients }));
        });
    }

    [Test]
    public async Task ChangePassword_WhenTemporaryReplaced_ShouldGiveRightsBackAndLoginWithTheNewOne()
    {
        var created = await CreateAsync("lea.morel", "Léa Morel");
        await GrantAsync(created.User.Id, Profiles.Developpeur, ScopeType.Labo);
        var lea = UserClient(created.User);

        var change = await lea.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        var access = await GetAsync<EffectiveAccessDto>(lea, "/api/me/access");
        var labo = await lea.GetAsync("/api/labo/accueil");
        var user = (await GetAsync<IReadOnlyList<UserDto>>(_Admin, "/api/rights/users")).Single(u => u.Id == created.User.Id);
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        var withNew = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "lea.morel", Password = NewPassword });
        var withTemporary = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "lea.morel", Password = created.Password });
        var audit = await GetAsync<AuditPage>(_Admin, "/api/audit?action=PasswordChange");

        Assert.Multiple(() =>
        {
            Assert.That(change.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(access.MustChangePassword, Is.False);
            Assert.That(access.Spaces, Is.EqualTo(new[] { Spaces.Labo }), "droits revenus sans nouvelle connexion");
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(user is { MustChangePassword: false, PasswordChangedAt: not null }, Is.True);
            Assert.That(withNew.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(withTemporary.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "le provisoire ne sert plus");
            Assert.That(audit.Items.Any(e => e.EntityId == created.User.Id && e.Success && e.Details!.StartsWith("mot de passe provisoire remplacé", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public async Task ChangePassword_WhenChanged_ShouldRevokeTheTokensAndChangeTheSessionStamp()
    {
        var created = await CreateAsync("agathe.roy", "Agathe Roy");
        await GrantAsync(created.User.Id, Profiles.Developpeur, ScopeType.Labo);
        var agathe = await ActivateAsync(created);
        var before = await GetAsync<EffectiveAccessDto>(agathe, "/api/me/access");
        var token = await SendAsync<ApiTokenCreatedDto>(agathe, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "mcp", Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        using var byToken = _Factory.CreateClient();
        byToken.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        var usable = await byToken.GetAsync("/api/me/access");

        await SendAsync<bool>(agathe, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = NewPassword, NewPassword = "Vert-Prairie-2027" });
        var revoked = await byToken.GetAsync("/api/me/access");
        var after = await GetAsync<EffectiveAccessDto>(agathe, "/api/me/access");
        var revokes = await GetAsync<AuditPage>(_Admin, "/api/audit?action=ApiTokenRevoke");

        Assert.Multiple(() =>
        {
            Assert.That(usable.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "jeton révoqué par le nouveau mot de passe");
            Assert.That(revokes.Items.Any(e => e.EntityId == $"user:{created.User.Id}" && e.Success && e.Details!.Contains("mcp", StringComparison.Ordinal)), Is.True,
                "la révocation de chaque jeton est auditée");
            Assert.That(before.PasswordStamp, Is.GreaterThan(0));
            Assert.That(after.PasswordStamp, Is.GreaterThan(before.PasswordStamp), "deux changements dans la même seconde se distinguent");
        });
    }

    [Test]
    public async Task ChangePassword_WhenCurrentPasswordWrong_ShouldRefuseAndAuditTheFailure()
    {
        var created = await CreateAsync("hugo.blanc", "Hugo Blanc");
        var hugo = UserClient(created.User);

        var response = await hugo.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = "pas-le-bon-2026", NewPassword = NewPassword });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var access = await GetAsync<EffectiveAccessDto>(hugo, "/api/me/access");
        var audit = await GetAsync<AuditPage>(_Admin, "/api/audit?action=PasswordChange");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Is.EqualTo(Messages.Account_Error_CurrentPassword));
            Assert.That(access.MustChangePassword, Is.True, "toujours provisoire");
            Assert.That(audit.Items.Any(e => e.EntityId == created.User.Id && !e.Success), Is.True);
        });
    }

    [Test]
    public async Task ChangePassword_WhenNewPasswordBreaksThePolicy_ShouldRefuseWithTheRule()
    {
        var created = await CreateAsync("ines.faure", "Inès Faure");
        var ines = UserClient(created.User);

        async Task<string?> RefusalAsync(string newPassword)
        {
            var response = await ines.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = newPassword });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), newPassword);
            return (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))!.Error!.Message;
        }

        var tooShort = await RefusalAsync("Court-2026");
        var withLogin = await RefusalAsync("ines.faure-2026");
        var sameAsCurrent = await RefusalAsync(created.Password);

        Assert.Multiple(() =>
        {
            Assert.That(tooShort, Does.Contain("12 caractères"));
            Assert.That(withLogin, Is.EqualTo(Messages.Account_Password_ContainsLogin));
            Assert.That(sameAsCurrent, Is.EqualTo(Messages.Account_Password_SameAsCurrent));
        });
    }

    [Test]
    public async Task ChangePassword_WhenFiveWrongCurrentPasswords_ShouldBlockEvenTheRightOne()
    {
        var created = await CreateAsync("remi.garnier", "Rémi Garnier");
        var remi = UserClient(created.User);
        for (var i = 0; i < 5; i++)
            await remi.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = $"mauvais-essai-{i}", NewPassword = NewPassword });

        var blocked = await remi.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });

        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    [Test]
    public async Task ChangePassword_WhenConfigurationOrEntraAccount_ShouldBeForbidden()
    {
        var entra = Client("7c9e6679-7425-40de-944b-e07fc1f90ae7", "claire@example.com", [UserRoles.DevOps]);
        var request = new PasswordChangeRequest { CurrentPassword = "Quelconque-2026", NewPassword = NewPassword };

        var asConfiguration = await _Admin.PostAsJsonAsync("/api/me/password", request);
        var configurationRefusal = await asConfiguration.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var asEntra = await entra.PostAsJsonAsync("/api/me/password", request);
        var entraRefusal = await asEntra.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var configurationAccount = await GetAsync<MyAccountDto>(_Admin, "/api/me/account");
        var entraAccount = await GetAsync<MyAccountDto>(entra, "/api/me/account");

        Assert.Multiple(() =>
        {
            Assert.That(asConfiguration.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(configurationRefusal!.Error!.Message, Is.EqualTo(Messages.Account_Error_NotLocalConfiguration));
            Assert.That(asEntra.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(entraRefusal!.Error!.Message, Is.EqualTo(Messages.Account_Error_NotLocalEntra));
            Assert.That(configurationAccount is { Kind: AccountKind.Configuration, Login: "admin" }, Is.True);
            Assert.That(entraAccount.Kind, Is.EqualTo(AccountKind.Entra));
            Assert.That(entraAccount.Profiles, Is.EqualTo(new[] { Profiles.AdminInfra }), "rôle DevOps du jeton");
        });
    }

    [Test]
    public async Task Login_WhenConfigurationAccount_ShouldStampLastLogin()
    {
        // "Sign-in: never" on My account for the configuration account (no row in the database). The successful
        // sign-in is traced in the log; My account reads back the last one.
        var secours = Client("local:secours", "secours", [UserRoles.DevOps]);
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        var before = await GetAsync<MyAccountDto>(secours, "/api/me/account");
        await web.PostAsJsonAsync("/api/auth/local/events", new LocalLoginEvent { Login = "secours", Ip = "10.0.0.9", Outcome = LocalLoginOutcome.Failed });
        var failedOnly = await GetAsync<MyAccountDto>(secours, "/api/me/account");
        var started = DateTimeOffset.UtcNow;
        await web.PostAsJsonAsync("/api/auth/local/events", new LocalLoginEvent { Login = "secours", Ip = "10.0.0.9", Outcome = LocalLoginOutcome.Succeeded });

        var after = await GetAsync<MyAccountDto>(secours, "/api/me/account");

        Assert.Multiple(() =>
        {
            Assert.That(before.LastLoginAt, Is.Null);
            Assert.That(failedOnly.LastLoginAt, Is.Null, "un échec n'est pas une connexion");
            Assert.That(after.LastLoginAt, Is.Not.Null.And.GreaterThanOrEqualTo(started.AddSeconds(-5)));
        });
    }

    [Test]
    public async Task CreateUser_WhenLoginIsReservedForAConfigurationAccount_ShouldRefuse()
    {
        var admin = await _Admin.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "admin", DisplayName = "Faux admin" });
        var rescue = await _Admin.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "secours", DisplayName = "Secours" });
        var other = await CreateAsync("tom.leroy", "Tom Leroy");
        var renamed = await _Admin.PutAsJsonAsync($"/api/rights/users/{other.User.Id}", new UserUpsertRequest { Login = "secours", DisplayName = "Tom Leroy" });
        var body = await admin.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(admin.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain("« admin »").And.Contain("configuration du serveur"));
            Assert.That(rescue.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(renamed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task SelfAdmin_WhenAdminRemovesOwnAdminInfra_ShouldRefuseUnlessAnotherSourceRemains()
    {
        var created = await CreateAsync("chef.infra", "Chef Infra");
        var direct = new { Id = await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, created.User.Id, Profiles.AdminInfra) };
        var chef = await ActivateAsync(created);

        var alone = await chef.DeleteAsync($"/api/rights/assignments/{direct.Id}");
        var aloneBody = await alone.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);

        // A group also gives them Infra admin: removing the direct assignment is allowed, leaving or deleting the group afterwards is not.
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Admins infra" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [created.User.Id] });
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.Group, PrincipalId = group.Id, Profile = Profiles.AdminInfra
        });
        // The group keeps them admin: nobody loses admin, the removal is done immediately.
        var directAgain = await chef.DeleteAsync($"/api/rights/assignments/{direct.Id}");
        var revoked = (await directAgain.Content.ReadFromJsonAsync<ApiResponse<RevokeResultDto>>(ApiFactory.Json))!.Data!;
        var leave = await chef.PutAsJsonAsync($"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [] });
        var deleteGroup = await chef.DeleteAsync($"/api/rights/groups/{group.Id}");
        var byOtherAdmin = await _Admin.DeleteAsync($"/api/rights/groups/{group.Id}");
        var audit = await GetAsync<AuditPage>(_Admin, "/api/audit?action=RightRevoke");

        Assert.Multiple(() =>
        {
            Assert.That(alone.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(aloneBody!.Error!.Message, Is.EqualTo("Vous ne pouvez pas retirer votre propre droit d'administration : demandez-le à un autre admin."));
            Assert.That(directAgain.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le groupe le garde admin");
            Assert.That(revoked.Pending, Is.False, "personne ne perd l'admin");
            Assert.That(leave.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(deleteGroup.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(byOtherAdmin.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), "un autre admin peut le demander, un troisième confirme");
            Assert.That(audit.Items.Any(e => !e.Success && e.Details == Messages.Account_Error_SelfAdmin), Is.True, "refus tracé");
        });
    }

    /// <summary>The removal is traced with the person's name, not only their identifier: search by name finds it.</summary>
    [Test]
    public async Task Revoke_WhenAdminRemovesARole_ShouldNameThePersonInTheAudit()
    {
        var created = await CreateAsync("nina.retrait", "Nina Retrait");
        var granted = await GrantAsync(created.User.Id, Profiles.LectureInfra);

        var revoked = await _Admin.DeleteAsync($"/api/rights/assignments/{granted.Id}");
        var audit = await GetAsync<AuditPage>(_Admin, "/api/audit?action=RightRevoke&search=Nina%20Retrait");

        Assert.Multiple(() =>
        {
            Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(audit.Items.Select(e => e.EntityName), Has.Some.EqualTo("Nina Retrait"));
        });
    }

    [Test]
    public async Task ResetPassword_WhenAdminResets_ShouldForceTheChangeAgainButNeverOnOwnAccount()
    {
        var created = await CreateAsync("eva.petit", "Eva Petit");
        await GrantAsync(created.User.Id, Profiles.Developpeur, ScopeType.Labo);
        var eva = await ActivateAsync(created);
        var chefAccount = await CreateAsync("chef.reset", "Chef Reset");
        await GrantAsync(chefAccount.User.Id, Profiles.AdminInfra);
        var chef = await ActivateAsync(chefAccount);

        var reset = await SendAsync<TemporaryPasswordDto>(chef, HttpMethod.Post, $"/api/rights/users/{created.User.Id}/password-reset", new { });
        var access = await GetAsync<EffectiveAccessDto>(eva, "/api/me/access");
        var labo = await eva.GetAsync("/api/labo/accueil");
        var own = await chef.PostAsync($"/api/rights/users/{chefAccount.User.Id}/password-reset", JsonContent.Create(new { }));
        var audit = await TextsAsync(_Admin, "/api/audit?action=PasswordReset");

        Assert.Multiple(() =>
        {
            Assert.That(reset.Password, Is.Not.EqualTo(created.Password));
            Assert.That(reset.User.MustChangePassword, Is.True);
            Assert.That(access is { MustChangePassword: true, Grants.Count: 0 }, Is.True, "plus aucun droit, session ouverte comprise");
            Assert.That(labo.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "son propre mot de passe se change dans « Mon compte »");
            Assert.That(audit, Does.Contain(created.User.Id), "réinitialisation tracée");
            Assert.That(audit.Any(t => t.Contains(reset.Password, StringComparison.Ordinal)), Is.False, "audité sans le mot de passe");
        });
    }

    /// <summary>The log reads in the person's language: details written as key and values, old rows kept as they are.</summary>
    [Test]
    public async Task GetAudit_WhenDetailsAreStoredNeutral_ShouldReadThemInTheLanguageOfThePerson()
    {
        var created = await CreateAsync("lea.journal", "Léa Journal");
        await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, $"/api/rights/users/{created.User.Id}/password-reset", new { });
        await SendAsync<SettingDto>(_Admin, HttpMethod.Put, $"/api/settings/{AuditSettings.SummaryDays.Key}", new SettingUpdateRequest { Value = "9" });
        using var reset = await _Admin.DeleteAsync($"/api/settings/{AuditSettings.SummaryDays.Key}");

        var french = await DetailsAsync("fr-FR");
        var english = await DetailsAsync("en-GB");

        Assert.Multiple(() =>
        {
            Assert.That(reset.IsSuccessStatusCode, Is.True);
            Assert.That(french[AuditActions.PasswordReset], Is.EqualTo("mot de passe provisoire, changement imposé"));
            Assert.That(english[AuditActions.PasswordReset], Is.EqualTo("temporary password, change required"));
            Assert.That(french[AuditActions.UserCreate], Is.EqualTo("login=lea.journal; mot de passe provisoire"));
            Assert.That(english[AuditActions.UserCreate], Is.EqualTo("login=lea.journal; temporary password"));
            Assert.That(french[AuditActions.SettingUpdate], Is.EqualTo("9 jours → 7 jours (réinitialisé)"), "la plus récente : le retour au défaut");
            Assert.That(english[AuditActions.SettingUpdate], Is.EqualTo("9 days → 7 days (reset)"));
        });
    }

    /// <summary>Detail of the most recent entry of each action, read in the requested language.</summary>
    private async Task<Dictionary<string, string?>> DetailsAsync(string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/audit?pageSize=200");
        request.Headers.AcceptLanguage.ParseAdd(language);
        var response = await _Admin.SendAsync(request);
        // The text as the API wrote it for this language (the client, for its part, rereads the pieces in its own language).
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
            .GroupBy(e => e.GetProperty("action").GetString()!)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.GetProperty("id").GetInt64()).First().GetProperty("details").GetString());
    }

    [Test]
    public async Task ViewAs_WhenAccountMustChangePassword_ShouldPreviewItsRightsReadOnly()
    {
        var created = await CreateAsync("zoe.marchand", "Zoé Marchand");
        await GrantAsync(created.User.Id, Profiles.Developpeur, ScopeType.Labo);

        using var accessRequest = ViewAs(HttpMethod.Get, "/api/me/access", created.User.Id);
        var seen = (await (await _Admin.SendAsync(accessRequest)).Content.ReadFromJsonAsync<ApiResponse<EffectiveAccessDto>>(ApiFactory.Json))!.Data!;
        using var accountRequest = ViewAs(HttpMethod.Get, "/api/me/account", created.User.Id);
        var account = (await (await _Admin.SendAsync(accountRequest)).Content.ReadFromJsonAsync<ApiResponse<MyAccountDto>>(ApiFactory.Json))!.Data!;
        using var changeRequest = ViewAs(HttpMethod.Post, "/api/me/password", created.User.Id);
        changeRequest.Content = JsonContent.Create(new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        var change = await _Admin.SendAsync(changeRequest);

        Assert.Multiple(() =>
        {
            Assert.That(seen is { ViewAs: true, MustChangePassword: true }, Is.True);
            Assert.That(seen.Spaces, Is.EqualTo(new[] { Spaces.Labo }), "aperçu des droits qui vaudront");
            Assert.That(account is { ViewAs: true, Login: "zoe.marchand", MustChangePassword: true }, Is.True);
            Assert.That(change.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "lecture seule");
        });
    }

    [Test]
    public async Task UpdateMyAccount_WhenPasswordChosen_ShouldChangeNameAndEmailOnly()
    {
        var created = await CreateAsync("max.duval", "Max Duval");
        var max = await ActivateAsync(created);

        var updated = await SendAsync<MyAccountDto>(max, HttpMethod.Put, "/api/me/account",
            new MyAccountUpdateRequest { DisplayName = "Maxime Duval", Email = "maxime.duval@example.com" });
        var invalid = await max.PutAsJsonAsync("/api/me/account", new MyAccountUpdateRequest { DisplayName = "Maxime Duval", Email = "pas-un-email" });
        var user = (await GetAsync<IReadOnlyList<UserDto>>(_Admin, "/api/rights/users")).Single(u => u.Id == created.User.Id);

        Assert.Multiple(() =>
        {
            Assert.That(updated is { DisplayName: "Maxime Duval", Email: "maxime.duval@example.com", Login: "max.duval" }, Is.True);
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(user is { DisplayName: "Maxime Duval", Login: "max.duval" }, Is.True, "l'identifiant reste à l'admin");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>
    ///     Operations hidden from the "running" lists: PBS verifications are by default, the person shows them again then hides them
    ///     again, hides a specific operation (removed when showing it again), and a request without a target or with two targets is refused.
    /// </summary>
    [Test]
    public async Task HiddenOperations_WhenPbsVerifyShownThenOneOperationHidden_ShouldKeepTheChoicesOfThePerson()
    {
        var initial = await GetAsync<MyHiddenOperationsDto>(_Admin, "/api/me/hidden-operations");
        var shown = await SendAsync<MyHiddenOperationsDto>(_Admin, HttpMethod.Put, "/api/me/hidden-operations", new MyHideOperationRequest { Kind = "pbs-verify", Hidden = false });
        var oneHidden = await SendAsync<MyHiddenOperationsDto>(_Admin, HttpMethod.Put, "/api/me/hidden-operations", new MyHideOperationRequest { Operation = "UPID:x", Hidden = true });
        var kindHidden = await SendAsync<MyHiddenOperationsDto>(_Admin, HttpMethod.Put, "/api/me/hidden-operations", new MyHideOperationRequest { Kind = "task:vzdump", Hidden = true });
        using var neither = await _Admin.PutAsJsonAsync("/api/me/hidden-operations", new MyHideOperationRequest { Hidden = true });
        using var both = await _Admin.PutAsJsonAsync("/api/me/hidden-operations", new MyHideOperationRequest { Kind = "a", Operation = "b", Hidden = true });
        var oneShown = await SendAsync<MyHiddenOperationsDto>(_Admin, HttpMethod.Put, "/api/me/hidden-operations", new MyHideOperationRequest { Operation = "UPID:x", Hidden = false });
        var back = await SendAsync<MyHiddenOperationsDto>(_Admin, HttpMethod.Put, "/api/me/hidden-operations", new MyHideOperationRequest { Kind = "pbs-verify", Hidden = true });
        var reset = await SendAsync<MyHiddenOperationsDto>(_Admin, HttpMethod.Put, "/api/me/hidden-operations", new MyHideOperationRequest { Kind = "task:vzdump", Hidden = false });

        Assert.Multiple(() =>
        {
            Assert.That(initial.Kinds, Is.EqualTo(new[] { "pbs-verify" }), "vérifications PBS masquées d'office");
            Assert.That(initial.DefaultKinds, Is.EqualTo(new[] { "pbs-verify" }));
            Assert.That(shown.Kinds, Is.Empty, "remontrées par la personne");
            Assert.That(oneHidden.Operations, Is.EqualTo(new[] { "UPID:x" }));
            Assert.That(kindHidden.Kinds, Is.EqualTo(new[] { "task:vzdump" }));
            Assert.That(neither.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(both.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(oneShown.Operations, Is.Empty);
            Assert.That(back.Kinds, Is.EquivalentTo(new[] { "pbs-verify", "task:vzdump" }), "retour à l'office : plus de ligne rangée");
            Assert.That(reset, Is.EqualTo(initial).Using<MyHiddenOperationsDto>((x, y) => x.Kinds.SequenceEqual(y.Kinds) && x.Operations.SequenceEqual(y.Operations)));
        });
    }

    /// <summary>
    ///     Grouped actions bar: at the bottom by default; the person's choice, stored like their language; the Settings default
    ///     for those who have not chosen; an unknown position refused.
    /// </summary>
    [Test]
    public async Task BulkBar_WhenChosenThenReset_ShouldFollowTheChoiceThenTheSettingsDefault()
    {
        var key = global::Entities.Settings.InterfaceSettings.BulkBarPosition.Key;
        var initial = await GetAsync<MyBulkBarDto>(_Admin, "/api/me/bulk-bar");
        var chosen = await SendAsync<MyBulkBarDto>(_Admin, HttpMethod.Put, "/api/me/bulk-bar", new MyBulkBarRequest { Position = "top" });
        var reread = await GetAsync<MyBulkBarDto>(_Admin, "/api/me/bulk-bar");
        using var unknown = await _Admin.PutAsJsonAsync("/api/me/bulk-bar", new MyBulkBarRequest { Position = "gauche" });
        var reset = await SendAsync<MyBulkBarDto>(_Admin, HttpMethod.Put, "/api/me/bulk-bar", new MyBulkBarRequest { Position = null });
        MyBulkBarDto followed;
        try
        {
            (await _Admin.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = "top" })).EnsureSuccessStatusCode();
            followed = await GetAsync<MyBulkBarDto>(_Admin, "/api/me/bulk-bar");
        }
        finally
        {
            (await _Admin.DeleteAsync($"/api/settings/{key}")).EnsureSuccessStatusCode();
        }

        Assert.Multiple(() =>
        {
            Assert.That(initial, Is.EqualTo(new MyBulkBarDto { Chosen = null, Default = "bottom", Effective = "bottom" }), "en bas d'office");
            Assert.That(chosen.Effective, Is.EqualTo("top"));
            Assert.That(reread, Is.EqualTo(new MyBulkBarDto { Chosen = "top", Default = "bottom", Effective = "top" }), "rangé pour la personne");
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(reset, Is.EqualTo(initial), "retour au défaut des Paramètres");
            Assert.That(followed, Is.EqualTo(new MyBulkBarDto { Chosen = null, Default = "top", Effective = "top" }), "défaut réglé dans Paramètres › Interface");
        });
    }

    /// <summary>Snapshot before an update: Yes by default, No retained for the person, going back to Yes removes the row.</summary>
    [Test]
    public async Task SnapshotBeforeUpdate_WhenChosenNoThenYes_ShouldBeRememberedThenBackToDefault()
    {
        var initial = await GetAsync<MySnapshotBeforeUpdateDto>(_Admin, "/api/me/snapshot-before-update");
        var no = await SendAsync<MySnapshotBeforeUpdateDto>(_Admin, HttpMethod.Put, "/api/me/snapshot-before-update", new MySnapshotBeforeUpdateRequest { Enabled = false });
        var reread = await GetAsync<MySnapshotBeforeUpdateDto>(_Admin, "/api/me/snapshot-before-update");
        var yes = await SendAsync<MySnapshotBeforeUpdateDto>(_Admin, HttpMethod.Put, "/api/me/snapshot-before-update", new MySnapshotBeforeUpdateRequest { Enabled = true });

        Assert.Multiple(() =>
        {
            Assert.That(initial, Is.EqualTo(new MySnapshotBeforeUpdateDto { Enabled = true, Default = true }), "Oui d'office");
            Assert.That(no.Enabled, Is.False);
            Assert.That(reread, Is.EqualTo(new MySnapshotBeforeUpdateDto { Enabled = false, Default = true }), "retenu pour la personne");
            Assert.That(yes, Is.EqualTo(initial));
        });
    }

    private async Task<TemporaryPasswordDto> CreateAsync(string login, string name) =>
        await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });

    private async Task<AssignmentDto> GrantAsync(string userId, string profile, ScopeType scope = ScopeType.All) =>
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = profile, ScopeType = scope
        });

    /// <summary>Account that replaced its temporary password: its rights are active.</summary>
    private async Task<HttpClient> ActivateAsync(TemporaryPasswordDto created)
    {
        var client = UserClient(created.User);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    /// <summary>Token as the interface signs it for an account of the Permissions page ("user:&lt;id&gt;", without role: everything comes
    /// from the database).</summary>
    private HttpClient UserClient(UserDto user) => Client("user:" + user.Id, user.Login, []);

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        _Clients.Add(client);
        return client;
    }

    private static HttpRequestMessage ViewAs(HttpMethod method, string url, string userId)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-Wilco-View-As", "user:" + userId);
        return request;
    }

    /// <summary>Same token as LocalApiTokenProvider on the interface side.</summary>
    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    /// <summary>All the texts of a JSON response, decoded ("+" arrives escaped as + in the raw JSON).</summary>
    private static async Task<IReadOnlyList<string>> TextsAsync(HttpClient client, string url)
    {
        using var document = JsonDocument.Parse(await client.GetStringAsync(url));
        var texts = new List<string>();
        void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    texts.Add(element.GetString()!);
                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                        Walk(property.Value);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        Walk(item);
                    break;
            }
        }

        Walk(document.RootElement);
        return texts;
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
