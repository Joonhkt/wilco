using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Wilco.Portail.Tests;

/// <summary>
///     Login limit (10 per minute and per address) behind a reverse proxy: the forwarded address (X-Forwarded-For) only counts if the
///     request comes from a trusted proxy (Portail:ProxysDeConfiance); otherwise the connection address counts, header or not.
/// </summary>
[TestFixture]
public sealed class ProxysPortailTests
{
    private static readonly IPAddress _Proxy = IPAddress.Parse("10.0.90.1");
    private BancPortail _Banc = null!;

    [SetUp]
    public async Task Demarrer() =>
        _Banc = await BancPortail.DemarrerAsync(new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero),
            new Dictionary<string, string?> { ["Portail:ProxysDeConfiance"] = "10.0.90.1, 192.0.2.0/24" });

    [TearDown]
    public async Task Arreter() => await _Banc.DisposeAsync();

    private Task<int> SigninAsync(IPAddress depuis, string? transmise) => SigninAsync(_Banc, depuis, transmise);

    private static async Task<int> SigninAsync(BancPortail banc, IPAddress depuis, string? transmise)
    {
        var contexte = await banc.App.GetTestServer().SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Scheme = "https";
            c.Request.Host = new HostString("localhost");
            c.Request.Path = "/signin";
            c.Connection.RemoteIpAddress = depuis;
            if (transmise is not null)
                c.Request.Headers["X-Forwarded-For"] = transmise;
        });
        return contexte.Response.StatusCode;
    }

    [Test]
    public async Task Signin_WhenBehindATrustedProxy_ShouldLimitEachForwardedAddressApart()
    {
        for (var i = 0; i < 10; i++)
            Assert.That(await SigninAsync(_Proxy, "203.0.113.5"), Is.Not.EqualTo(StatusCodes.Status429TooManyRequests));

        Assert.Multiple(async () =>
        {
            Assert.That(await SigninAsync(_Proxy, "203.0.113.5"), Is.EqualTo(StatusCodes.Status429TooManyRequests), "11e lecture de la même personne");
            Assert.That(await SigninAsync(_Proxy, "203.0.113.6"), Is.Not.EqualTo(StatusCodes.Status429TooManyRequests), "une autre personne derrière le même proxy");
        });
    }

    [Test]
    public async Task Signin_WhenATrustedNetworkForwardsAChain_ShouldCountTheAddressSeenByTheProxy()
    {
        // The proxy appends the address it saw to the received list: only the last one counts, a made-up address at the head changes nothing.
        for (var i = 0; i < 10; i++)
            await SigninAsync(IPAddress.Parse("192.0.2.7"), $"198.18.0.{i}, 203.0.113.9");

        Assert.That(await SigninAsync(IPAddress.Parse("192.0.2.7"), "198.18.0.99, 203.0.113.9"), Is.EqualTo(StatusCodes.Status429TooManyRequests));
    }

    [Test]
    public async Task Signin_WhenAnUnknownSourceSendsAFakeForwardedAddress_ShouldCountItsOwnAddress()
    {
        var direct = IPAddress.Parse("198.51.100.7");
        for (var i = 0; i < 10; i++)
            await SigninAsync(direct, $"203.0.113.{i}");

        Assert.Multiple(async () =>
        {
            Assert.That(await SigninAsync(direct, "203.0.113.200"), Is.EqualTo(StatusCodes.Status429TooManyRequests), "en-tête inventé ignoré");
            Assert.That(await SigninAsync(_Proxy, "203.0.113.0"), Is.Not.EqualTo(StatusCodes.Status429TooManyRequests),
                "l'adresse inventée n'a rien compté");
        });
    }

    /// <summary>
    ///     Security: without Portail:ProxysDeConfiance, behind the reverse proxy (private source), 10 reads from a single visitor blocked
    ///     everyone's login; each forwarded visitor now counts separately (common cap of 300 per minute).
    /// </summary>
    [Test]
    public async Task Signin_WhenNoProxyIsConfiguredBehindAPrivateProxy_ShouldLimitEachVisitorApart()
    {
        await using var sansProxy = await BancPortail.DemarrerAsync(new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero), []);
        for (var i = 0; i < 10; i++)
            await SigninAsync(sansProxy, _Proxy, "203.0.113.5");

        Assert.Multiple(async () =>
        {
            Assert.That(await SigninAsync(sansProxy, _Proxy, "203.0.113.5"), Is.EqualTo(StatusCodes.Status429TooManyRequests), "11e lecture du même visiteur");
            Assert.That(await SigninAsync(sansProxy, _Proxy, "203.0.113.6"), Is.Not.EqualTo(StatusCodes.Status429TooManyRequests), "un autre client n'est pas bloqué");
        });
    }

    [Test]
    public async Task Signin_WhenNoProxyIsConfiguredAndAPublicSourceForgesTheHeader_ShouldCountItsOwnAddress()
    {
        await using var sansProxy = await BancPortail.DemarrerAsync(new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero), []);
        var direct = IPAddress.Parse("198.51.100.7");
        var statut = 0;

        for (var i = 0; i < 11; i++)
            statut = await SigninAsync(sansProxy, direct, $"203.0.113.{i}");

        Assert.That(statut, Is.EqualTo(StatusCodes.Status429TooManyRequests));
    }

    [TestCase("", false)]
    [TestCase("traefik", false)]
    [TestCase("127.0.0.1", false)]
    [TestCase("10.0.90.1", true)]
    [TestCase("192.0.2.0/24", true)]
    public void ProxysRegles_WhenTheSettingIsRead_ShouldTellIfAProxyIsTrusted(string liste, bool attendu) =>
        Assert.That(LimiteConnexion.ProxysRegles(liste), Is.EqualTo(attendu));

    [TestCase("10.0.90.1", "198.18.0.1, 203.0.113.5", false, "10.0.90.1>203.0.113.5")]
    [TestCase("10.0.90.1", "203.0.113.5", true, "10.0.90.1")]
    [TestCase("198.51.100.7", "203.0.113.5", false, "198.51.100.7")]
    [TestCase("10.0.90.1", "pas-une-adresse", false, "10.0.90.1")]
    public void Cle_WhenNoProxyIsConfigured_ShouldSeparateVisitorsBehindAPrivateSourceOnly(string source, string transmise, bool regles, string attendue) =>
        Assert.That(LimiteConnexion.Cle(IPAddress.Parse(source), transmise, regles), Is.EqualTo(attendue));

    [Test]
    public void Lire_WhenAnEntryIsUnreadable_ShouldIgnoreItAndKeepTheOthers()
    {
        var (options, illisibles) = ProxysPortail.Lire("10.0.90.1, traefik, 10.0.0.0/33, 192.0.2.0/24");

        Assert.Multiple(() =>
        {
            Assert.That(illisibles, Is.EqualTo(new[] { "traefik", "10.0.0.0/33" }));
            Assert.That(options.KnownProxies, Is.EqualTo(new[] { IPAddress.Parse("10.0.90.1") }));
            Assert.That(options.KnownIPNetworks.Select(n => n.ToString()), Is.EqualTo(new[] { "192.0.2.0/24" }));
        });
    }

    [Test]
    public void Lire_WhenEmpty_ShouldTrustTheLoopbackOnly()
    {
        var (options, illisibles) = ProxysPortail.Lire("  ");

        Assert.Multiple(() =>
        {
            Assert.That(illisibles, Is.Empty);
            Assert.That(options.KnownProxies.All(IPAddress.IsLoopback) && options.KnownIPNetworks.All(n => IPAddress.IsLoopback(n.BaseAddress)), Is.True);
        });
    }
}
