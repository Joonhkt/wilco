using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "New VM…" Windows on a node without VirtIO drivers, against its own fake cluster (the drivers are removed from it): without the
///     request, SATA and e1000; with "Download the VirtIO drivers", the job has them downloaded first (download-url), then the VM
///     mounts them as 2nd drive, disk on SCSI and virtio card.
/// </summary>
[TestFixture]
public sealed class NewVmDriversIntegrationTests
{
    private const string Windows = "local:iso/fr-fr_windows_server_2022.iso";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        // Drivers removed from the fake cluster ("local" storage, seen by each node): the deletion task does it when it ends.
        using var pve = _Factory.CreateFakePveClient();
        var nodes = await OptionsAsync();
        var node = NewVmRules.RecommendNode(nodes.Nodes)!;
        var response = await pve.DeleteAsync($"api2/json/nodes/{node}/storage/local/content/{Uri.EscapeDataString("local:iso/virtio-win-0.1.262.iso")}");
        Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (NewVmRules.DriversIso((await OptionsAsync()).Isos, node) is not null && DateTime.UtcNow < deadline)
            await Task.Delay(100);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/new-vm";

    [Test]
    public async Task Create_WhenWindowsWithoutDrivers_ShouldUseSataUnlessTheirDownloadIsAsked()
    {
        // Without the request first (the drivers downloaded afterwards would stay on the node).
        var options = await OptionsAsync();
        var sata = Request(options, 3);
        var sataJob = await CreateAsync(sata);
        var sataConfig = await ReadConfigAsync(sata.Node, 23202003);

        var virtio = Request(options, 4) with { DownloadDrivers = true };
        var job = await CreateAsync(virtio);
        var config = await ReadConfigAsync(virtio.Node, 23202004);
        var after = await OptionsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(options.Defaults.DriversDownload, Is.True, "adresse des pilotes renseignée par défaut");
            Assert.That(NewVmRules.DriversIso(options.Isos, sata.Node), Is.Null, "pilotes absents du nœud");
            Assert.That(sataJob.State, Is.EqualTo(JobState.Ok), Steps(sataJob));
            Assert.That(sataConfig.ContainsKey("sata0"), Is.True, "sans demande : SATA");
            Assert.That(sataConfig["net0"], Does.StartWith("e1000"));

            Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
            Assert.That(job.Steps[0].Label, Does.StartWith("Télécharger les pilotes VirtIO virtio-win.iso"));
            Assert.That(job.OperationNumber, Does.StartWith("1171"), "un seul n° : celui de la nouvelle VM");
            Assert.That(config["ide0"], Does.StartWith("local:iso/virtio-win.iso,media=cdrom"));
            Assert.That(config["scsi0"], Does.StartWith("ceph-vm:vm-23202004-disk-0"));
            Assert.That(config["net0"], Does.StartWith("virtio"));
            Assert.That(NewVmRules.DriversIso(after.Isos, virtio.Node), Is.EqualTo("local:iso/virtio-win.iso"), "gardés pour les VM suivantes");
        });
    }

    // ------------------------------------------------------------------------------------------------ Outils

    private static NewVmRequest Request(NewVmOptionsDto options, int octet) => new()
    {
        Name = $"nv-win-{octet}", Vnet = "v202", Octet = octet, Node = NewVmRules.RecommendNode(options.Nodes)!, Storage = "ceph-vm", DiskGb = 32,
        Iso = Windows, Cores = 2, MemoryGb = 4, Start = false
    };

    private static string Steps(JobDto job) => string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}"));

    private async Task<NewVmOptionsDto> OptionsAsync()
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<NewVmOptionsDto>>($"{Root}/options", ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<JobDto> CreateAsync(NewVmRequest request)
    {
        var response = await _Client.PostAsJsonAsync(Root, request, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished || DateTime.UtcNow > deadline)
                return job;
            await Task.Delay(100);
        }
    }

    private async Task<Dictionary<string, string>> ReadConfigAsync(string node, int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }
}
