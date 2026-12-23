using Wilco.Demo;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class DemoHostAddressResolverTests
{
    [TestCase("app.acme.example", "203.0.113.10")]
    [TestCase("app.Lumiere.example", "203.0.113.25")]
    [TestCase("app.citadel.example", "198.51.100.250")]
    public async Task ResolveAsync_WhenAClientDomainOfTheDemo_ShouldGiveItsPublicAddress(string host, string expected)
    {
        var addresses = await new DemoHostAddressResolver().ResolveAsync(host, CancellationToken.None);

        Assert.That(addresses, Is.EqualTo(new[] { expected }));
    }
}
