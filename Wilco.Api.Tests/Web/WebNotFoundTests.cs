extern alias WilcoWeb;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     An unknown address renders the whole "not found" page (no more response cut by a browser call
///     during static rendering) and a single frame-ancestors header ("none").
/// </summary>
[TestFixture]
public sealed class WebNotFoundTests
{
    [Test]
    public async Task UnknownAddress_WhenSignedIn_ShouldAnswerAWhole404WithOneFrameAncestorsPolicy()
    {
        await using var factory = new WebApplicationFactory<WilcoWeb::Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.UseSetting("Authentication:Mode", "Dev");
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/page-inexistante-nav", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body, Does.Contain("</html>"));
            Assert.That(response.Headers.GetValues("Content-Security-Policy"), Is.EqualTo(new[] { "frame-ancestors 'none'" }));
        });
    }
}
