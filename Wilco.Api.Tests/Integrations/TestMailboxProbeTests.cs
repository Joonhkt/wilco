using System.Net;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

/// <summary>Test mailbox probe: the address actually connected to is checked again, an internal name does not lead to a non-private address.</summary>
[TestFixture]
public sealed class TestMailboxProbeTests
{
    private static Func<string, CancellationToken, Task<IPAddress[]>> Resolves(params string[] addresses) =>
        (_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());

    [TestCase("169.254.169.254")]
    [TestCase("203.0.113.9")]
    [TestCase("fe80::1")]
    public async Task Probe_WhenNameResolvesToLinkLocal_ShouldRefuse(string address) =>
        await Assert.ThrowsAsync<HttpRequestException>(() => TestMailboxProbe.ResolvePrivateAsync("mail.internal", Resolves(address), CancellationToken.None));

    [Test]
    public async Task Probe_WhenOneAddressIsNotPrivate_ShouldKeepOnlyThePrivateOne()
    {
        var addresses = await TestMailboxProbe.ResolvePrivateAsync("mail.local", Resolves("10.0.0.5", "fe80::1"), CancellationToken.None);

        Assert.That(addresses, Is.EqualTo(new[] { IPAddress.Parse("10.0.0.5") }), "double pile : seule l'adresse privée sert à la connexion");
    }

    [Test]
    public async Task Probe_WhenNameResolvesToPrivate_ShouldKeepTheCheckedAddresses()
    {
        var addresses = await TestMailboxProbe.ResolvePrivateAsync("mail.internal", Resolves("10.0.0.5"), CancellationToken.None);

        Assert.That(addresses, Is.EqualTo(new[] { IPAddress.Parse("10.0.0.5") }));
    }
}
