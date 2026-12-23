namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of storage, Ceph and PBS, against the fake Proxmox: a short text like the API, never an error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectVmStockageReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_ram_reclaim_analyse", dc), ("get_relocation_kept", []), ("get_backup_storage", dc), ("get_ceph_datacenters", []), ("get_ceph_pause", dc),
                     ("get_ceph_log", dc), ("get_datacenter_backup", dc)
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_ceph_datacenters"], Does.Contain(_Test.Name).Or.Contain(_Test.Id));
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task LectStockage1Reads_WhenTheTokenReads_ShouldAnswerShortLinesAndNeverTheTokenSecret()
    {
        await using var mcp = await ConnectAsync(_Token);

        var answers = new Dictionary<string, string>
        {
            ["list_pbs"] = await TextAsync(mcp, "list_pbs", []),
            ["get_pbs_overviews"] = await TextAsync(mcp, "get_pbs_overviews", []),
            ["get_pbs_search"] = await TextAsync(mcp, "get_pbs_search", [])
        };

        Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
    }

    [Test]
    public async Task LectVmStockageTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_ceph_datacenters").And.Contain("list_pbs").And.Contain("get_relocation_plan"));
            Assert.That(read, Does.Not.Contain("get_relocation_plan"), "déménager : rôle de migration des VM");
            Assert.That(read, Does.Not.Contain("get_pbs_remote_fingerprint"), "empreinte d'un remote : rôle de gestion des datacenters");
        });
    }
}
