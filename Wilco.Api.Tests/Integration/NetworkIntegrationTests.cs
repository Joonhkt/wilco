using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Network report against the fake Proxmox (node gateway = VM 199, PVE firewall, "dmz" VNet) and the fake PBS (network, remote):
///     readings kept then read again on demand; devices, tunnels and VLANs entered by hand, validated and audited.
/// </summary>
[TestFixture]
public sealed class NetworkIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Dc = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { GatewayVm = true, PbsServer = "fake-pbs.test" });
        _Client = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var pbs = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("pbs-paris"));
        Assert.That(pbs.IsSuccessStatusCode, Is.True, await pbs.Content.ReadAsStringAsync());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GetReport_ShouldDescribeHostsGatewaysVlansAndOpenPorts()
    {
        var report = await GetReportAsync(refresh: true);

        var nodes = report.Hosts.Where(h => h.Kind == NetworkHostKind.Node).ToList();
        var pbs = report.Hosts.Single(h => h.Kind == NetworkHostKind.Pbs);
        var gateway = report.Gateways.Single(g => g.Ip == "10.0.100.1");
        var dmz = report.Vlans.Single(v => v.Tag == 20);
        Assert.Multiple(() =>
        {
            Assert.That(nodes, Has.Count.EqualTo(3));
            Assert.That(nodes.Select(n => n.Network), Is.All.EqualTo("10.0.100.0/24"));
            Assert.That(nodes.Select(n => n.Interface), Is.All.EqualTo("vmbr0"));
            Assert.That(nodes.Select(n => n.GatewayKind), Is.All.EqualTo(NetworkGatewayKind.Vm));
            Assert.That(pbs is { Name: "pbs-paris", Ip: "10.0.100.20", Interface: "eno1", Cores: 16 }, Is.True);
            Assert.That(pbs.DatacenterId, Is.EqualTo(_Dc.Id), "même réseau que les nœuds");
            Assert.That(gateway is { Kind: NetworkGatewayKind.Vm, VmId: FakePveState.GatewayVmId, Name: "test-pfsense" }, Is.True);
            Assert.That(report.Attention.Any(a => a.VmId == FakePveState.GatewayVmId), Is.True);
            Assert.That(dmz is { Name: "dmz", NameSource: "sdn", Network: "10.0.120.0/24", NetworkGuessed: false, Gateway: "10.0.120.1" }, Is.True, "sous-réseau SDN");
            Assert.That(dmz.Bridges, Is.EqualTo(new[] { "vmbr0" }));
            Assert.That(dmz.Firewall, Does.Contain("80, 443 entrants"));
            Assert.That(dmz.Guests, Is.Not.Empty);
            Assert.That(report.Flows.Any(f => f.Port == "8007/tcp" && f.To.StartsWith("pbs-paris", StringComparison.Ordinal)), Is.True, "stockage PBS");
            Assert.That(report.Flows.Any(f => f.Origin.Contains("offsite", StringComparison.Ordinal)), Is.True, "remote du PBS");
            Assert.That(report.Flows.Single(f => f.Origin.Contains("ssh-admin", StringComparison.Ordinal)).ToCheck, Is.True, "SSH ouvert à toutes les sources");
            Assert.That(report.Flows.Any(f => f.Purpose == "Corosync (cluster)"), Is.True);
            Assert.That(report.Security.GuestsWithFirewall, Is.GreaterThan(0).And.LessThan(report.Security.Guests));
        });
    }

    [Test]
    public async Task GetReport_ShouldKeepItsReadsUntilARefreshIsAsked()
    {
        await GetReportAsync(refresh: true);
        var requests = _Factory.Network.Requests;

        await GetReportAsync(refresh: false);
        var kept = _Factory.Network.Requests;
        await GetReportAsync(refresh: true);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.EqualTo(requests), "lectures gardées : Proxmox n'est pas relu");
            Assert.That(_Factory.Network.Requests, Is.GreaterThan(kept), "« Relire » relit tout");
        });
    }

    [Test]
    public async Task Devices_ShouldBeAddedRenamedRefusedTwiceAndDeleted()
    {
        var added = await SendAsync<NetworkDeviceDto>(HttpMethod.Post, "/api/network/devices",
            new NetworkDeviceRequest { Name = "fw-test", Ip = "10.0.100.254", Role = NetworkDeviceRole.Firewall, Description = "FortiGate 60F" });
        var updated = await SendAsync<NetworkDeviceDto>(HttpMethod.Put, $"/api/network/devices/{added.Id}",
            new NetworkDeviceRequest { Name = "fw-paris", Ip = "10.0.100.254", Role = NetworkDeviceRole.Firewall });
        using var duplicate = await _Client.PostAsJsonAsync("/api/network/devices", new NetworkDeviceRequest { Name = "autre", Ip = "10.0.100.254" });
        using var invalid = await _Client.PostAsJsonAsync("/api/network/devices", new NetworkDeviceRequest { Name = "x", Ip = "10.0.100" });
        var listed = (await GetReportAsync(refresh: false)).Devices;
        using var deleted = await _Client.DeleteAsync($"/api/network/devices/{added.Id}");
        using var again = await _Client.DeleteAsync($"/api/network/devices/{added.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(updated is { Name: "fw-paris", Ip: "10.0.100.254", Description: null }, Is.True);
            Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(listed.Single(d => d.Id == added.Id).Name, Is.EqualTo("fw-paris"));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task TunnelsAndVlans_ShouldBeSavedAndShownInTheReport()
    {
        var tunnel = await SendAsync<NetworkTunnelRecordDto>(HttpMethod.Post, "/api/network/tunnels", new NetworkTunnelRequest
        {
            Name = "Paris ⇄ Metz", EndpointA = "10.0.100.1", EndpointB = "10.40.8.254", NetworksA = "10.0.100.0/24", NetworksB = "10.40.8.0/24; 10.40.9.0/24"
        });
        using var invalid = await _Client.PostAsJsonAsync("/api/network/tunnels",
            new NetworkTunnelRequest { Name = "x", EndpointA = "a", EndpointB = "b", NetworksA = "10.0.100.0/24", NetworksB = "pas-un-réseau" });
        await SendAsync<NetworkVlanSettingDto>(HttpMethod.Put, $"/api/network/datacenters/{_Dc.Id}/vlans/20", new NetworkVlanRequest { Name = "front", Color = "#123abc" });
        using var badColor = await _Client.PutAsJsonAsync($"/api/network/datacenters/{_Dc.Id}/vlans/20", new NetworkVlanRequest { Color = "rouge" });

        var report = await GetReportAsync(refresh: false);
        await SendAsync<NetworkVlanSettingDto>(HttpMethod.Put, $"/api/network/datacenters/{_Dc.Id}/vlans/20", new NetworkVlanRequest());
        var reset = await GetReportAsync(refresh: false);
        using var deleted = await _Client.DeleteAsync($"/api/network/tunnels/{tunnel.Id}");

        var shown = report.Tunnels.Single(t => t.Record.Id == tunnel.Id);
        Assert.Multiple(() =>
        {
            Assert.That(tunnel.NetworksB, Is.EqualTo(new[] { "10.40.8.0/24", "10.40.9.0/24" }));
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(badColor.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(shown.DatacenterA, Is.EqualTo(_Dc.Id));
            Assert.That(shown.EndpointALabel, Is.EqualTo("test-pfsense (VM 199)"));
            Assert.That(report.Vlans.Single(v => v.Tag == 20) is { Name: "front", NameSource: "manual", Color: "#123ABC", CustomColor: true }, Is.True);
            Assert.That(reset.Vlans.Single(v => v.Tag == 20) is { Name: "dmz", CustomColor: false }, Is.True, "vides : nom et couleur d'office");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    private async Task<NetworkReportDto> GetReportAsync(bool refresh)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<NetworkReportDto>>($"/api/network?refresh={refresh}", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object request)
    {
        using var message = new HttpRequestMessage(method, url) { Content = JsonContent.Create(request, options: ApiFactory.Json) };
        using var response = await _Client.SendAsync(message);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
