using System.Net;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

/// <summary>Connection guard of personal webhooks: the addresses actually resolved, never only the entered address.</summary>
[TestFixture]
public sealed class WebhookSenderTests
{
    private static Func<string, CancellationToken, Task<IPAddress[]>> Resolves(string address) => (_, _) => Task.FromResult(new[] { IPAddress.Parse(address) });

    [TestCase("10.0.0.5")]
    [TestCase("192.168.1.20")]
    [TestCase("100.64.0.9")]
    [TestCase("fd00::7")]
    public async Task PersonalSend_WhenResolvesToInternal_ShouldRefuse(string address) =>
        await Assert.ThrowsAsync<HttpRequestException>(() => WebhookSender.ResolvePersonalAsync("hooks.example.org", Resolves(address), "", CancellationToken.None));

    [TestCase("169.254.169.254")]
    [TestCase("127.0.0.1")]
    public async Task PersonalSend_WhenResolvesToForbidden_ShouldRefuse(string address) =>
        await Assert.ThrowsAsync<HttpRequestException>(() => WebhookSender.ResolvePersonalAsync("hooks.example.org", Resolves(address), "hooks.example.org", CancellationToken.None));

    [Test]
    public async Task PersonalSend_WhenResolvesToPublic_ShouldKeepTheCheckedAddresses()
    {
        var addresses = await WebhookSender.ResolvePersonalAsync("hooks.example.org", Resolves("203.0.113.10"), "", CancellationToken.None);

        Assert.That(addresses, Is.EqualTo(new[] { IPAddress.Parse("203.0.113.10") }));
    }

    [Test]
    public async Task PersonalSend_WhenTheHostIsInTheAllowedList_ShouldReachTheInternalAddress()
    {
        var addresses = await WebhookSender.ResolvePersonalAsync("hooks.example.org", Resolves("10.0.0.5"), "hooks.example.org", CancellationToken.None);

        Assert.That(addresses, Is.EqualTo(new[] { IPAddress.Parse("10.0.0.5") }));
    }
}
