using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Entered addresses (test and save of a datacenter, a PBS, a management card, a directory, a UniFi controller):
///     loopback in all its forms, link-local, unspecified and metadata refused before any connection; private network allowed;
///     demo (fake Proxmox on the loopback) allowed.
/// </summary>
[TestFixture]
public sealed class InputAddressGuardIntegrationTests
{
    private static string Refused => global::Entities.Resources.Messages.Validation_Webhook_Forbidden;

    private static readonly Dictionary<string, IPAddress> _Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["loop.example.test"] = IPAddress.Loopback, ["meta.example.test"] = IPAddress.Parse("169.254.169.254")
    };

    private static readonly string[] _ForbiddenUrls =
    [
        "https://127.0.0.1:19998", "https://localhost:19998", "https://2130706433:19998", "https://0x7f000001:19998", "https://127.1:19998",
        "https://[::ffff:127.0.0.1]:19998", "https://[::1]:19998", "https://169.254.169.254", "https://0.0.0.0:8006", "https://metadata.google.internal",
        "https://loop.example.test:8006", "https://meta.example.test:8006"
    ];

    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Guarded = null!;
    private HttpClient _Client = null!;
    private HttpClient _Demo = null!;

    /// <summary>Test resolver: two names to the loopback and the metadata, any other name to a private address.</summary>
    private static Task<IPAddress[]> Resolve(string host, CancellationToken ct) =>
        Task.FromResult(_Names.TryGetValue(host, out var ip) ? new[] { ip } : [IPAddress.Parse("10.0.0.5")]);

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        // Outside the demo: the address guard is active (the http URLs of the fake Proxmox remain readable by the tests).
        _Guarded = _Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new EndpointUrlRules(true, Resolve, allowsLocalAddresses: false))));
        _Client = _Guarded.CreateClient();
        _Demo = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        _Demo.Dispose();
        await _Guarded.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    private static async Task<(HttpStatusCode Status, string? Message)> ReadAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var body = string.IsNullOrEmpty(raw) ? null : System.Text.Json.JsonSerializer.Deserialize<ApiResponse<object>>(raw, ApiFactory.Json);
        return (response.StatusCode, body?.Error?.Message);
    }

    [TestCaseSource(nameof(_ForbiddenUrls))]
    public async Task TestConnection_WhenTheAddressIsLocalOrMetadata_ShouldRefuseBeforeAnyConnection(string url)
    {
        var sent = _Factory.Network.Requests;

        var pve = await ReadAsync(await _Client.PostAsJsonAsync("/api/datacenters/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakeDatacenter("Garde") with { ApiUrl = url } }));
        var pbs = await ReadAsync(await _Client.PostAsJsonAsync("/api/pbs/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakePbsServer("Garde PBS") with { ApiUrl = url.Replace(":8006", ":8007", StringComparison.Ordinal) } }));
        var fallback = await ReadAsync(await _Client.PostAsJsonAsync("/api/datacenters/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakeDatacenter("Garde") with { FallbackUrls = [url] } }));

        Assert.Multiple(() =>
        {
            Assert.That(new[] { pve.Status, pbs.Status, fallback.Status }, Is.All.EqualTo(HttpStatusCode.BadRequest), $"{pve.Message} | {pbs.Message} | {fallback.Message}");
            Assert.That(_Factory.Network.Requests - sent, Is.Zero, "aucune connexion avant le refus");
        });
    }

    [Test]
    public async Task TestConnection_WhenTheAddressIsLoopbackOrAName_ShouldSayAddressRefused()
    {
        var literal = await ReadAsync(await _Client.PostAsJsonAsync("/api/datacenters/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakeDatacenter("Garde") with { ApiUrl = "https://127.0.0.1:19998" } }));
        var resolved = await ReadAsync(await _Client.PostAsJsonAsync("/api/pbs/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakePbsServer("Garde PBS") with { ApiUrl = "https://loop.example.test:8007" } }));

        Assert.Multiple(() =>
        {
            Assert.That(literal.Message, Is.EqualTo(Refused));
            Assert.That(resolved.Message, Is.EqualTo(Refused));
        });
    }

    [Test]
    public async Task Save_WhenTheDatacenterAddressResolvesToLoopback_ShouldRefuseBeforeAnyConnection()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var sent = _Factory.Network.Requests;

        var created = await ReadAsync(await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Garde boucle") with { ApiUrl = "https://loop.example.test:8006" }));
        var updated = await ReadAsync(await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}",
            ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Test) with { ApiUrl = "https://169.254.169.254:8006" }));

        Assert.Multiple(() =>
        {
            Assert.That(created, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
            Assert.That(updated, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
            Assert.That(_Factory.Network.Requests - sent, Is.Zero);
        });
    }

    [Test]
    public async Task TestConnection_WhenTheAddressIsPrivate_ShouldConnect()
    {
        var sent = _Factory.Network.Requests;

        var result = await ReadAsync(await _Client.PostAsJsonAsync("/api/datacenters/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakeDatacenter("Privé") with { ApiUrl = "https://10.0.0.7:8006" } }));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(HttpStatusCode.OK), result.Message);
            Assert.That(_Factory.Network.Requests - sent, Is.Positive, "le réseau privé reste joignable");
        });
    }

    [Test]
    public async Task TestConnection_WhenTheEditionIsTheDemo_ShouldAllowTheLoopback()
    {
        var sent = _Factory.Network.Requests;

        var result = await ReadAsync(await _Demo.PostAsJsonAsync("/api/datacenters/test",
            new ConnectionTestRequest { Settings = ApiFactory.FakeDatacenter("Démo") with { ApiUrl = "http://127.0.0.1:8006" } }));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(HttpStatusCode.OK), result.Message);
            Assert.That(_Factory.Network.Requests - sent, Is.Positive, "démo : le faux Proxmox sur la boucle locale");
        });
    }

    [TestCase(ManagementCardKind.Redfish, "https://127.0.0.1:19998")]
    [TestCase(ManagementCardKind.Redfish, "https://169.254.169.254")]
    [TestCase(ManagementCardKind.Redfish, "https://0.0.0.0")]
    [TestCase(ManagementCardKind.Redfish, "https://loop.example.test")]
    [TestCase(ManagementCardKind.Ipmi, "127.0.0.1:623")]
    [TestCase(ManagementCardKind.Ipmi, "0.0.0.0:623")]
    [TestCase(ManagementCardKind.Ipmi, "meta.example.test:623")]
    public async Task ManagementCard_WhenTheAddressIsLocalOrMetadata_ShouldRefuseTestAndSave(ManagementCardKind kind, string address)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var card = new ManagementCardRequest { Kind = kind, Address = address, Username = "root", Password = "secret-de-carte" };

        var tested = await ReadAsync(await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve-node-01/hardware/card/test", card, ApiFactory.Json));
        var saved = await ReadAsync(await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/pve-node-01/hardware/card", card, ApiFactory.Json));

        Assert.Multiple(() =>
        {
            Assert.That(tested, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
            Assert.That(saved, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
        });
    }

    /// <summary>Same rule as the card of a node: the typed password never goes to a link-local address or a metadata service.</summary>
    [TestCase("169.254.10.1")]
    [TestCase("169.254.169.254")]
    [TestCase("https://meta.example.test")]
    public async Task PbsManagementCard_WhenTheAddressIsLinkLocalOrMetadata_ShouldRefuse(string address)
    {
        var pbs = await _Client.PostDataAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer("PBS carte " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test));

        var saved = await ReadAsync(await _Client.PutAsJsonAsync($"/api/pbs/{pbs.Id}/mute/card",
            new ManagementCardRequest { Kind = ManagementCardKind.Redfish, Address = address, Username = "root", Password = "secret-de-carte" }, ApiFactory.Json));

        Assert.That(saved, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
    }

    [TestCase("ldap://127.0.0.1:389")]
    [TestCase("ldaps://0.0.0.0:636")]
    [TestCase("ldaps://169.254.169.254:636")]
    [TestCase("ldap://loop.example.test:389")]
    public async Task DirectoryTest_WhenTheServerIsLocalOrMetadata_ShouldRefuse(string server)
    {
        var result = await ReadAsync(await _Client.PostAsJsonAsync("/api/signin-methods/directory/test", new DirectorySettingsRequest
        {
            Server = server, BindUser = "cn=svc,dc=example,dc=local", Password = "Lecture-1", BaseDn = "dc=example,dc=local",
            LoginWith = DirectoryLoginField.Username
        }));

        Assert.That(result, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
    }

    [Test]
    public async Task UnifiSave_WhenTheNameResolvesToLoopback_ShouldRefuse()
    {
        var result = await ReadAsync(await _Client.PostAsJsonAsync("/api/network/unifi", new NetworkUnifiRequest
        {
            Name = "UniFi boucle", Url = "https://loop.example.test:8443", Site = "default", ApiKey = "cle-unifi"
        }));

        Assert.That(result, Is.EqualTo((HttpStatusCode.BadRequest, (string?)Refused)));
    }
}
