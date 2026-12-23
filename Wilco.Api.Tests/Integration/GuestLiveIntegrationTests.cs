using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>VM page: instant counters per interface and per disk (status/current), IP card (public then agent), against the fake Proxmox.</summary>
[TestFixture]
public sealed class GuestLiveIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Live_WhenVmRuns_ShouldGiveGrowingCountersPerInterfaceAndDisk()
    {
        var first = await LiveAsync(100);
        await Task.Delay(1100);
        var second = await LiveAsync(100);

        var nics = GuestLiveRates.Nics(first, second);
        var disks = GuestLiveRates.Disks(first, second);
        Assert.Multiple(() =>
        {
            Assert.That(second.Nics.Select(n => n.Key), Is.EqualTo(new[] { "net0" }), "tap100i0 → net0");
            Assert.That(second.DisksSupported, Is.True);
            Assert.That(second.Disks.Select(d => d.Key), Does.Contain("scsi0"));
            Assert.That(nics.Single().InPerSecond, Is.GreaterThan(0));
            Assert.That(disks.First(d => d.Key == "scsi0").ReadIops, Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task Live_WhenContainer_ShouldHaveNeitherInterfacesNorDisks()
    {
        var live = await LiveAsync(200);

        Assert.Multiple(() =>
        {
            Assert.That(live.Nics, Is.Empty);
            Assert.That(live.DisksSupported, Is.False);
        });
    }

    [Test]
    public async Task Addresses_WhenPublicAddressOnTheVm_ShouldListItWithItsInterface()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<GuestIpAddress>>>($"/api/datacenters/{_Datacenter.Id}/guests/100/addresses",
            ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        var card = GuestIpRules.Card(body!.Data!);

        Assert.Multiple(() =>
        {
            Assert.That(card.Public, Is.EqualTo(new GuestIpAddress("203.0.113.10", "eth0")));
            Assert.That(card.Agent?.Address, Does.StartWith("172.21."));
            Assert.That(body.Data![0].Address, Does.StartWith("172.21."), "ordre de l'agent gardé pour les autres usages (Guacamole…)");
        });
    }

    [Test]
    public async Task Detail_WhenTheAgentRuns_ShouldNotWaitForItsAddresses()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/100", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            Assert.That(body!.Data!.Agent, Is.True);
            Assert.That(body.Data.Addresses.Select(a => a.Address), Does.Not.Contain("203.0.113.10"), "adresse vue par l'agent seulement : lue à part");
        });
    }

    [Test]
    public async Task Addresses_WhenUnknownVm_ShouldBeNotFound()
    {
        var response = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/99999/addresses");

        Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.NotFound));
    }

    /// <summary>
    ///     A 502 "Configuration file … does not exist" on the Live reading during a migration (VM read on its old
    ///     node, kept in cache). The VM is read again on its current node.
    /// </summary>
    [Test]
    public async Task Live_WhenTheVmMovedToAnotherNode_ShouldReadItOnItsNewNode()
    {
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var vm = guests.First(g => g is { Type: GuestType.Qemu, IsRunning: true, IsTemplate: false } && g.VmId != 100);
        await LiveAsync(vm.VmId);
        var fake = _Factory.FakePveState.Guest(vm.Node, "qemu", vm.VmId);
        fake.Node = vm.Node == "pve-node-01" ? "pve-node-02" : "pve-node-01";
        try
        {
            var live = await LiveAsync(vm.VmId);
            Assert.That(live.Nics, Is.Not.Empty, "lue sur le nouveau nœud");
        }
        finally
        {
            fake.Node = vm.Node;
        }
    }

    private async Task<GuestLiveDto> LiveAsync(int vmId)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestLiveDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/live", ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
