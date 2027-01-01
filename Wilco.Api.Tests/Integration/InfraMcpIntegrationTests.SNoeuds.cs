using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive actions on nodes and VM secrets through MCP against the fake Proxmox: each action acts on the
///     test datacenter (audit), asks for the arming link in production (object and value named, nothing is done), is refused without the right
///     (refusal traced); a password (root, cloud-init) is never returned or noted in the audit; a wrong retyped name is refused before any call.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string NodeSecret = "Mcp-secret-4d8";
    private const string CloudInitSecret = "Mcp-secret-2b6";

    [Test]
    public async Task NodeWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var node = (await GuestsAsync(null)).First().Node;

        var mapping = await mcp.CallToolAsync("create_node_device_mapping", On(_Test, ("name", "mcp-gpu"), ("type", "pci"), ("entries", new[] { $"{node}=0000:01:00.0" })));
        var badEntry = await mcp.CallToolAsync("create_node_device_mapping", On(_Test, ("name", "mcp-gpu2"), ("type", "pci"), ("entries", new[] { node })));
        var governor = await TextAsync(mcp, "set_node_tuning_governor", On(_Production, ("node", node), ("governor", "performance")));
        var governorRequest = await PendingAsync(_Production.Id);
        var joined = await TextAsync(mcp, "join_node_join", On(_Production, ("name", "pve9"), ("address", "10.9.9.9"), ("password", NodeSecret)));
        var joinRequest = await PendingAsync(_Production.Id);
        var requests = await RequestCountAsync();
        var wrongNode = await mcp.CallToolAsync("remove_node_removal", On(_Production, ("node", node), ("confirmName", node + "x")));
        var wrongKey = await mcp.CallToolAsync("delete_node_ssh_key", new Dictionary<string, object?> { ["confirmName"] = "SHA256:faux" });
        var requestsAfter = await RequestCountAsync();
        var refused = await reader.CallToolAsync("fix_node_setting", On(_Test, ("node", node), ("code", "dns")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.EntityName == "pci mcp-gpu"), Is.True, $"mapping tenté et audité : {Text(mapping)}");
            Assert.That(badEntry.IsError, Is.True, "matériel mal écrit : refusé avant tout appel");
            Assert.That(governor, Does.StartWith("Rien n'est fait"));
            Assert.That(governorRequest is { Gestures: "node-governor" } && governorRequest.VmNames == $"{node} → performance", Is.True, "nœud et governor nommés");
            Assert.That(joined, Does.StartWith("Rien n'est fait"));
            Assert.That(joinRequest is { Gestures: "node-join", VmNames: "pve9 10.9.9.9" }, Is.True, "nouveau nœud nommé");
            Assert.That(wrongNode.IsError == true && wrongKey.IsError == true, Is.True, "nom recopié faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP remove_node_removal"), Is.True, "refus tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_node_ssh_key"), Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP fix_node_setting"), Is.True);
            Assert.That(joined + Text(wrongNode), Does.Not.Contain(NodeSecret), "mot de passe root jamais rendu");
        });
        Assert.That(audit.Where(a => (a.Details + a.EntityName + a.DetailParts).Contains(NodeSecret, StringComparison.Ordinal)), Is.Empty,
            "mot de passe root jamais noté à l'audit");
    }

    [Test]
    public async Task CloudInitWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndNeverShowThePassword()
    {
        var commands = await _Client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "cloud-init", Scope = ApiTokenScopes.WriteAll + "," + ApiTokenScopes.CommandsGrant });
        await using var mcp = await ConnectAsync((await commands.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token);
        await using var writer = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = await TakeAsync("stopped");
        using (var pve = _Factory.CreateFakePveClient())
        using (var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["ide3"] = $"ceph-vm:vm-{vm.VmId}-cloudinit", ["ciuser"] = "debian" }))
            (await pve.PutAsync($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config", form)).EnsureSuccessStatusCode();

        var set = await TextAsync(mcp, "set_cloud_init", Vm(_Test, vm.VmId, ("user", "mcp"), ("password", CloudInitSecret)));
        var read = await TextAsync(mcp, "get_cloud_init", Vm(_Test, vm.VmId));
        var dump = await TextAsync(mcp, "get_cloud_init_dump", Vm(_Test, vm.VmId));
        var asked = await TextAsync(mcp, "set_cloud_init", Vm(_Production, vm.VmId, ("password", CloudInitSecret)));
        var request = await PendingAsync(_Production.Id);
        var badNic = await mcp.CallToolAsync("set_cloud_init", Vm(_Test, vm.VmId, ("nics", new[] { "net0=10.0.0.5" })));
        var refused = await reader.CallToolAsync("set_cloud_init", Vm(_Test, vm.VmId, ("user", "x")));
        var closed = await writer.CallToolAsync("set_cloud_init", Vm(_Test, vm.VmId, ("password", CloudInitSecret)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(set, Does.StartWith("Cloud-init de"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.CloudInit && a.Success), Is.True, "enregistrement audité");
            Assert.That(read, Does.Contain("Compte : mcp ; mot de passe : défini"));
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "guest-cloud-init" } && request.VmIds == vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture), Is.True, "la VM nommée");
            Assert.That(badNic.IsError, Is.True, "carte mal écrite : refusée avant tout appel");
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(closed), Is.EqualTo(Messages.Error_ApiToken_Scope), "a password opens the VM: the key needs the commands");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP set_cloud_init"), Is.True, "refus tracé");
            Assert.That(set + read + dump + asked, Does.Not.Contain(CloudInitSecret), "mot de passe jamais rendu, configuration générée comprise");
        });
        Assert.That(audit.Where(a => (a.Details + a.EntityName + a.DetailParts).Contains(CloudInitSecret, StringComparison.Ordinal)), Is.Empty,
            "mot de passe jamais noté à l'audit");
    }

    [Test]
    public async Task TeamKeysAndLogs_WhenTheTokenReadsOrWrites_ShouldAnswerShortLinesAndAskTheTypedName()
    {
        await using var mcp = await ConnectAsync(_Token);
        const string key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f mcp-equipe";

        var added = await AgreedAsync(mcp, "add_cloud_init_key", new Dictionary<string, object?> { ["line"] = key });
        var listed = await TextAsync(mcp, "list_cloud_init_keys", []);
        var id = long.Parse(Regex.Match(listed, @"n° (\d+) : mcp-equipe").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var wrong = await mcp.CallToolAsync("delete_cloud_init_key", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "mcp" });
        var deleted = await AgreedAsync(mcp, "delete_cloud_init_key", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "MCP-equipe" });
        var after = await TextAsync(mcp, "list_cloud_init_keys", []);
        var progress = await TextAsync(mcp, "get_logs_progress", new Dictionary<string, object?> { ["readId"] = "inconnue" });
        var alerts = await TextAsync(mcp, "get_logs_alerts", []);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(added, Does.Contain("mcp-equipe : fait"));
            Assert.That(wrong.IsError, Is.True, "nom recopié faux : refusé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_cloud_init_key"), Is.True, "refus tracé");
            Assert.That(deleted, Does.Contain("fait"));
            Assert.That(after, Does.Not.Contain("mcp-equipe"));
            Assert.That(progress, Does.StartWith("Lecture inconnue"));
            Assert.That(alerts, Is.Not.Empty);
        });
    }

    // A PBS with the same name as a visible datacenter: the SSH tool refuses as "ambiguous" instead of silently choosing the PBS.
    [Test]
    public async Task Host_WhenNameIsPbsAndDatacenter_ShouldRefuseAsAmbiguous()
    {
        await using var mcp = await ConnectAsync(_Token);
        var pbs = await PbsAsync(_Test.Name, DatacenterProtection.Test);
        try
        {
            var byName = await mcp.CallToolAsync("test_node_ssh", new Dictionary<string, object?> { ["host"] = _Test.Name, ["node"] = "pve-node-01" });

            Assert.Multiple(() =>
            {
                Assert.That(byName.IsError, Is.True);
                Assert.That(Text(byName), Does.Contain(pbs.Id).And.Contain(_Test.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            });
        }
        finally
        {
            await TextAsync(mcp, "delete_pbs", new() { ["id"] = pbs.Id, ["confirmName"] = pbs.Name });
        }
    }
}
