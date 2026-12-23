using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     New LXC through a Helper-Scripts script against the fake Metz cluster, SSH key played by the fake Proxmox
///     (Wilco:SimulatedNodeShell): catalog read again in the background and kept, script run as a job on the node (output followed, version
///     noted in the journal, container checked), refused without arming.
/// </summary>
[TestFixture]
public sealed class HelperScriptIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private string _Node = "";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var options = (await _Client.GetFromJsonAsync<ApiResponse<NewVmOptionsDto>>($"/api/datacenters/{_Datacenter.Id}/new-vm/options", ApiFactory.Json))!.Data!;
        _Node = options.Nodes.First(n => n.Online).Name;
        var test = (await (await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{_Node}", null)).Content
            .ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))!.Data!;
        Assert.That(test.Success, Is.True, test.Message);
        Assert.That(await _Factory.Services.GetRequiredService<HelperScriptCatalogService>().RefreshAsync(CancellationToken.None), Is.True, "catalogue du faux Proxmox");
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private HelperScriptRequest Request() => new()
    {
        Slug = "uptimekuma", Name = "uptime-kuma", Vnet = "v204", Octet = 6, Node = _Node, Storage = "ceph-vm", DiskGb = 4, Cores = 1, MemoryMb = 1024
    };

    [Test]
    public async Task Launch_WhenTheScriptIsInTheCatalog_ShouldRunItOnTheNodeAsAJobAndNoteItsVersion()
    {
        var catalog = (await _Client.GetFromJsonAsync<ApiResponse<HelperScriptCatalogDto>>($"/api/datacenters/{_Datacenter.Id}/new-vm/helper-scripts", ApiFactory.Json))!.Data!;
        var unknown = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/new-vm/helper-script", Request() with { Slug = "haos-vm" }, ApiFactory.Json);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/new-vm/helper-script", Request(), ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);
        var output = (await _Client.GetFromJsonAsync<ApiResponse<JobStepOutputDto>>($"/api/jobs/{job.Id}/steps/0/output", ApiFactory.Json))!.Data!;
        var config = await ReadConfigAsync(23204006);
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.HelperScript}&datacenterId={_Datacenter.Id}");
        var sha = HelperScriptRules.Version(string.Join('\n', output.Lines));

        Assert.Multiple(() =>
        {
            Assert.That(catalog.Scripts.Select(s => s.Script), Does.Contain("uptimekuma").And.Not.Contain("haos-vm").And.Not.Contain("oldtool"), "LXC seulement");
            Assert.That(catalog.ReadAt, Is.Not.Null);
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "script absent du catalogue LXC");
            Assert.That(job.Tool, Is.EqualTo(ToolIds.HelperScript));
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.OperationNumber, Does.StartWith("1283"), "LXC créé par un script (script SSH)");
            Assert.That(output.Lines, Does.Contain("helper=23204006"), "sortie gardée pour la console");
            Assert.That(sha, Is.Not.Null);
            Assert.That(job.Steps[0].Message, Does.Contain(sha!));
            Assert.That(config["hostname"], Is.EqualTo("uptime-kuma"));
            Assert.That(config["net0"], Does.Contain("bridge=v204").And.Contain("ip=172.23.204.6/"));
            Assert.That((config["cores"], config["memory"], config["unprivileged"]), Is.EqualTo(("1", "1024", "1")));
            Assert.That(audit, Does.Contain("helper-lxc uptimekuma:23204006:uptime-kuma").And.Contain($"version {sha}"), "commande et version au journal");
        });
    }

    [Test]
    public async Task Launch_WhenTheDatacenterIsNotArmed_ShouldBeRefusedBeforeAnything()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        var before = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<JobDto>>>("/api/jobs", ApiFactory.Json))!.Data!.Count;

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{production.Id}/new-vm/helper-script", Request() with { Octet = 7 }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var after = (await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<JobDto>>>("/api/jobs", ApiFactory.Json))!.Data!.Count;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(after, Is.EqualTo(before), "aucun job lancé");
        });
    }

    [Test]
    public async Task Launch_WithOnlyTheCreationOfVms_ShouldBeForbiddenAsItRunsAsRootOnTheHost()
    {
        await using var factory = new ApiFactory(roles: UserRoles.Of(Capabilities.VmCreate));
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/new-vm/helper-script", Request() with { Octet = 8 }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "maintenance des nœuds exigée");
    }

    [Test]
    public async Task Catalog_ShouldGiveEachScriptItsCategoryInFrench()
    {
        var catalog = (await _Client.GetFromJsonAsync<ApiResponse<HelperScriptCatalogDto>>($"/api/datacenters/{_Datacenter.Id}/new-vm/helper-scripts", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(catalog.Scripts.First(s => s.Script == "uptimekuma").Category, Is.EqualTo("supervision"));
            Assert.That(catalog.Scripts.First(s => s.Script == "grafana").Category, Is.EqualTo("tableaux de bord"));
        });
    }

    private async Task<Dictionary<string, string>> ReadConfigAsync(int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{_Node}/lxc/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 30);
}
