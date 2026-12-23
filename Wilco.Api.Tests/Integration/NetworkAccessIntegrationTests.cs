using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Firewall and UniFi tunnels in the Network report, end to end against the fake services: pfSense (REST API), Stormshield (API),
///     strongSwan over played SSH (Wilco key, sudo -n, host key retained), UniFi controller. Secret encrypted, never returned; read-only.
/// </summary>
[TestFixture]
public sealed class NetworkAccessIntegrationTests
{
    private const string ServicesUrl = "http://fake-services.test";

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private readonly FakeNetworkOptions _Options = new();

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:DemoNetwork:FirewallShellUrl"] = ServicesUrl + "/strongswan" })
        {
            FakeServices = () => _Services.GetTestServer()
        };
        await _Factory.InitializeFakePveAsync(o => o with { GatewayVm = true });
        _Client = _Factory.CreateClient();
        await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        using var key = await _Client.PostAsync("/api/node-ssh/key", null);
        Assert.That(key.IsSuccessStatusCode, Is.True, await key.Content.ReadAsStringAsync());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task PfSense_WhenSavedAndRead_ShouldShowItsTunnelsWithoutEverReturningTheKey()
    {
        var saved = await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls", new NetworkFirewallRequest
        {
            Name = "pfsense-test", GatewayIp = "10.0.100.1", Kind = FirewallKind.PfSense, Mode = FirewallAccessMode.Api, Address = ServicesUrl + "/pfsense",
            Secret = _Options.PfSenseKey
        });
        var read = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/firewalls/{saved.Id}/read", null);
        using var raw = await _Client.GetAsync("/api/network");
        var body = await raw.Content.ReadAsStringAsync();
        var report = (await raw.Content.ReadFromJsonAsync<ApiResponse<NetworkReportDto>>(ApiFactory.Json))!.Data!;
        using var moved = await _Client.PutAsJsonAsync($"/api/network/firewalls/{saved.Id}",
            new NetworkFirewallRequest { Name = "pfsense-test", GatewayIp = "10.0.100.1", Kind = FirewallKind.PfSense, Address = "https://ailleurs.example" });
        using var twice = await _Client.PostAsJsonAsync("/api/network/firewalls", new NetworkFirewallRequest
        {
            Name = "autre", GatewayIp = "10.0.100.1", Kind = FirewallKind.PfSense, Address = ServicesUrl + "/pfsense", Secret = "x"
        });
        using var deleted = await _Client.DeleteAsync($"/api/network/firewalls/{saved.Id}");

