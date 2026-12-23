using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Explain" and Claude API key: roles of both controllers, the key never returned nor in the audit.</summary>
[TestFixture]
public sealed class AiIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private const string Key = "sk-ant-test-0123456789abcdefghijklmnop";

    [Test]
    public async Task Key_WhenSavedByAnAdmin_ShouldNeverComeBackNorBeAudited()
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();

        var saved = await client.PutAsJsonAsync("/api/ai/key", new AiKeyRequest { Key = Key });
        var read = await client.GetAsync("/api/ai/key");
        var body = await read.Content.ReadAsStringAsync();
        var status = await client.GetFromJsonAsync<ApiResponse<AiStatusDto>>("/api/ai/status", ApiFactory.Json);
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var audit = await db.AuditLog.AsNoTracking().Select(a => a.Details ?? "").ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Does.Not.Contain("0123456789abcdef"), "jamais la clé");
            Assert.That(status?.Data?.Source, Is.EqualTo(AiKeySource.Settings));
            Assert.That(audit, Has.None.Contains("0123456789abcdef"));
        });
    }

    [Test]
    public async Task Roles_WhenSupportOrLaboOnly_ShouldExplainOnlyWithTheHealthAndNeverTouchTheKey()
    {
        var support = await _Hosts.GetAsync("Support");
        using var supportClient = support.CreateClient();
        var labo = await _Hosts.GetAsync("Wilco.Labo");
        using var laboClient = labo.CreateClient();

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await supportClient.GetAsync("/api/ai/status")).StatusCode, Is.EqualTo(HttpStatusCode.OK), "ExplainAlerts");
            Assert.That((await supportClient.GetAsync("/api/ai/key")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "ManageSettings");
            Assert.That((await supportClient.PutAsJsonAsync("/api/ai/key", new AiKeyRequest { Key = Key })).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await supportClient.DeleteAsync("/api/ai/key")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await laboClient.GetAsync("/api/ai/status")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await laboClient.PostAsJsonAsync("/api/ai/explain", new AiExplainRequest { Text = "x" })).StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Conversation_WhenItDoesNotWorkThreeTimes_ShouldGiveOtherSolutionsThenTheTextToCopyAndStayWithItsAuthor()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Ui:Edition"] = "Démo" });
        using var client = factory.CreateClient();
        var request = new AiExplainRequest
        {
            Text = "TASK ERROR: start failed", Check = "qmstart", Kind = "Tâche", Subject = "Démarrer web-01", Names = ["web-01"],
            Actions = [AiSolutionAction.Start], FullLog = "start VM 104 on web-01\nTASK ERROR: start failed",
            Target = new AiTargetRef("dc1", "Paris", 104, "web-01", "pve1")
        };

        var first = (await (await client.PostAsJsonAsync("/api/ai/explain", request)).Content.ReadFromJsonAsync<ApiResponse<AiExplanationDto>>(ApiFactory.Json))!.Data!;
        var id = first.ConversationId!.Value;
        var gesture = await client.PostAsJsonAsync($"/api/ai/conversations/{id}/gesture", new AiGestureReport { Action = AiSolutionAction.Start, Outcome = "lancé" });
        var retries = new List<AiExplanationDto>();
        for (var i = 0; i < 4; i++)
            retries.Add((await (await client.PostAsync($"/api/ai/conversations/{id}/retry", null)).Content.ReadFromJsonAsync<ApiResponse<AiExplanationDto>>(ApiFactory.Json))!.Data!);
        var list = await client.GetFromJsonAsync<ApiResponse<List<AiConversationSummaryDto>>>("/api/ai/conversations", ApiFactory.Json);
        var page = await client.GetFromJsonAsync<ApiResponse<AiConversationDto>>($"/api/ai/conversations/{id}", ApiFactory.Json);

        // Another person's conversation: never read or erased.
        long foreign;
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            var row = new AiConversationRow
            {
                OwnerId = "someone-else", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, Subject = "x", Sent = "x", Actions = "", Rounds = "[]"
            };
            db.AiConversations.Add(row);
            await db.SaveChangesAsync();
            foreign = row.Id;
        }

        var foreignRead = await client.GetAsync($"/api/ai/conversations/{foreign}");
        var foreignDelete = await client.DeleteAsync($"/api/ai/conversations/{foreign}");
        var deleted = await client.DeleteAsync($"/api/ai/conversations/{id}");

        Assert.Multiple(() =>
        {
            Assert.That(first.Solutions, Is.Not.Empty);
            Assert.That(first.MaxRetries, Is.EqualTo(3), "défaut de « ia.essais »");
            Assert.That(gesture.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(retries.Take(3).Select(r => r.Handoff), Has.All.Null);
            Assert.That(retries.Take(3).Select(r => r.Retries), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(retries[3].Handoff, Does.Contain("<journal>").And.Not.Contain("web-01"), "texte à copier masqué, journal complet");
            Assert.That(list?.Data?.Single().Subject, Is.EqualTo("Démarrer web-01"));
            Assert.That(list?.Data?.Single().Gesture, Is.EqualTo(AiSolutionAction.Start));
            Assert.That(page?.Data?.Target?.VmId, Is.EqualTo(104));
            Assert.That(page?.Data?.Tried, Is.Not.Empty);
            Assert.That(foreignRead.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignDelete.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }
}
