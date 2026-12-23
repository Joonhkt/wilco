using System.Net.Http.Json;
using Entities.Models;
using ModelContextProtocol.Protocol;

namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of the Clients area, the registry and the partners, against the fake Proxmox: a short text like the API, never a secret.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectClientsReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        var partner = await _Client.PostAsJsonAsync("/api/clients-registry/partners", new PartnerUpsertRequest { Code = "mcppart", Name = "Partenaire MCP" });
        Assert.That(partner.IsSuccessStatusCode, Is.True, await partner.Content.ReadAsStringAsync());
        await using var mcp = await ConnectAsync(_Token);

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_client_visible", []), ("get_clients_overview", []), ("get_client_alerts", []), ("get_client_support", []),
                     ("get_client_operation_my_runs", []), ("list_client_catalogs", []), ("get_client_catalog_templates", []),
                     ("get_client_catalog_proposals", []), ("get_client_deploy_setup", []),
                     ("list_client_directory_group", []), ("get_client_directory_group_search", new() { ["q"] = "admins" }),
                     ("list_client_registry", []), ("get_client_registry_datacenters", []), ("get_client_registry_semaphore_environments", []),
                     ("preview_client_registry_semaphore_import", []),
                     ("list_partners", []), ("get_partner", new() { ["code"] = "mcppart" })
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["list_partners"], Does.Contain("mcppart"));
            Assert.That(answers["list_client_registry"], Is.Not.Empty);
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
            Assert.That(answers.Values, Has.All.Not.Contain(_Test.TokenId));
        });
    }

    [Test]
    public async Task LectClientsReads_WhenTheClientIsUnknownOrTheRunNumberIsMissing_ShouldRefuseWithAReadableMessageAndNeverRepeatAValue()
    {
        await using var mcp = await ConnectAsync(_Token);

        var others = new List<(string Tool, Dictionary<string, object?> Args)>
        {
            ("get_client", new() { ["code"] = "nexistepas" }), ("get_client_check", new() { ["code"] = "nexistepas" }), ("get_client_history", new() { ["code"] = "nexistepas" }),
            ("get_client_action_lock", new() { ["code"] = "nexistepas" }), ("get_client_arming", new() { ["code"] = "nexistepas" }),
            ("list_client_operations", new() { ["code"] = "nexistepas" }), ("get_client_deploy_recovery", new() { ["code"] = "nexistepas" }),
            ("get_client_operation_run", new() { ["code"] = "nexistepas", ["runId"] = 1 }), ("get_partner", new() { ["code"] = "nexistepas" }),
            ("preview_client_registry_import", new() { ["datacenter"] = _Test.Id }) // datacenter that carries no clients: refused like the API
        };
        var refused = new Dictionary<string, CallToolResult>();
        foreach (var (tool, args) in others)
            refused[tool] = await mcp.CallToolAsync(tool, args);
        var values = await mcp.CallToolAsync("get_client_deploy_plan",
            new Dictionary<string, object?> { ["code"] = "nouveau", ["name"] = "Nouveau", ["values"] = new[] { "valeur-sans-nom" } });

        var unreadable = refused.Where(r => r.Value.IsError != true || Text(r.Value).Length == 0 || Text(r.Value).Contains("An error occurred", StringComparison.Ordinal))
            .Select(r => $"{r.Key}: {Text(r.Value)}").ToList();
        Assert.Multiple(() =>
        {
            Assert.That(unreadable, Is.Empty);
            Assert.That(Text(values), Does.Contain("1").And.Not.Contain("valeur-sans-nom"));
        });
    }

    [Test]
    public async Task LectClientsTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_client").And.Contain("list_client_registry").And.Contain("list_client_directory_group").And.Contain("get_client_deploy_plan"));
            Assert.That(read, Does.Not.Contain("list_client_registry"), "registre : rôle de gestion du registre");
            Assert.That(read, Does.Not.Contain("list_client_directory_group"), "groupes de l'annuaire : droit de gérer les droits");
        });
    }
}
