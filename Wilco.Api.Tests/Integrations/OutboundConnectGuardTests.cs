using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Wilco.Api.Extensions;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Integrations;

/// <summary>
///     Outbound calls to an address from the Settings or entered (Loki, Prometheus, Grafana, OpenID provider, management card, saved
///     datacenter): the webhook guard on each connection, never a byte to the loopback, a link-local address or metadata.
/// </summary>
[TestFixture]
public sealed class OutboundConnectGuardTests
{
    /// <summary>TCP server on the loopback: records each connection (and its first line), answers 200.</summary>
    private sealed class Loop : IDisposable
    {
        private readonly TcpListener _Listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _Lines = [];

        public Loop(string body = "{}")
        {
            _Listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = await _Listener.AcceptTcpClientAsync();
                    }
                    catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                    {
                        return;
                    }

                    _ = Task.Run(async () =>
                    {
                        using var _ = client;
                        var stream = client.GetStream();
                        var buffer = new byte[8192];
                        var read = await stream.ReadAsync(buffer);
                        lock (_Lines)
                            _Lines.Add(Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0]);
                        var bytes = Encoding.UTF8.GetBytes(body);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
                        await stream.WriteAsync(bytes);
                    });
                }
            });
        }

        public int Port => ((IPEndPoint)_Listener.LocalEndpoint).Port;

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_Lines)
                    return [.. _Lines];
            }
        }

        public void Dispose() => _Listener.Dispose();
    }

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static ISettingsService Settings(Dictionary<string, string> text)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetText(Arg.Any<SettingDefinition>()).Returns(c => text.TryGetValue(c.Arg<SettingDefinition>().Key, out var v) ? v : c.Arg<SettingDefinition>().Default);
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5L);
        return settings;
    }

    private static ServiceProvider Provider(ISettingsService settings, Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        register(services);
        services.AddSingleton(settings);
        services.AddSingleton(Substitute.For<ILokiCredentialStore>());
        services.AddSingleton(Substitute.For<IPrometheusKeyStore>());
        return services.BuildServiceProvider();
    }

    private static async Task<string?> LokiTestAsync(string url)
    {
        await using var provider = Provider(Settings(new() { [LokiSettings.Url.Key] = url, [LokiSettings.Auth.Key] = "none" }), JournauxModule.Register);
        return await provider.GetRequiredService<ILokiClient>().TestAsync(CancellationToken.None);
    }

    [Test]
    public async Task LokiTest_WhenUrlIsLoopbackOrMetadata_ShouldRefuseWithoutConnectingAndTellNoPortState()
    {
        using var loop = new Loop();
        var closedPort = ClosedPort();

        var open = await LokiTestAsync($"http://127.0.0.1:{loop.Port}");
        var closed = await LokiTestAsync($"http://127.0.0.1:{closedPort}");
        var metadata = await LokiTestAsync("http://[::ffff:169.254.169.254]/");

        Assert.Multiple(() =>
        {
            Assert.That(loop.Lines, Is.Empty, "aucune connexion à la boucle locale");
            Assert.That(open, Does.Contain("refusée"));
            Assert.That(open!.Replace(loop.Port.ToString(CultureInfo.InvariantCulture), "P", StringComparison.Ordinal), Is.EqualTo(closed!.Replace(closedPort.ToString(CultureInfo.InvariantCulture), "P", StringComparison.Ordinal)), "port ouvert ou fermé : même réponse");
            Assert.That(closed, Does.Not.Contain("Connection refused"));
            Assert.That(metadata, Does.Contain("refusée"), "métadonnées refusées, sans attendre le délai");
        });
    }

    [Test]
    public async Task PrometheusQuery_WhenUrlIsLoopback_ShouldRefuseAndNeverSendTheToken()
    {
        using var loop = new Loop("""{"status":"success","data":{"resultType":"matrix","result":[]}}""");
        await using var provider = Provider(Settings(new() { [PrometheusSettings.Url.Key] = $"http://127.0.0.1:{loop.Port}" }), PrometheusModule.Register);

        var window = new PromWindow(DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 60);
        await Assert.CatchAsync(async () => await provider.GetRequiredService<IPrometheusClient>().QueryRangeAsync("up", window, CancellationToken.None));
        Assert.That(loop.Lines, Is.Empty);
    }

    [Test]
    public async Task GrafanaClient_WhenUrlIsLoopback_ShouldRefuseAtConnect()
    {
        using var loop = new Loop();
        await using var provider = Provider(Settings([]), GrafanaModule.Register);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(GrafanaClient.HttpClientName);

        await Assert.ThrowsAsync<HttpRequestException>(async () => await client.GetAsync($"http://127.0.0.1:{loop.Port}/api/health"));
        Assert.That(loop.Lines, Is.Empty);
    }

    private static OidcClient Oidc(bool demo, out ServiceProvider provider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var urls = new EndpointUrlRules(demo);
        services.AddSingleton(urls);
        services.AddConnexionServices();
        provider = services.BuildServiceProvider();
        return new OidcClient(provider.GetRequiredService<IHttpClientFactory>(), Settings([]), NullLogger<OidcClient>.Instance, urls);
    }

    [Test]
    public async Task OidcDiscover_WhenAuthorityIsLoopback_ShouldRefuseInHttpAndAtConnectInHttps()
    {
        using var loop = new Loop();
        var oidc = Oidc(false, out var provider);
        await using var _ = provider;

        await Assert.ThrowsAsync<OidcUnavailableException>(async () => await oidc.DiscoverAsync($"http://127.0.0.1:{loop.Port}", CancellationToken.None), "http refusé");
        await Assert.ThrowsAsync<OidcUnavailableException>(async () => await oidc.DiscoverAsync($"https://127.0.0.1:{loop.Port}", CancellationToken.None), "boucle locale refusée");
        Assert.That(loop.Lines, Is.Empty, "pas même une poignée de main TLS");
    }

    [Test]
    public async Task OidcDiscover_WhenDemo_ShouldStillReachTheFakeProviderOnLoopback()
    {
        using var loop = new Loop();
        var oidc = Oidc(true, out var provider);
        await using var _ = provider;

        try
        {
            await oidc.DiscoverAsync($"http://127.0.0.1:{loop.Port}", CancellationToken.None);
        }
        catch (OidcUnavailableException)
        {
            // Empty document of the fake server: only the request received matters.
        }

        Assert.That(loop.Lines, Has.Some.StartsWith("GET /.well-known/openid-configuration"));
    }

    [Test]
    public async Task OidcClientToken_WhenTokenEndpointIsPlainHttp_ShouldNeverSendTheSecret()
    {
        using var loop = new Loop();
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient());
        var oidc = new OidcClient(factory, Settings([]), NullLogger<OidcClient>.Instance, new EndpointUrlRules(false));
        var provider = new OidcProvider("p1", SignInProviderKind.Entra, "Entra", "t", "https://sso.example.test/t/v2.0", "cid", "secret", "openid", null, true);
        var configuration = new OpenIdConnectConfiguration { TokenEndpoint = $"http://127.0.0.1:{loop.Port}/token" };

        await Assert.ThrowsAsync<OidcUnavailableException>(async () => await oidc.ClientTokenAsync(provider, configuration, "openid", CancellationToken.None));
        Assert.That(loop.Lines, Is.Empty);
    }

    [Test]
    public async Task RedfishHandler_WhenCardIsLoopback_ShouldRefuseBeforeTheBasicPassword()
    {
        using var loop = new Loop();
        using var client = new HttpClient(RedfishTransport.CreateHandler());
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{loop.Port}/redfish/v1/Systems");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("root:bmc-password")));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await client.SendAsync(request));
        Assert.That(loop.Lines, Is.Empty);

        using var demo = new HttpClient(RedfishTransport.CreateHandler(allowsLocalAddresses: true));
        using var response = await demo.GetAsync($"http://127.0.0.1:{loop.Port}/redfish/v1");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "démo : fausses cartes sur la boucle locale");
    }

    [Test]
    public async Task ProxmoxHandler_WhenSavedDatacenterIsLoopback_ShouldRefuseAtEachConnection()
    {
        using var loop = new Loop();
        var settings = Substitute.For<IConnecteurSettings>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(5);
        var connection = new ProxmoxConnection
        {
            DatacenterId = "dc", DatacenterName = "pve.example.test", ApiUrl = $"https://127.0.0.1:{loop.Port}", TokenId = "w@pve!t", TokenSecret = "-",
            Kind = EndpointKind.Pve
        };
        var factory = new ProxmoxHttpHandlerFactory(settings, new EndpointUrlRules(false).ConnectGuard);
        using var client = new HttpClient(factory.Create(connection));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await client.GetAsync($"https://127.0.0.1:{loop.Port}/api2/json/version"));
        Assert.That(loop.Lines, Is.Empty);
    }
}
