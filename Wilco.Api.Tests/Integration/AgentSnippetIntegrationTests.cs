using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     QEMU agent in new VMs against the fake Proxmox: with the "Templates: snippets storage" setting filled, the
///     snippet is placed on the node by the SSH key then added as "cicustom: vendor=" before the first cloud-init image; a storage
///     without the "snippets" content is mentioned in the window choices and creation is done without it.
/// </summary>
[TestFixture]
public sealed class AgentSnippetIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in (await OptionsAsync()).Nodes)
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{node.Name}", null);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [TearDown]
    public async Task ResetSetting() => (await _Client.DeleteAsync($"/api/settings/{ModelesSettings.SnippetsStorage.Key}")).EnsureSuccessStatusCode();

    private string Root => $"/api/datacenters/{_Datacenter.Id}/new-vm";

    [Test]
    public async Task Create_WhenTheSnippetsStorageIsSet_ShouldPlaceTheSnippetThenAddItAsVendor()
    {
        await SetStorageAsync("local");
        var options = await OptionsAsync();
        var request = Request(options, 60);

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 2320060);
        var step = job.Steps.SingleOrDefault(s => s.Label.StartsWith("Agent QEMU", StringComparison.Ordinal));
        var labels = job.Steps.Select(s => s.Label).ToList();
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.NodeSetup}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That((options.SnippetStorage, options.SnippetStorageMissingOn), Is.EqualTo(("local", Array.Empty<string>())));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(step?.Message, Does.Contain("local:snippets/wilco-agent.yaml"));
            Assert.That(labels.FindIndex(l => l.StartsWith("Agent QEMU", StringComparison.Ordinal)),
                Is.GreaterThan(0).And.LessThan(labels.FindIndex(l => l.StartsWith("Première configuration", StringComparison.Ordinal))), "après le clone, avant l'image cloud-init");
            Assert.That(config.GetValueOrDefault("cicustom"), Is.EqualTo("vendor=local:snippets/wilco-agent.yaml"));
            Assert.That(_Factory.FakePveState.HasAgentSnippet(request.Node, "local"), Is.True, "posé par le script du nœud");
            Assert.That(audit, Does.Contain("snippet-agent local"), "écriture sur le nœud auditée");
        });
    }

    [Test]
    public async Task Create_WhenTheStorageHasNoSnippetsContent_ShouldSayItAndCreateWithoutTheAgent()
    {
        await SetStorageAsync("local-lvm");
        var options = await OptionsAsync();
        var request = Request(options, 61);

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 2320061);

        Assert.Multiple(() =>
        {
            Assert.That(options.SnippetStorageMissingOn, Does.Contain(request.Node), "dit dans la fenêtre");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps.Select(s => s.Label), Has.None.StartsWith("Agent QEMU"));
            Assert.That(config.ContainsKey("cicustom"), Is.False);
        });
    }

    [Test]
    public async Task Create_WhenTheSettingIsEmpty_ShouldPlaceNothing()
    {
        var options = await OptionsAsync();
        var request = Request(options, 62);

        var job = await CreateAsync(request);
        var config = await ReadConfigAsync(request.Node, 2320062);

        Assert.Multiple(() =>
        {
            Assert.That((options.SnippetStorage, options.SnippetStorageMissingOn), Is.EqualTo(((string?)null, Array.Empty<string>())), "base neutre");
            Assert.That(job.State, Is.EqualTo(JobState.Ok));
            Assert.That(job.Steps.Select(s => s.Label), Has.None.StartsWith("Agent QEMU"));
            Assert.That(config.ContainsKey("cicustom"), Is.False);
        });
    }

    private async Task SetStorageAsync(string storage) =>
        (await _Client.PutAsJsonAsync($"/api/settings/{ModelesSettings.SnippetsStorage.Key}", new SettingUpdateRequest { Value = storage })).EnsureSuccessStatusCode();

    private async Task<NewVmOptionsDto> OptionsAsync()
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<NewVmOptionsDto>>($"{Root}/options", ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static NewVmRequest Request(NewVmOptionsDto options, int octet) => new()
    {
        Name = $"nv-agent-{octet}", Vnet = "vnet20", Octet = octet, Node = NewVmRules.RecommendNode(options.Nodes)!, Storage = "ceph-vm", DiskGb = 20,
        Iso = "", Template = 9010, CloudInitUser = "debian", CloudInitUpgrade = false, Cores = 2, MemoryGb = 4, Start = false
    };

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
