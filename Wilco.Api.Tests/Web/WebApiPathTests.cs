extern alias WilcoWeb;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Entities.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     "/api/…" requested from the interface answers in JSON (401 or 404), never with a redirect to /login. Alone in
///     progress: two interface hosts started at the same time freeze the startup log twice (Serilog).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class WebApiPathTests
{
    private static WebApplicationFactory<WilcoWeb::Program> Factory(string mode) =>
        new WebApplicationFactory<WilcoWeb::Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.UseSetting("Authentication:Mode", mode);
            host.UseSetting("Authentication:LocalSigningKey", Convert.ToBase64String(new byte[32]));
        });

    private static async Task<(HttpStatusCode Status, string? Location, string? Code)> GetAsync(WebApplicationFactory<WilcoWeb::Program> factory,
        string path, string? bearer = null)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        string? code = null;
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
            code = JsonSerializer.Deserialize<ApiResponse<object>>(body, JsonSerializerOptions.Web)?.Error?.Code;
        return (response.StatusCode, response.Headers.Location?.ToString(), code);
    }

    [Test]
    public async Task Get_WhenApiPathIsAskedToTheInterfaceWithAnInvalidToken_ShouldAnswer401JsonWithoutRedirect()
    {
        await using var factory = Factory("Dev");

        var (status, location, code) = await GetAsync(factory, "/api/me", "wlc_bad");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(location, Is.Null);
            Assert.That(code, Is.EqualTo(ApiErrorCodes.Unauthorized));
        });
    }

    [Test]
    public async Task Get_WhenApiPathIsAskedWithoutSessionInLocalMode_ShouldAnswer401JsonNotTheLoginPage()
    {
        await using var factory = Factory("Local");

        var (status, location, code) = await GetAsync(factory, "/api/me/tokens");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(location, Is.Null, "jamais de 302 vers /login");
            Assert.That(code, Is.EqualTo(ApiErrorCodes.Unauthorized));
        });
    }

    [Test]
    public async Task Get_WhenApiPathIsAskedWithASession_ShouldAnswer404Json()
    {
        await using var factory = Factory("Dev");

        var (status, location, code) = await GetAsync(factory, "/api/me");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(location, Is.Null);
            Assert.That(code, Is.EqualTo(ApiErrorCodes.NotFound));
        });
    }
}
