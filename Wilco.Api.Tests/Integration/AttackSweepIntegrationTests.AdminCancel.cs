using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Requests for an admin action closed without being confirmed: the requester cancels their own, a deleted account
///     or group takes its own with it (refused automatically); it is traced, and the mail link does nothing anymore.
/// </summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task AdminCancel_WhenTheRequesterCancelsHisRequest_ShouldCloseItTraceItAndDisarmTheLink()
    {
        var target = await AdminUserAsync("annule.cible", "Annule Cible");
        var confirmer = await AdminUserAsync("annule.conf", "Annule Conf");
        var requestId = await RequestIdAsync(await _Admin.DeleteAsync($"/api/rights/users/{target.Id}"));
        var token = await SeedLinkAsync(requestId, confirmer.Id);

        var byOther = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/cancel", new { });
        var cancelled = await SendAsync<AdminRevocationDto>(_Admin, HttpMethod.Post, $"/api/rights/admin-revocations/{requestId}/cancel", new { });
        var pending = await GetAsync<IReadOnlyList<AdminRevocationDto>>(confirmer.Client, "/api/rights/admin-revocations");
        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });
        var linkRead = await SendAsync<AdminRevocationDto>(confirmer.Client, HttpMethod.Post, "/api/rights/admin-revocations/link",
            new AdminRevocationLinkRequest { Token = token });
        var linkConfirmed = await confirmer.Client.PostAsJsonAsync("/api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = token });
        var cancelledAgain = await _Admin.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/cancel", new { });
        var audit = await AuditDetailsAsync(AuditActions.RightRevokeRefuse);

        Assert.Multiple(async () =>
        {
            Assert.That(byOther.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "seul le demandeur annule");
            Assert.That(await ErrorOfAsync(byOther), Is.EqualTo(Messages.Rights_Revocation_Error_NotRequester));
            Assert.That(cancelled.Status, Is.EqualTo(AdminRevocationStatus.Cancelled));
            Assert.That(pending.Select(p => p.Id), Does.Not.Contain(requestId), "plus en attente");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un autre admin ne la confirme plus");
            Assert.That(await ErrorOfAsync(confirmed), Is.EqualTo(Messages.Rights_Revocation_Error_Cancelled));
            Assert.That(linkRead.Status, Is.EqualTo(AdminRevocationStatus.Cancelled), "le lien dit « demande annulée »");
            Assert.That(linkConfirmed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "le lien ne fait rien");
            Assert.That(await ErrorOfAsync(linkConfirmed), Is.EqualTo(Messages.Rights_Revocation_Error_Cancelled));
            Assert.That(cancelledAgain.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une seule fois");
            Assert.That((await UsersAsync()).Any(u => u.Id == target.Id), Is.True, "le compte reste");
            Assert.That(audit.Any(d => d.Contains("Annule Cible", StringComparison.Ordinal) && d.Contains("annulée par celui qui l'a demandée", StringComparison.Ordinal)),
                Is.True, "annulation tracée");
        });
    }

    [Test]
    public async Task AdminCancel_WhenTheTargetAccountIsDeleted_ShouldRefuseItsRequestsOnItsOwn()
    {
        var confirmer = await AdminUserAsync("orphelin.conf", "Orphelin Conf");
        var target = await ActivateAsync("orphelin.cible", "Orphelin Cible");
        var requestId = await RequestIdAsync(await SendRawAsync(HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = target.Id, Profile = Profiles.AdminInfra }));
        var token = await SeedLinkAsync(requestId, confirmer.Id);

        var deleted = await _Admin.DeleteAsync($"/api/rights/users/{target.Id}");
        var pending = await GetAsync<IReadOnlyList<AdminRevocationDto>>(confirmer.Client, "/api/rights/admin-revocations");
        var confirmed = await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/confirm", new { });
        var linkRead = await SendAsync<AdminRevocationDto>(confirmer.Client, HttpMethod.Post, "/api/rights/admin-revocations/link",
            new AdminRevocationLinkRequest { Token = token });
        var audit = await AuditDetailsAsync(AuditActions.RightRevokeRefuse);

        Assert.Multiple(async () =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK), "pas encore admin : supprimé tout de suite");
            Assert.That(pending.Select(p => p.Id), Does.Not.Contain(requestId), "la demande disparaît avec le compte");
            Assert.That(confirmed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await ErrorOfAsync(confirmed), Is.EqualTo(Messages.Rights_Revocation_Error_Cancelled));
            Assert.That(linkRead is { Status: AdminRevocationStatus.Refused, TargetGone: true }, Is.True, "le lien dit que la cible n'existe plus");
            Assert.That(audit.Any(d => d.Contains("Orphelin Cible", StringComparison.Ordinal) && d.Contains("refusée d'office : compte supprimé", StringComparison.Ordinal)),
                Is.True, "refus d'office tracé");
        });
    }

    [Test]
    public async Task AdminCancel_WhenTheTargetGroupIsDeleted_ShouldRefuseItsRequestsOnItsOwn()
    {
        await AdminUserAsync("orphelin.gconf", "Orphelin GConf");
        var member = await ActivateAsync("orphelin.membre", "Orphelin Membre");
        var group = await SendAsync<GroupDto>(_Admin, HttpMethod.Post, "/api/rights/groups", new GroupUpsertRequest { Name = "Groupe orphelin" });
        await SendAsync<GroupDto>(_Admin, HttpMethod.Put, $"/api/rights/groups/{group.Id}/members", new GroupMembersRequest { UserIds = [member.Id] });
        var requestId = await RequestIdAsync(await SendRawAsync(HttpMethod.Post, "/api/rights/assignments",
            new AssignmentRequest { PrincipalType = PrincipalType.Group, PrincipalId = group.Id, Profile = Profiles.AdminInfra }));

        var deleted = await _Admin.DeleteAsync($"/api/rights/groups/{group.Id}");
        var pending = await GetAsync<IReadOnlyList<AdminRevocationDto>>(_Admin, "/api/rights/admin-revocations");
        var audit = await AuditDetailsAsync(AuditActions.RightRevokeRefuse);

        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(pending.Select(p => p.Id), Does.Not.Contain(requestId), "la demande disparaît avec le groupe");
            Assert.That(audit.Any(d => d.Contains("refusée d'office : groupe supprimé", StringComparison.Ordinal)), Is.True, "refus d'office tracé");
        });
    }

    /// <summary>The action waits for another admin (202): the id of the request.</summary>
    private static async Task<string> RequestIdAsync(HttpResponseMessage attempt)
    {
        var body = await attempt.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json);
        Assert.That(attempt.StatusCode, Is.EqualTo(HttpStatusCode.Accepted), body?.Error?.Message);
        return body?.Error?.Context ?? "";
    }

    /// <summary>Personal link of the mail (this sweep has no mail service): set up in the database, its token.</summary>
    private async Task<string> SeedLinkAsync(string requestId, string adminUserId)
    {
        var token = AdminRevocationRules.NewToken();
        await using var db = await Db();
        db.AdminRevocationLinks.Add(new AdminRevocationLinkRow { RequestId = requestId, AdminId = "user:" + adminUserId, TokenHash = AdminRevocationRules.Hash(token) });
        await db.SaveChangesAsync();
        return token;
    }

    private static async Task<string?> ErrorOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json))?.Error?.Message;
}
