using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Break-glass accounts (Settings › Security) and mail address verified by a code (My account):
///     strong password shown once, Infra admin never Blocked, absent from Permissions, the last one kept, sign-in traced; code sent
///     (never returned nor written in the log), attempts counted, address verified.
/// </summary>
[TestFixture]
public sealed class BreakGlassIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private readonly CapturingSender _Sender = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Admin = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        // Verification code captured here rather than sent by the mail service.
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IVerificationCodeSender>();
            services.AddSingleton<IVerificationCodeSender>(_Sender);
        }));
        _Admin = _Api.CreateClient();
        _Admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("local:admin", "admin", [UserRoles.DevOps]));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Clients.ForEach(c => c.Dispose());
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task CreateBreakGlass_WhenCreated_ShouldShowAStrongPasswordOnceAndStayOutOfRights()
    {
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.a", DisplayName = "Secours A" });

        var methods = await _Admin.GetStringAsync("/api/signin-methods");
        var users = await GetAsync<IReadOnlyList<UserDto>>(_Admin, "/api/rights/users");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.UserCreate}");
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        var login = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.a", Password = created.Password });
        var verdict = await login.Content.ReadFromJsonAsync<ApiResponse<LocalLoginResult>>(ApiFactory.Json);
        var access = await GetAsync<EffectiveAccessDto>(_Admin, $"/api/rights/access/user:{created.Account.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(created.Password, Has.Length.EqualTo(24));
            Assert.That(PasswordPolicy.Validate(created.Password, "secours.a"), Is.Null);
            Assert.That(methods, Does.Contain("secours.a").And.Not.Contain(created.Password), "listé dans Sécurité, jamais avec son mot de passe");
            Assert.That(users.Select(u => u.Login), Does.Not.Contain("secours.a"), "absent de la page Droits");
            Assert.That(audit, Does.Contain("secours.a").And.Not.Contain(created.Password));
            Assert.That(verdict!.Data is { BreakGlass: true, Login: "secours.a" }, Is.True, "se connecte par le formulaire local");
            Assert.That(access is { BreakGlass: true, Blocked: false, MustChangePassword: false, MailToVerify: false }, Is.True);
            Assert.That(access.Profiles, Is.EqualTo(new[] { Profiles.AdminInfra }));
        });
    }

    [Test]
    public async Task BreakGlass_WhenBlockedOrManagedFromRights_ShouldRefuseAndStayAdmin()
    {
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.b", DisplayName = "Secours B" });
        var id = created.Account.Id;
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Bloqués " + id[..6] });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [id] });
        await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.Group, PrincipalId = group.Id, Profile = Profiles.Bloque });

        var direct = await _Admin.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = id, Profile = Profiles.Bloque });
        var disable = await _Admin.PutAsJsonAsync($"/api/rights/users/{id}",
            new UserUpsertRequest { Login = "secours.b", DisplayName = "Secours B", Enabled = false });
        var delete = await _Admin.DeleteAsync($"/api/rights/users/{id}");
        var access = await GetAsync<EffectiveAccessDto>(_Admin, $"/api/rights/access/user:{id}");

        Assert.Multiple(() =>
        {
            Assert.That(direct.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "Bloqué refusé");
            Assert.That(disable.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "pas désactivé depuis Droits");
            Assert.That(delete.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "pas supprimé depuis Droits");
            Assert.That(access is { Active: true, Blocked: false }, Is.True, "Bloqué par un groupe : sans effet");
            Assert.That(access.Profiles, Is.EqualTo(new[] { Profiles.AdminInfra }));
        });
    }

    [Test]
    public async Task Explain_WhenBreakGlass_ShouldSayAdminInfraOnEverything()
    {
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.x", DisplayName = "Secours X" });

        var explained = await GetAsync<AccessExplanationDto>(_Admin, $"/api/rights/explain/user:{created.Account.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(explained.SeesNothing, Is.False, "le compte de secours a Admin infra sur tout");
            Assert.That(explained.Sections.SelectMany(s => s.Lines).Select(l => l.Reason.RoleId), Has.Some.EqualTo(Profiles.AdminInfra));
        });
    }

    [Test]
    public async Task DeleteBreakGlass_WhenLastOne_ShouldRefuseAndAllowOnceAnotherExists()
    {
        var before = await GetAsync<SignInMethodsDto>(_Admin, "/api/signin-methods");
        foreach (var account in before.BreakGlassAccounts.Skip(1))
            await _Admin.DeleteAsync($"/api/signin-methods/break-glass/{account.Id}");
        var only = (before.BreakGlassAccounts.Count > 0 ? before.BreakGlassAccounts[0] : null)
                   ?? (await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
                       new BreakGlassRequest { Login = "secours.c", DisplayName = "Secours C" })).Account;

        var refused = await _Admin.DeleteAsync($"/api/signin-methods/break-glass/{only.Id}");
        var reason = await refused.Content.ReadFromJsonAsync<ApiResponse<bool?>>(ApiFactory.Json);
        await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.d", DisplayName = "Secours D" });
        var allowed = await _Admin.DeleteAsync($"/api/signin-methods/break-glass/{only.Id}");
        var after = await GetAsync<SignInMethodsDto>(_Admin, "/api/signin-methods");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(reason!.Error!.Message, Is.EqualTo(BreakGlassRules.DeleteRefusal(1)), "le refus dit sa raison");
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.BreakGlassAccounts.Select(a => a.Login), Is.EqualTo(new[] { "secours.d" }));
        });
    }

    [Test]
    public async Task DeleteBreakGlass_WhenAnotherRemains_ShouldDeleteItStopItsSignInAndAuditIt()
    {
        // Erasure end to end: an account
        // that has already been used (sign-in traced), with another one beside it, is erased; it can no longer get in, it leaves the list, the audit keeps it.
        var gone = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.g", DisplayName = "Secours G" });
        await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.h", DisplayName = "Secours H" });
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        await SendAsync<bool>(web, HttpMethod.Post, "/api/auth/local/events",
            new LocalLoginEvent { Login = "secours.g", Ip = "10.0.0.7", Outcome = LocalLoginOutcome.Succeeded });

        var deleted = await _Admin.DeleteAsync($"/api/signin-methods/break-glass/{gone.Account.Id}");
        var methods = await GetAsync<SignInMethodsDto>(_Admin, "/api/signin-methods");
        var login = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.g", Password = gone.Password });
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.UserDelete}");

        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(methods.BreakGlassAccounts.Select(a => a.Login), Does.Not.Contain("secours.g").And.Contain("secours.h"));
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "le compte effacé n'entre plus");
            Assert.That(audit, Does.Contain("secours.g"));
        });
    }

    [Test]
    public async Task RenewBreakGlass_WhenRenewed_ShouldOnlyAcceptTheNewPassword()
    {
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.e", DisplayName = "Secours E" });

        var renewed = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, $"/api/signin-methods/break-glass/{created.Account.Id}/password", new { });
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        var withOld = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.e", Password = created.Password });
        var withNew = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.e", Password = renewed.Password });

        Assert.Multiple(() =>
        {
            Assert.That(renewed.Password, Is.Not.EqualTo(created.Password));
            Assert.That(withOld.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(withNew.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task LoginEvent_WhenBreakGlassSignsIn_ShouldBeAuditedAsSuch()
    {
        await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.f", DisplayName = "Secours F" });
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);

        await SendAsync<bool>(web, HttpMethod.Post, "/api/auth/local/events",
            new LocalLoginEvent { Login = "secours.f", Ip = "10.0.0.9", Outcome = LocalLoginOutcome.Succeeded });
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.LocalLogin}");

        Assert.That(audit, Does.Contain("bris de glace"));
    }

    [Test]
    public async Task CreateApiToken_WhenBreakGlass_ShouldRefuseAndAuditTheRefusal()
    {
        // A break-glass account created itself an Infra admin token, never blocked, usable without alert.
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.j", DisplayName = "Secours J" });
        var rescue = Client("user:" + created.Account.Id, "secours.j", []);

        var create = await rescue.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "porte", Days = 7, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var list = await GetAsync<ApiTokenListDto>(rescue, "/api/me/tokens");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.ApiTokenCreate}");

        Assert.Multiple(() =>
        {
            Assert.That(create.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(list is { BreakGlass: true, Tokens.Count: 0 }, Is.True, "l'écran le dit, aucun jeton");
            Assert.That(audit, Does.Contain("compte de secours : aucune clé API/MCP"), "refus audité");
        });
    }

    [Test]
    public async Task ApiToken_WhenOwnedByABreakGlassAccount_ShouldBeRefused()
    {
        // Token created before the fix: refused at use (API and MCP go through the same check).
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.k", DisplayName = "Secours K" });
        var token = ApiTokenRules.Generate();
        await using (var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.ApiTokens.Add(new ApiTokenRow
            {
                OwnerId = "user:" + created.Account.Id, OwnerLogin = "secours.k", Name = "ancien", Hash = ApiTokenRules.Hash(token),
                Hint = ApiTokenRules.Hint(token), Roles = "", Groups = "", CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
            });
            await db.SaveChangesAsync();
        }

        using var client = _Api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var account = await client.GetAsync("/api/me/account");
        var datacenters = await client.GetAsync("/api/datacenters");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.AccessDenied}");

        Assert.Multiple(() =>
        {
            Assert.That(account.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(datacenters.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(audit, Does.Contain("d'un compte de secours"), "refus audité");
        });
    }

    [Test]
    public async Task BreakGlassSession_WhenChangingItsPasswordOrManagingEmergencyAccounts_ShouldRefuseAndKeepTheVaultPassword()
    {
        // Other lasting accesses: its own password (the one in the vault would no longer be valid), a new break-glass account, a renewal.
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.l", DisplayName = "Secours L" });
        var rescue = Client("user:" + created.Account.Id, "secours.l", []);

        var password = await rescue.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        var another = await rescue.PostAsJsonAsync("/api/signin-methods/break-glass", new BreakGlassRequest { Login = "secours.m", DisplayName = "Secours M" });
        var renew = await rescue.PostAsJsonAsync($"/api/signin-methods/break-glass/{created.Account.Id}/password", new { });
        var web = Client("service:web", "web", [UserRoles.WilcoWeb]);
        var vault = await web.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.l", Password = created.Password });
        var methods = await GetAsync<SignInMethodsDto>(_Admin, "/api/signin-methods");

        Assert.Multiple(() =>
        {
            Assert.That(password.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "mot de passe du coffre gardé");
            Assert.That(another.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(renew.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(vault.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le mot de passe du coffre vaut toujours");
            Assert.That(methods.BreakGlassAccounts.Select(a => a.Login), Does.Not.Contain("secours.m"));
        });
    }

    /// <summary>The refusal to delete one's own break-glass account is traced, like the other refusals.</summary>
    [Test]
    public async Task DeleteBreakGlass_WhenFromItsOwnSession_ShouldRefuseAndAuditTheRefusal()
    {
        var created = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.n", DisplayName = "Secours N" });
        await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.o", DisplayName = "Secours O" });
        var rescue = Client("user:" + created.Account.Id, "secours.n", []);

        var deleted = await rescue.DeleteAsync($"/api/signin-methods/break-glass/{created.Account.Id}");
        var audit = await GetAsync<AuditPage>(_Admin, $"/api/audit?action={AuditActions.UserDelete}&search=Secours%20N");

        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(audit.Items.Any(e => !e.Success && e.EntityId == created.Account.Id), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task VerifyEmail_WhenRightCodeAfterAWrongOne_ShouldVerifyTheAddressWithoutEverShowingTheCode()
    {
        var (user, client) = await ActiveUserAsync("nina.roux", "Nina Roux");
        var before = await GetAsync<EffectiveAccessDto>(client, "/api/me/access");

        var sent = await SendAsync<EmailCodeSentDto>(client, HttpMethod.Post, "/api/me/email/code", new EmailCodeRequest { Email = "nina.roux@example.com" });
        var code = _Sender.Codes["nina.roux@example.com"];
        var wrong = await client.PostAsJsonAsync("/api/me/email/verify", new EmailVerifyRequest { Code = code == "000000" ? "111111" : "000000" });
        var wrongBody = await wrong.Content.ReadFromJsonAsync<ApiResponse<MyAccountDto>>(ApiFactory.Json);
        var verified = await SendAsync<MyAccountDto>(client, HttpMethod.Post, "/api/me/email/verify", new EmailVerifyRequest { Code = code });
        var after = await GetAsync<EffectiveAccessDto>(client, "/api/me/access");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.EmailVerification}");

        Assert.Multiple(() =>
        {
            Assert.That(before.MailToVerify, Is.True, "compte local sans adresse vérifiée : invité à le faire");
            Assert.That(sent.SentTo, Is.EqualTo("n•••@example.com"));
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(wrongBody!.Error!.Message, Does.Contain("4"), "essais restants");
            Assert.That(verified.Email, Is.EqualTo("nina.roux@example.com"));
            Assert.That(verified.EmailVerifiedAt, Is.Not.Null);
            Assert.That(after.MailToVerify, Is.False);
            Assert.That(audit, Does.Contain(user.Id).And.Not.Contain(code));
        });
    }

    [Test]
    public async Task SendEmailCode_WhenAskedTwiceAtOnce_ShouldSendOneMailAndKeepItsCodeValid()
    {
        var (_, client) = await ActiveUserAsync("eva.petit", "Eva Petit");
        var asked = new EmailCodeRequest { Email = "eva.petit@example.com" };

        // Double click: two requests at the same time, a single mail, and the received code is the valid one.
        var both = await Task.WhenAll(SendAsync<EmailCodeSentDto>(client, HttpMethod.Post, "/api/me/email/code", asked),
            SendAsync<EmailCodeSentDto>(client, HttpMethod.Post, "/api/me/email/code", asked));
        var code = _Sender.Codes["eva.petit@example.com"];
        var verified = await SendAsync<MyAccountDto>(client, HttpMethod.Post, "/api/me/email/verify", new EmailVerifyRequest { Code = code });

        Assert.Multiple(() =>
        {
            Assert.That(_Sender.Sent["eva.petit@example.com"], Is.EqualTo(1), "un seul mail pour deux clics");
            Assert.That(both.Count(c => c.AlreadySent), Is.EqualTo(1), "l'autre réponse dit « déjà envoyé »");
            Assert.That(both.Single(c => c.AlreadySent).RetryAfterSeconds, Is.GreaterThan(0));
            Assert.That(verified.EmailVerifiedAt, Is.Not.Null, "le code du mail unique est le bon");
        });
    }

    [Test]
    public async Task SendEmailCode_WhenAddressCorrectedRightAfter_ShouldSendToTheNewAddressAtOnce()
    {
        var (_, client) = await ActiveUserAsync("sam.petit", "Sam Petit");
        await SendAsync<EmailCodeSentDto>(client, HttpMethod.Post, "/api/me/email/code", new EmailCodeRequest { Email = "sam.petti@example.com" });
        var corrected = await SendAsync<EmailCodeSentDto>(client, HttpMethod.Post, "/api/me/email/code", new EmailCodeRequest { Email = "sam.petit@example.com" });

        Assert.Multiple(() =>
        {
            Assert.That(corrected.AlreadySent, Is.False, "faute de frappe corrigée : pas d'attente");
            Assert.That(_Sender.Codes.ContainsKey("sam.petit@example.com"), Is.True);
        });
    }

    [Test]
    public async Task VerifyEmail_WhenAttemptsExhausted_ShouldAskForANewCode()
    {
        var (_, client) = await ActiveUserAsync("paul.henry", "Paul Henry");
        await SendAsync<EmailCodeSentDto>(client, HttpMethod.Post, "/api/me/email/code", new EmailCodeRequest { Email = "paul.henry@example.com" });
        var code = _Sender.Codes["paul.henry@example.com"];
        var wrongCode = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/api/me/email/verify", new EmailVerifyRequest { Code = wrongCode });
        var late = await client.PostAsJsonAsync("/api/me/email/verify", new EmailVerifyRequest { Code = code });
        var account = await GetAsync<MyAccountDto>(client, "/api/me/account");

        Assert.Multiple(() =>
        {
            Assert.That(late.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "le bon code ne vaut plus");
            Assert.That(account.EmailVerifiedAt, Is.Null);
        });
    }

    [Test]
    public async Task SendEmailCode_WhenAddressMissing_ShouldRefuse()
    {
        var (_, client) = await ActiveUserAsync("lea.morel", "Léa Morel");

        var response = await client.PostAsJsonAsync("/api/me/email/code", new EmailCodeRequest { Email = " " });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Account of the Permissions page that replaced its temporary password.</summary>
    private async Task<(UserDto User, HttpClient Client)> ActiveUserAsync(string login, string name)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = name });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return (created.User, client);
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, name, roles));
        _Clients.Add(client);
        return client;
    }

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

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    /// <summary>Test sending channel: keeps the last code per address and counts the mails.</summary>
    private sealed class CapturingSender : IVerificationCodeSender
    {
        public ConcurrentDictionary<string, string> Codes { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Mails sent per address.</summary>
        public ConcurrentDictionary<string, int> Sent { get; } = new(StringComparer.OrdinalIgnoreCase);

        public VerificationChannel Channel => VerificationChannel.Mail;

        public Task<string?> SendAsync(string destination, string code, int minutes, AppUser author, CancellationToken ct)
        {
            Codes[destination] = code;
            Sent.AddOrUpdate(destination, 1, (_, n) => n + 1);
            return Task.FromResult<string?>(null);
        }

        public Task<bool> ReadyAsync(CancellationToken ct) => Task.FromResult(true);
    }
}
