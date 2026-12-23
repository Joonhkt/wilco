using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Sensitive: datacenters" against the fake Proxmox: add, colour, modify, check the rights and remove a
///     datacenter; only leaving production returns the link of the arming request (datacenter named); a token without the right is
///     refused with a "MCP outil" trace; a wrong retyped name is refused before any call; the token secret never comes out, not even in the audit.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task DatacentersWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var created = await TextAsync(mcp, "create_datacenter", Datacenter("DC MCP neuf"));
        var dc = await DatacenterAsync("DC MCP neuf");

        var colored = await TextAsync(mcp, "set_datacenter_color", new() { ["datacenter"] = dc.Id, ["color"] = "#0EA5A4" });
        var edited = await TextAsync(mcp, "update_datacenter", new() { ["datacenter"] = dc.Name, ["description"] = "par MCP" });
        var rights = await TextAsync(mcp, "start_datacenter_token_rights", new() { ["datacenter"] = dc.Id });
        var asked = await TextAsync(mcp, "update_datacenter", new() { ["datacenter"] = dc.Id, ["protection"] = "Test" });
        var request = await PendingAsync(dc.Id);
        var still = await DatacenterAsync("DC MCP neuf");
        var refused = await reader.CallToolAsync("set_datacenter_color", new Dictionary<string, object?> { ["datacenter"] = dc.Id, ["color"] = "#EC4899" });
        var address = await reader.CallToolAsync("test_public_address", new Dictionary<string, object?> { ["url"] = "http://127.0.0.1:9" });
        await TextAsync(mcp, "delete_datacenter", new() { ["datacenter"] = dc.Id, ["confirmName"] = dc.Name });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.StartWith("Datacenter DC MCP neuf : fait."));
            Assert.That(colored, Does.Contain("#0EA5A4"));
            Assert.That(edited, Does.Not.StartWith("Rien n'est fait"), "rester en production : enregistré sans armement, comme à l'écran");
            Assert.That(still.Description, Is.EqualTo("par MCP"));
            Assert.That(rights, Is.Not.Empty);
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{dc.Id}/"), "sortir de la production : le lien");
            Assert.That(request is { Gestures: "datacenter-edit", VmNames: "DC MCP neuf" }, Is.True, "le datacenter nommé dans la demande");
            Assert.That(still.Protection, Is.EqualTo(DatacenterProtection.Production), "rien n'est changé avant l'accord");
            Assert.That(refused.IsError, Is.True);
            Assert.That(address.IsError, Is.True, "adresse de l'application : réglages seulement");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP set_datacenter_color"), Is.True, "refus tracé");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP test_public_address"), Is.True, "refus tracé");
        });
    }

    [Test]
    public async Task DatacentersWrites_WhenASecretIsGiven_ShouldNeverReturnAuditOrLogIt()
    {
        const string wrongSecret = "Mauvais-Secret-Mcp-dc";
        await using var mcp = await ConnectAsync(_Token);

        var created = await TextAsync(mcp, "create_datacenter", Datacenter("DC secret MCP"));
        var tested = await TextAsync(mcp, "test_datacenter", new()
        {
            ["apiUrl"] = ApiFactory.FakeDatacenter().ApiUrl, ["apiAccount"] = ApiFactory.FakeToken, ["tokenSecret"] = ApiFactory.FakeSecret
        });
        var reused = await TextAsync(mcp, "test_datacenter", new()
        {
            ["apiUrl"] = ApiFactory.FakeDatacenter().ApiUrl, ["apiAccount"] = ApiFactory.FakeToken, ["datacenter"] = "DC secret MCP"
        });
        var wrong = await mcp.CallToolAsync("update_datacenter", new Dictionary<string, object?>
        {
            ["datacenter"] = "DC secret MCP", ["apiUrl"] = "http://dead-pve.test:8006", ["tokenSecret"] = wrongSecret
        });
        var dc = await DatacenterAsync("DC secret MCP");
        await TextAsync(mcp, "delete_datacenter", new() { ["datacenter"] = dc.Id, ["confirmName"] = dc.Name });

        var audit = await AuditAsync();
        var texts = new[] { created, tested, reused, Text(wrong) };
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.StartWith("Datacenter DC secret MCP : fait."));
            Assert.That(reused, Does.Not.Contain("Validation"), "secret enregistré repris vers la même adresse");
            Assert.That(wrong.IsError, Is.True, "connexion injoignable : rien n'est enregistré");
            Assert.That(dc.ApiUrl, Is.EqualTo(ApiFactory.FakeDatacenter().ApiUrl));
            Assert.That(texts, Has.None.Contain(ApiFactory.FakeSecret).And.None.Contain(wrongSecret), "jamais rendu");
            Assert.That(audit.Where(a => new[] { a.Details, a.DetailParts, a.EntityName }.Any(t => (t ?? "").Contains(ApiFactory.FakeSecret, StringComparison.Ordinal)
                                                                                                    || (t ?? "").Contains(wrongSecret, StringComparison.Ordinal))),
                Is.Empty, "jamais à l'audit");
        });
    }

    [Test]
    public async Task DatacentersDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        await TextAsync(mcp, "create_datacenter", Datacenter("DC a retirer MCP", "Test"));
        var dc = await DatacenterAsync("DC a retirer MCP");

        var wrong = await mcp.CallToolAsync("delete_datacenter", new Dictionary<string, object?> { ["datacenter"] = dc.Id, ["confirmName"] = "autre" });
        var missing = await mcp.CallToolAsync("delete_datacenter", new Dictionary<string, object?> { ["datacenter"] = dc.Id });
        var kept = await _Client.GetAsync($"/api/datacenters/{dc.Id}");
        var removed = await TextAsync(mcp, "delete_datacenter", new() { ["datacenter"] = dc.Id, ["confirmName"] = "dc a retirer mcp" });
        var gone = await _Client.GetAsync($"/api/datacenters/{dc.Id}");

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(new[] { wrong, missing }.Select(r => r.IsError), Is.All.True);
            Assert.That(Text(wrong), Does.Contain("confirmName"));
            Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP delete_datacenter"), Is.True, "nom faux : refus tracé");
            Assert.That(kept.IsSuccessStatusCode, Is.True, "rien n'est retiré sans le nom recopié");
            Assert.That(removed, Does.Contain("DC a retirer MCP"));
            Assert.That(gone.IsSuccessStatusCode, Is.False);
        });
    }

    private static Dictionary<string, object?> Datacenter(string name, string protection = "Production") => new()
    {
        ["name"] = name, ["apiUrl"] = ApiFactory.FakeDatacenter().ApiUrl, ["apiAccount"] = ApiFactory.FakeToken, ["tokenSecret"] = ApiFactory.FakeSecret,
        ["protection"] = protection
    };

    private async Task<DatacenterDto> DatacenterAsync(string name)
    {
        var all = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<DatacenterDto>>>("/api/datacenters", ApiFactory.Json);
        return all!.Data!.Single(d => d.Name == name);
    }
}
