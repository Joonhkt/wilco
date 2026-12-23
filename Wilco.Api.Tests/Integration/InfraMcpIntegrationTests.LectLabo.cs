namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of the Lab, against the fake Proxmox: a short text like the API, never an unexpected error, never a password.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectLaboReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);

        // The Lab is not configured in this fake datacenter: the administration reads answer, those of an environment say why (API message).
        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_lab_admin_settings", []), ("get_lab_admin_datacenters", []), ("get_lab_admin_storages", new() { ["datacenterId"] = _Test.Id }),
                     ("get_lab_admin_template_access", []), ("get_lab_admin_quotas", []), ("get_lab_admin_environments", []),
                     ("get_lab_extension_requests", new() { ["pending"] = true }), ("get_lab_extension_count_pending_requests", [])
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        var refused = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_lab_vm_names", new() { ["name"] = "essai", ["count"] = 2 }), ("get_lab_pool", []), ("get_lab_capacity", []),
                     ("get_lab_job", new() { ["environment"] = "inconnu" }), ("get_lab_credentials", new() { ["environment"] = "inconnu", ["vmId"] = 100 })
                 })
            refused[tool] = Text(await mcp.CallToolAsync(tool, args));

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_lab_admin_datacenters"], Does.Contain(_Test.Name));
            Assert.That(answers["get_lab_extension_count_pending_requests"], Does.Match(@"^\d+$"));
            Assert.That(answers.Values.Concat(refused.Values), Has.All.Not.Contain("An error occurred"));
            Assert.That(refused.Values, Has.All.Not.Empty);
        });
    }

    [Test]
    public async Task LectLaboTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var lab = await ConnectAsync(_LaboToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await lab.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_lab_pool").And.Contain("get_lab_admin_settings").And.Contain("get_lab_extension_requests"));
            Assert.That(read, Does.Contain("get_lab_pool").And.Contain("get_lab_credentials"));
            Assert.That(read, Does.Not.Contain("get_lab_admin_settings"), "réglages du labo : rôle d'administration du labo");
            Assert.That(read, Does.Not.Contain("get_lab_extension_requests"), "prolongations : rôle d'accord des prolongations");
        });
    }
}
