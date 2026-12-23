using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Tests.Integration;

/// <summary>Confirmed admin request whose replay is refused: the request goes back to pending and the mail link reopens.</summary>
public sealed partial class AttackSweepIntegrationTests
{
    [Test]
    public async Task Confirm_WhenReplayRefused_ShouldReopenTheLink()
    {
        var read = await ActivateAsync("rejeu.lu", "Rejeu Lu");
        var hidden = await ActivateAsync("rejeu.cache", "Rejeu Caché");
        var confirmer = await AdminUserAsync("conf.rejeu", "Conf Rejeu");
        var role = await SendAsync<RoleDto>(_Admin, HttpMethod.Post, "/api/rights/roles",
            new RoleUpsertRequest { Name = "Lecture de l'audit (rejeu)", Description = "Lire l'audit", Functions = [Capabilities.AuditRead] });
        await GrantAsync(read.Id, role.Id);
        var attempt = await SendRawAsync(HttpMethod.Put, $"/api/rights/roles/{role.Id}",
            new RoleUpsertRequest { Name = role.Name, Description = role.Description, Functions = [Capabilities.AuditRead, Capabilities.RightsManage] });
        var requestId = (await attempt.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(ApiFactory.Json))?.Error?.Context ?? "";
        await GrantAsync(hidden.Id, role.Id);
        var token = await SeedLinkAsync(requestId, confirmer.Id);

        var first = await confirmer.Client.PostAsJsonAsync("/api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = token });
        var again = await confirmer.Client.PostAsJsonAsync("/api/rights/admin-revocations/link/confirm", new AdminRevocationLinkRequest { Token = token });
        await using var db = await Db();
        var request = await db.AdminRevocations.AsNoTracking().SingleAsync(r => r.Id == requestId);

        Assert.Multiple(async () =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "rejeu refusé");
            Assert.That(request.Status, Is.EqualTo(AdminRevocationStatus.Pending), "la demande attend de nouveau");
            Assert.That(await ErrorOfAsync(again), Is.EqualTo(await ErrorOfAsync(first)), "le lien se rouvre : même refus, jamais « lien déjà utilisé »");
        });
        await confirmer.Client.PostAsJsonAsync($"/api/rights/admin-revocations/{requestId}/refuse", new { });
    }
}
