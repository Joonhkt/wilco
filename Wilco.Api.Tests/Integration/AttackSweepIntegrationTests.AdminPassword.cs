using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Signing in as another admin: resetting their password never returns the temporary one to whoever
///     resets. Without a mail service (this sweep has none), the request waits for another admin, who alone receives it, once.
/// </summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminPassword_WhenOneAdminResetsAnotherAdmin_ShouldNeverHandTheSecretToTheRequester()
    {
        var target = await AdminUserAsync("mdp.cible", "Mdp Cible");
        var confirmer = await AdminUserAsync("mdp.conf", "Mdp Conf");
        var before = await PasswordHashAsync(target.Id);

        var attempt = await _Admin.PostAsJsonAsync($"/api/rights/users/{target.Id}/password-reset", new { });
        var raw = await attempt.Content.ReadAsStringAsync();
        var requestId = JsonSerializer.Deserialize<ApiResponse<JsonElement>>(raw, ApiFactory.Json)?.Error?.Context ?? "";
        var unchanged = await PasswordHashAsync(target.Id) == before;
        var seenByRequester = (await GetAsync<IReadOnlyList<AdminRevocationDto>>(_Admin, "/api/rights/admin-revocations")).SingleOrDefault(r => r.Id == requestId);
        var bySelf = await _Admin.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });
        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });
        var decided = (await confirmed.Content.ReadFromJsonAsync<ApiResponse<AdminRevocationDto>>(ApiFactory.Json))?.Data;
        var password = decided?.TemporaryPassword ?? "";
        var after = await PasswordHashAsync(target.Id);
        var audit = await AuditDetailsAsync(AuditActions.PasswordReset);

        Assert.Multiple(() =>
        {
            Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), raw);
            Assert.That(unchanged, Is.True, "rien n'est fait à la demande : l'admin garde son mot de passe");
            Assert.That(seenByRequester is { Mine: true, Gesture: AdminGesture.PasswordReset, TemporaryPassword: null }, Is.True, "le demandeur voit sa demande, sans secret");
            Assert.That(bySelf.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "le demandeur ne confirme pas lui-même");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(password, Is.Not.Empty, "l'admin qui confirme reçoit le mot de passe provisoire");
            Assert.That(LocalPasswordHasher.Verify(password, after), Is.True, "c'est bien le nouveau mot de passe");
            Assert.That(raw, Does.Not.Contain(password), "jamais dans la réponse au demandeur");
            Assert.That(audit.Any(d => d.Contains("remis à l'admin qui confirme", StringComparison.Ordinal)), Is.True, "tracé");
            Assert.That(audit.Any(d => d.Contains(password, StringComparison.Ordinal)), Is.False, "jamais dans l'audit");
        });
    }

    [Test]
    public async Task AdminPassword_WhenTheAdminAccountIsDisabled_ShouldStillWaitForAnotherAdmin()
    {
        var target = await AdminUserAsync("mdp.inactif", "Mdp Inactif");
        await using (var db = await Db())
            await db.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Enabled, false));

        var attempt = await _Admin.PostAsJsonAsync($"/api/rights/users/{target.Id}/password-reset", new { });

        // Disabled, reset then reactivated: without this guard, an admin's password would still go through.
        Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), await attempt.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task AdminPassword_WhenTheAccountIsNotAdmin_ShouldStillShowTheTemporaryPassword()
    {
        var target = await ActivateAsync("mdp.simple", "Mdp Simple");

        var reset = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, $"/api/rights/users/{target.Id}/password-reset", new { });

        Assert.That(reset is { SentByMail: false, Password.Length: > 0 } && LocalPasswordHasher.Verify(reset.Password, await PasswordHashAsync(target.Id)), Is.True);
    }

    private async Task<string?> PasswordHashAsync(string userId)
    {
        await using var db = await Db();
        return await db.Users.Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleAsync();
    }
}
