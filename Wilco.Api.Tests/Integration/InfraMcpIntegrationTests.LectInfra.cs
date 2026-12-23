using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of the infrastructure, against the fake Proxmox: a short text like the API, never an error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectInfra1Reads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };
        var node = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["node"] = vm.Node };
        var guest = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_availability", []), ("get_cloud_models", dc), ("get_latest_cloud_models", []), ("get_cluster_ha", dc), ("get_cluster_folders", node),
                     ("get_cluster_options", dc), ("get_connectivity", []), ("get_datacenter", dc), ("get_datacenter_overview", dc), ("get_datacenter_guest_ips", dc),
                     ("get_datacenter_guest_vnets", dc), ("get_datacenter_guest_agent_gaps", dc), ("get_datacenter_guest_agent_triage", dc), ("get_app_status", []),
                     ("get_node_rights", node), ("list_isos", dc), ("list_service_links", []), ("list_guest_links", guest), ("list_pools", dc), ("get_proxmox_alerts", dc)
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_datacenter"], Does.Contain(_Test.Name).And.Not.Contain(_Test.TokenId));
            Assert.That(answers["get_datacenter_overview"], Does.Contain(vm.Node));
            Assert.That(answers["get_connectivity"], Does.Contain(_Test.Name));
            Assert.That(answers["get_node_rights"], Does.StartWith("Node "));
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task LectInfra2Reads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_ready_template_options", dc), ("list_replication_jobs", dc), ("get_reverse_proxies", []), ("get_reverse_proxy_config", []), ("list_services", []),
                     ("get_services_progress", []), ("list_datacenter_services", dc), ("list_web_links", [])
                 })
            answers[tool] = await TextAsync(mcp, tool, args);
        await mcp.CallToolAsync("get_replication_log", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["id"] = "inconnu-0" });

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_services_progress"], Is.Not.Empty);
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    /// <summary>A replication log names its job (VM, target), a malformed number is explained, never "replication job 'GUID'".</summary>
    [Test]
    public async Task GetReplicationLog_WhenTheIdIsAJobOrAGuid_ShouldNameTheJobOrExplainTheId()
    {
        await using var mcp = await ConnectAsync(_Token);
        var id = await ReplicationAsync();

        var named = await TextAsync(mcp, "get_replication_log", new() { ["datacenter"] = _Test.Id, ["id"] = id });
        var guid = await mcp.CallToolAsync("get_replication_log", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["id"] = "3d04b86825d5445eb4e331de0ea27716" });

        Assert.Multiple(() =>
        {
            Assert.That(named, Does.StartWith("VM ").And.Contain(" → ").And.Contain($"({id})"));
            Assert.That(Text(guid), Does.Contain("101-0").And.Not.Contain("replication job '"));
        });
    }

    /// <summary>A missing VNet, an empty PBS group or an unknown datastore are reported by name, never "Proxmox a répondu : Bad Request".</summary>
    [Test]
    public async Task GetFirewallVnetAndPbsSnapshots_WhenNothingIsThere_ShouldSaySoByName()
    {
        await using var mcp = await ConnectAsync(_Token);
        var pbs = await PbsAsync("PBS vide MCP", DatacenterProtection.Test);

        var vnet = await mcp.CallToolAsync("get_firewall_vnet", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vnet"] = "absent" });
        var badName = await mcp.CallToolAsync("get_firewall_vnet", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vnet"] = "x" });
        var snapshots = await TextAsync(mcp, "get_pbs_snapshots", new() { ["id"] = pbs.Id, ["store"] = PbsStore, ["type"] = "vm", ["backupId"] = "999999" });
        var store = await mcp.CallToolAsync("get_pbs_snapshots", new Dictionary<string, object?> { ["id"] = pbs.Id, ["store"] = "inconnu", ["type"] = "vm", ["backupId"] = "100" });

        Assert.Multiple(() =>
        {
            Assert.That(Text(vnet), Does.Contain("absent").And.Not.Contain("Bad Request"));
            Assert.That(Text(badName), Does.Contain("8 minuscules").And.Not.Contain("verification failed"), "nom refusé : message nommé, pas celui de Proxmox");
            Assert.That(snapshots, Does.Contain("vm/999999").And.Not.Contain("Bad Request"));
            Assert.That(Text(store), Does.Contain("inconnu").And.Contain("vm/100").And.Not.Contain("Bad Request"));
        });
    }

    [Test]
    public async Task LectInfraTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(read, Does.Contain("get_datacenter").And.Contain("list_pools"));
            Assert.That(read, Does.Not.Contain("get_latest_cloud_models"), "réglages : rôle de gestion des réglages");
            Assert.That(read, Does.Not.Contain("get_reverse_proxy_config"), "intégrations : rôle de gestion des intégrations");
        });
    }
}
