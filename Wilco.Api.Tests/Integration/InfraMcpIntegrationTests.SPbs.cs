using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Sensitive: PBS and restores" against the fake Proxmox and the fake PBS: a test PBS or datacenter
///     acts, production returns the link of the arming request (object named), a token without the right is refused with a "MCP outil" trace,
///     a wrong or missing retyped name is refused before any call, and no secret comes out or goes to the audit.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    private const string PbsStore = "backups";

    // ------------------------------------------------------------------ PBS

    [Test]
    public async Task PbsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var test = await PbsAsync("PBS test MCP", DatacenterProtection.Test);
        var production = await PbsAsync("PBS prod MCP", DatacenterProtection.Production);

        var done = await mcp.CallToolAsync("garbage_pbs_collect", new Dictionary<string, object?> { ["id"] = test.Name, ["store"] = PbsStore });
        var asked = await TextAsync(mcp, "verify_pbs", new() { ["id"] = production.Id, ["store"] = PbsStore });
        var request = await PendingAsync(production.Id);
        var refused = await reader.CallToolAsync("prune_pbs", new Dictionary<string, object?> { ["id"] = test.Id, ["store"] = PbsStore });
        var unknown = await mcp.CallToolAsync("upgrade_pbs", new Dictionary<string, object?> { ["id"] = "pbs-inconnu" });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(done), Does.Not.StartWith("Rien n'est fait").And.Not.Contain("Droit manquant"), "PBS de test : le service est appelé");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/pbs/{production.Id}/"), "PBS de production : rien n'est lancé");
            Assert.That(request is { Gestures: "pbs-verify", VmNames: PbsStore, TargetKind: TokenArmingTarget.Pbs }, Is.True, "le datastore nommé dans la demande");
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP prune_pbs"), Is.True, "refus tracé");
            Assert.That(unknown.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP upgrade_pbs"), Is.True, "PBS inconnu : refus tracé");
        });
    }

    [Test]
    public async Task PbsWrites_WhenASecretIsGiven_ShouldNeverReturnAuditOrLogIt()
    {
        const string remoteSecret = "Remote-Secret-Mcp-77";
        await using var mcp = await ConnectAsync(_Token);

        var created = await TextAsync(mcp, "create_pbs", new()
        {
            ["name"] = "PBS secret MCP", ["apiUrl"] = "http://fake-pbs.test:8007", ["apiAccount"] = ApiFactory.FakePbsToken, ["tokenSecret"] = ApiFactory.FakeSecret,
            ["protection"] = "Test"
        });
        var tested = await TextAsync(mcp, "test_pbs", new()
        {
            ["apiUrl"] = "http://fake-pbs.test:8007", ["apiAccount"] = ApiFactory.FakePbsToken, ["tokenSecret"] = ApiFactory.FakeSecret
        });
        var remote = await mcp.CallToolAsync("add_pbs_remote", new Dictionary<string, object?>
        {
            ["id"] = "PBS secret MCP", ["name"] = "distant-mcp", ["address"] = "10.0.9.8", ["authId"] = "sync@pbs!wilco", ["password"] = remoteSecret
        });

        var audit = await AuditAsync();
        var texts = new[] { created, tested, Text(remote) };
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.StartWith("Serveur PBS PBS secret MCP : fait."));
            Assert.That(texts, Has.None.Contain(ApiFactory.FakeSecret).And.None.Contain(remoteSecret), "jamais rendu");
            Assert.That(audit.Where(a => (a.Details ?? "").Contains(ApiFactory.FakeSecret, StringComparison.Ordinal)
                                         || (a.Details ?? "").Contains(remoteSecret, StringComparison.Ordinal)
                                         || (a.DetailParts ?? "").Contains(remoteSecret, StringComparison.Ordinal)), Is.Empty, "jamais à l'audit");
        });
    }

    [Test]
    public async Task PbsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var pbs = await PbsAsync("PBS a retirer MCP", DatacenterProtection.Test);

        var wrongServer = await mcp.CallToolAsync("delete_pbs", new Dictionary<string, object?> { ["id"] = pbs.Id, ["confirmName"] = "autre" });
        var wrongJob = await mcp.CallToolAsync("delete_pbs_job", new Dictionary<string, object?> { ["id"] = pbs.Id, ["kind"] = "Verify", ["jobId"] = "v-1", ["confirmName"] = "v-2" });
        var missingRemote = await mcp.CallToolAsync("delete_pbs_remote", new Dictionary<string, object?> { ["id"] = pbs.Id, ["name"] = "distant" });
        var kept = await _Client.GetAsync($"/api/pbs/{pbs.Id}");
        var removed = await TextAsync(mcp, "delete_pbs", new() { ["id"] = pbs.Id, ["confirmName"] = "pbs a retirer mcp" });
        var gone = await _Client.GetAsync($"/api/pbs/{pbs.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(new[] { wrongServer, wrongJob, missingRemote }.Select(r => r.IsError), Is.All.True);
            Assert.That(Text(wrongServer), Does.Contain("confirmName"));
            Assert.That(Text(wrongJob), Does.Contain("confirmName"));
            Assert.That(kept.IsSuccessStatusCode, Is.True, "rien n'est retiré sans le nom recopié");
            Assert.That(removed, Does.Contain("PBS a retirer MCP"));
            Assert.That(gone.IsSuccessStatusCode, Is.False);
        });
    }

    private async Task<DatacenterDto> PbsAsync(string name, DatacenterProtection protection)
    {
        var created = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(name, protection), ApiFactory.Json);
        return (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
    }
}
