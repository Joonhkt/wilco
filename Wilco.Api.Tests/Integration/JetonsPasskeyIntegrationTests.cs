using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>API tokens under "Production arming by passkey": a token that writes is signed at creation, a read token is not.</summary>
[TestFixture]
public sealed class JetonsPasskeyIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Create_WhenPasskeyProductionAndTokenWrites_ShouldRequireASignatureAndCreateNothing()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        await ProductionPasskeyTestSetup.SetAsync(factory.Services, true);

        var write = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "agent", Days = 7, Scope = "vms:w" });
        var read = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "lecture", Days = 7, Scope = ApiTokenScopes.ReadAll });
        var writeBody = await write.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json);
        var list = (await client.GetFromJsonAsync<ApiResponse<ApiTokenListDto>>("/api/me/tokens", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(write.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(writeBody?.Error?.Message, Is.EqualTo(Messages.Error_Passkey_TokenUnsigned));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK), "un jeton en lecture seule ne change pas");
            Assert.That(list.Tokens.Select(t => t.Name), Is.EquivalentTo(new[] { "lecture" }));
            Assert.That(list.PasskeyProductions.Select(p => p.Id), Does.Contain(dc.Id));
        });
    }

    [Test]
    public async Task Create_WhenPasskeyModeOff_ShouldCreateAWriteTokenAsBefore()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await ApiFactory.CreateDatacenterAsync(client);

        var write = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "agent", Days = 7, Scope = "vms:w" });
        var list = (await client.GetFromJsonAsync<ApiResponse<ApiTokenListDto>>("/api/me/tokens", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(write.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(list.PasskeyProductions, Is.Empty);
        });
    }
}
