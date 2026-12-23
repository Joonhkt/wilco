using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>Shutdown of a host through its management card (IPMI) when the three-node cluster already has one down: quorum would be lost.</summary>
[TestFixture]
public sealed class NodeHardwareQuorumIntegrationTests
{
    private const string IpmiPassword = "mot-de-passe-ipmi";
    private const string RedfishPassword = "mot-de-passe-idrac";
    private const string Catalog = "BIOS|2.21.0|http://depot.test/bios-2.21.0.exe; PERC|52.30.0|http://depot.test/perc-52.30.0.exe";

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, Redfish = new FakeRedfishOptions { User = "root", Password = RedfishPassword, TaskDuration = TimeSpan.FromMilliseconds(200) },
            Ipmi = new FakeIpmiOptions { Port = 0, BindAddress = "127.0.0.1", Password = IpmiPassword }
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string> { [MaterielSettings.FirmwareCatalog.Key] = Catalog, [MaterielSettings.ReadAttempts.Key] = "1" }
        };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    /// <summary>Test datacenter with three nodes, the first one down; the second, emptied of its VMs, is returned.</summary>
    private async Task<(DatacenterDto Datacenter, string Node)> OneNodeDownAsync()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var nodes = (await inventory.GetNodesAsync(await inventory.GetDatacenterAsync(dc.Id, CancellationToken.None), CancellationToken.None))
            .Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        Assert.That(nodes, Has.Count.EqualTo(3));
        // One node out of three already down: shutting down a second would cost the last one its quorum.
        _Factory.FakePveState.NodeCommand(nodes[0], "shutdown");
        _Factory.FakePveState.StopGuestsOn(nodes[1]);
        return (dc, nodes[1]);
    }

    [Test]
    public async Task UpdateFirmware_WhenTheRestartWouldBreakQuorum_ShouldRefuseBeforeAnyUpdate()
    {
        var (dc, node) = await OneNodeDownAsync();
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = RedfishPassword };
        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/firmware-update", new FirmwareUpdateRequest(), ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("quorum"));
            Assert.That(_Services.Services.GetRequiredService<FakeRedfishState>().Get(node).Actions, Is.Empty, "aucune mise à jour posée");
        });
    }

    [Test]
    public async Task PowerOff_WhenTheNodeLossWouldBreakQuorum_ShouldRefuseBeforeTouchingTheCard()
    {
        var (dc, node) = await OneNodeDownAsync();
        var address = $"127.0.0.1:{_Services.Services.GetRequiredService<FakeIpmiServer>().Port}";
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = address, Username = node, Password = IpmiPassword };
        Assert.That((await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json)).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/power-off", null);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("quorum"));
            Assert.That(_Services.Services.GetRequiredService<FakeIpmiState>().Get(node).Actions, Is.Empty, "la carte n'est pas touchée");
        });
    }
}
