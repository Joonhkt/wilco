using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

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
    public async Task Launch_WhenTheScriptMakesNoContainer_ShouldFailWithWhatTheNodeSaysOfIt()
    {
        const string said = "script uptimekuma terminé sans créer le conteneur 23204009 : User exited script";
        _Factory.FakePveState.SshAnswers[(_Node, "helper-lxc")] = () => new FakeShellAnswer(3, ["script-sha=3f2a9c1e7b44"]) { Errors = [said] };
        try
        {
            var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/new-vm/helper-script", Request() with { Octet = 9 }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            var job = await WaitForJobAsync(body.Data!.Id);

            Assert.That((job.State, job.Steps[0].State, job.Steps[0].Message), Is.EqualTo((JobState.Error, JobState.Error, said)));
        }
        finally
        {
            _Factory.FakePveState.SshAnswers.Clear();
        }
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
    public async Task Launch_WhenAnotherActionIsSigned_ShouldBeRefused()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client);
        await ProductionPasskeyTestSetup.SetForTesterAsync(_Factory.Services);
        try
        {
            async Task<string?> LaunchAsync(PasskeyPlan plan)
            {
                await ProductionPasskeyTestSetup.SignAsync(_Client, production.Id, plan);
                // Unknown node: read once the arming has passed, nothing runs.
                var response = await _Client.PostAsJsonAsync($"/api/datacenters/{production.Id}/new-vm/helper-script", Request() with { Node = "absent" }, ApiFactory.Json);
                return (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Error?.Code;
            }

            var other = await LaunchAsync(PasskeyPlan.ForAudit(AuditActions.CephPool));
            var own = await LaunchAsync(PasskeyPlan.ForTool(ToolIds.HelperScript));

            Assert.That((other, own), Is.EqualTo((ApiErrorCodes.DatacenterLocked, ApiErrorCodes.ValidationError)));
        }
        finally
        {
            await ProductionPasskeyTestSetup.SetAsync(_Factory.Services, false);
        }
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

    [Test]
    public async Task Refresh_WhenTheCatalogGivesNoScript_ShouldOnlySayThatOneIsKeptWhenThereIsOne()
    {
        await using var factory = new ApiFactory();
        const string nothing = """{"items":[],"totalPages":1}""";
        var source = new PageSource(nothing, JsonSerializer.Serialize(FakePveState.HelperScriptCatalog(1, 200)), nothing);
        var logger = new WarningLog();
        var catalog = new HelperScriptCatalogService(factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), source,
            Substitute.For<ISettingsService>(), TimeProvider.System, logger);

        var read = new[] { await catalog.RefreshAsync(CancellationToken.None), await catalog.RefreshAsync(CancellationToken.None), await catalog.RefreshAsync(CancellationToken.None) };
        var kept = await catalog.GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(new[] { false, true, false }));
            Assert.That(logger.Lines, Is.EqualTo(new[]
            {
                "Catalogue Helper-Scripts sans aucun script, et aucun gardé : rien à proposer", "Catalogue Helper-Scripts sans aucun script : le précédent est gardé"
            }));
            Assert.That(kept.Scripts, Is.Not.Empty);
        });
    }

    /// <summary>One page for each reading, in this order.</summary>
    private sealed class PageSource(params string[] pages) : IHelperScriptSource
    {
        private readonly Queue<string> _Pages = new(pages);

        public Task<string> PageAsync(int page, CancellationToken ct) => Task.FromResult(_Pages.Dequeue());
    }

    private sealed class WarningLog : ILogger<HelperScriptCatalogService>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Lines.Add(formatter(state, exception));
        }
    }

    private async Task<Dictionary<string, string>> ReadConfigAsync(int vmId)
    {
        using var pve = _Factory.CreateFakePveClient();
        using var document = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{_Node}/lxc/{vmId}/config"));
        return document.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString());
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 30);
}
