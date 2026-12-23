using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Security pass: all the endpoints published by the API (controllers, SignalR hub, console and Docker relays, MCP
///     server) require a signed-in person; only health and branding are anonymous. The API has an authenticated
///     default policy: an endpoint added without authorization is closed.
/// </summary>
[TestFixture]
public sealed class EndpointAuthorizationIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    // The branding (name and logo) shows on the sign-in page, before any authorization.
    // "/api/app-files": file of an application template for the VM, served only against a single-use token (header, hashed in the database, lapsed otherwise 404).
    // "/api/public-address/probe/{nonce}": "Test" of the application address, only answers { match } for a challenge issued by this API less than a minute ago.
    private static readonly string[] _Anonymous = ["/api/app-files", "/api/public-address/probe/{nonce}", "/health/live", "/health/ready", "/marque", "/marque/logo"];

    [Test]
    public async Task Endpoints_WhenMapped_ShouldAllRequireAuthorizationButHealth()
    {
        var factory = await _Hosts.GetAsync();
        using var _ = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var open = endpoints
            .Where(e => !_Anonymous.Contains("/" + e.RoutePattern.RawText?.TrimStart('/'), StringComparer.OrdinalIgnoreCase))
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null
                        || (e.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0 && e.Metadata.GetMetadata<AuthorizationPolicy>() is null))
            .Select(e => e.RoutePattern.RawText ?? e.DisplayName ?? "?")
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var paths = endpoints.Select(e => "/" + e.RoutePattern.RawText?.TrimStart('/')).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(open, Is.Empty, "points publiés sans autorisation");
            Assert.That(paths, Has.Some.StartsWith("/mcp"), "le serveur MCP est parcouru");
            Assert.That(paths, Has.Some.StartsWith("/hubs/"), "le hub SignalR est parcouru");
            Assert.That(paths, Has.Some.StartsWith("/api/console/"), "le relais de la console est parcouru");
        });
    }

    [Test]
    public async Task Endpoints_WhenAnonymous_ShouldOnlyAllowExpectedList()
    {
        var factory = await _Hosts.GetAsync();
        using var _ = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var fallback = await factory.Services.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync();

        var anonymous = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => "/" + e.RoutePattern.RawText?.TrimStart('/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(anonymous, Is.EqualTo(_Anonymous.Order(StringComparer.Ordinal)), "points anonymes");
            Assert.That(fallback, Is.Not.Null, "politique par défaut de l'API");
            Assert.That(fallback!.Requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement>(), Is.Not.Empty,
                "la politique par défaut exige une personne connectée");
        });
    }
}
