using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Writes: infrastructure and VMs" against the fake Proxmox: actions towards Proxmox done on the test datacenter,
///     requested by link in production (action and object named), refused without the right (refusal audited); writes internal to the
///     application (reverse proxies, web links) done or refused; a deletion without the retyped name is refused before any call.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string SshKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl mcp@test";

    [Test]
    public async Task GuestDefenderWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        // A VM read without taking it: the action fails on the fake Proxmox (no Windows), the other tests keep it.
        var vm = (await GuestsAsync(null)).Last();

        var done = await mcp.CallToolAsync("set_guest_defender", Vm(_Test, vm.VmId, ("enable", false)));
        var asked = await TextAsync(mcp, "set_guest_defender", Vm(_Production, vm.VmId, ("enable", false)));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("set_guest_defender", Vm(_Test, vm.VmId, ("enable", true)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request.Gestures, Is.EqualTo("defender-off"));
            Assert.That(request.VmIds, Is.EqualTo(vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP set_guest_defender"), Is.True);
        });
    }

    [Test]
    public async Task GuestPackagesWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var refused = await reader.CallToolAsync("delete_guest_packages_snapshots", new Dictionary<string, object?> { ["jobId"] = "job-x", ["confirmName"] = "job-x" });
        var refusedCancel = await reader.CallToolAsync("cancel_guest_packages_auto_delete", new Dictionary<string, object?> { ["id"] = 1, ["confirmName"] = "x" });
        var unknown = await mcp.CallToolAsync("delete_guest_packages_snapshots", new Dictionary<string, object?> { ["jobId"] = "job-x", ["confirmName"] = "job-x" });
        var unknownCancel = await mcp.CallToolAsync("cancel_guest_packages_auto_delete", new Dictionary<string, object?> { ["id"] = 987654, ["confirmName"] = "x" });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(refused), Does.Contain("Droit manquant"), "rôles de l'action avant toute lecture du job");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP delete_guest_packages_snapshots"), Is.True);
            Assert.That(refusedCancel.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP cancel_guest_packages_auto_delete"), Is.True);
            Assert.That(unknown.IsError, Is.True);
            Assert.That(Text(unknown), Does.Not.Contain("Droit manquant").And.Not.Contain("Non confirmé"), "le service est atteint (job inconnu)");
            Assert.That(unknownCancel.IsError, Is.True);
            Assert.That(Text(unknownCancel), Does.Not.Contain("Droit manquant"));
        });
    }

    [Test]
    public async Task GuestPackagesDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var before = await RequestCountAsync();

        var wrong = await mcp.CallToolAsync("delete_guest_packages_snapshots", new Dictionary<string, object?> { ["jobId"] = "job-x", ["confirmName"] = "autre" });
        var missing = await mcp.CallToolAsync("delete_guest_packages_snapshots", new Dictionary<string, object?> { ["jobId"] = "job-x" });
        var missingCancel = await mcp.CallToolAsync("cancel_guest_packages_auto_delete", new Dictionary<string, object?> { ["id"] = 1 });

        Assert.Multiple(async () =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"), "refusé avant de lire le job");
            Assert.That(missing.IsError, Is.True);
            Assert.That(missingCancel.IsError, Is.True);
            Assert.That(Text(missingCancel), Does.Contain("confirmName"));
            Assert.That(await RequestCountAsync(), Is.EqualTo(before));
        });
    }

    [Test]
    public async Task GuestRemainsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var done = await mcp.CallToolAsync("remove_guest_remains_ha", Vm(_Test, 4242, ("confirmName", "4242")));
        var asked = await TextAsync(mcp, "remove_guest_remains_ha", Vm(_Production, 4242, ("confirmName", "4242")));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("remove_guest_remains_ha", Vm(_Test, 4242, ("confirmName", "4242")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "datacenter de test : le service est appelé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "ha-remains", VmNames: "4242" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP remove_guest_remains_ha"), Is.True);
        });
    }

    [Test]
    public async Task GuestRemainsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var before = await RequestCountAsync();

        var wrong = await mcp.CallToolAsync("remove_guest_remains_ha", Vm(_Production, 4243, ("confirmName", "4244")));
        var missing = await mcp.CallToolAsync("remove_guest_remains_ha", Vm(_Production, 4243));

        Assert.Multiple(async () =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(await RequestCountAsync(), Is.EqualTo(before), "aucune demande d'armement");
        });
    }

    [Test]
    public async Task ProxmoxAlertsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var enabled = await TextAsync(mcp, "enable_proxmox_alert", On(_Test, ("address", "it@example.com"), ("sendTest", false)));
        var disabled = await TextAsync(mcp, "disable_proxmox_alert", On(_Test));
        var asked = await TextAsync(mcp, "enable_proxmox_alert", On(_Production, ("address", "prod@example.com")));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("enable_proxmox_alert", On(_Test, ("address", "x@example.com")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(enabled, Does.Contain("fait"));
            Assert.That(disabled, Does.Contain("fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.ProxmoxAlertsOn), Is.True);
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.ProxmoxAlertsOff), Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "proxmox-alerts-on", VmNames: "prod@example.com" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP enable_proxmox_alert"), Is.True);
        });
    }

    [Test]
    public async Task ReadyTemplatesWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var options = (await _Client.GetFromJsonAsync<ApiResponse<ReadyTemplateOptionsDto>>($"/api/datacenters/{_Test.Id}/ready-templates/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;
        var storage = options.Storages.First(s => s.Node == node && s.Shared).Storage;
        Dictionary<string, object?> Ready(DatacenterDto dc, int vmId) => On(dc, ("source", "CloudImage"), ("image", "debian-13"), ("node", node),
            ("storage", storage), ("vmId", vmId), ("name", "tpl-mcp"), ("noAgent", true), ("sshKey", SshKey));

        var review = await TextAsync(mcp, "review_ready_template", Ready(_Test, 9160));
        var asked = await TextAsync(mcp, "start_ready_template", Ready(_Production, 9161));
        var request = await PendingAsync(_Production.Id);
        var undo = await mcp.CallToolAsync("undo_ready_template", Vm(_Test, 9011, ("confirmName", "autre")));
        var refused = await reader.CallToolAsync("review_ready_template", Ready(_Test, 9162));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(review, Does.Contain("tpl-mcp"), "revue : le plan du modèle, rien n'est créé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "ready-template", VmNames: "tpl-mcp" }, Is.True);
            Assert.That(undo.IsError, Is.True);
            Assert.That(Text(undo), Does.Contain("Non confirmé"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP review_ready_template"), Is.True);
        });
    }

    [Test]
    public async Task ReplicationWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var id = await ReplicationAsync();

        var run = await TextAsync(mcp, "run_replication", On(_Test, ("id", id)));
        var leaving = await RemovingAsync(id, "full");
        var kept = await mcp.CallToolAsync("run_replication", On(_Test, ("id", id)));
        await RemovingAsync(id, null);
        var updated = await TextAsync(mcp, "update_replication", On(_Test, ("id", id), ("comment", "mcp")));
        var asked = await TextAsync(mcp, "set_replication_enabled", On(_Production, ("id", id), ("enabled", false)));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("run_replication", On(_Test, ("id", id)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(run, Does.Contain(id).And.Not.StartWith("Rien n'est fait"));
            Assert.That(leaving, Is.True);
            Assert.That(kept.IsError, Is.True, "job à retirer : jamais relancé");
            Assert.That(updated, Does.Not.StartWith("Rien n'est fait"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.ReplicationRun), Is.True);
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.ReplicationUpdate), Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request.Gestures, Is.EqualTo("replication"));
            Assert.That(request.VmNames, Is.EqualTo(id));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP run_replication"), Is.True);
        });
    }

    [Test]
    public async Task ReplicationDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var before = await RequestCountAsync();
        var auditBefore = (await AuditAsync()).Count(a => a.Action == AuditActions.ReplicationDelete);

        var wrong = await mcp.CallToolAsync("delete_replication", On(_Test, ("id", "100-0"), ("confirmName", "100-1")));
        var missing = await mcp.CallToolAsync("delete_replication", On(_Production, ("id", "100-0")));

        Assert.Multiple(async () =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(await RequestCountAsync(), Is.EqualTo(before));
            Assert.That((await AuditAsync()).Count(a => a.Action == AuditActions.ReplicationDelete), Is.EqualTo(auditBefore), "aucun appel au service");
        });
    }

    [Test]
    public async Task ReverseProxyConfigWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var added = await TextAsync(mcp, "add_reverse_proxy_config", new Dictionary<string, object?>
        {
            ["name"] = "Traefik MCP", ["kind"] = "Traefik", ["address"] = "http://traefik-mcp.example:8080", ["username"] = "admin", ["secret"] = "secret-mcp-traefik"
        });
        var id = added.Split("id ")[1].Split(' ', ',', ';', '·', ')')[0].Trim();
        var updated = await TextAsync(mcp, "update_reverse_proxy_config", new Dictionary<string, object?> { ["id"] = id, ["note"] = "interne" });
        var refused = await reader.CallToolAsync("add_reverse_proxy_config", new Dictionary<string, object?>
        {
            ["name"] = "Lecteur", ["kind"] = "Traefik", ["address"] = "http://lecteur.example"
        });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(added, Does.Contain("Traefik MCP").And.Not.Contain("secret-mcp-traefik"), "le secret n'est jamais rendu");
            Assert.That(updated, Does.Contain("Traefik MCP").And.Not.Contain("secret-mcp-traefik"));
            Assert.That(audit.Any(a => a.Action == AuditActions.Create && a.EntityId == $"proxy/{id}"), Is.True);
            Assert.That(audit.Any(a => a.Action == AuditActions.Update && a.EntityId == $"proxy/{id}"), Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP add_reverse_proxy_config"), Is.True);
        });
    }

    [Test]
    public async Task ReverseProxyConfigDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var added = await TextAsync(mcp, "add_reverse_proxy_config", new Dictionary<string, object?>
        {
            ["name"] = "HAProxy MCP", ["kind"] = "HaProxy", ["address"] = "haproxy-mcp.example", ["username"] = "root",
            ["configPath"] = "/etc/haproxy/haproxy.cfg"
        });
        var id = added.Split("id ")[1].Split(' ', ',', ';', '·', ')')[0].Trim();

        var wrong = await mcp.CallToolAsync("delete_reverse_proxy_config", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "autre" });
        var missing = await mcp.CallToolAsync("delete_reverse_proxy_config", new Dictionary<string, object?> { ["id"] = id });
        var still = await TextAsync(mcp, "get_reverse_proxy_config", []);
        var deleted = await TextAsync(mcp, "delete_reverse_proxy_config", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "haproxy mcp" });

        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(still, Does.Contain("HAProxy MCP"), "rien n'est retiré sans le nom recopié");
            Assert.That(deleted, Does.Contain("fait"));
        });
    }

    /// <summary>Job marked as leaving on the fake Proxmox (<paramref name="mode" />: "full" or "local"), or no longer.</summary>
    private async Task<bool> RemovingAsync(string id, string? mode)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { [mode is null ? "delete" : "remove_job"] = mode ?? "remove_job" });
        using var put = await pve.PutAsync($"api2/json/cluster/replication/{id}", form);
        return put.IsSuccessStatusCode;
    }

    /// <summary>Replication job set on the fake Proxmox (a VM from the first node to the second), like "Replicate" in Health.</summary>
    private async Task<string> ReplicationAsync()
    {
        // The VM is not taken: setting a replication job does not change its state.
        var vm = (await GuestsAsync(null)).First(g => g.Node == Node1);
        var id = vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-0";
        using var pve = _Factory.CreateFakePveClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = id, ["target"] = "pve-node-02", ["type"] = "local", ["schedule"] = "*/15" });
        // The fake Proxmox is shared by the tests of the class: a job already set ("already exists") is used as is.
        using var posted = await pve.PostAsync("api2/json/cluster/replication", form);
        if (!posted.IsSuccessStatusCode && !(await posted.Content.ReadAsStringAsync()).Contains("already exists", StringComparison.Ordinal))
            posted.EnsureSuccessStatusCode();
        return id;
    }

    [Test]
    public async Task WebLinksWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var done = await TextAsync(mcp, "generate_web_link", new Dictionary<string, object?> { ["id"] = _Test.Id });
        var refused = await reader.CallToolAsync("generate_web_link", new Dictionary<string, object?> { ["id"] = _Test.Id });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain(_Test.Name).And.Contain("fait"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP generate_web_link"), Is.True);
        });
    }
}
