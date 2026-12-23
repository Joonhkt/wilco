using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Clone" with the rules of "New VM", against the fake Metz cluster: number proposed from the first free IP of the source's
///     VNet; cloud-init VM with static IP: the clone gets the chosen IP (job: clone, then address), never the source's.
/// </summary>
[TestFixture]
public sealed class CloneIpIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private GuestSummary _Vm = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        _Vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false, Lock: null });
        // Network read BEFORE the source gets its static IP, like an IP set since the last reread of the Network report: this
        // read does not know it. Without that, the case depended on the race between the startup read and the creation of the datacenter.
        await _Factory.Services.GetRequiredService<Wilco.Api.Services.INetworkService>().RefreshAllAsync(CancellationToken.None);
        // Source: cloud-init VM with static IP on vnet20 (172.23.20.0/24, SDN subnet of the fake cluster).
        using var pve = _Factory.CreateFakePveClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["net0"] = "virtio=BC:24:11:AA:BB:CC,bridge=vnet20", ["ide3"] = $"ceph-vm:vm-{_Vm.VmId}-cloudinit", ["ipconfig0"] = "ip=172.23.20.40/24,gw=172.23.20.1"
        });
        (await pve.PutAsync($"api2/json/nodes/{_Vm.Node}/qemu/{_Vm.VmId}/config", form)).EnsureSuccessStatusCode();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/guests/{_Vm.VmId}";

    [Test]
    public async Task Clone_WhenCloudInitWithAFixedIp_ShouldProposeTheVnetNumberAndSetTheChosenIp()
    {
        var options = (await _Client.GetFromJsonAsync<ApiResponse<CloneOptionsDto>>($"{Root}/clone-options", ApiFactory.Json))!.Data!;

        var response = await _Client.PostAsJsonAsync($"{Root}/clone",
            new CloneRequest { Name = "clone-ip", VmId = 2320050, Octet = 50 }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Job!.Id);
        var config = await ConfigAsync(_Vm.Node, 2320050);
        using var again = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "clone-ip-2", VmId = 2320051, Octet = 50 }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(options.Vnet?.Name, Is.EqualTo("vnet20"));
            Assert.That(options.CloudInitIp, Is.EqualTo("172.23.20.40/24"));
            Assert.That(options.NextVmId, Is.EqualTo(options.Vnet!.SuggestedVmId), "n° tiré de la première IP libre du VNet");
            Assert.That(options.Vnet.FreeOctets, Does.Not.Contain(40), "l'IP de la source n'est pas libre");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["ipconfig0"], Is.EqualTo("ip=172.23.20.50/24,gw=172.23.20.1"));
            Assert.That(config["name"], Is.EqualTo("clone-ip"));
            Assert.That(job.Tool, Is.EqualTo(ToolIds.Clone), "origine : Clonage, pas Nouvelle VM");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "IP posée par le clone, même avant la relecture du réseau");
        });
    }

    [Test]
    public async Task Clone_WhenStartAfterWithANewIp_ShouldStartTheCloneLast()
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "clone-start", VmId = 2320070, Octet = 70, Start = true }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Job!.Id);
        using var pve = _Factory.CreateFakePveClient();
        using var status = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{_Vm.Node}/qemu/2320070/status/current"));

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps, Has.Count.EqualTo(3), "clone, IP, démarrage");
            Assert.That(status.RootElement.GetProperty("data").GetProperty("status").GetString(), Is.EqualTo("running"));
        });
    }

    [Test]
    public async Task Clone_WhenStartAfterKeepingTheSourceFixedIp_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "clone-meme-ip", VmId = 2320080, Start = true }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.That((body?.Success, body?.Error?.Message), Is.EqualTo((false, "Le clone garde l'IP de la source (172.23.20.40) : il ne démarre pas d'office.")));
    }

    [Test]
    public async Task Clone_WhenTheIpIsTheSourceOne_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "clone-pris", VmId = 2320060, Octet = 40 }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.That(body?.Success, Is.False, "IP de la source refusée");
    }

    [Test]
    public async Task Clone_WhenTheFixedIpIsOutsideAnyVnet_ShouldProposeAFreeIpOfItsNetworkAndNeverKeepTheSourceOne()
    {
        // Source: cloud-init VM with static IP on vmbr0, outside any VNet (like db-demo1, 172.21.9.213).
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        var vm = guests.First(g => g is { Type: GuestType.Qemu, IsTemplate: false, Lock: null } && g.VmId != _Vm.VmId);
        using (var pve = _Factory.CreateFakePveClient())
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["net0"] = "virtio=BC:24:11:AA:BB:DD,bridge=vmbr0", ["ide3"] = $"ceph-vm:vm-{vm.VmId}-cloudinit", ["ipconfig0"] = "ip=172.21.9.213/24,gw=172.21.9.1"
            });
            (await pve.PutAsync($"api2/json/nodes/{vm.Node}/qemu/{vm.VmId}/config", form)).EnsureSuccessStatusCode();
        }

        var root = $"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}";
        var options = (await _Client.GetFromJsonAsync<ApiResponse<CloneOptionsDto>>($"{root}/clone-options", ApiFactory.Json))!.Data!;
        var same = await _Client.PostAsJsonAsync($"{root}/clone", new CloneRequest { Name = "db-demo1-pris", VmId = 219213, Octet = 213 }, ApiFactory.Json);
        var response = await _Client.PostAsJsonAsync($"{root}/clone", new CloneRequest { Name = "db-demo1-clone", VmId = 219214, Octet = 214 }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Job!.Id);
        var config = await ConfigAsync(vm.Node, 219214);

        Assert.Multiple(() =>
        {
            Assert.That(options.CloudInitIp, Is.EqualTo("172.21.9.213/24"));
            Assert.That(options.Vnet?.Prefix, Is.EqualTo("172.21.9"), "réseau de la source, hors VNet");
            Assert.That(options.Vnet!.FreeOctets, Does.Not.Contain(213), "jamais l'IP de la source");
            Assert.That(options.Vnet.SuggestedOctet, Is.Not.Null.And.Not.EqualTo(213));
            Assert.That(same.IsSuccessStatusCode, Is.False, "IP de la source refusée");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(config["ipconfig0"], Is.EqualTo("ip=172.21.9.214/24,gw=172.21.9.1"));
        });
    }

    [Test]
    public async Task Clone_WhenDone_ShouldStartTheNewVmLifeWithItsCloneTask()
    {
        var response = await _Client.PostAsJsonAsync($"{Root}/clone", new CloneRequest { Name = "clone-vie", VmId = 2320090, Octet = 90 }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Job!.Id);
        var page = (await _Client.GetFromJsonAsync<ApiResponse<TaskPageDto>>($"/api/tasks/guests/{_Datacenter.Id}/2320090", ApiFactory.Json))!.Data!;
        var life = (await _Client.GetFromJsonAsync<ApiResponse<GuestLifeStoryDto>>($"/api/tasks/guests/{_Datacenter.Id}/2320090/life", ApiFactory.Json))!.Data!;
        var source = _Vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(page.Tasks.Select(t => t.Type), Does.Contain("qmclone"), "le clonage (au n° de la source) dans ses tâches");
            Assert.That(life.Entries, Is.Not.Empty);
            Assert.That(life.Entries[0].Kind, Is.EqualTo(GuestLifeEntryKind.Creation), "sa vie commence par le clonage");
            Assert.That(life.Entries[0].Source, Is.EqualTo(source), "« Créée par clonage de » la source");
            Assert.That(life.Entries.Count(e => e.Kind == GuestLifeEntryKind.Creation), Is.EqualTo(1), "une seule naissance");
        });
    }

    private async Task<Dictionary<string, string>> ConfigAsync(string node, int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 30);
}
