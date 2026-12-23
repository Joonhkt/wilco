using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sensitive actions on Ceph through MCP against the fake Proxmox: each family reaches the service on the test
///     datacenter (action or refusal audited), asks for the arming link in production (object and value named, nothing is done), is refused
///     without the right (refusal traced); removing an OSD or wiping an orphan disk without the retyped name is refused before any call.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task CephRestart_WhenReadKeyNoRightOrProduction_ShouldNameTheKeyRefuseOrAskTheLink()
    {
        // A read-only key of a person who has the right said "ask an administrator".
        var created = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "lecture-t17", Scope = global::Entities.Services.ApiTokenScopes.ReadAll });
        var readKey = (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        await using var read = await ConnectAsync(readKey);
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var mcp = await ConnectAsync(_Token);

        var keyHides = await read.CallToolAsync("get_ceph_restart_plan", On(_Test, ("node", "pve1")));
        var personLacks = await reader.CallToolAsync("get_ceph_restart_plan", On(_Test, ("node", "pve1")));
        var refused = await reader.CallToolAsync("restart_ceph_node", On(_Test, ("node", "pve1")));
        var asked = await TextAsync(mcp, "restart_ceph_node", On(_Production, ("node", "pve1")));
        var request = await PendingAsync(_Production.Id);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(keyHides), Is.EqualTo(Messages.Error_ApiToken_Scope), "la clé est en cause, pas l'administrateur");
            Assert.That(Text(personLacks), Is.EqualTo(Messages.Error_Mcp_RoleMissing), "la personne n'a pas le droit");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action == AuditActions.AccessDenied && a.EntityId == "MCP restart_ceph_node"), Is.True, "refus tracé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: global::Entities.Services.TokenArmingRules.CephNodeRestart, VmNames: "pve1" }, Is.True, "geste et nœud nommés");
        });
    }

    [Test]
    public async Task CephWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        // The service is reached: the proposed number of PGs is validated again against the report (done, or refusal audited).
        await mcp.CallToolAsync("apply_ceph_pg", On(_Test, ("pool", "ceph-vm"), ("pgNum", 4096)));
        await mcp.CallToolAsync("edit_ceph_pool", On(_Test, ("pool", "ceph-vm"), ("size", 3), ("minSize", 2)));
        var asked = await TextAsync(mcp, "set_ceph_pause", On(_Production, ("pause", true), ("flag", "noscrub")));
        var request = await PendingAsync(_Production.Id);
        var askedPool = await TextAsync(mcp, "edit_ceph_pool", On(_Production, ("pool", "ceph-vm"), ("autoscale", "warn")));
        var poolRequest = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("apply_ceph_pg", On(_Test, ("pool", "ceph-vm"), ("pgNum", 128)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.CephPg), Is.True, "PG : le service est atteint et audité");
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.CephPoolEdit), Is.True, "pool : le service est atteint et audité");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "ceph-flags", VmNames: "+noscrub" }, Is.True, "le flag voulu nommé dans la demande");
            Assert.That(askedPool, Does.StartWith("Rien n'est fait"));
            Assert.That(poolRequest is { Gestures: "ceph-pool-edit", VmNames: "ceph-vm" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP apply_ceph_pg"), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task CephSetupWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);

        var created = await TextAsync(mcp, "create_ceph_pool", On(_Test, ("name", "mcp-ceph"), ("pgNum", 64), ("autoscale", "warn")));
        var job = Regex.Match(created, "Job : (\\S+) ;").Groups[1].Value;
        var finished = await TextAsync(mcp, "wait_job", new Dictionary<string, object?> { ["jobId"] = job });
        var requests = await RequestCountAsync();
        var wrongOsd = await mcp.CallToolAsync("remove_ceph_osd", On(_Production, ("osdId", 6), ("confirmName", "osd.5")));
        var wrongDisk = await mcp.CallToolAsync("wipe_ceph_orphan", On(_Production, ("node", Node1), ("disk", "sdz"), ("confirmName", "sdy")));
        var requestsAfter = await RequestCountAsync();
        var asked = await TextAsync(mcp, "restart_ceph_osd", On(_Production, ("osdId", 5)));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("restart_ceph_osd", On(_Test, ("osdId", 5)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(job, Is.Not.Empty, created);
            Assert.That(finished, Is.Not.Empty);
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.CephPoolCreate && a.Success), Is.True, "pool créé, audité");
            Assert.That(wrongOsd.IsError == true && wrongDisk.IsError == true, Is.True, "nom recopié faux : refusé");
            Assert.That(requestsAfter, Is.EqualTo(requests), "avant toute demande d'armement");
            Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP remove_ceph_osd"), Is.True, "refus tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP wipe_ceph_orphan"), Is.True, "refus tracé");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { Gestures: "ceph-osd-restart", VmNames: "osd.5" }, Is.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP restart_ceph_osd"), Is.True);
        });
    }

    // Empty field = missing field: only the PG is checked, never "unknown pool ''".
    [Test]
    public async Task ScrubCeph_WhenEmptyStrings_ShouldTreatAsMissing()
    {
        await using var mcp = await ConnectAsync(_Token);

        var result = await mcp.CallToolAsync("scrub_ceph", On(_Test, ("pg", "2.1f"), ("pool", "")));

        // The empty pool is no longer judged: the check goes up to the node (here, the fake Proxmox SSH key is missing).
        Assert.That(Text(result), Does.Not.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Ceph_Pg_UnknownPool, "")));
    }
}