        var status = report.Firewalls.Single(f => f.Access.Id == saved.Id);
        Assert.Multiple(() =>
        {
            Assert.That(saved.HasSecret, Is.True);
            Assert.That(read is { Success: true }, Is.True, read.Message);
            Assert.That(read.Message, Does.Contain("Tunnels : 3, établis : 2"));
            Assert.That(body, Does.Not.Contain(_Options.PfSenseKey), "la clé ne sort jamais de l'API");
            Assert.That(status is { Tunnels: 3, TunnelsUp: 2, Method: "API REST pfSense", Error: null }, Is.True);
            Assert.That(report.Gateways.Single(g => g.Ip == "10.0.100.1").FirewallId, Is.EqualTo(saved.Id));
            Assert.That(report.ObservedTunnels.Any(t => t.Name == "Bureau Nantes" && t.State == TunnelState.Up), Is.True);
            Assert.That(moved.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nouvelle adresse sans la clé");
            Assert.That(twice.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une passerelle, un pare-feu");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task PfSense_WhenTheKeyIsRefused_ShouldSayItWithoutFailing()
    {
        var saved = await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls", new NetworkFirewallRequest
        {
            Name = "pfsense-mauvaise-cle", GatewayIp = "10.9.0.1", Kind = FirewallKind.PfSense, Address = ServicesUrl + "/pfsense", Secret = "mauvaise-cle"
        });
        var read = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/firewalls/{saved.Id}/read", null);
        await _Client.DeleteAsync($"/api/network/firewalls/{saved.Id}");

        Assert.That(read is { Success: false } && read.Message.Contains("401", StringComparison.Ordinal), Is.True, read.Message);
    }

    [Test]
    public async Task Stormshield_ShouldLogInWithTheReadOnlyAccountAndReadPoliciesAndSas()
    {
        var saved = await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls", new NetworkFirewallRequest
        {
            Name = "sns-test", GatewayIp = "172.24.0.1", Kind = FirewallKind.Stormshield, Address = ServicesUrl + "/stormshield", Username = _Options.StormshieldUser,
            Secret = _Options.StormshieldPassword
        });
        var read = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/firewalls/{saved.Id}/read", null);
        var wrong = await SendAsync<NetworkFirewallDto>(HttpMethod.Put, $"/api/network/firewalls/{saved.Id}", new NetworkFirewallRequest
        {
            Name = "sns-test", GatewayIp = "172.24.0.1", Kind = FirewallKind.Stormshield, Address = ServicesUrl + "/stormshield", Username = _Options.StormshieldUser,
            Secret = "faux"
        });
        var refused = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/firewalls/{wrong.Id}/read", null);
        await _Client.DeleteAsync($"/api/network/firewalls/{saved.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(read is { Success: true }, Is.True, read.Message);
            Assert.That(read.Message, Does.Contain("Tunnels : 2, établis : 1"));
            Assert.That(refused is { Success: false } && refused.Message.Contains("AUTH_FAILED", StringComparison.Ordinal), Is.True, refused.Message);
        });
    }

    [Test]
    public async Task StrongSwan_ShouldBeReadOverSshWithSudoAndPinTheHostKey()
    {
        var saved = await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls", new NetworkFirewallRequest
        {
            Name = "fw-metz", GatewayIp = "172.23.0.1", Kind = FirewallKind.StrongSwan, Mode = FirewallAccessMode.Ssh, Address = "fw-metz.demo.local", Username = "wilco"
        });
        var read = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/firewalls/{saved.Id}/read", null);
        var legacy = await SendAsync<NetworkFirewallDto>(HttpMethod.Put, $"/api/network/firewalls/{saved.Id}", new NetworkFirewallRequest
        {
            Name = "fw-metz", GatewayIp = "172.23.0.1", Kind = FirewallKind.StrongSwan, Mode = FirewallAccessMode.Ssh, Address = "fw-legacy.demo.local", Username = "root"
        });
        var statusAll = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/firewalls/{saved.Id}/read", null);
        var report = await SendAsync<NetworkReportDto>(HttpMethod.Get, "/api/network", null);
        await _Client.DeleteAsync($"/api/network/firewalls/{saved.Id}");

        var status = report.Firewalls.Single(f => f.Access.Id == saved.Id);
        Assert.Multiple(() =>
        {
            Assert.That(read is { Success: true }, Is.True, read.Message);
            Assert.That(read.Message, Does.Contain("Tunnels : 3, établis : 1"), "client-acme établi, metz-paris en négociation, metz-lyon configuré");
            Assert.That(legacy.HostKey, Is.Null, "autre hôte : clé d'hôte à retenir de nouveau");
            Assert.That(statusAll is { Success: true }, Is.True, statusAll.Message);
            Assert.That(status.Method, Is.EqualTo("ipsec statusall (SSH)"));
            Assert.That(status.Access.HostKey, Is.EqualTo(FakeNetworkAppliances.StrongSwanHostKey));
        });
    }

