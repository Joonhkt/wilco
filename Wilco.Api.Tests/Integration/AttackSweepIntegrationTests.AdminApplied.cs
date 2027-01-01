using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Roles of a person changed by an admin and confirmed by another: the person has their new rights on their next request
///     (API database and authorization), without signing in again; nothing changes until the other admin has confirmed.
/// </summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminApplied_WhenAnotherAdminConfirmsTheAdminRoleForAnOpenIdPerson_ShouldGiveItOnTheNextRequest()
    {
        var confirmer = await AdminUserAsync("conf.applique.gain", "Conf Appliqué Gain");
        var person = await OpenIdPersonAsync("3f6c2a1e-7b4d-4c8e-9a51-0d2e6f7a8b91", "Personne Gain");
        await SeedGrantAsync(PrincipalType.User, person.Id, Profiles.LectureInfra);
        var before = await person.Client.GetAsync("/api/rights/assignments");

        var attempt = await SendRawAsync(HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = person.Id, Profile = Profiles.AdminInfra });
        var waiting = await person.Client.GetAsync("/api/rights/assignments");
        var confirmed = await ConfirmAsync(confirmer, attempt);
        var after = await person.Client.GetAsync("/api/rights/assignments");

        Assert.Multiple(async () =>
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "lecture seule au départ");
            Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), await attempt.Content.ReadAsStringAsync());
            Assert.That(waiting.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "rien n'est donné avant la confirmation");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await confirmed.Content.ReadAsStringAsync());
            Assert.That(await HasAsync(person.Id, Profiles.AdminInfra), Is.True, "rôle enregistré à la confirmation");
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la personne a l'admin à sa requête suivante");
        });
    }

    [Test]
    public async Task AdminApplied_WhenAnotherAdminConfirmsTheAdminRoleRemovedFromAnOpenIdPerson_ShouldTakeItOnTheNextRequest()
    {
        var confirmer = await AdminUserAsync("conf.applique.perte", "Conf Appliqué Perte");
        var person = await OpenIdPersonAsync("9b2d4e6f-1a3c-4b5d-8e7f-2c4a6b8d0e13", "Personne Perte");
        var adminId = await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, person.Id, Profiles.AdminInfra);
        var before = await person.Client.GetAsync("/api/rights/assignments");

        // "Edit their roles": read granted, then admin removed (the removal waits for the other admin).
        await GrantAsync(person.Id, Profiles.LectureInfra);
        var revoke = await _Admin.DeleteAsync($"/api/rights/assignments/{adminId}");
        var body = await revoke.Content.ReadFromJsonAsync<ApiResponse<RevokeResultDto>>(ApiFactory.Json);
        var waiting = await person.Client.GetAsync("/api/rights/assignments");
        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{body?.Data?.Request?.Id}/confirm", new { });
        var after = await person.Client.GetAsync("/api/rights/assignments");

        Assert.Multiple(async () =>
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK), "admin au départ");
            Assert.That(body?.Data?.Pending, Is.True, "le retrait attend un autre admin");
            Assert.That(waiting.StatusCode, Is.EqualTo(HttpStatusCode.OK), "rien n'est retiré avant la confirmation");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await confirmed.Content.ReadAsStringAsync());
            Assert.That(await HasAsync(person.Id, Profiles.AdminInfra), Is.False, "rôle retiré à la confirmation");
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "la personne n'a plus l'admin à sa requête suivante");
        });
    }

    /// <summary>Person who came through OpenID (identifier of their provider, without prefix), known to the Permissions page, and their client.</summary>
    private async Task<LocalUser> OpenIdPersonAsync(string id, string name)
    {
        await using (var db = await Db())
        {
            // Their provider is in use: people of a removed one are refused.
            if (!await db.SignInProviders.AnyAsync(p => p.Id == "oidc"))
                db.SignInProviders.Add(new SignInProviderRow { Id = "oidc", Kind = SignInProviderKind.Keycloak, ButtonName = "Seeded", ClientId = "seeded" });
            db.ExternalPeople.Add(new ExternalPersonRow
            {
                Id = id, Source = "oidc", Login = id, DisplayName = name, GroupKeys = [], GroupNames = [],
                FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        return new LocalUser(id, Client(id, name, []));
    }

    private static async Task<HttpResponseMessage> ConfirmAsync(LocalUser confirmer, HttpResponseMessage attempt)
    {
        var body = await attempt.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json);
        return await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{body?.Error?.Context}/confirm", new { });
    }
}
