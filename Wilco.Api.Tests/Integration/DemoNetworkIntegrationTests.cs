using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Wilco.Api.Tests.FakePve;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Network report of the demo end to end: Wilco:DemoNetwork settings of docker-compose.yml (demo profile) (firewall, UniFi, tunnels, Lille
///     device) saved at startup, fake services in live demo: tunnels established, Lille negotiating and named, everything is read.
/// </summary>
[TestFixture]
public sealed class DemoNetworkIntegrationTests
{
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        var live = DemoCompose.Environment(DemoCompose.Services).GetValueOrDefault("FAKEPVE_DEMO") == "1";
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1, Network = new FakeNetworkOptions { LiveDemo = live } },
            configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        var settings = DemoCompose.Environment(DemoCompose.Api)
            .Where(v => v.Key.StartsWith("Wilco__DemoNetwork__", StringComparison.Ordinal) || v.Key == "Wilco__SimulatedNodeShell")
            .ToDictionary(v => v.Key.Replace("__", ":", StringComparison.Ordinal), v => v.Value, StringComparer.Ordinal);
        _Factory = new ApiFactory(settings: settings) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakePveAsync(o => DemoCompose.Options(DemoCompose.Paris) with { TokenId = o.TokenId, TokenSecret = o.TokenSecret, TaskDuration = o.TaskDuration });
        _Client = _Factory.CreateClient();
        using var created = await _Client.PostAsJsonAsync("/api/datacenters",
            ApiFactory.FakeDatacenter(DemoCompose.DotEnv["DEMO_DC1_NAME"]) with { ApiUrl = DemoCompose.DotEnv["DEMO_DC1_URL"] }, ApiFactory.Json);
        Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Report_WhenTheDemoStarts_ShouldShowTunnelsUpAndLilleNegotiatingByName()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<NetworkReportDto>>("/api/network?refresh=true", ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        var report = body!.Data!;
        var tunnels = report.Tunnels.ToDictionary(t => t.Record.Name, StringComparer.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(report.Firewalls.Select(f => (f.Access.Name, f.Error)), Is.EquivalentTo(new[] { ("pfsense-lyon", (string?)null), ("fw-metz", null) }),
                "pare-feu lus (fw-metz par la clé SSH créée au démarrage)");
            Assert.That(report.UnifiControllers.Select(u => (u.Controller.Name, u.Error)), Is.EqualTo(new[] { ("UniFi Paris", (string?)null) }));
            Assert.That(tunnels.Keys, Is.EquivalentTo(new[] { "Paris ⇄ Lyon", "Paris ⇄ Metz", "Lyon ⇄ Lille" }));
            Assert.That(tunnels["Paris ⇄ Lyon"].Status, Is.EqualTo(NetworkTunnelStatus.Up), tunnels["Paris ⇄ Lyon"].StatusDetail);
            Assert.That(tunnels["Paris ⇄ Metz"].Status, Is.EqualTo(NetworkTunnelStatus.Up), tunnels["Paris ⇄ Metz"].StatusDetail);
            Assert.That(tunnels["Lyon ⇄ Lille"].Status, Is.EqualTo(NetworkTunnelStatus.Connecting), tunnels["Lyon ⇄ Lille"].StatusDetail);
            Assert.That(tunnels["Lyon ⇄ Lille"].EndpointBLabel, Is.EqualTo("Lille"), "le site distant par son nom, pas par son IP");
            Assert.That(report.Devices.Select(d => d.Name), Does.Contain("Lille"));
        });
    }
}
