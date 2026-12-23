using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Last MCP tools against the fake Proxmox: a node version upgrade first returns its state and its previewId, refuses a
///     wrong datacenter name before any request, then in production does nothing and names the action and the node; a VM upgrade asks for its
///     retyped name and the three VM actions; a schedule runs right away under its retyped name; the key reads its own mandates.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task NodeMajorUpgrade_WhenPreviewedThenConfirmedOnProductionOrNotValidated_ShouldAskTheLinkOrRefuse()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var node = (await GuestsAsync("running")).First().Node;
        Dictionary<string, object?> Start(DatacenterDto dc, string? previewId = null, string? confirm = null) =>
            On(dc, ("node", node), ("previewId", previewId), ("confirmName", confirm));

        var state = await TextAsync(mcp, "get_node_major_upgrade", On(_Test, ("node", node)));
        var validated = await TextAsync(mcp, "validate_node_major_upgrade", On(_Test, ("node", node)));
        var preview = await TextAsync(mcp, "start_node_major_upgrade", Start(_Production));
        var requests = await RequestCountAsync();
        var wrongName = await mcp.CallToolAsync("start_node_major_upgrade", Start(_Production, PreviewId(preview), "autre"));
        var requestsAfter = await RequestCountAsync();
        var asked = await TextAsync(mcp, "start_node_major_upgrade", Start(_Production, PreviewId(preview), _Production.Name));
        var request = await PendingAsync(_Production.Id);
        var testPreview = await TextAsync(mcp, "start_node_major_upgrade", Start(_Test));
        var notValidated = await mcp.CallToolAsync("start_node_major_upgrade", Start(_Test, PreviewId(testPreview), _Test.Name));
        var refused = await reader.CallToolAsync("start_node_major_upgrade", Start(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(state, Is.Not.Empty);
            Assert.That(validated, Is.Not.Empty);
            Assert.That(preview, Does.StartWith("Rien n'est fait. previewId : "), "l'état d'abord");
            Assert.That(wrongName.IsError, Is.True, "nom du datacenter faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(request is { Gestures: "maintenance-major" } && request.VmNames == node, Is.True, "le geste et le nœud nommés");
            Assert.That(notValidated.IsError, Is.True, "« Valider » obligatoire avant « Lancer » : le refus du service");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP start_node_major_upgrade"), Is.True, "sans le droit : refus tracé");
        });
    }

    [Test]
    public async Task GuestDistUpgrade_WhenNameWrongOrOnProduction_ShouldRefuseBeforeArmingOrAskTheThreeGestures()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = await TakeAsync("running");

        var offer = await TextAsync(mcp, "get_guest_dist_upgrade_offer", On(_Test, ("vmId", vm.VmId)));
        var requests = await RequestCountAsync();
        var wrongName = await mcp.CallToolAsync("start_guest_dist_upgrade", On(_Production, ("vmId", vm.VmId), ("confirmName", "autre")));
        var requestsAfter = await RequestCountAsync();
        var asked = await TextAsync(mcp, "start_guest_dist_upgrade", On(_Production, ("vmId", vm.VmId), ("confirmName", vm.Name)));
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var gestures = await db.TokenArmingRequests.AsNoTracking().Where(r => r.DatacenterId == _Production.Id && r.State == TokenArmingState.Pending)
            .Select(r => r.Gestures).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(offer, Does.StartWith("Aucune montée de version proposée"), "VM sans Debian lu : pas de bouton");
            Assert.That(wrongName.IsError, Is.True, "nom de la VM faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(string.Join(",", gestures), Does.Contain("packages").And.Contain("snapshot").And.Contain("reboot"), "paquets, snapshot et redémarrage de la VM");
        });
    }

    [Test]
    public async Task RunPlannerNow_WhenNameWrongOrRight_ShouldRefuseBeforeAnyCallOrStartTheJob()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = await TakeAsync("running");
        var schedule = $$$"""{"name":"Passage direct","vmIds":[{{{vm.VmId}}}],"steps":[{"kind":"Reboot"}],"when":{"repeat":"Daily","time":"05:00:00"}}""";
        var created = await TextAsync(mcp, "create_planner", new() { ["datacenter"] = _Test.Id, ["schedule"] = schedule });
        var id = int.Parse(ScheduleId().Match(created).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        var wrong = await mcp.CallToolAsync("run_planner_now", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "pas-elle" });
        var ran = await TextAsync(mcp, "run_planner_now", new() { ["id"] = id, ["confirmName"] = "passage direct" });

        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(ran, Does.StartWith("Programmation « Passage direct » exécutée").And.Contain("Job : "));
        });
    }

    [Test]
    public async Task KeyMandates_WhenTheKeyAsksItsOwn_ShouldListThem()
    {
        await using var mcp = await ConnectAsync(_Token);

        var mandates = await TextAsync(mcp, "list_key_mandates", []);
        var rows = await TextAsync(mcp, "get_health_fix_rows", new() { ["target"] = _Test.Id });
        var packages = await TextAsync(mcp, "list_app_packages", []);

        Assert.Multiple(() =>
        {
            Assert.That(mandates, Does.Match("(Jours par défaut|Default days)").And.Matches("(Jours max|Max \\(days\\))"), "les mandats de la clé qui appelle et ce qu'elle peut proposer");
            Assert.That(mandates, Does.Contain("« claude-infra »").And.Not.Contain("***"), "nom de la clé, jamais masqué");
            Assert.That(rows, Is.Not.Empty);
            Assert.That(packages, Is.Not.Empty);
        });
    }
}
