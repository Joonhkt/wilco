using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Sensitive: clients and partners" against the fake Proxmox: a client of a test datacenter acts, a
///     production client returns the link of the request on that client (then acts under the approval), a token without the right or an unknown
///     client is refused with a "MCP outil" trace, a wrong retyped code or name is refused before any call, and no entered value comes out.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task ClientsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await WithClientDatacentersAsync(async () =>
        {
            await using var mcp = await ConnectAsync(_Token);
            // Person of the Clients area without "Operate the clients" or the catalog: the tool class is open to them, the action is not.
            var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
            await using var reader = await ConnectAsync((await tokens.CreateAsync(new AccessInputs("dev-client-mcp@example.com", "client-mcp@example.com",
                [UserRoles.WilcoClients, UserRoles.Support], []), "Client", new ApiTokenCreateRequest { Name = "client", Scope = global::Entities.Services.ApiTokenScopes.WriteAll },
                new HashSet<string>(), AppUser.System, CancellationToken.None)).Token);
            var created = await ClientAsync(mcp, "mcptest", _Test);
            await ClientAsync(mcp, "mcpprod", _Production);

            var acted = await mcp.CallToolAsync("run_client_action", new Dictionary<string, object?> { ["code"] = "mcptest", ["action"] = "RelaunchServices" });
            var asked = await TextAsync(mcp, "run_client_action", new() { ["code"] = "mcpprod", ["action"] = "RelaunchServices" });
            var request = await ClientRequestAsync("mcpprod");
            var grant = await ArmingApproval.GrantAsync(_Client, $"/api/clients/mcpprod/arming-requests/{request!.Id}/grant");
            var granted = await mcp.CallToolAsync("run_client_action", new Dictionary<string, object?> { ["code"] = "mcpprod", ["action"] = "RelaunchServices" });
            var refused = await reader.CallToolAsync("run_client_action", new Dictionary<string, object?> { ["code"] = "mcptest", ["action"] = "RelaunchVpn" });
            var unknown = await mcp.CallToolAsync("check_client_check", new Dictionary<string, object?> { ["code"] = "nexistepas" });
            var catalog = await reader.CallToolAsync("create_client_catalog", new Dictionary<string, object?> { ["templateId"] = 1, ["templateName"] = "t", ["label"] = "x" });
            var active = await TextAsync(mcp, "set_client_registry_active", new() { ["code"] = "mcptest", ["active"] = false });

            var audit = await AuditAsync();
            Assert.Multiple(() =>
            {
                Assert.That(created, Does.StartWith("Client Client mcptest : fait."));
                Assert.That(Text(acted), Does.Not.StartWith("Rien n'est fait"), "datacenter de test : le service est appelé");
                Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain("/arming/clients/mcpprod/"), "production : le lien de la demande sur le client");
                Assert.That(request is { Gestures: "client-relaunch", VmNames: "RelaunchServices", TargetKind: TokenArmingTarget.Client }, Is.True, "bouton nommé");
                Assert.That(grant.State, Is.EqualTo(TokenArmingState.Granted));
                Assert.That(Text(granted), Does.Not.StartWith("Rien n'est fait"), "accordée : l'outil agit sous l'accord");
                Assert.That(refused.IsError, Is.True);
                Assert.That(unknown.IsError, Is.True);
                Assert.That(catalog.IsError, Is.True);
                foreach (var tool in new[] { "run_client_action", "check_client_check", "create_client_catalog" })
                    Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP " + tool), Is.True, $"refus tracé : {tool}");
                Assert.That(active, Does.Contain("fait."));
            });
        });
    }

    [Test]
    public async Task ClientsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await WithClientDatacentersAsync(async () =>
        {
            await using var mcp = await ConnectAsync(_Token);
            await ClientAsync(mcp, "mcpsuppr", _Test);
            await ClientAsync(mcp, "mcpgarde", _Production);

            var destroy = await mcp.CallToolAsync("destroy_client_operation",
                new Dictionary<string, object?> { ["code"] = "mcpgarde", ["reason"] = "essai", ["confirmName"] = "autre" });
            var abandon = await mcp.CallToolAsync("abandon_client_deploy", new Dictionary<string, object?> { ["code"] = "mcpgarde", ["confirmName"] = "autre" });
            var wrongName = await mcp.CallToolAsync("delete_client_registry", new Dictionary<string, object?> { ["code"] = "mcpsuppr", ["confirmName"] = "mcpsuppr" });
            var deleted = await TextAsync(mcp, "delete_client_registry", new() { ["code"] = "mcpsuppr", ["confirmName"] = "Client mcpsuppr" });
            var gone = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<ClientDto>>>("/api/clients-registry", ApiFactory.Json);
            var pending = await ClientRequestAsync("mcpgarde", orNull: true);

            var audit = await AuditAsync();
            Assert.Multiple(() =>
            {
                Assert.That(new[] { destroy, abandon, wrongName }.Select(Text), Has.All.Contains("confirmName"));
                foreach (var tool in new[] { "destroy_client_operation", "abandon_client_deploy", "delete_client_registry" })
                    Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP " + tool), Is.True, $"refus tracé : {tool}");
                Assert.That(pending, Is.Null, "nom faux : aucune demande d'armement");
                Assert.That(deleted, Does.Contain("Client mcpsuppr : fait."));
                Assert.That(gone!.Data!.Select(c => c.Code), Does.Not.Contain("mcpsuppr"), "fiche jamais déployée supprimée");
            });
        });
    }

    [Test]
    public async Task ClientsDeployWrites_WhenASecretIsGiven_ShouldNeverReturnAuditOrLogIt()
    {
        const string secret = "Secret-Client-Mcp-46";
        await WithClientDatacentersAsync(async () =>
        {
            await using var mcp = await ConnectAsync(_Token);
            await ClientAsync(mcp, "mcpvaleur", _Test);

            var results = new List<CallToolResult>
            {
                await mcp.CallToolAsync("deploy_client_deploy", new Dictionary<string, object?> { ["code"] = "mcpneuf", ["name"] = "Neuf", ["values"] = new[] { "password=" + secret } }),
                await mcp.CallToolAsync("launch_client_operation", new Dictionary<string, object?> { ["code"] = "mcpvaleur", ["operationId"] = 1, ["values"] = new[] { "password=" + secret } }),
                await mcp.CallToolAsync("retry_client_deploy", new Dictionary<string, object?> { ["code"] = "mcpvaleur", ["values"] = new[] { secret } }),
                await mcp.CallToolAsync("deploy_client_network", new Dictionary<string, object?>
                {
                    ["datacenter"] = _Test.Name, ["code"] = "mcpreseau", ["name"] = "Reseau", ["machines"] = new[] { "Application/Vm/Debian13/M" },
                    ["applications"] = new[] { "app1:1" }, ["applicationValues"] = new[] { "app1:1:admin=" + secret }
                })
            };

            var audit = await AuditAsync();
            Assert.Multiple(() =>
            {
                Assert.That(results.Select(Text), Has.None.Contain(secret), "jamais rendu");
                Assert.That(audit.Where(a => (a.Details ?? "").Contains(secret, StringComparison.Ordinal) || (a.DetailParts ?? "").Contains(secret, StringComparison.Ordinal)),
                    Is.Empty, "jamais à l'audit");
            });
        });
    }

    [Test]
    public async Task PartnersWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await WithClientDatacentersAsync(async () =>
        {
            await using var mcp = await ConnectAsync(_Token);
            await ClientAsync(mcp, "mcppartc", _Test);

            var created = await TextAsync(mcp, "create_partner", new() { ["code"] = "mcpp47", ["name"] = "Partenaire 47" });
            var updated = await TextAsync(mcp, "update_partner", new() { ["code"] = "mcpp47", ["name"] = "Partenaire 47 bis" });
            var attached = await TextAsync(mcp, "attach_partner", new() { ["code"] = "mcpp47", ["clients"] = new[] { "mcppartc" } });
            var detached = await TextAsync(mcp, "detach_partner", new() { ["code"] = "mcpp47", ["client"] = "mcppartc" });
            var sorted = await mcp.CallToolAsync("set_partner_servers", new Dictionary<string, object?> { ["code"] = "mcppartc", ["servers"] = new[] { "101=Production" } });
            var wrong = await mcp.CallToolAsync("delete_partner", new Dictionary<string, object?> { ["code"] = "mcpp47", ["confirmName"] = "autre" });
            var deleted = await TextAsync(mcp, "delete_partner", new() { ["code"] = "mcpp47", ["confirmName"] = "mcpp47" });
            var unknown = await mcp.CallToolAsync("update_partner", new Dictionary<string, object?> { ["code"] = "nexistepas" });

            var audit = await AuditAsync();
            Assert.Multiple(() =>
            {
                Assert.That(created, Does.StartWith("Partenaire Partenaire 47 : fait."));
                Assert.That(updated, Does.Contain("Partenaire 47 bis"));
                Assert.That(attached, Does.Contain("mcppartc"));
                Assert.That(detached, Does.Not.Contain("mcppartc"));
                Assert.That(Text(sorted), Does.Contain("101=Production/Database"), "entrée illisible : le format attendu");
                Assert.That(Text(wrong), Does.Contain("confirmName"));
                Assert.That(deleted, Does.Contain("mcpp47 : fait."));
                Assert.That(unknown.IsError, Is.True);
                foreach (var tool in new[] { "set_partner_servers", "delete_partner", "update_partner" })
                    Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP " + tool), Is.True, $"refus tracé : {tool}");
            });
        });
    }

    /// <summary>The test datacenter and the production one carry clients for the duration of the test; the previous setting is restored afterwards.</summary>
    private async Task WithClientDatacentersAsync(Func<Task> test)
    {
        var settings = _Factory.Services.GetRequiredService<ISettingsService>();
        var before = settings.GetText(ClientsSettings.Datacenters);
        await PutSettingAsync($"{_Test.Name},{_Production.Name}");
        try
        {
            await test();
        }
        finally
        {
            await PutSettingAsync(before);
        }

        async Task PutSettingAsync(string value)
        {
            var put = await _Client.PutAsJsonAsync($"/api/settings/{ClientsSettings.Datacenters.Key}", new SettingUpdateRequest { Value = value });
            Assert.That(put.IsSuccessStatusCode, Is.True, await put.Content.ReadAsStringAsync());
        }
    }

    /// <summary>Page created by the MCP tool, its pool set up first in the fake Proxmox (already there: kept).</summary>
    private async Task<string> ClientAsync(McpClient mcp, string code, DatacenterDto datacenter)
    {
        using var pve = _Factory.CreateFakePveClient();
        (await pve.PostAsync("api2/json/pools", new FormUrlEncodedContent(new Dictionary<string, string> { ["poolid"] = code }))).Dispose();
        return await TextAsync(mcp, "create_client_registry", new() { ["code"] = code, ["name"] = "Client " + code, ["datacenter"] = datacenter.Id, ["pool"] = code });
    }

    private async Task<TokenArmingRequestRow?> ClientRequestAsync(string code, bool orNull = false)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var rows = db.TokenArmingRequests.AsNoTracking().Where(r => r.TargetKind == TokenArmingTarget.Client && r.TargetId == code).OrderByDescending(r => r.Id);
        return orNull ? await rows.FirstOrDefaultAsync() : await rows.FirstAsync();
    }
}
