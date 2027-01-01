using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Tests.Integration;

/// <summary>What another admin read is what is done: same person and not same name, members as they were seen, roles of a linked group.</summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminHomonym_WhenAnotherPersonOfTheSameNameTakesThePlace_ShouldRefuseToReplay()
    {
        var read = await ActivateAsync("homonyme.lu", "Homonyme");
        var other = await ActivateAsync("homonyme.autre", "Homonyme");
        var confirmer = await AdminUserAsync("conf.homonyme", "Conf Homonyme");
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture de l'audit (homonyme)", Description = "Lire l'audit", Functions = [Capabilities.AuditRead] });
        await GrantAsync(read.Id, role.Id);
        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = role.Name, Description = role.Description, Functions = [Capabilities.AuditRead, Capabilities.RightsManage] });
        var requestId = (await attempt.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json))?.Error?.Context ?? "";
        await GrantAsync(other.Id, role.Id);
        await using (var db = await Db())
            await db.RoleAssignments.Where(a => a.PrincipalId == read.Id && a.Profile == role.Id).ExecuteDeleteAsync();

        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });

        Assert.Multiple(async () =>
        {
            Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await RoleAsync(role.Id)).Functions, Does.Not.Contain(Capabilities.RightsManage));
        });
        await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/refuse", new { });
    }

    [Test]
    public async Task GroupMembers_WhenSavedFromAnOldPageOrConfirmedLater_ShouldOnlyApplyWhatWasChanged()
    {
        var gone = await AdminUserAsync("membre.parti", "Membre Parti");
        var stays = await ActivateAsync("membre.reste", "Membre Reste");
        var added = await ActivateAsync("membre.ajoute", "Membre Ajouté");
        var confirmer = await AdminUserAsync("conf.membres", "Conf Membres");
        var plain = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Membres vus" });
        var admins = await AdminGroupAsync("Membres admins", null, gone.Id);
        await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{plain.Id}/members", new { userIds = new[] { stays.Id } });

        // The page was opened when the group held "parti" alone; "reste" came in and "parti" left since.
        var saved = await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{plain.Id}/members",
            new { userIds = new[] { gone.Id, added.Id }, seenUserIds = new[] { gone.Id } });
        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{admins.Id}/members", new { userIds = new[] { gone.Id, added.Id } });
        var requestId = (await attempt.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json))?.Error?.Context ?? "";
        await SendRawAsync(HttpMethod.Put, $"/api/rights/groups/{admins.Id}/members", new { userIds = Array.Empty<string>() });
        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });

        Assert.Multiple(async () =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await GroupAsync(plain.Id)).MemberIds, Is.EquivalentTo(new[] { stays.Id, added.Id }));
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await confirmed.Content.ReadAsStringAsync());
            Assert.That((await GroupAsync(admins.Id)).MemberIds, Is.EquivalentTo(new[] { added.Id }), "whoever left since the request does not come back");
        });
    }

    [Test]
    public async Task LinkedGroupChange_WhenTheAdminRemovedMustBeConfirmedOrARoleWasNotSeen_ShouldSaySo()
    {
        const string key = "ldap:cn=admins-relies,dc=example,dc=test";
        await AddDirectoryPersonAsync("ldap:relie.admin", "Relié Admin", key);
        var confirmer = await AdminUserAsync("conf.relie", "Conf Relié");
        var group = await AdminGroupAsync("Admins reliés", null);
        await using (var db = await Db())
            await db.Groups.Where(g => g.Id == group.Id).ExecuteUpdateAsync(s => s.SetProperty(g => g.EntraGroupId, key).SetProperty(g => g.Source, SignInRules.DirectorySource));
        var seen = (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Single(a => a.PrincipalId == group.Id);
        await SeedGrantAsync(PrincipalType.Group, group.Id, Profiles.SupportClient);

        object Change(params long[] ids) => new { key, name = group.Name, source = "ldap", profile = Profiles.LectureInfra, scopeType = ScopeType.All, seenAssignmentIds = ids };
        var stale = await SendRawAsync(HttpMethod.Put, $"/api/rights/linked-groups/{group.Id}", Change(seen.Id));
        var untouched = (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Count(a => a.PrincipalId == group.Id);
        var all = (await GetAsync<IReadOnlyList<AssignmentDto>>(_Admin, "/api/rights/assignments")).Where(a => a.PrincipalId == group.Id).Select(a => a.Id).ToArray();
        var waits = await SendRawAsync(HttpMethod.Put, $"/api/rights/linked-groups/{group.Id}", Change(all));
        var error = (await waits.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json))?.Error;

        Assert.Multiple(async () =>
        {
            Assert.That((stale.StatusCode, untouched), Is.EqualTo((HttpStatusCode.Conflict, 2)), "a role given since is not removed unseen");
            Assert.That(waits.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(error?.Code, Is.EqualTo(ApiErrorCodes.AdminConfirmationPending));
            Assert.That(await HasAsync(group.Id, Profiles.AdminInfra), Is.True, "still admin until another admin confirms");
            Assert.That(await HasAsync(group.Id, Profiles.LectureInfra), Is.True);
        });
        // The pending request is refused: it does not stand in the way of the next test.
        if (error?.Context is { Length: > 0 } request)
            await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{request}/refuse", new { });
    }
}
