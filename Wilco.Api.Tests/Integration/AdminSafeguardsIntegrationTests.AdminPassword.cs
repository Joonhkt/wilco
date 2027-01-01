using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Admin password reset with a mail service: it goes to the account's verified address, never displayed; an
///     address changed by another admin is no longer verified and receives nothing.
/// </summary>
public sealed partial class AdminSafeguardsIntegrationTests
{
    [Test]
    public async Task ResetAdminPassword_WhenItsAddressIsVerified_ShouldMailItAndNeverShowIt()
    {
        await SetSmtpAsync(true);
        var target = await AdminAsync("mdp.mail", "mdp.mail@example.com");
        await VerifyAddressAsync(target.Id);

        var response = await _Admin.PostAsJsonAsync($"/api/rights/users/{target.Id}/password-reset", new { });
        var raw = await response.Content.ReadAsStringAsync();
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json);
        var mail = _Mail.To("mdp.mail@example.com") is [.., var last] ? last : null;
        var password = mail is null ? "" : SentPassword().Match(mail.Text).Groups[1].Value;
        await using var db = await Db();
        var hash = await db.Users.Where(u => u.Id == target.Id).Select(u => u.PasswordHash).SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), raw);
            Assert.That(body?.Data is { SentByMail: true, Password: "" }, Is.True, "l'écran dit « envoyé », sans le secret");
            Assert.That(mail?.Subject, Is.EqualTo("Votre mot de passe provisoire"));
            Assert.That(password, Is.Not.Empty);
            Assert.That(LocalPasswordHasher.Verify(password, hash), Is.True, "le mail porte le nouveau mot de passe");
            Assert.That(raw, Does.Not.Contain(password), "jamais rendu par l'API");
        });
    }

    [Test]
    public async Task ResetAdminPassword_WhenAnotherAdminChangedItsAddress_ShouldWaitAndMailNothingToTheNewAddress()
    {
        await SetSmtpAsync(true);
        await ActiveAdminAsync("mdp.conf2", "mdp.conf2@example.com");
        var target = await AdminAsync("mdp.change", "mdp.change@example.com");
        await VerifyAddressAsync(target.Id);
        var before = _Mail.To("mdp.conf2@example.com").Count;

        await SendAsync<UserDto>(_Admin, HttpMethod.Put, $"/api/rights/users/{target.Id}",
            new UserUpsertRequest { Login = target.Login, DisplayName = target.DisplayName, Email = "pirate@example.com", Enabled = true });
        var response = await _Admin.PostAsJsonAsync($"/api/rights/users/{target.Id}/password-reset", new { });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), body?.Error?.Message);
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.AdminConfirmationPending));
            Assert.That(_Mail.To("pirate@example.com"), Is.Empty, "une adresse posée par un autre n'est pas vérifiée : rien n'y part");
            Assert.That(_Mail.To("mdp.conf2@example.com").Skip(before).Select(m => m.Subject),
                Has.Some.StartsWith("Mot de passe d'un admin à réinitialiser"), "l'autre admin reçoit la demande");
        });
    }

    // The verified address receives the temporary password of an admin: a stolen key must not move it, nor silence the owner.
    [Test]
    public async Task OwnAccount_WhenWrittenByAKeyWithAllRights_ShouldBeRefused()
    {
        await SetSmtpAsync(true);
        var (owner, user) = await ActiveAdminAsync("cle.volee", "cle.volee@example.com");
        await VerifyAddressAsync(user.Id);
        var created = await SendAsync<ApiTokenCreatedDto>(owner, HttpMethod.Post, "/api/me/tokens",
            new ApiTokenCreateRequest { Name = "stolen", Days = 7, Scope = ApiTokenScopes.WriteAll });
        using var key = _Api.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created.Token);

        var refused = new Dictionary<string, HttpStatusCode>
        {
            ["code"] = (await key.PostAsJsonAsync("/api/me/email/code", new EmailCodeRequest { Email = "thief@example.com" })).StatusCode,
            ["verify"] = (await key.PostAsJsonAsync("/api/me/email/verify", new EmailVerifyRequest { Code = "000000" })).StatusCode,
            ["account"] = (await key.PutAsJsonAsync("/api/me/account", new MyAccountUpdateRequest { DisplayName = "x", Email = "thief@example.com" })).StatusCode,
            ["password"] = (await key.PostAsJsonAsync("/api/me/password", new PasswordChangeRequest { CurrentPassword = NewPassword, NewPassword = "Vert-Matin-2026" })).StatusCode,
            ["webhook"] = (await key.PutAsJsonAsync("/api/bell/destinations/webhook", new PersonalWebhookRequest { Url = "https://thief.example.test/" })).StatusCode,
            ["teams"] = (await key.PutAsync("/api/bell/destinations/teams", null)).StatusCode,
            ["removal"] = (await key.DeleteAsync($"/api/bell/destinations/{NotificationRoute.Webhook}")).StatusCode,
            ["test"] = (await key.PostAsync($"/api/bell/destinations/{NotificationRoute.Webhook}/test", null)).StatusCode
        };
        var read = await key.GetAsync("/api/me/account");
        await using var db = await Db();
        var address = await db.Users.Where(u => u.Id == user.Id).Select(u => u.Email).SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(refused.Where(r => r.Value != HttpStatusCode.Forbidden), Is.Empty, "doors open to a key");
            Assert.That(_Mail.To("thief@example.com"), Is.Empty);
            Assert.That(address, Is.EqualTo("cle.volee@example.com"));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK), "reading stays open");
        });
    }

    [Test]
    public async Task Email_WhenItChanges_ShouldTellThePreviousAddressWhoeverChangesIt()
    {
        await SetSmtpAsync(true);
        var (owner, user) = await ActiveAdminAsync("adresse.suivie", "suivie.1@example.com");

        await SendAsync<MyAccountDto>(owner, HttpMethod.Put, "/api/me/account", new MyAccountUpdateRequest { DisplayName = "Suivie", Email = "suivie.2@example.com" });
        await SendAsync<EmailCodeSentDto>(owner, HttpMethod.Post, "/api/me/email/code", new EmailCodeRequest { Email = "suivie.3@example.com" });
        await SendAsync<MyAccountDto>(owner, HttpMethod.Post, "/api/me/email/verify",
            new EmailVerifyRequest { Code = SentCode().Match(_Mail.To("suivie.3@example.com")[^1].Text).Value });
        await SendAsync<UserDto>(_Admin, HttpMethod.Put, $"/api/rights/users/{user.Id}",
            new UserUpsertRequest { Login = user.Login, DisplayName = user.DisplayName, Email = "suivie.4@example.com", Enabled = true });
        // Same address saved again: nothing to tell.
        await SendAsync<UserDto>(_Admin, HttpMethod.Put, $"/api/rights/users/{user.Id}",
            new UserUpsertRequest { Login = user.Login, DisplayName = user.DisplayName, Email = "suivie.4@example.com", Enabled = true });

        var told = Enumerable.Range(1, 4).Select(n => _Mail.To($"suivie.{n}@example.com").Count(m => m.Subject == "L'adresse mail de votre compte a changé"));
        Assert.That(told, Is.EqualTo(new[] { 1, 1, 1, 0 }));
    }

    [GeneratedRegex(@"\d{6}")]
    private static partial Regex SentCode();

    private async Task VerifyAddressAsync(string userId)
    {
        await using var db = await Db();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailVerifiedAt, DateTimeOffset.UtcNow));
    }

    [GeneratedRegex(@"Mot de passe provisoire : (\S+)")]
    private static partial Regex SentPassword();
}
