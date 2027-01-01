using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Taking admin away from someone without a second admin: each API path (deleted or disabled account,
///     leaving an admin group, deleted group, modified role, unlinked directory group, Blocked given) answers 202 "Request sent" and
///     changes nothing; the requester does not confirm it themselves; another admin confirms, and the action is done and traced.
/// </summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminLoss_WhenOneAdminDeletesAnotherAdminAccount_ShouldWaitForAnotherAdmin()
    {
        var target = await AdminUserAsync("perte.supprime", "Perte Supprimé");
        var confirmer = await AdminUserAsync("conf.supprime", "Conf Supprimé");

        var attempt = await _Admin.DeleteAsync($"/api/rights/users/{target.Id}");

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Supprimé", async () => (await UsersAsync()).Any(u => u.Id == target.Id),
            async () => (await UsersAsync()).All(u => u.Id != target.Id));
    }

    [Test]
    public async Task AdminLoss_WhenOneAdminDisablesAnotherAdmin_ShouldWaitForAnotherAdmin()
    {
        var target = await AdminUserAsync("perte.desactive", "Perte Désactivé");
        var confirmer = await AdminUserAsync("conf.desactive", "Conf Désactivé");

        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/users/{target.Id}",
            new UserUpsertRequest { Login = "perte.desactive", DisplayName = "Perte Désactivé", Enabled = false });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Désactivé", async () => (await UsersAsync()).Single(u => u.Id == target.Id).Enabled,
            async () => !(await UsersAsync()).Single(u => u.Id == target.Id).Enabled);
    }

    [Test]
    public async Task AdminLoss_WhenOneAdminRemovesAnotherFromTheAdminGroup_ShouldWaitForAnotherAdmin()
    {
        var target = await ActivateAsync("perte.sortie", "Perte Sortie");
        var confirmer = await AdminUserAsync("conf.sortie", "Conf Sortie");
        var group = await AdminGroupAsync("Admins sortie", null, target.Id);

        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [] });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Sortie", async () => (await GroupAsync(group.Id)).MemberIds.Contains(target.Id),
            async () => (await GroupAsync(group.Id)).MemberIds.Count == 0);
    }

    [Test]
    public async Task AdminLoss_WhenOneAdminDeletesTheAdminGroup_ShouldWaitForAnotherAdmin()
    {
        var target = await ActivateAsync("perte.groupe", "Perte Groupe");
        var confirmer = await AdminUserAsync("conf.groupe", "Conf Groupe");
        var group = await AdminGroupAsync("Admins supprimés", null, target.Id);

        var attempt = await _Admin.DeleteAsync($"/api/rights/groups/{group.Id}");

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Groupe", async () => (await GroupsAsync()).Any(g => g.Id == group.Id),
            async () => (await GroupsAsync()).All(g => g.Id != group.Id));
    }

    [Test]
    public async Task AdminLoss_WhenOneAdminTakesTheRightsOutOfTheAdminRole_ShouldWaitForAnotherAdmin()
    {
        var target = await ActivateAsync("perte.role", "Perte Rôle");
        var confirmer = await AdminUserAsync("conf.role", "Conf Rôle");
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Gestion des droits (perte)", Description = "Gérer les droits", Functions = [Capabilities.RightsManage] });
        await SeedGrantAsync(PrincipalType.User, target.Id, role.Id);

        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = role.Name, Description = role.Description, Functions = [Capabilities.AuditRead] });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Rôle", async () => (await RoleAsync(role.Id)).Functions.Contains(Capabilities.RightsManage),
            async () => !(await RoleAsync(role.Id)).Functions.Contains(Capabilities.RightsManage));
    }

    [Test]
    public async Task AdminLoss_WhenOneAdminUnlinksTheDirectoryGroup_ShouldWaitForAnotherAdmin()
    {
        var confirmer = await AdminUserAsync("conf.annuaire", "Conf Annuaire");
        var group = await AdminGroupAsync("Admins annuaire", "5b0c1f6e-7d1a-4f43-9a52-2a8e6d0c4b17");
        await using (var db = await Db())
        {
            // Their directory is in use: people of a disabled or removed source are nobody's other admin.
            if (!await db.Directories.AnyAsync())
                db.Directories.Add(new DirectoryRow { Server = "ldap.example.test" });
            db.ExternalPeople.Add(new ExternalPersonRow
            {
                Id = "ldap:perte.annuaire", Source = SignInRules.DirectorySource, Login = "perte.annuaire", DisplayName = "Perte Annuaire",
                GroupKeys = ["5B0C1F6E-7D1A-4F43-9A52-2A8E6D0C4B17"], GroupNames = ["Admins"], FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // "Unlink" (Linked groups) deletes the group: same request.
        var unlinked = await _Admin.DeleteAsync($"/api/rights/groups/{group.Id}");
        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{group.Id}", new GroupUpsertRequest { Name = group.Name, EntraGroupId = null });

        Assert.That(unlinked.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), "ne plus relier attend aussi un second admin");
        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Annuaire", async () => (await GroupAsync(group.Id)).EntraGroupId is not null,
            async () => (await GroupAsync(group.Id)).EntraGroupId is null);
    }

    [Test]
    public async Task AdminLoss_WhenOneAdminBlocksAnotherAdmin_ShouldWaitForAnotherAdmin()
    {
        var target = await AdminUserAsync("perte.bloque", "Perte Bloqué");
        var confirmer = await AdminUserAsync("conf.bloque", "Conf Bloqué");
        var blocked = new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = target.Id, Profile = Profiles.Bloque };

        var attempt = await SendRawAsync(HttpMethod.Post, "/api/rights/assignments", blocked);

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Perte Bloqué", async () => !await BlockedAsync(target.Id), () => BlockedAsync(target.Id));
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>
    ///     The action waits (202, nothing changed, request at the top of Permissions), the requester does not confirm it; another admin confirms: done,
    ///     and traced (request, confirmation). <paramref name="loser" />: who would lose (or receive) admin.
    /// </summary>
    private async Task AssertWaitsThenDoneAsync(HttpResponseMessage attempt, LocalUser confirmer, string loser, Func<Task<bool>> unchanged, Func<Task<bool>> done)
    {
        var body = await attempt.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json);
        var requestId = body?.Error?.Context ?? "";
        var stillThere = await unchanged();
        var request = (await GetAsync<IReadOnlyList<AdminRevocationDto>>(confirmer.Client, "/api/rights/admin-revocations")).SingleOrDefault(r => r.Id == requestId);
        var bySelf = await _Admin.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });
        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });
        var asked = await AuditDetailsAsync(AuditActions.RightRevokeRequest);
        var decided = await AuditDetailsAsync(AuditActions.RightRevokeConfirm);

        Assert.Multiple(async () =>
        {
            Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), $"un admin seul ne passe pas : {body?.Error?.Message}");
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.AdminConfirmationPending));
            Assert.That(body?.Error?.Message, Does.Contain(loser));
            Assert.That(stillThere, Is.True, "rien n'est fait à la demande");
            Assert.That(request is { Mine: false } && $"{request.LoserNames} {request.GainerNames}".Contains(loser, StringComparison.Ordinal), Is.True,
                "l'autre admin voit la demande et qui perd (ou reçoit) l'admin");
            Assert.That(bySelf.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "le demandeur ne confirme pas lui-même");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await confirmed.Content.ReadAsStringAsync());
            Assert.That(await done(), Is.True, "fait à la confirmation");
            Assert.That(asked.Any(d => d.Contains(loser, StringComparison.Ordinal)), Is.True, "demande tracée, avec qui perd (ou reçoit) l'admin");
            Assert.That(decided.Any(d => request is not null && d.StartsWith(request.Summary, StringComparison.Ordinal)), Is.True, "confirmation tracée");
        });
    }

    private async Task<IReadOnlyList<string>> AuditDetailsAsync(string action) =>
        [.. (await GetAsync<AuditPage>(_Admin, $"/api/audit?action={action}&pageSize=500")).Items.Select(i => i.Details ?? "")];

    /// <summary>
    ///     Admin already there (set up in the database): giving admin through the API waits for another admin, and this sweep
    ///     already counts several.
    /// </summary>
    private async Task<LocalUser> AdminUserAsync(string login, string name)
    {
        var user = await ActivateAsync(login, name);
        await SeedGrantAsync(PrincipalType.User, user.Id, Profiles.AdminInfra);
        return user;
    }

    /// <summary>Group giving Infra admin on everything, linked to a directory group or not, with these local members (already there, in the database).</summary>
    private async Task<GroupDto> AdminGroupAsync(string name, string? key, params string[] members)
    {
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = name, EntraGroupId = key });
        await using (var db = await Db())
        {
            db.GroupMembers.AddRange(members.Select(m => new GroupMemberRow { GroupId = group.Id, UserId = m }));
            await db.SaveChangesAsync();
        }

        await SeedGrantAsync(PrincipalType.Group, group.Id, Profiles.AdminInfra);
        return group;
    }

    /// <summary>Assignment set up in the database (starting situation of a test), cached rights reread.</summary>
    private Task SeedGrantAsync(PrincipalType type, string id, string profile) => RightsSeed.GrantAsync(_Factory.Services, type, id, profile);

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        return await _Admin.SendAsync(request);
    }

    private Task<IReadOnlyList<UserDto>> UsersAsync() => GetAsync<IReadOnlyList<UserDto>>(_Admin, "/api/rights/users");

    private Task<IReadOnlyList<GroupDto>> GroupsAsync() => GetAsync<IReadOnlyList<GroupDto>>(_Admin, "/api/rights/groups");

    private async Task<GroupDto> GroupAsync(string id) => (await GroupsAsync()).Single(g => g.Id == id);

    private async Task<RoleDto> RoleAsync(string id) => (await GetAsync<IReadOnlyList<RoleDto>>(_Admin, "/api/rights/roles")).Single(r => r.Id == id);

    private async Task<bool> BlockedAsync(string userId) =>
        (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Any(a => a.PrincipalId == userId && a.Profile == Profiles.Bloque);

    private Task<WilcoDbContext> Db() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
