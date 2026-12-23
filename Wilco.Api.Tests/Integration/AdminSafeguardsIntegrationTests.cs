using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Security: admin actions done from a break-glass session (mail to admins, audit only without a mail service); removal of an
///     admin role confirmed by another admin (single-use link received by mail, or Permissions page), request expired after 24 h.
/// </summary>
[TestFixture]
public sealed partial class AdminSafeguardsIntegrationTests
{
    private const string NewPassword = "Bleu-Horizon-2026";

    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly CapturingMail _Mail = new();
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Admin = null!;
    private readonly List<HttpClient> _Clients = [];

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Notifications:PublicUrl"] = "https://wilco.test"
        });
        // Mails captured here rather than handed to an SMTP server.
        _Api = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMailSender>();
            services.AddSingleton<IMailSender>(_Mail);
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
    public async Task BreakGlassGestures_WhenMailIsSetUp_ShouldMailTheAdminsAndMarkTheAudit()
    {
        await AdminAsync("chef.secours", "chef.secours@example.com");
        var rescue = await RescueSessionAsync("secours.mail");
        await SetSmtpAsync(true);
        var before = _Mail.To("chef.secours@example.com").Count;

        var created = await SendAsync<TemporaryPasswordDto>(rescue, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "cree.secours", DisplayName = "Créé en secours", Enabled = true });
        await SendAsync<AssignmentDto>(rescue, HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = Profiles.LectureInfra });
        await SendAsync<UserDto>(rescue, HttpMethod.Put, $"/api/rights/users/{created.User.Id}",
            new UserUpsertRequest { Login = "cree.secours", DisplayName = "Créé en secours", Enabled = false });
        var deleted = await rescue.DeleteAsync($"/api/rights/users/{created.User.Id}");
        var mails = _Mail.To("chef.secours@example.com").Skip(before).ToList();
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.RightGrant}");

        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK), "le secours peut toujours tout faire");
            Assert.That(mails.Select(m => m.Subject), Is.EqualTo(new[]
            {
                "Session de secours : Compte créé", "Session de secours : Rôle donné", "Session de secours : Compte modifié", "Session de secours : Compte supprimé"
            }));
            Assert.That(mails[1].Text, Does.Contain("secours.mail").And.Contain("Créé en secours"));
            Assert.That(audit, Does.Contain(BreakGlassRules.AuditMark));
        });
    }

    [Test]
    public async Task BreakGlassGesture_WhenNoMailIsSetUp_ShouldOnlyBeAudited()
    {
        await AdminAsync("chef.sansmail", "chef.sansmail@example.com");
        var rescue = await RescueSessionAsync("secours.sansmail");
        await SetSmtpAsync(false);
        var before = _Mail.All.Count;

        await SendAsync<TemporaryPasswordDto>(rescue, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "cree.sansmail", DisplayName = "Créé sans messagerie", Enabled = true });
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.UserCreate}");

        Assert.Multiple(() =>
        {
            Assert.That(_Mail.All.Count, Is.EqualTo(before), "aucun mail");
            Assert.That(audit, Does.Contain("cree.sansmail").And.Contain(BreakGlassRules.AuditMark));
        });
    }

    [Test]
    public async Task OrdinaryGesture_WhenNotFromARescueSession_ShouldNotMailTheAdmins()
    {
        await AdminAsync("chef.ordinaire", "chef.ordinaire@example.com");
        await SetSmtpAsync(true);
        var before = _Mail.All.Count;

        await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = "cree.ordinaire", DisplayName = "Créé normalement", Enabled = true });

        Assert.That(_Mail.All.Count, Is.EqualTo(before));
    }

    // ------------------------------------------------------------------------------------------- Removal of an admin role

    [Test]
    public async Task RevokeAdmin_WhenAnotherAdminConfirmsByTheMailLink_ShouldRemoveTheRoleOnlyThen()
    {
        var (requester, _) = await ActiveAdminAsync("dem.lien", "dem.lien@example.com");
        var (_, confirmerUser) = await ActiveAdminAsync("conf.lien", "conf.lien@example.com");
        var confirmer = UserClient(confirmerUser);
        var target = await AdminAsync("cible.lien", "cible.lien@example.com");
        await SetSmtpAsync(true);
        var assignment = await AdminAssignmentAsync(target.Id);

        var result = await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
        var stillThere = await AssignmentExistsAsync(assignment.Id);
        var token = LinkToken(_Mail.To("conf.lien@example.com")[^1]);
        var byRequester = await requester.PostAsJsonAsync($"/api/rights/admin-revocations/{result.Request!.Id}/confirm", new { });
        var confirmed = await SendAsync<AdminRevocationDto>(confirmer, HttpMethod.Post, "/api/rights/admin-revocations/link/confirm",
            new AdminRevocationLinkRequest { Token = token });
        var reused = await confirmer.PostAsJsonAsync("/api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = token });
        var audit = await _Admin.GetStringAsync("/api/audit?search=cible.lien");

        Assert.Multiple(async () =>
        {
            Assert.That(result is { Pending: true, Request.Status: AdminRevocationStatus.Pending, Request.Mine: true }, Is.True);
            Assert.That(stillThere, Is.True, "rien n'est retiré à la demande");
            Assert.That(_Mail.To("dem.lien@example.com").Any(m => m.Subject.StartsWith("Retrait d'admin", StringComparison.Ordinal)), Is.False,
                "le demandeur ne reçoit pas de lien");
            Assert.That(byRequester.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "le demandeur ne confirme pas lui-même");
            Assert.That(await ErrorAsync(byRequester), Is.EqualTo(Messages.Rights_Revocation_Error_Requester));
            Assert.That(confirmed.Status, Is.EqualTo(AdminRevocationStatus.Confirmed));
            Assert.That(await AssignmentExistsAsync(assignment.Id), Is.False, "retiré à la confirmation");
            Assert.That(reused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "lien à usage unique");
            Assert.That(await ErrorAsync(reused), Is.EqualTo(Messages.Rights_Revocation_Error_LinkUsed));
            Assert.That(audit, Does.Contain(AuditActions.RightRevokeRequest).And.Contain(AuditActions.RightRevokeConfirm).And.Contain(AuditActions.RightRevoke));
        });
    }

    /// <summary>The DroitUnique migration erased the targeted duplicate; the confirmed removal takes away the kept twin.</summary>
    [Test]
    public async Task RevokeAdmin_WhenTheTargetedDuplicateWasRemoved_ShouldRemoveTheIdenticalRight()
    {
        var (requester, _) = await ActiveAdminAsync("dem.jumeau", null);
        var (confirmer, _) = await ActiveAdminAsync("conf.jumeau", null);
        var target = await AdminAsync("cible.jumeau", "cible.jumeau@example.com");
        var assignment = await AdminAssignmentAsync(target.Id);
        var result = await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
        await using (var db = await Db())
            await db.AdminRevocations.Where(r => r.Id == result.Request!.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.AssignmentId, assignment.Id + 1_000_000));

        var confirmed = await SendAsync<AdminRevocationDto>(confirmer, HttpMethod.Post, $"/api/rights/admin-revocations/{result.Request!.Id}/confirm", new { });

        Assert.That(confirmed.Status, Is.EqualTo(AdminRevocationStatus.Confirmed));
        Assert.That(await AssignmentExistsAsync(assignment.Id), Is.False, "le plus ancien des jumeaux ne reste pas");
    }

    [Test]
    public async Task RevokeAdminLink_WhenExpired_ShouldRefuseKeepTheRoleAndAuditTheExpiry()
    {
        var (requester, _) = await ActiveAdminAsync("dem.expire", "dem.expire@example.com");
        var (_, confirmerUser) = await ActiveAdminAsync("conf.expire", "conf.expire@example.com");
        var target = await AdminAsync("cible.expire", null);
        await SetSmtpAsync(true);
        var assignment = await AdminAssignmentAsync(target.Id);
        var result = await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
        var token = LinkToken(_Mail.To("conf.expire@example.com")[^1]);
        await using (var db = await Db())
            await db.AdminRevocations.Where(r => r.Id == result.Request!.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));

        var late = await UserClient(confirmerUser).PostAsJsonAsync("/api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = token });
        var pending = await GetAsync<IReadOnlyList<AdminRevocationDto>>(_Admin, "/api/rights/admin-revocations");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.RightRevokeExpire}");

        Assert.Multiple(async () =>
        {
            Assert.That(late.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await ErrorAsync(late), Is.EqualTo(Messages.Rights_Revocation_Error_Expired));
            Assert.That(await AssignmentExistsAsync(assignment.Id), Is.True, "le rôle reste");
            Assert.That(pending.Select(p => p.Id), Does.Not.Contain(result.Request!.Id));
            Assert.That(audit, Does.Contain("cible.expire"));
        });
    }

    /// <summary>A request lapsed without confirmation: the engine round marks it "expired", once, and only the admin who made it sees it in their bell.</summary>
    [Test]
    public async Task ExpireDueAsync_WhenARequestExpiredUnconfirmed_ShouldTellTheRequesterOnceInTheBell()
    {
        var (requester, _) = await ActiveAdminAsync("dem.cloche", null);
        var (other, _) = await ActiveAdminAsync("conf.cloche", null);
        var target = await AdminAsync("cible.cloche", null);
        var assignment = await AdminAssignmentAsync(target.Id);
        var result = await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
        await using (var db = await Db())
            await db.AdminRevocations.Where(r => r.Id == result.Request!.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var rights = _Api.Services.GetRequiredService<IRightsService>();

        await rights.ExpireDueAsync(CancellationToken.None);
        await rights.ExpireDueAsync(CancellationToken.None);
        var mine = await GetAsync<BellDto>(requester, "/api/bell");
        var theirs = await GetAsync<BellDto>(other, "/api/bell");
        var audit = await _Admin.GetStringAsync($"/api/audit?action={AuditActions.RightRevokeExpire}");

        const string Expired = "a expiré sans confirmation";
        Assert.Multiple(() =>
        {
            Assert.That(mine.Items.Count(i => i.Title.Contains(Expired, StringComparison.Ordinal)), Is.EqualTo(1), "une seule ligne chez le demandeur");
            Assert.That(mine.Items.First(i => i.Title.Contains(Expired, StringComparison.Ordinal)).Family, Is.EqualTo(BellFamily.Admin));
            Assert.That(theirs.Items.Any(i => i.Title.Contains(Expired, StringComparison.Ordinal)), Is.False, "l'autre admin n'est pas prévenu");
            Assert.That(audit, Does.Contain("cible.cloche"), "tracée");
        });
    }

    [Test]
    public async Task RevokeAdminLink_WhenUsedByAnotherAdmin_ShouldRefuse()
    {
        var (requester, _) = await ActiveAdminAsync("dem.autre", "dem.autre@example.com");
        await ActiveAdminAsync("conf.autre", "conf.autre@example.com");
        var (thief, _) = await ActiveAdminAsync("voleur.autre", null);
        var target = await AdminAsync("cible.autre", null);
        await SetSmtpAsync(true);
        var assignment = await AdminAssignmentAsync(target.Id);
        await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
        var token = LinkToken(_Mail.To("conf.autre@example.com")[^1]);

        var stolen = await thief.PostAsJsonAsync("/api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = token });
        var read = await thief.PostAsJsonAsync("/api/rights/admin-revocations/link", new AdminRevocationLinkRequest { Token = token });

        Assert.Multiple(async () =>
        {
            Assert.That(stolen.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await ErrorAsync(stolen), Is.EqualTo(Messages.Rights_Revocation_Error_Link));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la demande d'un autre lien n'est pas dite");
            Assert.That(await AssignmentExistsAsync(assignment.Id), Is.True);
        });
    }

    [Test]
    public async Task RevokeAdmin_WhenRefusedInTheRightsPageOrAnOrdinaryRole_ShouldKeepItOrRemoveAtOnce()
    {
        // Without a mail service: the request is handled in the Permissions page; an ordinary role is always removed immediately.
        await SetSmtpAsync(false);
        var (requester, _) = await ActiveAdminAsync("dem.refus", null);
        var target = await AdminAsync("cible.refus", null);
        var assignment = await AdminAssignmentAsync(target.Id);
        var reader = await SendAsync<AssignmentDto>(_Admin, HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = target.Id, Profile = Profiles.LectureInfra });

        var request = (await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { })).Request!;
        var listed = await GetAsync<IReadOnlyList<AdminRevocationDto>>(_Admin, "/api/rights/admin-revocations");
        var refused = await SendAsync<AdminRevocationDto>(_Admin, HttpMethod.Post, $"/api/rights/admin-revocations/{request.Id}/refuse", new { });
        var ordinary = await SendAsync<RevokeResultDto>(requester, HttpMethod.Delete, $"/api/rights/assignments/{reader.Id}", new { });

        Assert.Multiple(async () =>
        {
            Assert.That(listed.Single(r => r.Id == request.Id) is { Mine: false, PrincipalName: "cible.refus" }, Is.True, "les autres admins la voient");
            Assert.That(refused.Status, Is.EqualTo(AdminRevocationStatus.Refused));
            Assert.That(await AssignmentExistsAsync(assignment.Id), Is.True, "refusée : le rôle reste");
            Assert.That(ordinary.Pending, Is.False);
            Assert.That(await AssignmentExistsAsync(reader.Id), Is.False);
        });
    }

    [Test]
    public async Task RevokeAdmin_WhenFromARescueSession_ShouldAlsoWaitForAnotherAdminAndSendTheRescueMail()
    {
        await ActiveAdminAsync("conf.secours", "conf.secours@example.com");
        var rescue = await RescueSessionAsync("secours.retrait");
        var target = await AdminAsync("cible.secours", null);
        await SetSmtpAsync(true);
        var assignment = await AdminAssignmentAsync(target.Id);
        var before = _Mail.To("conf.secours@example.com").Count;

        var result = await SendAsync<RevokeResultDto>(rescue, HttpMethod.Delete, $"/api/rights/assignments/{assignment.Id}", new { });
        var mails = _Mail.To("conf.secours@example.com").Skip(before).Select(m => m.Subject).ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(result.Pending, Is.True);
            Assert.That(await AssignmentExistsAsync(assignment.Id), Is.True);
            Assert.That(mails, Has.Some.StartsWith("Retrait d'admin à confirmer").And.Some.StartsWith("Session de secours"));
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Active Infra admin (temporary password already changed): their session and account.</summary>
    private async Task<(HttpClient Client, UserDto User)> ActiveAdminAsync(string login, string? email)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = email, Enabled = true });
        await RightsSeed.GrantAsync(_Api.Services, PrincipalType.User, created.User.Id, Profiles.AdminInfra);
        var client = UserClient(created.User);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return (client, created.User);
    }

    private HttpClient UserClient(UserDto user) => Client(AccountRules.LocalPrefix + user.Id, user.Login, []);

    private async Task<AssignmentDto> AdminAssignmentAsync(string userId) =>
        (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Single(a => a.PrincipalId == userId && a.Profile == Profiles.AdminInfra);

    private async Task<bool> AssignmentExistsAsync(long id)
    {
        await using var db = await Db();
        return await db.RoleAssignments.AnyAsync(a => a.Id == id);
    }

    private Task<WilcoDbContext> Db() => _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    /// <summary>Token of the personal link of a request mail ("…/droits?removal=…").</summary>
    private static string LinkToken(OutgoingMail mail) => Uri.UnescapeDataString(LinkPattern().Match(mail.Text).Groups[1].Value);

    [GeneratedRegex(@"removal=([A-Za-z0-9_\-%]+)")]
    private static partial Regex LinkPattern();

    private static async Task<string?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message;

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    /// <summary>Account of the Permissions page with an address, Infra admin on everything.</summary>
    private async Task<UserDto> AdminAsync(string login, string? email)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = email, Enabled = true });
        await RightsSeed.GrantAsync(_Api.Services, PrincipalType.User, created.User.Id, Profiles.AdminInfra);
        return created.User;
    }

    /// <summary>Session of a break-glass account (created by the configuration admin).</summary>
    private async Task<HttpClient> RescueSessionAsync(string login)
    {
        var rescue = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = login, DisplayName = login });
        return Client(AccountRules.LocalPrefix + rescue.Account.Id, login, []);
    }

    private async Task SetSmtpAsync(bool enabled)
    {
        var response = await _Admin.PutAsJsonAsync($"/api/integrations/{IntegrationType.Smtp}", new IntegrationUpsertRequest
        {
            Enabled = enabled, Url = "smtp.example.com", Port = 25,
            Options = new IntegrationOptions { FromAddress = "wilco@example.com", Security = SmtpSecurity.None }
        }, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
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
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{method} {url} : {body?.Error?.Message}");
        return body!.Data!;
    }

    /// <summary>Delivered mails, per recipient.</summary>
    private sealed class CapturingMail : IMailSender
    {
        private readonly ConcurrentQueue<OutgoingMail> _Sent = new();

        public IReadOnlyList<OutgoingMail> All => [.. _Sent];

        public IReadOnlyList<OutgoingMail> To(string address) => [.. _Sent.Where(m => m.To.Contains(address, StringComparer.OrdinalIgnoreCase))];

        public Task SendAsync(IntegrationSettings smtp, OutgoingMail mail, CancellationToken ct)
        {
            _Sent.Enqueue(mail);
            return Task.CompletedTask;
        }
    }
}
