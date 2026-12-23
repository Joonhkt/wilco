using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Reverse proxy and public address, outside the demo: an entered name that resolves to the loopback is refused before any connection
///     (saving a HAProxy, SSH reading, port trial, "Test" of the public address); a local listener proves that no
///     connection arrives. Each field that is too long states its own limit.
/// </summary>
[TestFixture]
public sealed class ReverseProxyAddressGuardIntegrationTests
{
    private const string LoopName = "loop.example.test";

    private static string Refused => global::Entities.Resources.Messages.Validation_Webhook_Forbidden;

    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Guarded = null!;
    private HttpClient _Client = null!;
    private TcpListener _Listener = null!;

    private int Port => ((IPEndPoint)_Listener.LocalEndpoint).Port;

    /// <summary>Test resolver: the loopback name to 127.0.0.1, any other name to a private address.</summary>
    private static Task<IPAddress[]> Resolve(string host, CancellationToken ct) =>
        Task.FromResult(string.Equals(host, LoopName, StringComparison.OrdinalIgnoreCase) ? new[] { IPAddress.Loopback } : [IPAddress.Parse("10.0.0.5")]);

    private static EndpointUrlRules Guard => new(true, Resolve, allowsLocalAddresses: false);

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Listener = new TcpListener(IPAddress.Loopback, 0);
        _Listener.Start();
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Guarded = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(Guard)));
        _Client = _Guarded.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Listener.Dispose();
        _Client.Dispose();
        await _Guarded.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    private static async Task<(HttpStatusCode Status, string? Message)> ReadAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var body = string.IsNullOrEmpty(raw) ? null : System.Text.Json.JsonSerializer.Deserialize<ApiResponse<object>>(raw, ApiFactory.Json);
        return (response.StatusCode, body?.Error?.Message);
    }

    private static ReverseProxyRequest HaProxy(string address, int port) => new()
    {
        Name = "HAProxy garde", Kind = ReverseProxyKind.HaProxy, Address = address, Port = port, Username = "wilco-ro", ConfigPath = "/etc/haproxy/haproxy.cfg"
    };

    [Test]
    public async Task Save_WhenTheHaProxyHostNameResolvesToLoopback_ShouldRefuseIt()
    {
        var saved = await ReadAsync(await _Client.PostAsJsonAsync("/api/reverse-proxies", HaProxy(LoopName, Port), ApiFactory.Json));

        Assert.Multiple(() =>
        {
            Assert.That(saved.Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(saved.Message, Is.EqualTo(Refused));
            Assert.That(_Listener.Pending(), Is.False, "aucune connexion vers la boucle locale");
        });
    }

    [Test]
    public async Task SshShell_WhenTheHostNameResolvesToLoopback_ShouldNeverConnect()
    {
        using var rsa = RSA.Create(2048);
        var shell = new SshReverseProxyShell(Guard);
        var target = new ReverseProxyShellTarget("HAProxy garde", LoopName, Port, "wilco-ro", rsa.ExportRSAPrivateKeyPem(), null);

        await Assert.ThrowsAsync<NodeShellUnreachableException>(() => shell.ReadFileAsync(target, "/etc/haproxy/haproxy.cfg", TimeSpan.FromSeconds(2), CancellationToken.None));
        var open = await shell.OpenPortsAsync(LoopName, [Port], TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(open, Is.Empty, "port de la boucle locale jamais essayé");
            Assert.That(_Listener.Pending(), Is.False, "aucune connexion SSH ni essai de port vers la boucle locale");
        });
    }

    [Test]
    public async Task SshShell_WhenTheAddressIsAllowed_ShouldProbeTheResolvedAddress()
    {
        // Control: in the demo (loopback allowed), the same trial reaches the listener; so the "no connection" above is not vacuous.
        var shell = new SshReverseProxyShell(new EndpointUrlRules(true, Resolve, allowsLocalAddresses: true));

        var open = await shell.OpenPortsAsync(LoopName, [Port], TimeSpan.FromSeconds(2), CancellationToken.None);
        using var accepted = await _Listener.AcceptTcpClientAsync();

        Assert.That(open, Is.EqualTo(new[] { Port }));
    }

    [Test]
    public async Task PublicAddressTest_WhenTheNameResolvesToLoopback_ShouldRefuseWithOneMessageWhateverThePort()
    {
        var listening = await ReadAsync(await _Client.PostAsJsonAsync("/api/public-address/test",
            new PublicAddressRequest { Url = $"https://{LoopName}:{Port}" }, ApiFactory.Json));
        var closed = await ReadAsync(await _Client.PostAsJsonAsync("/api/public-address/test",
            new PublicAddressRequest { Url = $"https://{LoopName}:9" }, ApiFactory.Json));

        Assert.Multiple(() =>
        {
            Assert.That(listening.Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(listening.Message, Is.EqualTo(Refused));
            Assert.That(closed, Is.EqualTo(listening), "même réponse, port ouvert ou fermé");
            Assert.That(_Listener.Pending(), Is.False, "aucune connexion vers la boucle locale");
        });
    }

    [TestCase(70, 0, 64)]
    [TestCase(0, 70, 64)]
    public async Task Save_WhenTheNameOrNoteIsTooLong_ShouldGiveThatFieldsOwnLimit(int nameLength, int noteLength, int limit)
    {
        var request = HaProxy("10.0.0.9", 22) with
        {
            Name = nameLength > 0 ? new string('n', nameLength) : "HAProxy garde", Note = noteLength > 0 ? new string('o', noteLength) : null
        };

        var saved = await ReadAsync(await _Client.PostAsJsonAsync("/api/reverse-proxies", request, ApiFactory.Json));

        Assert.That(saved.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Validation_Network_TooLong, limit)));
    }
}
