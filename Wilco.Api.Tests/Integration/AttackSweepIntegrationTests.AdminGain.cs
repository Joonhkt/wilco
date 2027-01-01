using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     A single admin does not make a second admin: they create an account (they see its temporary password),
///     then give it admin to have their own requests confirmed. Each path that gives admin (granted role, joining a group,
///     linked directory group, extended role, reactivated account, Blocked removed) answers "Request sent" and changes nothing; another admin
///     confirms. The break-glass account keeps its actions, traced and sent to the admins.
/// </summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminGain_WhenOneAdminGivesTheAdminRoleToAnAccountItCreated_ShouldWaitForAnotherAdmin()
    {
        var target = await ActivateAsync("gain.role", "Gain Rôle");
        var confirmer = await AdminUserAsync("conf.gain.role", "Conf Gain Rôle");

        var attempt = await SendRawAsync(HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = target.Id, Profile = Profiles.AdminInfra });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Gain Rôle", async () => !await HasAsync(target.Id, Profiles.AdminInfra),
            () => HasAsync(target.Id, Profiles.AdminInfra));
    }

    [Test]
    public async Task AdminGain_WhenOneAdminPutsAnAccountInTheAdminGroup_ShouldWaitForAnotherAdmin()
    {
        var target = await ActivateAsync("gain.groupe", "Gain Groupe");
        var confirmer = await AdminUserAsync("conf.gain.groupe", "Conf Gain Groupe");
        var group = await AdminGroupAsync("Admins entrée", null);

        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [target.Id] });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Gain Groupe", async () => (await GroupAsync(group.Id)).MemberIds.Count == 0,
            async () => (await GroupAsync(group.Id)).MemberIds.Contains(target.Id));
    }

    [Test]
    public async Task AdminGain_WhenOneAdminLinksADirectoryGroupThatGivesTheAdmin_ShouldWaitForAnotherAdmin()
    {
        var confirmer = await AdminUserAsync("conf.gain.annuaire", "Conf Gain Annuaire");
        await AddDirectoryPersonAsync("ldap:gain.annuaire", "Gain Annuaire", "8d2e4c1a-0b7f-4e5d-9c3a-61f0a2b4c5d6");
        var group = await AdminGroupAsync("Admins à relier", null);

        // Through "Linked groups" as through the group page: same request.
        var linked = await _Admin.PostAsJsonAsync("/api/rights/linked-groups", new LinkGroupRequest
        {
            Key = "8d2e4c1a-0b7f-4e5d-9c3a-61f0a2b4c5d6", Name = "Admins annuaire reliés", Source = "ldap", Profile = Profiles.AdminInfra
        }, ApiFactory.Json);
        await RefuseAsync(confirmer, linked);
        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{group.Id}",
            new GroupUpsertRequest { Name = group.Name, EntraGroupId = "8D2E4C1A-0B7F-4E5D-9C3A-61F0A2B4C5D6" });

        Assert.That(linked.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), await linked.Content.ReadAsStringAsync());
        await AssertWaitsThenDoneAsync(attempt, confirmer, "Gain Annuaire", async () => (await GroupAsync(group.Id)).EntraGroupId is null,
            async () => (await GroupAsync(group.Id)).EntraGroupId is not null);
    }

    [Test]
    public async Task AdminGain_WhenOneAdminGivesRightsToARoleSomeoneHolds_ShouldWaitForAnotherAdmin()
    {
        var target = await ActivateAsync("gain.etendu", "Gain Étendu");
        var confirmer = await AdminUserAsync("conf.gain.etendu", "Conf Gain Étendu");
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture de l'audit (gain)", Description = "Lire l'audit", Functions = [Capabilities.AuditRead] });
        await GrantAsync(target.Id, role.Id);

        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = role.Name, Description = role.Description, Functions = [Capabilities.AuditRead, Capabilities.RightsManage] });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Gain Étendu", async () => !(await RoleAsync(role.Id)).Functions.Contains(Capabilities.RightsManage),
            async () => (await RoleAsync(role.Id)).Functions.Contains(Capabilities.RightsManage));
    }

    [Test]
    public async Task AdminGain_WhenTheRequesterWidensTheGestureBeforeTheConfirmation_ShouldRefuseToReplayIt()
    {
        var read = await ActivateAsync("gain.lu", "Gain Lu");
        var hidden = await ActivateAsync("gain.cache", "Gain Caché");
        var confirmer = await AdminUserAsync("conf.gain.elargi", "Conf Gain Élargi");
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture de l'audit (élargi)", Description = "Lire l'audit", Functions = [Capabilities.AuditRead] });
        await GrantAsync(read.Id, role.Id);
        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = role.Name, Description = role.Description, Functions = [Capabilities.AuditRead, Capabilities.RightsManage] });
        var requestId = (await attempt.Content.ReadFromJsonAsync<ApiResponse<System.Text.Json.JsonElement>>(ApiFactory.Json))?.Error?.Context ?? "";
        // The role does not give admin yet: giving it to another account goes through without a request. The other admin, for their part, read "Gain Lu" alone.
        await GrantAsync(hidden.Id, role.Id);

        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });

        Assert.Multiple(async () =>
        {
            Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await confirmed.Content.ReadAsStringAsync());
            Assert.That((await RoleAsync(role.Id)).Functions, Does.Not.Contain(Capabilities.RightsManage), "personne ne reçoit l'admin sans avoir été lu");
        });
        await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/refuse", new { });
    }

    [Test]
    public async Task AdminGain_WhenOneAdminEnablesADisabledAdminAgain_ShouldWaitForAnotherAdmin()
    {
        var target = await AdminUserAsync("gain.reactive", "Gain Réactivé");
        var confirmer = await AdminUserAsync("conf.gain.reactive", "Conf Gain Réactivé");
        await using (var db = await Db())
            await db.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Enabled, false));

        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/users/{target.Id}",
            new UserUpsertRequest { Login = "gain.reactive", DisplayName = "Gain Réactivé", Enabled = true });

        await AssertWaitsThenDoneAsync(attempt, confirmer, "Gain Réactivé", async () => !(await UsersAsync()).Single(u => u.Id == target.Id).Enabled,
            async () => (await UsersAsync()).Single(u => u.Id == target.Id).Enabled);
    }

    [Test]
    public async Task AdminGain_WhenOneAdminLiftsTheBlockOfAnAdmin_ShouldWaitForAnotherAdmin()
    {
        var target = await AdminUserAsync("gain.debloque", "Gain Débloqué");
        await SeedGrantAsync(PrincipalType.User, target.Id, Profiles.Bloque);
        await AdminUserAsync("conf.gain.debloque", "Conf Gain Débloqué");
        var blocked = (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments"))
            .Single(a => a.PrincipalId == target.Id && a.Profile == Profiles.Bloque);

        var result = await SendAsync<RevokeResultDto>(_Admin, HttpMethod.Delete, $"/api/rights/assignments/{blocked.Id}", null);

        Assert.Multiple(async () =>
        {
            Assert.That(result is { Pending: true, Request.GainerNames: "Gain Débloqué (gain.debloque)" }, Is.True, "Bloqué retiré : l'admin revient, un autre admin confirme");
            Assert.That(await BlockedAsync(target.Id), Is.True, "rien n'est fait à la demande");
        });
    }

    [Test]
    public async Task AdminGain_WhenTheBreakGlassAccountGivesTheAdmin_ShouldDoItAtOnceAndTraceIt()
    {
        var rescue = await SendAsync<BreakGlassPasswordDto>(_Admin, HttpMethod.Post, "/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.gain", DisplayName = "Secours Gain" });
        var session = Client("user:" + rescue.Account.Id, "secours.gain", []);
        var target = await ActivateAsync("gain.secours", "Gain Secours");
        await AdminUserAsync("conf.gain.secours", "Conf Gain Secours");

        var granted = await session.PostAsJsonAsync("/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = target.Id, Profile = Profiles.AdminInfra }, ApiFactory.Json);
        var audit = await AuditDetailsAsync(AuditActions.RightGrant);

        Assert.Multiple(async () =>
        {
            Assert.That(granted.StatusCode, Is.EqualTo(HttpStatusCode.OK), await granted.Content.ReadAsStringAsync());
            Assert.That(await HasAsync(target.Id, Profiles.AdminInfra), Is.True);
            Assert.That(audit.Any(d => d.Contains("admin donné à Gain Secours", StringComparison.Ordinal) && d.Contains(BreakGlassRules.AuditMark, StringComparison.Ordinal)),
                Is.True, "tracé, marqué « en session de secours »");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    private async Task<bool> HasAsync(string principalId, string profile) =>
        (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Any(a => a.PrincipalId == principalId && a.Profile == profile);

    private async Task AddDirectoryPersonAsync(string id, string name, string key)
    {
        await using var db = await Db();
        // Their directory is in use: people of a disabled or removed source are nobody's other admin.
        if (!await db.Directories.AnyAsync())
            db.Directories.Add(new DirectoryRow { Server = "ldap.example.test" });
        db.ExternalPeople.Add(new ExternalPersonRow
        {
            Id = id, Source = SignInRules.DirectorySource, Login = id, DisplayName = name, GroupKeys = [key.ToUpperInvariant()], GroupNames = ["Admins"],
            FirstLoginAt = DateTimeOffset.UtcNow, LastLoginAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    /// <summary>A pending request refused by another admin (the test's next action does not stumble on it).</summary>
    private static async Task RefuseAsync(LocalUser confirmer, HttpResponseMessage attempt)
    {
        var body = await attempt.Content.ReadFromJsonAsync<ApiResponse<System.Text.Json.JsonElement>>(ApiFactory.Json);
        if (body?.Error?.Context is { Length: > 0 } id)
            await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{id}/refuse", new { });
    }
}
