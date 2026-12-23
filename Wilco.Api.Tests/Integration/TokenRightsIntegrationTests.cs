using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Check rights" against the fake Proxmox: read-only, masked nodes, secret never returned, audited.</summary>
[TestFixture]
public sealed class TokenRightsIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task TokenRights_WhenRolesOnEachNodeReplaceTheRoot_ShouldListTheMaskedNodesWithTheirCommands()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with
        {
            NodeCount = 4, MaskedNodes = ["pve-node-01", "pve-node-02", "pve-node-03", "pve-node-04"]
        });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);

        var response = await client.GetAsync($"/api/datacenters/{dc.Id}/token-rights");
        var text = await response.Content.ReadAsStringAsync();
        var rights = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<PveTokenRightsDto>>(text, ApiFactory.Json)!.Data!;
        var audit = (await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<ApiResponse<AuditPage>>(client,
            $"/api/audit?action={AuditActions.TestConnection}&datacenterId={dc.Id}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(rights.PermissionsRead, Is.True, rights.PermissionsError);
            Assert.That(rights.TokenId, Is.EqualTo(ApiFactory.FakeToken));
            Assert.That(rights.MaskedPaths.Select(m => m.Path), Is.EqualTo(new[] { "/nodes/pve-node-01", "/nodes/pve-node-02", "/nodes/pve-node-03", "/nodes/pve-node-04" }));
            Assert.That(rights.MaskedPaths[0].Remaining, Is.EqualTo(new[] { "Sys.Modify", "Sys.PowerMgmt" }));
            Assert.That(rights.MaskedPaths[0].Commands, Is.EqualTo(new[] { "pveum acl delete /nodes/pve-node-01 --users wilco@pve --roles WilcoApt,WilcoReboot" }),
                "ACL lue (faux Proxmox avec /access/acl) : celle de l'utilisateur, avec ses rôles");
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.NodeStats).State, Is.EqualTo(TokenRightState.Missing));
            Assert.That(rights.Functions.Single(f => f.Function == TokenFunction.VmPower).State, Is.EqualTo(TokenRightState.Granted));
            Assert.That(text, Does.Not.Contain(ApiFactory.FakeSecret), "le secret ne sort pas");
            Assert.That(audit.Items, Has.Some.Matches<AuditEntryDto>(e => e is { Success: true, Details: { } d } && d.Contains(", 4 ", StringComparison.Ordinal)));
        });
    }

    [Test]
    public async Task TokenRights_WhenNothingIsMasked_ShouldSayWilcoCanDoEverything()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with { MappingModify = true });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);

        var rights = (await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<ApiResponse<PveTokenRightsDto>>(client,
            $"/api/datacenters/{dc.Id}/token-rights", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(rights.Percent, Is.EqualTo(100));
            Assert.That(rights.MaskedPaths, Is.Empty);
            Assert.That(rights.Privileges.All(p => p.Granted), Is.True);
        });
    }

    [Test]
    public async Task TokenRightsRun_WhenStartedThenPolled_ShouldListEveryFunctionPendingThenGiveTheFinalVerdictAuditedOnce()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync(o => o with { MappingModify = true });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);

        var started = (await (await client.PostAsync($"/api/datacenters/{dc.Id}/token-rights", null)).Content
            .ReadFromJsonAsync<ApiResponse<TokenRightsProgressDto>>(ApiFactory.Json))!.Data!;
        var progress = started;
        for (var i = 0; i < 100 && !progress.Done; i++)
        {
            await Task.Delay(50);
            progress = (await client.GetFromJsonAsync<ApiResponse<TokenRightsProgressDto>>($"/api/datacenters/{dc.Id}/token-rights/{started.RunId}", ApiFactory.Json))!.Data!;
        }

        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.TestConnection}&datacenterId={dc.Id}", ApiFactory.Json))!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(started.Functions, Has.Count.EqualTo(global::Entities.Services.PveTokenRights.Catalog.Count));
            Assert.That(started.Functions.All(f => f.State is TokenRightState.Pending or TokenRightState.Granted), Is.True);
            Assert.That(progress.Done, Is.True);
            Assert.That(progress.Result!.Percent, Is.EqualTo(100));
            Assert.That(progress.Functions.All(f => f.State == TokenRightState.Granted), Is.True);
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(1), "une seule ligne d'audit par vérification");
        });
    }

    [Test]
    public async Task TokenRightsRun_WhenTheRunIsUnknown_ShouldAnswerNotFoundNamingTheCheck()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);

        var response = await client.GetAsync($"/api/datacenters/{dc.Id}/token-rights/run-x42");
        var body = await response.Content.ReadAsStringAsync();

        // Unknown check: never "Datacenter "<GUID>" not found".
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.NotFound));
            Assert.That(body, Does.Contain("run-x42").And.Not.Contain(dc.Id));
        });
    }
}
