using System.Globalization;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive actions of node maintenance, power and management cards through MCP against the fake
///     Proxmox: a maintenance first returns its preview and its previewId (expired: the new preview); in production nothing is done and the
///     request names the action and the node (or the datacenter); what only touches the database acts right away (schedule, cancel, ignored
///     return, card); wrong retyped name refused before any request; without the right, refusal traced; a card password is never returned or
///     noted.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string CardSecret = "Mcp-carte-7c1";

    [Test]
    public async Task MaintenanceWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var node = (await GuestsAsync("running")).First().Node;
        Dictionary<string, object?> Start(DatacenterDto dc, string? previewId = null) =>
            previewId is null ? On(dc, ("node", node), ("operations", "evacuate")) : On(dc, ("node", node), ("operations", "evacuate"), ("previewId", previewId));

        var preview = await TextAsync(mcp, "start_maintenance", Start(_Test));
        var stale = await TextAsync(mcp, "start_maintenance", Start(_Test, "000000000000"));
        var asked = await TextAsync(mcp, "start_maintenance", Start(_Production, PreviewId(await TextAsync(mcp, "start_maintenance", Start(_Production)))));
        var request = await PendingAsync(_Production.Id);
        var cluster = await TextAsync(mcp, "start_maintenance_cluster", On(_Production));
        var helper = await TextAsync(mcp, "launch_helper_script", On(_Production, ("slug", "debian"), ("name", "mcp-ct"), ("vnet", "vnet1"), ("octet", 50),
            ("node", node), ("storage", "local-lvm"), ("diskGb", 4), ("cores", 1), ("memoryMb", 512)));
        var helperRequest = await PendingAsync(_Production.Id);
        var requests = await RequestCountAsync();
        var wrongName = await mcp.CallToolAsync("restore_host_backup", On(_Production, ("node", node), ("backupTime", 1_700_000_000L), ("parts", new[] { "Network" }),
            ("confirmName", node + "x")));
        var requestsAfter = await RequestCountAsync();
        // Database only: scheduled on the test datacenter (preview first), then cancelled; return ignored.
        var runAt = DateTimeOffset.UtcNow.AddHours(8).ToString("o", CultureInfo.InvariantCulture);
        var schedulePreview = await TextAsync(mcp, "schedule_maintenance", On(_Test, ("node", node), ("runAt", runAt), ("operations", "evacuate")));
        var scheduled = await TextAsync(mcp, "schedule_maintenance", On(_Test, ("node", node), ("runAt", runAt), ("operations", "evacuate"), ("previewId", PreviewId(schedulePreview))));
        var cancelled = await TextAsync(mcp, "cancel_maintenance_schedule", new() { ["id"] = int.Parse(ScheduleId().Match(scheduled).Groups[1].Value, CultureInfo.InvariantCulture) });
        var dismissed = await TextAsync(mcp, "dismiss_maintenance_return", On(_Test, ("node", node)));
        var unknownJob = await mcp.CallToolAsync("resume_maintenance", On(_Test, ("jobId", "inconnu")));
        var refused = await reader.CallToolAsync("start_maintenance", Start(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(preview, Does.StartWith("Rien n'est fait. previewId : ").And.Contain(node), "l'aperçu d'abord");
            Assert.That(stale, Does.StartWith("Rien n'est fait : l'aperçu a changé").And.Contain(PreviewId(preview)), "aperçu périmé : le nouvel aperçu");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "maintenance-start" } && request.VmNames == node, Is.True, "le geste et le nœud nommés dans la demande");
            Assert.That(cluster, Does.StartWith("Rien n'est fait. previewId : "), "tout le cluster : le plan d'abord");
            Assert.That(helper, Does.StartWith("Rien n'est fait"));
            Assert.That(helperRequest is { Gestures: "helper-script", VmNames: "mcp-ct" }, Is.True, "le conteneur à créer nommé");
            Assert.That(wrongName.IsError, Is.True, "nom recopié faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP restore_host_backup"), Is.True, "refus tracé");
            Assert.That(scheduled, Does.StartWith("Maintenance programmée (id "));
            Assert.That(cancelled, Does.EndWith("annulée."));
            Assert.That(audit.Any(a => a.Action == AuditActions.MaintenanceSchedule && a.Success) && audit.Any(a => a.Action == AuditActions.MaintenanceUnschedule),
                Is.True, "programmation et annulation auditées");
            Assert.That(dismissed, Does.StartWith("Retour ignoré sur " + node));
            Assert.That(audit.Any(a => a.Action == AuditActions.ReturnDismiss && a.EntityId == node), Is.True, "retour ignoré audité");
            Assert.That(unknownJob.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP resume_maintenance"), Is.True, "job inconnu : refus tracé");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP start_maintenance"), Is.True, "sans le droit : refus tracé");
        });
    }

    [Test]
    public async Task NodeHardwareWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var node = (await GuestsAsync("running")).Last().Node;

        var saved = await TextAsync(mcp, "save_node_hardware_card", On(_Test, ("node", node), ("kind", "Idrac"), ("address", $"http://bmc.test/{node}"),
            ("username", "root"), ("password", CardSecret)));
        var powerOn = await TextAsync(mcp, "power_node_hardware_on", On(_Production, ("node", node)));
        var request = await PendingAsync(_Production.Id);
        var shutdown = await TextAsync(mcp, "shutdown_cluster_power", On(_Production, ("confirmName", _Production.Name)));
        var shutdownRequest = await PendingAsync(_Production.Id);
        var requests = await RequestCountAsync();
        var wrongNode = await mcp.CallToolAsync("power_node_hardware_off", On(_Production, ("node", node), ("confirmName", "autre")));
        var wrongDc = await mcp.CallToolAsync("shutdown_cluster_power", On(_Production, ("confirmName", "autre")));
        var requestsAfter = await RequestCountAsync();
        var refused = await reader.CallToolAsync("start_cluster_node_scripts", On(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(saved, Does.StartWith($"Carte de gestion de {node} : fait."));
            Assert.That(audit.Any(a => a.Action == AuditActions.NodeManagementCard && a.EntityId == node), Is.True, "carte enregistrée, auditée");
            Assert.That(powerOn, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "bmc-power-on" } && request.VmNames == node, Is.True, "le geste et le nœud nommés");
            Assert.That(shutdown, Does.StartWith("Rien n'est fait"));
            Assert.That(shutdownRequest is { Gestures: "cluster-shutdown" } && shutdownRequest.VmNames == _Production.Name, Is.True, "le datacenter nommé");
            Assert.That(wrongNode.IsError == true && wrongDc.IsError == true, Is.True, "nom recopié faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP power_node_hardware_off"), Is.True, "refus tracé");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP start_cluster_node_scripts"), Is.True, "sans le droit : refus tracé");
            Assert.That(saved + powerOn, Does.Not.Contain(CardSecret), "mot de passe jamais rendu");
        });
        Assert.That(audit.Where(a => (a.Details + a.EntityName + a.DetailParts).Contains(CardSecret, StringComparison.Ordinal)), Is.Empty,
            "mot de passe jamais noté à l'audit");
    }
}
