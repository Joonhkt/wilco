using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive network actions through MCP against the fake Proxmox: each action acts on the test datacenter (audit),
///     asks in production for the arming link (object and value named, nothing is done), is refused without the right (refusal traced); a wrong
///     retyped name is refused before any request; "Apply" on the SDN goes through its preview; the Network report only writes to the database.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task CorosyncLinksWrites_WhenProductionWrongNameOrNoRight_ShouldAskTheLinkOrRefuseBeforeAnyCallAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var cluster = (await _Client.GetFromJsonAsync<ApiResponse<CorosyncLinksDto>>($"/api/datacenters/{_Production.Id}/corosync-links", ApiFactory.Json))!
            .Data!.ClusterName;

        var asked = await TextAsync(mcp, "edit_corosync_link",
            On(_Production, ("link", 1), ("confirmName", cluster), ("addresses", new[] { "pve2=10.9.1.2" }), ("priority", 5)));
        var request = await PendingAsync(_Production.Id);
        var before = await RequestCountAsync();
        var wrong = await mcp.CallToolAsync("remove_corosync_link", On(_Production, ("link", 1), ("confirmName", cluster + "-x")));
        var after = await RequestCountAsync();
        var refused = await reader.CallToolAsync("edit_corosync_link", On(_Test, ("link", 1), ("confirmName", cluster)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "corosync-link-edit", VmNames: "link1 pve2=10.9.1.2 priority=5" }, Is.True, "lien et valeurs nommés");
            Assert.That(wrong.IsError, Is.True, "nom du cluster faux : refusé");
            Assert.That(after, Is.EqualTo(before), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP remove_corosync_link"), Is.True, "refus tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.CorosyncLinkRemove or AuditActions.CorosyncLinkEdit), Is.False, "rien n'est lancé");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP edit_corosync_link"), Is.True);
        });
    }

    [Test]
    public async Task NetworkReportWrites_WhenAddedChangedOrDeleted_ShouldWriteInWilcoOnlyAndRefuseAWrongNameOrNoRight()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var added = await TextAsync(mcp, "add_network_device", new Dictionary<string, object?> { ["name"] = "fw-mcp", ["ip"] = "10.77.0.1", ["role"] = "Firewall" });
        var id = Regex.Match(added, "id=(\\S+)\\)?").Groups[1].Value.TrimEnd(')');
        var updated = await TextAsync(mcp, "update_network_device", new Dictionary<string, object?> { ["id"] = id, ["name"] = "fw-mcp-2" });
        var wrong = await mcp.CallToolAsync("delete_network_device", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "fw-mcp" });
        var deleted = await TextAsync(mcp, "delete_network_device", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "fw-mcp-2" });
        var tunnel = await TextAsync(mcp, "add_network_tunnel",
            new Dictionary<string, object?> { ["name"] = "vpn-mcp", ["endpointA"] = "10.77.0.1", ["endpointB"] = "10.78.0.1", ["networksA"] = "10.77.0.0/24", ["networksB"] = "10.78.0.0/24" });
        var tunnelId = Regex.Match(tunnel, "id=(\\S+)").Groups[1].Value;
        var tunnelGone = await TextAsync(mcp, "delete_network_tunnel", new Dictionary<string, object?> { ["id"] = tunnelId, ["confirmName"] = "vpn-mcp" });
        var vlan = await TextAsync(mcp, "save_network_vlan", On(_Production, ("tag", 140), ("name", "clients"), ("color", "#336699")));
        var refused = await reader.CallToolAsync("add_network_device", new Dictionary<string, object?> { ["name"] = "x", ["ip"] = "10.77.0.9" });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(added, Does.Contain("fw-mcp (10.77.0.1)"));
            Assert.That(updated, Does.Contain("fw-mcp-2 (10.77.0.1)"), "adresse gardée");
            Assert.That(wrong.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_network_device"), Is.True, "nom faux : tracé");
            Assert.That(deleted, Does.Contain("fw-mcp-2"));
            Assert.That(tunnelGone, Does.Contain("vpn-mcp"));
            Assert.That(vlan, Does.Contain("140 clients #336699"), "en production : en base, sans armement");
            Assert.That(audit.Count(a => a.EntityType == AuditEntityTypes.Network && a.Success), Is.GreaterThanOrEqualTo(6), "chaque écriture auditée");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP add_network_device"), Is.True);
        });
    }

    [Test]
    public async Task NodeNetworkEditWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var node = _Factory.FakePveState.NodeStates().Select(n => n.Name).Order(StringComparer.Ordinal).First();
        Dictionary<string, object?> Bridge(DatacenterDto dc) => On(dc, ("node", node), ("kind", "Bridge"), ("name", "vmbr9"), ("ports", new[] { "eno4" }));

        var saved = await TextAsync(mcp, "save_node_network", Bridge(_Test));
        var cancelled = await TextAsync(mcp, "cancel_node_network", On(_Test, ("node", node)));
        var asked = await TextAsync(mcp, "apply_node_network", On(_Production, ("node", node)));
        var request = await PendingAsync(_Production.Id);
        var before = await RequestCountAsync();
        var wrong = await mcp.CallToolAsync("delete_node_network", On(_Production, ("node", node), ("iface", "vmbr9"), ("confirmName", "vmbr8")));
        var after = await RequestCountAsync();
        var refused = await reader.CallToolAsync("save_node_network", Bridge(_Test));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(saved, Does.Contain("vmbr9"), "écrit en attente, réseau relu");
            Assert.That(cancelled, Does.Not.StartWith("Rien n'est fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.NodeNetworkEdit && a.Success), Is.True, "écriture auditée");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "node-net-apply" } && request.VmNames == node, Is.True, "le nœud nommé dans la demande");
            Assert.That(wrong.IsError, Is.True);
            Assert.That(after, Is.EqualTo(before), "nom faux : avant toute demande");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_node_network"), Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_node_network"), Is.True);
        });
    }

    [Test]
    public async Task SdnWrites_WhenTestDatacenterProductionWrongNameOrNoRight_ShouldActAskTheLinkOrRefuseAndApplyAfterThePreview()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var zone = await TextAsync(mcp, "create_sdn_zone", On(_Test, ("name", "mcpz"), ("type", "simple")));
        var vnet = await TextAsync(mcp, "create_sdn_vnet", On(_Test, ("name", "mcpv"), ("zone", "mcpz")));
        var subnet = await TextAsync(mcp, "create_sdn_subnet", On(_Test, ("vnet", "mcpv"), ("cidr", "10.66.0.0/24"), ("gateway", "10.66.0.1")));
        var preview = await TextAsync(mcp, "apply_sdn", On(_Test));
        var stale = await TextAsync(mcp, "apply_sdn", On(_Test, ("previewId", "000000000000")));
        var applied = await TextAsync(mcp, "apply_sdn", On(_Test, ("previewId", SdnPreviewId(preview))));
        var asked = await TextAsync(mcp, "update_sdn_vnet", On(_Production, ("vnet", "mcpv"), ("alias", "clients")));
        var request = await PendingAsync(_Production.Id);
        var before = await RequestCountAsync();
        var wrongZone = await mcp.CallToolAsync("delete_sdn_zone", On(_Production, ("zone", "mcpz"), ("confirmName", "mcp")));
        var wrongRollback = await mcp.CallToolAsync("rollback_sdn", On(_Production, ("confirmName", "x")));
        var after = await RequestCountAsync();
        var refused = await reader.CallToolAsync("create_sdn_zone", On(_Test, ("name", "mcpr"), ("type", "simple")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(zone + vnet + subnet, Does.Contain("mcpz").And.Contain("mcpv").And.Contain("10.66.0.0/24"));
            Assert.That(audit.Count(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.Sdn && a.Success), Is.GreaterThanOrEqualTo(3), "écritures auditées");
            Assert.That(preview, Does.StartWith("Rien n'est appliqué").And.Contain("vnet mcpv"), "l'aperçu d'abord, avec les changements");
            Assert.That(stale, Does.StartWith("Rien n'est appliqué").And.Contain(SdnPreviewId(preview)), "aperçu périmé : le nouvel aperçu");
            Assert.That(applied, Does.Contain("Job :"));
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "sdn-vnet-edit" } && request.VmNames!.StartsWith("vnet mcpv", StringComparison.Ordinal)
                        && request.VmNames.Contains("alias=clients", StringComparison.Ordinal), Is.True, "VNet et valeur nommés");
            Assert.That(wrongZone.IsError == true && wrongRollback.IsError == true, Is.True, "noms recopiés faux : refusés");
            Assert.That(after, Is.EqualTo(before), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_sdn_zone"), Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP rollback_sdn"), Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP create_sdn_zone"), Is.True);
        });
    }

    /// <summary>Preview identifier returned by apply_sdn (12 hexadecimal characters).</summary>
    private static string SdnPreviewId(string text) => Regex.Match(text, "previewId = ([0-9a-f]{12})").Groups[1].Value;
}
