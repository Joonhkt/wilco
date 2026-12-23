using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Hops of the Network report end to end against the fake Proxmox and the fake PBS (SSH key played by them, Wilco:SimulatedNodeShell):
///     "route" run through the key on the reached nodes after the background reading, to the PBS (same network: one hop), attached to the hosts
///     and summarized for the diagram; unreached node, script too old shown as a clean "not read", without modifying anything on the node.
/// </summary>
[TestFixture]
public sealed class NetworkRoutesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Routes_WhenNodesAreJoined_ShouldBeReadThroughTheKeyAfterTheBackgroundReadAndShownOnHostsAndSchema()
    {
        var dc = await SetUpAsync();
        await JoinAsync(dc.Id, "pve-node-01", "pve-node-02");

        await RefreshAsync();
        var report = await ReportAsync();

        var first = report.Hosts.Single(h => h.Name == "pve-node-01").Routes!;
        var second = report.Hosts.Single(h => h.Name == "pve-node-02").Routes!;
        var summary = report.Routes.Single(r => r.FromId == dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(first.Error, Is.Null);
            Assert.That(first.Tool, Is.EqualTo("traceroute"));
            Assert.That(second.Tool, Is.EqualTo("tracepath"), "outil propre à chaque nœud");
            Assert.That(first.DefaultGateway, Is.EqualTo("10.0.100.1"));
            Assert.That(first.Traces.Single(), Has.Property(nameof(NetworkTraceDto.Target)).EqualTo("10.0.100.20")
                .And.Property(nameof(NetworkTraceDto.TargetKind)).EqualTo(NetworkRouteTargetKind.Pbs)
                .And.Property(nameof(NetworkTraceDto.TargetName)).EqualTo("pbs-routes")
                .And.Property(nameof(NetworkTraceDto.HopCount)).EqualTo(1)
                .And.Property(nameof(NetworkTraceDto.Via)).Null, "même réseau : direct");
            Assert.That(report.Hosts.Single(h => h.Name == "pve-node-03").Routes!.Error,
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_NotJoined, "pve-node-03")), "jamais de premier contact");
            Assert.That(report.Hosts.Single(h => h.Kind == NetworkHostKind.Pbs).Routes, Is.Null);
            Assert.That(summary is { HopCount: 1, Nodes: 2, ReachedBy: 2, Target.Kind: NetworkRouteTargetKind.Pbs }, Is.True);
            Assert.That(report.RoutesReadAt, Is.Not.Null);
        });
    }

    [TestCase(2)]
    [TestCase(1)]
    public async Task Routes_WhenTheScriptIsTooOld_ShouldBeUnreadWithItsReasonAndNeverUpdateTheScriptSilently(int version)
    {
        var dc = await SetUpAsync(o => o with { SshScriptVersion = version });
        await JoinAsync(dc.Id, "pve-node-01");

        await RefreshAsync();
        var report = await ReportAsync();

        var message = version >= NodeSshRules.SelfUpdateSince ? Messages.NodeSsh_ScriptOutdated : Messages.NodeSsh_ScriptTooOld;
        Assert.Multiple(() =>
        {
            Assert.That(report.Hosts.Single(h => h.Name == "pve-node-01").Routes!.Error,
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, message, "pve-node-01", version, NodeSshRules.MinVersion(NodeSshCommand.Route))));
            Assert.That(_Factory.FakePveState.Shell("pve-node-01").Version, Is.EqualTo(version), "une lecture ne remplace jamais le script");
            Assert.That(report.Routes, Is.Empty);
        });
    }

    // ------------------------------------------------------------------------------------------------

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(variant, variant);
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var pbs = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("pbs-routes"));
        Assert.That(pbs.IsSuccessStatusCode, Is.True, await pbs.Content.ReadAsStringAsync());
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return dc;
    }

    private async Task JoinAsync(string dcId, params string[] nodes)
    {
        foreach (var node in nodes)
        {
            var response = await _Client.PostAsync($"/api/node-ssh/test/{dcId}/{node}", null);
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json);
            Assert.That(body!.Data!.Success, Is.True, body.Data.Message);
        }
    }

    /// <summary>Background reading of the report (as at startup or at the interval), hops included.</summary>
    private Task RefreshAsync() => _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);

    private async Task<NetworkReportDto> ReportAsync()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<NetworkReportDto>>("/api/network", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
