using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Tests.Integration;

/// <summary>Security: the three WebSocket relays (Docker terminal, console, node shell) refuse a personal token.</summary>
[TestFixture]
public sealed class RelaysTokenIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [TestCase("/api/docker/ws/abc")]
    [TestCase("/api/console/abc")]
    [TestCase("/api/node-shell/ws/abc")]
    public async Task Relay_WhenCalledWithAPersonalToken_ShouldRefuseItWithTheShellMessage(string path)
    {
        var factory = await _Hosts.GetAsync();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "relais", Days = 7, Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        var token = (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        using var byToken = factory.CreateClient();
        byToken.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var refused = await byToken.GetAsync(path);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        var person = await client.GetAsync(path);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Message, Is.EqualTo(Messages.Error_ApiToken_NoShell));
            Assert.That(person.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "l'interface passe l'autorisation (400 : pas un WebSocket)");
        });
    }
}