    [Test]
    public async Task ReadAsync_WhenTheSshSessionBreaksDuringACommand_ShouldReturnTheErrorInsteadOfThrowing()
    {
        // Connection cut in the middle of a command (SSH.NET: SshConnectionException, IOException): the reading says so, the reading of the other
        // firewalls continues.
        using var reader = ActivatorUtilities.CreateInstance<FirewallTunnelService>(_Factory.Services, new BrokenShell());
        var target = new FirewallTarget("fw-coupe", "fw-coupe", "10.99.0.1", FirewallKind.StrongSwan, FirewallAccessMode.Ssh, "fw-coupe.example.com", null,
            "wilco", null, false, "SHA256:coupure");

        var reading = await reader.ReadAsync(target, CancellationToken.None);
        var links = await reader.ReadConnectionsAsync(target, 10, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reading.Error, Does.Contain("connexion coupée"));
            Assert.That(links.Problem, Does.Contain("connexion coupée"));
        });
    }

    [Test]
    public async Task Unifi_ShouldGiveDevicesPortsAndTheGatewayOfTheReport()
    {
        var saved = await SendAsync<NetworkUnifiControllerDto>(HttpMethod.Post, "/api/network/unifi", new NetworkUnifiRequest
        {
            Name = "UniFi test", Url = ServicesUrl + "/unifi", Site = "default", ApiKey = _Options.UnifiKey
        });
        var read = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/unifi/{saved.Id}/read", null);
        using var raw = await _Client.GetAsync("/api/network?refresh=true");
        var body = await raw.Content.ReadAsStringAsync();
        var report = (await raw.Content.ReadFromJsonAsync<ApiResponse<NetworkReportDto>>(ApiFactory.Json))!.Data!;
        var badSite = await SendAsync<NetworkUnifiControllerDto>(HttpMethod.Put, $"/api/network/unifi/{saved.Id}",
            new NetworkUnifiRequest { Name = "UniFi test", Url = ServicesUrl + "/unifi", Site = "absent" });
        var noSite = await SendAsync<NetworkAccessTestDto>(HttpMethod.Post, $"/api/network/unifi/{badSite.Id}/read", null);
        using var deleted = await _Client.DeleteAsync($"/api/network/unifi/{saved.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(read is { Success: true }, Is.True, read.Message);
            Assert.That(read.Message, Does.Contain("Équipements : 4, clients : 6"));
            Assert.That(body, Does.Not.Contain(_Options.UnifiKey));
            Assert.That(report.Gateways.Single(g => g.Ip == "10.0.100.1").Unifi, Is.EqualTo("UDM Pro · UniFi 4.1.13"));
            Assert.That(report.Hosts.Where(h => h.Kind == NetworkHostKind.Node).Select(h => h.UnifiPort), Has.Some.StartsWith("usw-paris-baie · port "));
            Assert.That(report.UnifiDevices.Single(d => d.Device.Name == "ap-paris-bureau").Device.Online, Is.False);
            Assert.That(report.UnifiControllers.Single().Unread, Is.Empty, "API classique lue avec la même clé");
            Assert.That(noSite is { Success: false } && noSite.Message.Contains("absent", StringComparison.Ordinal), Is.True, noSite.Message);
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task FirewallLinks_WhenRead_ShouldKeepConnectionsTouchingVmsAndAskForTheMissingRight()
    {
        NetworkFirewallRequest Firewall(string name, string gateway, FirewallKind kind, FirewallAccessMode mode, string address, string? user, string? secret) =>
            new() { Name = name, GatewayIp = gateway, Kind = kind, Mode = mode, Address = address, Username = user, Secret = secret };
        var saved = new List<NetworkFirewallDto>
        {
            await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls",
                Firewall("liens-pfsense", "10.71.0.1", FirewallKind.PfSense, FirewallAccessMode.Api, ServicesUrl + "/pfsense", null, _Options.PfSenseKey)),
            await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls",
                Firewall("liens-sns", "172.28.0.1", FirewallKind.Stormshield, FirewallAccessMode.Api, ServicesUrl + "/stormshield", _Options.StormshieldUser,
                    _Options.StormshieldPassword)),
            await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls",
                Firewall("liens-shorewall", "10.73.0.1", FirewallKind.StrongSwan, FirewallAccessMode.Ssh, "fw-liens.example.com", "wilco", null)),
            await SendAsync<NetworkFirewallDto>(HttpMethod.Post, "/api/network/firewalls",
                Firewall("liens-root", "10.74.0.1", FirewallKind.StrongSwan, FirewallAccessMode.Ssh, "fw-root.example.com", "root", null))
        };

        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        var reader = _Factory.Services.GetRequiredService<IFirewallLinkReader>();
        await reader.RefreshAsync(CancellationToken.None);
        var states = reader.Latest.ToDictionary(s => s.Name);
        foreach (var firewall in saved)
            await _Client.DeleteAsync($"/api/network/firewalls/{firewall.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(states["liens-pfsense"] is { Problem: null, NeedsRight: false, Count: > 0 }, Is.True, states["liens-pfsense"].Problem);
            Assert.That(states["liens-sns"] is { Problem: null, Count: > 0 }, Is.True, states["liens-sns"].Problem);
            Assert.That(states["liens-shorewall"].NeedsRight, Is.True, "conntrack refusé, sudo sans mot de passe absent : à autoriser");
            Assert.That(states["liens-root"] is { Problem: null, Count: > 0 }, Is.True, states["liens-root"].Problem);
        });
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body, options: ApiFactory.Json) };
        using var response = await _Client.SendAsync(request);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(result?.Success, Is.True, $"{method} {url} : {result?.Error?.Message}");
        return result!.Data!;
    }

    /// <summary>Reachable firewall whose connection drops on the very first command.</summary>
    private sealed class BrokenShell : IFirewallShell
    {
        public Task<IFirewallSession> ConnectAsync(FirewallShellTarget target, TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult<IFirewallSession>(new Session());

        private sealed class Session : IFirewallSession
        {
            public string HostKey => "SHA256:coupure";

            public Task<(int Exit, string Output)> RunAsync(string command, CancellationToken ct) => throw new IOException("connexion coupée");

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
