using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Writes: silent PBS, jobs, tasks, Health and reports" against the fake Proxmox: each tool acts
///     like its screen, asks for the arming link in production when it talks to Proxmox, and each refusal (right, unknown object, wrong
///     retyped name) leaves a "MCP outil" trace; a deletion without the retyped name is refused before any call.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    // ------------------------------------------------------------------ silent PBS, jobs and tasks

    [Test]
    public async Task JobsWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var record = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Test.Id, CancellationToken.None);
        var hold = new TaskCompletionSource();
        var job = await _Factory.Services.GetRequiredService<IJobRunner>().StartAsync("mcp-sante", "Job tenu", record, AppUser.System,
            [new JobStep("tenue", async _ => { await hold.Task; return (string?)null; }), new JobStep("suite", _ => Task.FromResult<string?>(null))], 1);

        var refused = await reader.CallToolAsync("cancel_job", new Dictionary<string, object?> { ["id"] = job.Id });
        var unknown = await mcp.CallToolAsync("cancel_job", new Dictionary<string, object?> { ["id"] = "job-inconnu" });
        var done = await TextAsync(mcp, "cancel_job", new() { ["id"] = job.Id });
        hold.SetResult();

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("Interruption de « Job tenu » demandée"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(unknown.IsError, Is.True);
            Assert.That(audit.Count(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP cancel_job"), Is.GreaterThanOrEqualTo(2), "refus et job inconnu tracés");
        });
    }

    [Test]
    public async Task PbsMuteWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var created = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS muet MCP", DatacenterProtection.Production), ApiFactory.Json);
        var pbs = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        Dictionary<string, object?> Card() => new()
        {
            ["id"] = pbs.Id, ["kind"] = "Idrac", ["address"] = "10.0.9.9", ["username"] = "root", ["password"] = "Carte-Secrete-42"
        };

        // The address of the card sets where its password goes: saving requires arming the production server, like the rest.
        var unarmed = await mcp.CallToolAsync("save_pbs_mute_card", Card());
        var asked = await TextAsync(mcp, "restart_pbs_mute_service", new() { ["id"] = pbs.Id });
        var request = await PendingAsync(pbs.Id);
        var refused = await reader.CallToolAsync("save_pbs_mute_card", Card());
        // Test server: no arming, the card is saved.
        var tested = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS carte MCP test", DatacenterProtection.Test), ApiFactory.Json);
        var testPbs = (await tested.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        var saved = await TextAsync(mcp, "save_pbs_mute_card", new Dictionary<string, object?>
        {
            ["id"] = testPbs.Id, ["kind"] = "Idrac", ["address"] = "10.0.9.9", ["username"] = "root", ["password"] = "Carte-Secrete-42"
        });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(unarmed.IsError, Is.True, "serveur de production non armé : carte refusée");
            Assert.That(saved, Does.Contain("Carte de gestion du PBS PBS carte MCP test : fait.").And.Not.Contain("Carte-Secrete-42"));
            Assert.That(audit.Any(a => a.Action == AuditActions.PbsManagementCard && a.EntityId == testPbs.Id), Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"), "PBS de production : armement demandé, service non relancé");
            Assert.That(request is { Gestures: "pbs-mute-restart", VmNames: "PBS muet MCP", TargetKind: TokenArmingTarget.Pbs }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_pbs_mute_card"), Is.True);
        });
    }

    [Test]
    public async Task TasksWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var listed = await TextAsync(mcp, "list_tasks", new() { ["datacenter"] = _Test.Id, ["limit"] = 1 });
        var upid = System.Text.RegularExpressions.Regex.Match(listed, @"UPID:[^\s,;]+").Value;

        var done = await mcp.CallToolAsync("stop_task", On(_Test, ("upid", upid)));
        var asked = await TextAsync(mcp, "stop_task", On(_Production, ("upid", upid)));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("stop_task", On(_Test, ("upid", upid)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(upid, Does.StartWith("UPID:"));
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "task-stop" } && request.VmNames == upid, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP stop_task"), Is.True);
        });
    }

    // ------------------------------------------------------------------ Health and reports

    [Test]
    public async Task HealthWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var report = await SendDataAsync<HealthReportDto>(HttpMethod.Post, "/api/health/refresh");
        var alert = report.Sections.Single(s => s.Id == _Test.Id).Findings.First(f => f.Key is not null && f.Check is not null);
        Dictionary<string, object?> Alert() => new() { ["target"] = _Test.Id, ["check"] = alert.Check, ["subject"] = alert.Subject, ["comment"] = "ticket MCP", ["days"] = 7 };

        var ignored = await TextAsync(mcp, "ignore_health", Alert());
        var decision = (await _Client.GetDataAsync<IReadOnlyList<HealthDecisionDto>>("/api/health/decisions")).First(d => d.Key == alert.Key && d.Active);
        var reactivated = await TextAsync(mcp, "reactivate_health", new() { ["id"] = decision.Id });
        var unknown = await mcp.CallToolAsync("ignore_health", new Dictionary<string, object?> { ["target"] = _Test.Id, ["check"] = "inconnue", ["comment"] = "x" });
        var refused = await reader.CallToolAsync("ignore_health", Alert());
        var totp = await mcp.CallToolAsync("start_health_root_totp", On(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(ignored, Does.Contain(": fait."));
            Assert.That(reactivated, Does.Contain(": fait."));
            Assert.That(unknown.IsError, Is.True);
            Assert.That(audit.Count(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP ignore_health"), Is.GreaterThanOrEqualTo(2), "alerte inconnue et droit manquant tracés");
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(totp), Does.Contain("2FA de root"), "le secret de la 2FA ne passe jamais par un agent");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP start_health_root_totp"), Is.True);
        });
    }

    [Test]
    public async Task HealthGesturesWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = (await GuestsAsync(null)).First();
        Dictionary<string, object?> Replicate(DatacenterDto dc) => On(dc, ("vmIds", new[] { vm.VmId }), ("target", "pve-node-02"));

        var done = await mcp.CallToolAsync("replicate_health", Replicate(_Test));
        var asked = await TextAsync(mcp, "replicate_health", Replicate(_Production));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("replicate_health", Replicate(_Test));
        var refusedRerun = await reader.CallToolAsync("rerun_health", On(_Test, ("upid", "UPID:pve-node-01:0:0:0:qmigrate:100:root@pam:")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request.Gestures, Is.EqualTo("health-replicate"));
            Assert.That(request.VmIds, Is.EqualTo(vm.VmId.ToString(CultureInfo.InvariantCulture)));
            Assert.That(refused.IsError, Is.True);
            Assert.That(refusedRerun.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP replicate_health"), Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP rerun_health"), Is.True);
        });
    }

    [Test]
    public async Task LoadCapacityPlanWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var target = On(_Test, ("node", "pve-node-01"), ("model", "EPYC 9354"), ("cores", 32), ("threads", 64));

        var saved = await TextAsync(mcp, "save_load_capacity_plan_target", target);
        var removed = await TextAsync(mcp, "remove_load_capacity_plan_target", On(_Test, ("node", "pve-node-01"), ("confirmName", "pve-node-01")));
        var refused = await reader.CallToolAsync("save_load_capacity_plan_target", target);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(saved, Does.Contain("Cible CPU de pve-node-01 : fait.").And.Contain("EPYC 9354"));
            Assert.That(removed, Does.Contain("Retrait de la cible CPU de pve-node-01 : fait."));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_load_capacity_plan_target"), Is.True);
        });
    }

    [Test]
    public async Task LoadCapacityPlanDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        await TextAsync(mcp, "save_load_capacity_plan_target", On(_Test, ("node", "pve-node-02"), ("model", "Xeon 6"), ("cores", 16), ("threads", 32)));

        var wrong = await mcp.CallToolAsync("remove_load_capacity_plan_target", On(_Test, ("node", "pve-node-02"), ("confirmName", "pve-node-01")));
        var missing = await mcp.CallToolAsync("remove_load_capacity_plan_target", On(_Test, ("node", "pve-node-02")));
        var wrongReference = await mcp.CallToolAsync("remove_load_capacity_plan_reference", On(_Test, ("confirmName", "autre")));
        var kept = await TextAsync(mcp, "remove_load_capacity_plan_target", On(_Test, ("node", "pve-node-02"), ("confirmName", "pve-node-02")));

        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(Text(wrongReference), Does.Contain("Non confirmé"));
            Assert.That(kept, Does.Contain(": fait."), "la cible était restée jusqu'au bon nom");
        });
    }

    [Test]
    public async Task LogAlertsWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var preview = await TextAsync(mcp, "preview_log_alert", new() { ["pattern"] = "segfault" });
        var created = await TextAsync(mcp, "create_log_alert", new() { ["pattern"] = "segfault-mcp", ["levels"] = new[] { "Error" } });
        var number = (await _Factory.Services.GetRequiredService<ILogAlertService>().ListAsync(CancellationToken.None)).Single(a => a.Pattern == "segfault-mcp").Number;
        var updated = await TextAsync(mcp, "update_log_alert", new() { ["number"] = number, ["threshold"] = 9 });
        var badLevel = await mcp.CallToolAsync("update_log_alert", new Dictionary<string, object?> { ["number"] = number, ["levels"] = new[] { "Fatal" } });
        var deleted = await TextAsync(mcp, "delete_log_alert", new() { ["number"] = number, ["confirmName"] = number.ToString(CultureInfo.InvariantCulture) });
        var refused = await reader.CallToolAsync("create_log_alert", new Dictionary<string, object?> { ["pattern"] = "x" });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(preview, Is.Not.Empty);
            Assert.That(created, Does.Contain($"Alerte de journaux n° {number} : fait."));
            Assert.That(updated, Does.Contain("9").And.Contain("segfault-mcp"), "seuil changé, motif gardé");
            Assert.That(Text(badLevel), Does.Contain("Fatal"));
            Assert.That(deleted, Does.Contain(": fait."));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP create_log_alert"), Is.True);
        });
    }

    [Test]
    public async Task LogAlertsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var alerts = _Factory.Services.GetRequiredService<ILogAlertService>();
        var alert = await alerts.CreateAsync(new LogAlertRequest { Pattern = "garde-mcp" }, AppUser.System, CancellationToken.None);

        var wrong = await mcp.CallToolAsync("delete_log_alert", new Dictionary<string, object?> { ["number"] = alert.Number, ["confirmName"] = "0" });
        var missing = await mcp.CallToolAsync("delete_log_alert", new Dictionary<string, object?> { ["number"] = alert.Number });

        Assert.Multiple(async () =>
        {
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That((await alerts.ListAsync(CancellationToken.None)).Any(a => a.Number == alert.Number), Is.True, "alerte gardée");
        });
    }

    [Test]
    public async Task ReportMailWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var layout = (await _Client.GetDataAsync<ReportMailConfigDto>("/api/report-mail")).Layout;
        var json = JsonSerializer.Serialize(layout, ApiFactory.Json);

        var preview = await TextAsync(mcp, "preview_report_mail", []);
        var values = await TextAsync(mcp, "values_report_mail", new() { ["layout"] = json });
        var saved = await TextAsync(mcp, "save_report_mail", new() { ["layout"] = json });
        var unreadable = await mcp.CallToolAsync("save_report_mail", new Dictionary<string, object?> { ["layout"] = "{\"blocks\":" });
        var refused = await reader.CallToolAsync("save_report_mail", new Dictionary<string, object?> { ["layout"] = json });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(preview, Does.StartWith("Objet").And.Not.Contain("<"), "texte, jamais de HTML");
            Assert.That(values, Is.Not.Empty);
            Assert.That(saved, Does.StartWith("Mail de rapport : fait."));
            Assert.That(Text(unreadable), Does.Contain("Mise en page illisible"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_report_mail"), Is.True);
        });
    }

    [Test]
    public async Task ReportsWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = (await GuestsAsync(null)).First();

        var reached = await mcp.CallToolAsync("ignore_report_pra_risk", Vm(_Test, vm.VmId, ("comment", "risque accepté")));
        var refused = await reader.CallToolAsync("ignore_report_pra_risk", Vm(_Test, vm.VmId));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(reached), Does.Not.Contain("Droit manquant"), "le service est appelé");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP ignore_report_pra_risk"), Is.True);
        });
    }

    [Test]
    public async Task VulnerabilitiesWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var review = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Dictionary<string, object?> Mute(string on) => new() { ["kind"] = "Package", ["value"] = "openssl-mcp", ["reason"] = "suivi par ticket", ["reviewOn"] = on };

        var muted = await TextAsync(mcp, "mute_vulnerability", Mute(review));
        var id = (await _Client.GetDataAsync<IReadOnlyList<VulnerabilityMuteDto>>("/api/vulnerabilities/mutes")).Single(m => m.Value == "openssl-mcp").Id;
        var unmuted = await TextAsync(mcp, "unmute_vulnerability", new() { ["id"] = id });
        var badDate = await mcp.CallToolAsync("mute_vulnerability", Mute("31/12/2027"));
        var refused = await reader.CallToolAsync("mute_vulnerability", Mute(review));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(muted, Does.Contain("Sourdine de openssl-mcp : fait."));
            Assert.That(unmuted, Does.Contain(": fait."));
            Assert.That(Text(badDate), Does.Contain("Date illisible"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP mute_vulnerability"), Is.True);
        });
    }

    private async Task<T> SendDataAsync<T>(HttpMethod method, string url)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
