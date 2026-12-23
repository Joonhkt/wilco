using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Writes: settings and common" against the fake Proxmox: notification rules and muting, probes, trash,
///     webhooks and the list of my SSH keys act like the screen, a wrong retyped name is refused before any call, the address and secret of a
///     webhook never come out anywhere, and each refusal leaves a "MCP outil" trace.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{

    [Test]
    public async Task SettingsWrites_WhenAllowedOrNot_ShouldActKeepWhatIsLeftOutAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var rule = await TextAsync(mcp, "save_notification_rule", new() { ["eventId"] = NotificationCatalog.BackupFailed, ["immediate"] = true, ["systems"] = new[] { "Teams" } });
        var badSystem = await mcp.CallToolAsync("save_notification_rule", new Dictionary<string, object?> { ["eventId"] = NotificationCatalog.BackupFailed, ["systems"] = new[] { "Sms" } });
        var badEvent = await mcp.CallToolAsync("save_notification_rule", new Dictionary<string, object?> { ["eventId"] = "evenement-inconnu" });
        var silenced = await TextAsync(mcp, "set_notification_silence", On(_Test, ("choice", "OneHour")));
        var during = await _Client.GetDataAsync<NotificationSilenceDto>($"/api/datacenters/{_Test.Id}/notifications-silence");
        var cleared = await TextAsync(mcp, "clear_notification_silence", On(_Test));
        var alerts = await TextAsync(mcp, "set_probe_alerts", new() { ["clientCode"] = "acme-mcp", ["teams"] = true });
        var keptAlerts = await TextAsync(mcp, "set_probe_alerts", new() { ["clientCode"] = "acme-mcp", ["emailTo"] = "it@example.com" });
        var unknownProbe = await mcp.CallToolAsync("set_probe_paused", new Dictionary<string, object?> { ["id"] = 987654, ["paused"] = true });
        var badMigration = await mcp.CallToolAsync("migrate_probe", new Dictionary<string, object?> { ["items"] = new[] { "illisible" } });
        var refused = await reader.CallToolAsync("save_notification_rule", new Dictionary<string, object?> { ["eventId"] = NotificationCatalog.BackupFailed, ["immediate"] = false });

        var saved = (await _Client.GetDataAsync<NotificationRulesDto>("/api/notification-rules")).Rules.Single(r => r.EventId == NotificationCatalog.BackupFailed);
        var probeAlerts = (await _Client.GetDataAsync<IReadOnlyList<ProbeClientAlerts>>("/api/probes/alerts")).Single(a => a.ClientCode == "acme-mcp");
        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(rule, Does.Contain(": fait."));
            Assert.That((saved.Immediate, saved.Systems), Is.EqualTo((true, new[] { IntegrationType.Teams })), "règle enregistrée, celle du lecteur refusée");
            Assert.That(Text(badSystem), Does.Contain("Sms").And.Contain("Smtp"), "système inconnu : valeurs permises");
            Assert.That(badEvent.IsError, Is.True);
            Assert.That(silenced, Does.Contain(": fait."));
            Assert.That(cleared, Does.Contain(": fait."));
            Assert.That(during.Until, Is.Not.Null, "notifications coupées");
            Assert.That(alerts, Does.Contain(": fait."));
            Assert.That(keptAlerts, Does.Contain(": fait."));
            Assert.That((probeAlerts.Teams, probeAlerts.EmailTo), Is.EqualTo((true, "it@example.com")), "ce qui n'est pas donné est gardé");
            Assert.That(unknownProbe.IsError is true && badMigration.IsError is true, Is.True);
            Assert.That(refused.IsError, Is.True);
            foreach (var tool in new[] { "save_notification_rule", "set_probe_paused" })
                Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == $"MCP {tool}"), Is.True, $"refus de {tool} tracé");
        });
    }

    [Test]
    public async Task TrashWrites_WhenRestoredErasedOrEmptied_ShouldActAndAskTheNameOrThePreview()
    {
        await using var mcp = await ConnectAsync(_Token);
        var ids = await SeedTrashAsync("mcp-corbeille-a", "mcp-corbeille-b", "mcp-corbeille-c");

        var restored = await TextAsync(mcp, "restore_trash", new() { ["id"] = ids[0] });
        var wrong = await mcp.CallToolAsync("erase_trash", new Dictionary<string, object?> { ["id"] = ids[1], ["confirmName"] = "autre" });
        var kept = (await _Client.GetDataAsync<IReadOnlyList<TrashItemDto>>("/api/trash")).Count;
        var erased = await TextAsync(mcp, "erase_trash", new() { ["id"] = ids[1], ["confirmName"] = "mcp-corbeille-b" });
        var preview = await TextAsync(mcp, "empty_trash", []);
        var previewId = System.Text.RegularExpressions.Regex.Match(preview, @"previewId ([0-9a-f]{12})").Groups[1].Value;
        var stale = await TextAsync(mcp, "empty_trash", new() { ["previewId"] = "000000000000" });
        var left = await _Client.GetDataAsync<IReadOnlyList<TrashItemDto>>("/api/trash");
        var emptied = await TextAsync(mcp, "empty_trash", new() { ["previewId"] = previewId });
        var after = await _Client.GetDataAsync<IReadOnlyList<TrashItemDto>>("/api/trash");

        Assert.Multiple(() =>
        {
            Assert.That(restored, Does.Contain("mcp-corbeille-a").And.Contain(": fait."));
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(kept, Is.GreaterThanOrEqualTo(2), "rien n'est effacé sans le bon nom");
            Assert.That(erased, Does.Contain("mcp-corbeille-b").And.Contain(": fait."));
            Assert.That(preview, Does.Contain("mcp-corbeille-c").And.Contain("Rien n'est fait"), "l'aperçu n'efface rien");
            Assert.That(stale, Does.Contain("a changé").And.Contain("previewId"), "identifiant périmé : nouvel aperçu, rien d'effacé");
            Assert.That(left.Any(i => i.Name == "mcp-corbeille-c"), Is.True);
            Assert.That(emptied, Does.Contain("Corbeille vidée"));
            Assert.That(after, Is.Empty);
        });
    }

    [Test]
    public async Task WebhooksWrites_WhenASecretIsGiven_ShouldNeverReturnOrAuditItAndAskTheNameToDelete()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        const string url = "https://hooks.example.test/services/JETON-ADRESSE-42";
        const string secret = "Secret-Webhook-42";

        var added = await TextAsync(mcp, "add_webhook", new() { ["name"] = "Webhook MCP", ["format"] = "Slack", ["url"] = url, ["secret"] = secret });
        var id = (await _Factory.Services.GetRequiredService<IWebhookService>().GetAllAsync(CancellationToken.None)).Single(w => w.Name == "Webhook MCP").Id;
        var changed = await TextAsync(mcp, "update_webhook", new() { ["id"] = id, ["enabled"] = false });
        var invalid = await mcp.CallToolAsync("add_webhook", new Dictionary<string, object?> { ["name"] = "Mauvais", ["format"] = "Json", ["url"] = "pas-une-adresse", ["secret"] = secret });
        var refused = await reader.CallToolAsync("add_webhook", new Dictionary<string, object?> { ["name"] = "Refusé", ["format"] = "Json", ["url"] = url, ["secret"] = secret });
        var wrong = await mcp.CallToolAsync("delete_webhook", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "autre" });
        var unknown = await mcp.CallToolAsync("update_webhook", new Dictionary<string, object?> { ["id"] = "inconnu", ["enabled"] = true });
        var deleted = await TextAsync(mcp, "delete_webhook", new() { ["id"] = id, ["confirmName"] = "Webhook MCP" });

        var audit = await AuditAsync();
        var texts = new[] { added, changed, Text(invalid), Text(refused), Text(wrong), Text(unknown), deleted }
            .Concat(audit.SelectMany(a => new[] { a.Details, a.DetailParts, a.EntityName, a.EntityId }));
        Assert.Multiple(() =>
        {
            Assert.That(added, Does.Contain("Webhook MCP : fait.").And.Contain("hooks.example.test"), "l'hôte seulement");
            Assert.That(changed, Does.Contain(": fait."));
            Assert.That(invalid.IsError is true && refused.IsError is true && unknown.IsError is true, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(deleted, Does.Contain(": fait."));
            Assert.That(texts.Where(t => t is not null && (t.Contains(secret, StringComparison.Ordinal) || t.Contains("JETON-ADRESSE", StringComparison.Ordinal))), Is.Empty,
                "ni l'adresse ni le secret dans une réponse ou à l'audit");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP update_webhook"), Is.True);
        });
    }

    /// <summary>Walls put in the trash as the deletion of a wall does; their identifiers in the trash.</summary>
    private async Task<long[]> SeedTrashAsync(params string[] names)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var user = new AppUser("alice", "alice@x", [UserRoles.DevOps], null, null);
        var rows = names.Select(n => TrashBin.Add(db, TrashKinds.Wall, n, new WallTrashSnapshot { Wall = new WallRow { Name = n, Title = n } }, user, DateTimeOffset.UtcNow)).ToList();
        await db.SaveChangesAsync();
        return [.. rows.Select(r => r.Id)];
    }
}
