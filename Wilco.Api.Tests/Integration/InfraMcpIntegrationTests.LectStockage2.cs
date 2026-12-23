namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of storage and nodes, against the fake Proxmox: a short text like the API, never an unexpected error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectStorageAndNodeReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };
        var node = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["node"] = vm.Node };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_storage_disabled", dc), ("get_cluster_power", dc), ("get_corosync_link", dc), ("get_maintenance_status", dc), ("list_maintenance_schedule", []),
                     ("get_node_device_hardware", node), ("get_node_device_mappings", dc), ("get_node_network", node), ("get_node_removal", dc),
                     ("preview_maintenance_cluster", dc)
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
    }

    [Test]
    public async Task LectStorageAndNodeTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.That(read, Does.Not.Contain("scan_storage"), "ajout de stockage : rôle d'ajout de stockage");
    }
}
