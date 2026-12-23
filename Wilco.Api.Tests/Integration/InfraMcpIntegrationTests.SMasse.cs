using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using ModelContextProtocol.Protocol;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools for bulk actions and the Tools. The first call shows the preview (VMs named, excluded ones only counted) and its
///     previewId; with this previewId, the tool acts on a test datacenter, returns the arming link in production; an expired previewId returns
///     the new preview; without the right, refusal audited; a destructive action without the retyped text is refused before any call.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task BulkGuestsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vms = (await GuestsAsync(null))[^2..];
        int[] ids = [vms[0].VmId, vms[1].VmId, 99999];
        Dictionary<string, object?> Agent(string? previewId) => new() { ["datacenter"] = _Test.Id, ["vmIds"] = ids, ["previewId"] = previewId };
        Dictionary<string, object?> Power(string? previewId) => new() { ["datacenter"] = _Production.Id, ["vmIds"] = ids, ["action"] = "reset", ["previewId"] = previewId };

        var lower = await TextAsync(mcp, "bulk_guests_power", new() { ["datacenter"] = _Test.Id, ["vmIds"] = ids, ["action"] = "start" });
        var preview = await TextAsync(mcp, "bulk_guests_agent_job", Agent(null));
        var stale = await TextAsync(mcp, "bulk_guests_agent_job", Agent("000000000000"));
        var done = await TextAsync(mcp, "bulk_guests_agent_job", Agent(PreviewId(preview)));
        var replayed = await mcp.CallToolAsync("bulk_guests_agent_job", Agent(PreviewId(preview)));
        var asked = await TextAsync(mcp, "bulk_guests_power_job", Power(PreviewId(await TextAsync(mcp, "bulk_guests_power_job", Power(null)))));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("bulk_guests_power_job", Power(null));
        await RefuseAsync(_Production.Id, request.Id);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(lower, Does.StartWith("Aperçu (").Or.StartWith("Rien n'est fait"), "action « start » acceptée comme « Start »");
            Assert.That(preview, Does.StartWith("Aperçu (").And.Contain($"{vms[0].Name} ({vms[0].VmId})").And.Contain("Écartées : 1 VM").And.Contain("previewId : "));
            Assert.That(preview, Does.Not.Contain("99999"), "une VM écartée est comptée, jamais nommée");
            Assert.That(stale, Does.StartWith("Rien n'est fait : l'aperçu a changé").And.Contain(PreviewId(preview)), "previewId périmé : le nouvel aperçu");
            Assert.That(done, Does.Contain("Job : "));
            Assert.That(Text(replayed), Does.StartWith("Rien n'est fait : ce previewId a déjà servi"), "previewId à usage unique");
            Assert.That(audit.Any(a => a.Action == AuditActions.AccessDenied && a.Details?.Contains("HTTP 409", StringComparison.Ordinal) == true), Is.True,
                "rejeu tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP bulk_guests_agent_job"), Is.True, "VM écartée tracée au lancement");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(request.Gestures, Is.EqualTo("reset"));
            Assert.That(request.VmIds, Does.Contain(vms[0].VmId.ToString(CultureInfo.InvariantCulture)).And.Contain(vms[1].VmId.ToString(CultureInfo.InvariantCulture)),
                "une seule demande pour toutes les VM du lot");
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(refused), Does.Contain("Droit manquant"));
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP bulk_guests_power_job"), Is.True, "refus audité");
        });
    }

    [Test]
    public async Task BulkGuestsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        // A snapshot taken on the test datacenter: the fake cluster is shared, so the VM also has a last snapshot seen from production.
        var vm = (await GuestsAsync(null))[^1];
        await TextAsync(mcp, "create_snapshot", Vm(_Test, vm.VmId, ("snapshot", "mcp-masse")));
        var plan = new Dictionary<string, object?> { ["datacenter"] = _Production.Id, ["vmIds"] = new[] { vm.VmId } };
        Assert.That(await UntilAsync(async () => (await TextAsync(mcp, "get_bulk_snapshot_last_plan", plan)).Contains("mcp-masse", StringComparison.Ordinal)), Is.True,
            "le snapshot pris se voit dans le plan");
        var before = await ArmingRequestsAsync(_Production.Id);

        var results = new List<(string Tool, CallToolResult Wrong, CallToolResult Missing)>();
        foreach (var tool in new[] { "bulk_guests_snapshot_rollback_job", "bulk_guests_snapshot_rollback_delete_job", "bulk_guests_snapshot_delete_job" })
        {
            var arguments = new Dictionary<string, object?> { ["datacenter"] = _Production.Id, ["vmIds"] = new[] { vm.VmId } };
            var preview = await TextAsync(mcp, tool, arguments);
            arguments["previewId"] = PreviewId(preview);
            var missing = await mcp.CallToolAsync(tool, arguments);
            arguments["confirmName"] = "pas-elle";
            results.Add((tool, await mcp.CallToolAsync(tool, arguments), missing));
        }

        var after = await ArmingRequestsAsync(_Production.Id);
        Assert.Multiple(() =>
        {
            foreach (var (tool, wrong, missing) in results)
            {
                Assert.That(wrong.IsError, Is.True, tool);
                Assert.That(Text(wrong), Does.Contain("Non confirmé").And.Contain(vm.Name), tool);
                Assert.That(missing.IsError, Is.True, tool);
            }

            Assert.That(after, Is.EqualTo(before), "aucune demande d'armement pour un geste non confirmé");
        });
    }

    [Test]
    public async Task ApplyTool_WhenGrantedForOneToolOnAVm_ShouldAskAgainForAnotherToolOnTheSameVm()
    {
        await using var mcp = await ConnectAsync(_Token);
        var running = await GuestsAsync("running");
        var all = await TextAsync(mcp, "apply_tool", new() { ["datacenter"] = _Production.Id, ["tool"] = "onboot" });
        var vm = running.FirstOrDefault(g => all.Contains($"{g.Name} ({g.VmId})", StringComparison.Ordinal));
        Assert.That(vm, Is.Not.Null, "une VM allumée sans démarrage automatique dans le faux cluster : " + all);
        Dictionary<string, object?> Onboot(string? previewId) =>
            new() { ["datacenter"] = _Production.Id, ["tool"] = "onboot", ["vmIds"] = new[] { vm!.VmId }, ["previewId"] = previewId };
        Dictionary<string, object?> Evacuate(string? previewId) =>
            new() { ["datacenter"] = _Production.Id, ["tool"] = "evacuate", ["choice"] = vm!.Node, ["vmIds"] = new[] { vm.VmId }, ["previewId"] = previewId };

        var first = await TextAsync(mcp, "apply_tool", Onboot(null));
        var asked = await TextAsync(mcp, "apply_tool", Onboot(PreviewId(first)));
        Assert.That(asked, Does.StartWith("Rien n'est fait"), first + " || " + asked);
        var request = await PendingAsync(_Production.Id);
        await DecideAsync(_Production.Id, request.Id);
        var evacuate = await TextAsync(mcp, "apply_tool", Evacuate(PreviewId(await TextAsync(mcp, "apply_tool", Evacuate(null)))));
        Assert.That(evacuate, Does.StartWith("Rien n'est fait"), "un accord pour onboot ne sert pas à evacuate : " + evacuate);
        var other = await PendingAsync(_Production.Id);
        var onboot = await TextAsync(mcp, "apply_tool", Onboot(PreviewId(await TextAsync(mcp, "apply_tool", Onboot(null)))));

        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(request.Gestures, Is.EqualTo(global::Entities.Services.TokenArmingRules.ToolApply));
            Assert.That(request.VmNames, Does.EndWith(",onboot"), "l'accord nomme l'outil après la VM");
            Assert.That(evacuate, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{other.Id}"), "un accord pour onboot ne sert pas à evacuate");
            Assert.That(other.Id, Is.Not.EqualTo(request.Id));
            Assert.That(other.VmNames, Does.EndWith(",evacuate"));
            Assert.That(onboot, Does.Contain("Job : "), "l'outil accordé passe sous son accord");
        });
    }

    [Test]
    public async Task ToolsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = (await GuestsAsync(null)).FirstOrDefault(g => !_Used.Contains(g.VmId)) ?? (await GuestsAsync(null))[^1];
        Dictionary<string, object?> Cpu(string? previewId)
        {
            var arguments = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmIds"] = new[] { vm.VmId }, ["sockets"] = 1, ["cores"] = vm.CpuCores == 3 ? 2 : 3 };
            if (previewId is not null)
                arguments["previewId"] = previewId;
            return arguments;
        }

        var preview = await TextAsync(mcp, "preview_cpu_bulk", Cpu(null));
        var applied = await TextAsync(mcp, "apply_cpu_bulk", Cpu(PreviewId(preview)));
        var ram = await TextAsync(mcp, "apply_ram_reclaim", new() { ["datacenter"] = _Test.Id, ["vmIds"] = new[] { vm.VmId } });
        var tool = await TextAsync(mcp, "apply_tool", new() { ["datacenter"] = _Test.Id, ["tool"] = "onboot" });
        var node = (await GuestsAsync(null))[0].Node;
        var asked = await TextAsync(mcp, "refresh_tool_updates", new() { ["datacenter"] = _Production.Id, ["node"] = node });
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("apply_cpu_bulk", Cpu(PreviewId(preview)));
        await RefuseAsync(_Production.Id, request.Id);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(preview, Does.StartWith("Aperçu (").And.Contain($"{vm.Name} ({vm.VmId})").And.Contain("previewId : ").And.Contain("appeler apply_cpu_bulk"),
                "l'aperçu seul nomme l'outil qui applique");
            Assert.That(applied, Does.Contain("Job : "), "même previewId : le CPU change, un job");
            Assert.That(ram, Does.StartWith("Aperçu ("), "sans previewId : l'aperçu seulement");
            Assert.That(tool, Does.StartWith("Aperçu (").And.Contain("onboot"));
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(request.Gestures, Is.EqualTo(global::Entities.Services.TokenArmingRules.UpdatesRefresh));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP apply_cpu_bulk"), Is.True, "refus audité");
        });
    }

    /// <summary>Arming request denied at the end of the test: the fake cluster is shared, another test does not take it for its own.</summary>
    private async Task RefuseAsync(string datacenterId, long id) =>
        (await _Client.PostAsync($"/api/datacenters/{datacenterId}/arming-requests/{id}/refuse", null)).EnsureSuccessStatusCode();

    private static string PreviewId(string preview) => PreviewIdPattern().Match(preview) is { Success: true } match ? match.Groups[1].Value : "";

    [GeneratedRegex("previewId [:=] ([0-9a-f]{12})")]
    private static partial Regex PreviewIdPattern();
}
