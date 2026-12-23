using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Api.Tests.Integration;

namespace Wilco.Api.Tests.Integrations;

/// <summary>
///     Administrator outbound guard by address class: private network (datacenters, Docker bridges) and public always allowed;
///     loopback only with the startup option; link-local, unspecified, multicast and metadata never.
/// </summary>
[TestFixture]
public sealed class OutboundLoopbackOptionTests
{
    private static Func<string, CancellationToken, Task<IPAddress[]>> Resolves(string address) => (_, _) => Task.FromResult(new[] { IPAddress.Parse(address) });

    [TestCase("10.0.100.11")]
    [TestCase("172.17.0.2")]
    [TestCase("172.18.0.5")]
    [TestCase("192.168.1.10")]
    [TestCase("100.64.0.1")]
    [TestCase("203.0.113.5")]
    [TestCase("fd12:3456::1")]
    public void IsForbidden_WhenPrivateDockerBridgeOrPublic_ShouldAllowWithoutOption(string address)
    {
        Assert.That(OutboundAddressRules.IsForbidden(IPAddress.Parse(address), false), Is.False);
    }

    [TestCase("127.0.0.1")]
    [TestCase("127.0.1.1")]
    [TestCase("::1")]
    [TestCase("::ffff:127.0.0.1")]
    public void IsForbidden_WhenLoopback_ShouldRefuseWithoutOptionAndAllowWithIt(string address)
    {
        var ip = IPAddress.Parse(address);
        Assert.Multiple(() =>
        {
            Assert.That(OutboundAddressRules.IsForbidden(ip, false), Is.True, "sans l'option");
            Assert.That(OutboundAddressRules.IsForbidden(ip, true), Is.False, "avec l'option");
        });
    }

    [TestCase("169.254.169.254")]
    [TestCase("169.254.1.1")]
    [TestCase("100.100.100.200")]
    [TestCase("168.63.129.16")]
    [TestCase("fd00:ec2::254")]
    [TestCase("0.0.0.0")]
    [TestCase("fe80::1")]
    [TestCase("224.0.0.1")]
    [TestCase("::ffff:169.254.169.254")]
    public void IsForbidden_WhenLinkLocalMetadataOrUnspecified_ShouldRefuseEvenWithTheOption(string address)
    {
        Assert.That(OutboundAddressRules.IsForbidden(IPAddress.Parse(address), true), Is.True);
    }

    [Test]
    public void IsForbiddenHost_WhenLocalhostOrMetadataName_ShouldFollowTheOptionForLoopbackOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OutboundAddressRules.IsForbiddenHost("localhost", false), Is.True);
            Assert.That(OutboundAddressRules.IsForbiddenHost("localhost", true), Is.False);
            Assert.That(OutboundAddressRules.IsForbiddenHost("api.localhost.", true), Is.False);
            Assert.That(OutboundAddressRules.IsForbiddenHost("[::1]", true), Is.False);
            Assert.That(OutboundAddressRules.IsForbiddenHost("metadata.google.internal", true), Is.True, "métadonnées jamais");
            Assert.That(OutboundAddressRules.IsForbiddenHost("169.254.169.254", true), Is.True, "métadonnées jamais");
            Assert.That(OutboundAddressRules.IsForbiddenHost("pve.example.test", false), Is.False);
        });
    }

    [Test]
    public async Task ResolveAllowedAsync_WhenNameResolvesToLoopback_ShouldFollowTheOptionAndNeverAllowMetadata()
    {
        Assert.That(await OutboundAddressRules.ResolveAllowedAsync("loki.example.test", Resolves("127.0.0.1"), CancellationToken.None, allowLoopback: true),
            Is.EqualTo(new[] { IPAddress.Loopback }));
        await Assert.ThrowsAsync<HttpRequestException>(() => OutboundAddressRules.ResolveAllowedAsync("loki.example.test", Resolves("127.0.0.1"), CancellationToken.None, false));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            OutboundAddressRules.ResolveAllowedAsync("loki.example.test", Resolves("169.254.169.254"), CancellationToken.None, allowLoopback: true));
        Assert.That(await OutboundAddressRules.ResolveAllowedAsync("pve1.example.test", Resolves("10.0.100.11"), CancellationToken.None, false),
            Is.EqualTo(new[] { IPAddress.Parse("10.0.100.11") }), "datacenter sur le réseau privé : permis sans l'option");
    }
}

/// <summary>
///     Startup option <c>Wilco__Sortant__BouclageAutorise</c> on the real API: read at startup (never a setting), it opens the loopback
///     to saved clients and the wilco State shows it; without it, refused before any byte. Class on its own (process option).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class OutboundLoopbackOptionIntegrationTests
{
    [TearDown]
    public void TearDown() => OutboundAddressRules.SetLoopbackAllowed(false);

    [TestCase(true)]
    [TestCase(false)]
    public async Task Startup_WhenLoopbackOption_ShouldOpenLoopbackToSavedClientsAndTellTheWilcoState(bool on)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var factory = new ApiFactory("Admin", on ? new Dictionary<string, string> { [OutboundAddressRules.LoopbackOption] = "true" } : null);
        using var _ = factory.CreateClient();
        // Common guard as the API sets it at startup (saved Proxmox clients, Loki, Prometheus, Grafana, OpenID, webhooks).
        Func<DnsEndPoint, CancellationToken, ValueTask<Stream>> guard = (endPoint, ct) =>
            OutboundAddressRules.ConnectGuardedAsync(endPoint, (host, token) => Dns.GetHostAddressesAsync(host, token), ct);
        var state = await factory.Services.GetRequiredService<IEtatWilcoService>().GetAsync(CancellationToken.None);
        var personal = OutboundAddressRules.IsAllowedPersonalAddresses("hook.example.test", [IPAddress.Loopback], null);

        if (on)
        {
            await using var stream = await guard(new DnsEndPoint("localhost", port), CancellationToken.None);
            using var accepted = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(accepted.Connected, Is.True, "datacenter sur localhost joint");
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(async () => await guard(new DnsEndPoint("127.0.0.1", port), CancellationToken.None));
            Assert.That(listener.Pending(), Is.False, "aucune connexion ouverte");
        }

        Assert.Multiple(() =>
        {
            Assert.That(OutboundAddressRules.LoopbackAllowed, Is.EqualTo(on));
            Assert.That(state.Alerts.Any(a => a.Kind == EtatAlerteKind.OutboundLoopbackAllowed), Is.EqualTo(on), "État de wilco");
            Assert.That(personal, Is.False, "webhook personnel : jamais la boucle locale, option ou pas");
        });
    }
}
