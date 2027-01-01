using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cloud-init templates against the fake Proxmox: checks of the demo templates, "Complete" (agent added), "Prepare a
///     template…" (image downloaded to the "import" storage, VM created from the image, converted into a template), image of the day taken over.
/// </summary>
[TestFixture]
public sealed class CloudTemplatesIntegrationTests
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
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Root => $"/api/datacenters/{_Datacenter.Id}/cloud-templates";

    [Test]
    public async Task List_ShouldGiveTheChecksOfEachTemplate()
    {
        var templates = await ListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(templates.Single(t => t.Name == "tpl-debian13-cloud") is { Ready: true, Windows: false, Disk: "scsi0", Shared: true },
                Is.True, "lecteur, agent et console série");
            Assert.That(templates.Single(t => t.Name == "tpl-app-srv") is { Ready: true, Windows: true }, Is.True, "Windows : pas de console série");
        });
    }

    [Test]
    public async Task Options_ShouldGiveTheCoresOfEachNodeAndThoseAlreadyAllocated()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<CloudTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json);
        var nodes = body!.Data!.Nodes;

        Assert.Multiple(() =>
        {
            Assert.That(nodes, Is.Not.Empty);
            Assert.That(nodes.Where(n => n.Online).Select(n => n.Cores), Is.All.GreaterThan(0));
            Assert.That(nodes.Sum(n => n.AllocatedCores), Is.GreaterThan(0), "cœurs des VM du nœud, comme dans « Nouvelle VM »");
        });
    }

    [Test]
    public async Task Fix_WhenTheAgentIsMissing_ShouldEnableIt()
    {
        var before = (await ListAsync()).Single(t => t.VmId == 9011);
        var response = await _Client.PostAsJsonAsync($"{Root}/9011/fix", new { }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;

        Assert.Multiple(async () =>
        {
            Assert.That(before is { Ready: false, Agent: false, CloudInitDrive: true, SerialConsole: true }, Is.True);
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That((await ListAsync()).Single(t => t.VmId == 9011).Ready, Is.True);
        });
    }

    [Test]
    public async Task Prepare_ShouldDownloadTheImageCreateTheVmAndConvertItThenReuseTheImage()
    {
        var options = (await _Client.GetFromJsonAsync<ApiResponse<CloudTemplateOptionsDto>>($"{Root}/options", ApiFactory.Json))!.Data!;
        var node = options.Nodes.First(n => n.Online).Name;

        var first = await PrepareAsync(new CloudTemplateRequest { Image = "debian-13", Node = node, Storage = "ceph-vm", VmId = 9050, Name = "tpl-test-a" });
        var second = await PrepareAsync(new CloudTemplateRequest { Image = "debian-13", Node = node, Storage = "ceph-vm", VmId = 9051, Name = "tpl-test-b" });
        var config = await ReadConfigAsync(node, 9050);

        Assert.Multiple(async () =>
        {
            Assert.That(options.Images.Select(i => i.Id), Does.Contain("debian-13").And.Contain("ubuntu-2404"));
            Assert.That(options.ImportStorages.Select(s => s.Storage), Does.Contain("local"));
            Assert.That(first.State, Is.EqualTo(JobState.Ok), string.Join(" | ", first.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(first.Steps[0].Label, Does.StartWith("Télécharger Debian 13"));
            Assert.That(second.State, Is.EqualTo(JobState.Ok), string.Join(" | ", second.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(second.Steps[0].Label, Does.StartWith("Image debian-13-"), "image du jour reprise");
            Assert.That(config["template"], Is.EqualTo("1"));
            Assert.That(config["scsi0"], Does.StartWith("ceph-vm:base-9050-disk-0").And.Contain("size=3G").And.Not.Contain("import-from"));
            Assert.That(config["ide2"], Is.EqualTo("ceph-vm:vm-9050-cloudinit,media=cdrom"));
            Assert.That((config["serial0"], config["agent"]), Is.EqualTo(("socket", "enabled=1")));
            Assert.That((await ListAsync()).Single(t => t.VmId == 9050).Ready, Is.True);
        });
    }

    [Test]
    public async Task Prepare_WhenTheImageIsUnknown_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync(Root, new CloudTemplateRequest { Image = "inconnue", Node = "pve-node-01", Storage = "ceph-vm", VmId = 9060, Name = "x" },
            ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.That(body.Error?.Message, Is.EqualTo("Image inconnue."));
    }

    [Test]
    public async Task NewVm_WhenTheTokenCannotClone_ShouldSayWhichRightIsMissingBeforeTheJob()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { ClusterName = "pve-metz", NodePrefix = "metz-pve", DeniedPrivileges = ["VM.Clone"] },
            seed: Wilco.FakePve.FakePveState.MetzSeed);
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var request = new NewVmRequest
        {
            Name = "nv-clone", Vnet = "vnet20", Octet = 40, Node = "metz-pve-01", Storage = "ceph-vm", DiskGb = 20, Cores = 2, MemoryGb = 2,
            Template = 9010, CloudInitUser = "debian", Start = false
        };

        var response = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/new-vm", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.That(body?.Error?.Message, Is.EqualTo($"Jeton de « {dc.Name} » sans VM.Clone sur tpl-debian13-cloud."));
    }

    private async Task<IReadOnlyList<CloudTemplateDto>> ListAsync()
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<CloudTemplateDto>>>(Root, ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<JobDto> PrepareAsync(CloudTemplateRequest request)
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
