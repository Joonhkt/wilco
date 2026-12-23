using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "/mcp" published against a loop: rate limit per IP address before authentication (429 without reading the token), refusals grouped in
///     the audit (one line per address, per kind of refusal and per window).
/// </summary>
[TestFixture]
public sealed class McpFloodIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Mcp_WhenALoopSendsNoTokenOrFakeTokens_ShouldAnswer429AfterTheLimitAndAuditOnlyOneRefusalOfEachKind()
    {
        var saved = await _Client.PutAsJsonAsync("/api/settings/" + ApiTokenSettings.McpPerIpPerMinute.Key, new SettingUpdateRequest { Value = "10" });
        Assert.That(saved.IsSuccessStatusCode, Is.True);

        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 30; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = i, method = "tools/list" }) };
            if (i % 2 == 1)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wlc_" + new string((char)('A' + i % 26), 43));
            last?.Dispose();
            last = await _Factory.CreateClient().SendAsync(request);
            statuses.Add(last.StatusCode);
        }

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        var refusals = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.AccessDenied).Select(a => a.Details!).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(statuses.Take(10), Is.All.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(statuses.Skip(10), Is.All.EqualTo(HttpStatusCode.TooManyRequests), "débit par adresse, avant le jeton");
            Assert.That(last!.Headers.RetryAfter?.Delta, Is.Not.Null);
            Assert.That(refusals, Has.Count.EqualTo(3), string.Join(" | ", refusals));
            Assert.That(refusals, Has.One.Contains("HTTP 401 — clé API/MCP inconnue"));
            Assert.That(refusals, Has.One.Contains("HTTP 401 — Authentification absente"));
            Assert.That(refusals, Has.One.Contains("HTTP 429"));
        });
        last?.Dispose();
    }
}
