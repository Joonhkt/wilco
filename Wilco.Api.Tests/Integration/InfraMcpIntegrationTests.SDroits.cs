using Entities.Resources;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP reads of the Permissions page, against the fake Proxmox: a short text like the API, never an error, never a
///     password; a key narrowed to an object group does not read the rights (like the API: "Permissions and accounts" applies to everything), refusal
///     traced.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task RightsReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApiAndNeverAPassword()
    {
        var login = "mcp-droits-" + Guid.NewGuid().ToString("N")[..6];
        var created = await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = login, DisplayName = login, Enabled = true });
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK), await created.Content.ReadAsStringAsync());
        var account = (await created.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))!.Data!;
        var principal = AccountRules.LocalPrefix + account.User.Id;
        var builtIn = ObjectGroupRules.BuiltInId(_Test.Id);
        await using var mcp = await ConnectAsync(_Token);

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_accounts_users", []), ("get_rights_groups", []), ("get_rights_roles", []),
                     ("get_rights_role_notifications", new() { ["profile"] = Profiles.LectureInfra }), ("get_rights_datacenters", []), ("get_rights_clients", []),
                     ("get_rights_scope_options", new() { ["datacenter"] = _Test.Id }), ("get_rights_assignments", []), ("get_rights_admin_revocations", []),
                     ("get_rights_access", new() { ["principal"] = principal }), ("get_rights_explanation", new() { ["principal"] = principal }),
                     ("get_rights_suggestions", new() { ["datacenter"] = _Test.Id, ["pool"] = "absent" }),
                     ("list_object_groups", []), ("get_object_group", new() { ["id"] = builtIn }),
                     ("preview_object_group_change", new() { ["members"] = new[] { $"Vm:{_Test.Id}/101" }, ["name"] = "aperçu" }),
                     ("preview_object_group_delete", new() { ["id"] = builtIn }), ("get_object_usage", new() { ["type"] = "Datacenter", ["id"] = _Test.Id }),
                     ("search_objects", new() { ["type"] = "Vm", ["datacenter"] = _Test.Id }),
                     ("get_sign_in_rights_people", []), ("get_sign_in_rights_linked_groups", []), ("get_sign_in_rights_directory_counts", []),
                     ("get_sign_in_rights_search", new() { ["query"] = "ops" }), ("preview_sign_in_rights", new() { ["login"] = "personne@example.com" }),
                     ("preview_sign_in_rights_link", new() { ["key"] = "g-ops", ["name"] = "ops", ["source"] = "seen", ["profile"] = Profiles.LectureInfra })
                 })
            answers[tool] = await TextAsync(mcp, tool, args);
        var unknown = await mcp.CallToolAsync("preview_object_group_change", new Dictionary<string, object?> { ["members"] = new[] { "Disque:x" } });
        // Unknown account not found; reading an unknown object is never traced as "access denied".
        var nobody = await mcp.CallToolAsync("get_rights_access", new Dictionary<string, object?> { ["principal"] = "user:personne-t6" });
        var noGroup = await mcp.CallToolAsync("get_object_group", new Dictionary<string, object?> { ["id"] = "groupe-t6-absent" });
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_accounts_users"], Does.Contain(login).And.Contain(Messages.Mcp_Prop_HasPassword));
            Assert.That(answers["get_rights_access"], Does.Contain(account.User.Id));
            Assert.That(answers["list_object_groups"], Does.Contain(builtIn));
            Assert.That(answers["preview_object_group_change"], Does.Contain($"{_Test.Id}/101"), "objet ajouté");
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
            Assert.That(account.Password, Is.Not.Empty);
            Assert.That(answers.Values, Has.All.Not.Contain(account.Password), "mot de passe provisoire rendu");
            Assert.That(unknown.IsError, Is.True);
            Assert.That(Text(unknown), Does.Contain("Disque:x"), "objet illisible nommé");
            Assert.That(nobody.IsError, Is.True, "compte inconnu");
            Assert.That(Text(nobody), Does.Contain("user:personne-t6"));
            Assert.That(noGroup.IsError, Is.True);
            Assert.That(audit.Where(a => a.EntityId is "MCP get_object_group" or "MCP get_rights_access"), Is.Empty, "introuvable : pas d'accès refusé");
        });
    }

    [Test]
    public async Task RightsReads_WhenTheKeyHoldsOnlyAnObjectGroup_ShouldHideTheToolsAndTraceTheRefusal()
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest
        {
            Name = "l45-groupe", Scope = ApiTokenScopes.WriteAll, Perimeter = [ObjectGroupRules.BuiltInId(_Test.Id)]
        });
        var narrowed = (await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        await using var mcp = await ConnectAsync(narrowed);

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToList();
        var refused = await mcp.CallToolAsync("get_rights_assignments", new Dictionary<string, object?>());
        var why = await TextAsync(mcp, "why_hidden", new() { ["tool"] = "get_rights_assignments" });
        var before = (await AuditAsync()).Count(a => a.Action == AuditActions.AccessDenied);
        var outside = await mcp.CallToolAsync("set_guest_notes", Vm(_Production, (await GuestsAsync(null))[0].VmId, ("notes", "hors périmètre")));
        var audit = await AuditAsync();

        Assert.Multiple(() =>
        {
            Assert.That(outside.IsError, Is.True, Text(outside));
            Assert.That(audit.Count(a => a.Action == AuditActions.AccessDenied) - before, Is.EqualTo(1), "un geste refusé hors périmètre : une seule ligne");
            Assert.That(tools, Does.Not.Contain("get_rights_assignments").And.Not.Contain("get_accounts_users").And.Not.Contain("get_object_usage"));
            Assert.That(refused.IsError, Is.True, Text(refused));
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP get_rights_assignments"), Is.True, "refus tracé");
            Assert.That(why, Does.Contain("resserrée"), "why_hidden : la clé en cause, pas la personne");
        });
    }
}
