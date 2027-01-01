using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>A session of an "initialize" client serves the key that opened it, and no other, not even another key of the same person.</summary>
public sealed partial class McpArmingCodeIntegrationTests
{
    [TestCase("POST", true)]
    [TestCase("GET", true)]
    [TestCase("DELETE", true)]
    [TestCase("POST", false)]
    [TestCase("GET", false)]
    [TestCase("DELETE", false)]
    public async Task Session_WhenAnotherKeyUsesIt_ShouldRefuseItAndStayWithItsOwn(string method, bool samePerson)
    {
        using var http = _Factory.CreateClient();
        var session = await OpenSessionAsync(http, _Token);
        var other = samePerson ? await SecondKeyAsync() : await KeyOfAsync("bea", "DevOps", ApiTokenScopes.WriteAll);

        using var refused = await SendMcpAsync(http, method, other, session, Ping);
        using var kept = await SendMcpAsync(http, "POST", _Token, session, Ping);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(kept.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the session goes on for the key that opened it");
        });
    }

    private const string Ping = """{"jsonrpc":"2.0","id":7,"method":"ping"}""";

    private static async Task<string> OpenSessionAsync(HttpClient http, string token)
    {
        using var opened = await SendMcpAsync(http, "POST", token, null,
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{"elicitation":{"form":{}}},"clientInfo":{"name":"test","version":"1"}}}""");
        Assert.That(opened.StatusCode, Is.EqualTo(HttpStatusCode.OK), await opened.Content.ReadAsStringAsync());
        var session = opened.Headers.GetValues("Mcp-Session-Id").Single();
        using var ready = await SendMcpAsync(http, "POST", token, session, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.That(ready.IsSuccessStatusCode, Is.True);
        return session;
    }

    /// <summary>One raw request, answered as soon as its headers are there: the stream of a GET never ends by itself.</summary>
    private static async Task<HttpResponseMessage> SendMcpAsync(HttpClient http, string method, string token, string? session, string body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "/mcp");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (method == "POST")
        {
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (session is not null)
        {
            request.Headers.Add("Mcp-Session-Id", session);
            request.Headers.Add("MCP-Protocol-Version", "2025-11-25");
        }

        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    /// <summary>Another key of the person of the tests.</summary>
    private async Task<string> SecondKeyAsync()
    {
        var response = await _Client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "second-" + Guid.NewGuid().ToString("N")[..8], Scope = ApiTokenScopes.WriteAll });
        return (await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
    }

    /// <summary>A key of somebody else.</summary>
    private async Task<string> KeyOfAsync(string person, string roles, string scope)
    {
        var token = ApiTokenRules.Generate();
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        db.ApiTokens.Add(new ApiTokenRow
        {
            OwnerId = person, OwnerLogin = person, Name = "key-" + Guid.NewGuid().ToString("N")[..8], Hash = ApiTokenRules.Hash(token), Hint = ApiTokenRules.Hint(token),
            Roles = roles, Scope = scope, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
        });
        await db.SaveChangesAsync();
        return token;
    }
}
