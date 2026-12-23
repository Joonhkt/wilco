namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of nodes, network, SDN and firewall, against the fake Proxmox: a short text like the API, never an error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectNoeuds2Reads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("list_datacenters_nodes", []), ("get_datacenter_nodes", dc), ("get_node_ssh", []), ("get_node_ssh_script", []),
                     ("get_node_tuning_datacenter", dc), ("get_tool_evacuated", dc), ("get_tool_capacity", dc), ("get_tool_updates", dc),
                     ("get_firewall", dc), ("list_firewall_profile", []), ("get_network_report", []), ("get_network_alignment", dc), ("get_sdn", dc)
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["list_datacenters_nodes"], Does.Contain(_Test.Name));
            Assert.That(answers["get_datacenter_nodes"], Does.Contain(_Test.Name));
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task LectNoeuds2Tools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_node").And.Contain("get_sdn").And.Contain("get_node_ssh").And.Contain("get_network_pin_arrivals"));
            Assert.That(read, Does.Not.Contain("get_node_ssh"), "clé SSH de maintenance : rôle de gestion des intégrations");
            Assert.That(read, Does.Not.Contain("get_network_alignment"), "alignement des noms : rôle SDN");
        });
    }
}
