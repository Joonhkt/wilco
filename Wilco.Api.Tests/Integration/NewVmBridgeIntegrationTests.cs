using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>"New VM…" on a fake cluster without SDN: bridges of the nodes, next free number, VLAN, DHCP or fixed address, short refusals.</summary>
[TestFixture]
public sealed class NewVmBridgeIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private NewVmOptionsDto _Options = null!;
    private string _Node = "";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync(o => o with { NoSdn = true });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Options = (await _Client.GetFromJsonAsync<ApiResponse<NewVmOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        _Node = NewVmRules.RecommendNode(_Options.Nodes)!;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/new-vm";

    private NewVmRequest Iso(string name) => new()
    {
        Name = name, Bridge = "vmbr0", Node = _Node, Storage = "ceph-vm", DiskGb = 32, Iso = "local:iso/debian-12.7.0-amd64-netinst.iso", Cores = 2, MemoryGb = 4, Start = false
    };

    private NewVmRequest Template(string name) => Iso(name) with { Iso = "", Template = 9011, DiskGb = 20, CloudInitUser = "almalinux", CloudInitUpgrade = false };

    [Test]
    public async Task Create_WhenThereIsNoSdn_ShouldPutTheVmOnTheBridgeWithItsVlan()
    {
        var job = await CreateAsync(Iso("br-iso") with { VlanTag = 20 });
        var card = (await ReadConfigAsync("br-iso"))["net0"];

        Assert.Multiple(() =>
        {
            Assert.That(_Options.Vnets, Is.Empty);
            Assert.That(_Options.Bridges.Where(b => b.Node == _Node).Select(b => b.Name), Is.EqualTo(new[] { "vmbr0", "vmbr1" }));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(card, Does.Contain("bridge=vmbr0").And.Contain("tag=20"));
        });
    }

    [Test]
    public async Task Create_WhenFromAReadyTemplate_ShouldWriteDhcpOrTheFixedAddress()
    {
        await CreateAsync(Template("br-dhcp"));
        await CreateAsync(Template("br-fixe") with { Ip = "192.0.2.50/24", Gateway = "192.0.2.1" });
        var (dhcp, fixe) = (await ReadConfigAsync("br-dhcp"), await ReadConfigAsync("br-fixe"));

        Assert.Multiple(() =>
        {
            Assert.That(dhcp["ipconfig0"], Is.EqualTo("ip=dhcp"));
            Assert.That(fixe["ipconfig0"], Is.EqualTo("ip=192.0.2.50/24,gw=192.0.2.1"));
            Assert.That(fixe["net0"], Does.Contain("bridge=vmbr0").And.Not.Contain("tag="));
        });
    }

    [Test]
    public async Task Create_WhenASeriesIsAsked_ShouldGiveEachVmItsOwnNumber()
    {
        var job = await CreateAsync(Iso("br-serie-01") with { Series = [new NewVmSeriesItem("br-serie-01", 0), new NewVmSeriesItem("br-serie-02", 0)] });
        var guests = await GuestsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(guests.Where(g => g.Name.StartsWith("br-serie-", StringComparison.Ordinal)).Select(g => g.VmId).Distinct().Count(), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Create_WhenTheBridgeOrTheAddressIsWrong_ShouldRefuseShortly()
    {
        using var pve = _Factory.CreateFakePveClient();
        using var network = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{_Node}/network"));
        var nodeAddress = network.RootElement.GetProperty("data").EnumerateArray().Single(i => i.GetProperty("iface").GetString() == "vmbr0").GetProperty("cidr").GetString()!;

        var absent = await PostAsync(Iso("br-ko") with { Bridge = "vmbr9" });
        var unwritten = await PostAsync(Iso("br-ko") with { Ip = "192.0.2.60/24" });
        var malformed = await PostAsync(Template("br-ko") with { Ip = "192.0.2.60" });
        var taken = await PostAsync(Template("br-ko") with { Ip = nodeAddress });

        Assert.Multiple(() =>
        {
            Assert.That(absent, Is.EqualTo((HttpStatusCode.BadRequest, $"Pont vmbr9 absent du nœud {_Node}.")));
            Assert.That(unwritten, Is.EqualTo((HttpStatusCode.BadRequest, "L'adresse se règle dans le système installé.")), "ISO : jamais oubliée en silence");
            Assert.That(malformed.Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(taken.Status, Is.EqualTo(HttpStatusCode.Conflict), "adresse d'un nœud");
        });
    }

    private async Task<JobDto> CreateAsync(NewVmRequest request)
    {
        var response = await _Client.PostAsJsonAsync(Root, request, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return await _Client.PollJobAsync(body.Data!.Id, 30);
    }

    private async Task<(HttpStatusCode Status, string? Message)> PostAsync(NewVmRequest request)
    {
        var response = await _Client.PostAsJsonAsync(Root, request, ApiFactory.Json);
        return (response.StatusCode, (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))?.Error?.Message);
    }

    /// <summary>VMs of the fake cluster, read from it: the number is not known in advance.</summary>
    private async Task<IReadOnlyList<(string Name, int VmId)>> GuestsAsync()
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync("api2/json/cluster/resources?type=vm"));
        return [.. document.RootElement.GetProperty("data").EnumerateArray().Select(g => (g.GetProperty("name").GetString()!, g.GetProperty("vmid").GetInt32()))];
    }

    private async Task<Dictionary<string, string>> ReadConfigAsync(string name)
    {
        var vmId = (await GuestsAsync()).Single(g => g.Name == name).VmId;
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{_Node}/qemu/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }
}
