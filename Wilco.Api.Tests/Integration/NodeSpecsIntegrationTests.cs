using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Hardware of a host, end to end against the fake Proxmox and the fake Redfish: processor and disks read from Proxmox, RAM type
///     and disk protocol through the management card; without a card, the RAM type stays empty and no error is raised.
/// </summary>
[TestFixture]
public sealed class NodeSpecsIntegrationTests
{
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;
    private IReadOnlyList<string> _Nodes = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, Redfish = new FakeRedfishOptions { User = "root", Password = "mot-de-passe-idrac" },
            Ipmi = new FakeIpmiOptions { Port = 0, BindAddress = "127.0.0.1", Password = "x" }
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string> { [MaterielSettings.ReadAttempts.Key] = "1", [MaterielSettings.CallSeconds.Key] = "5" }
        };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var datacenter = await inventory.GetDatacenterAsync(_Test.Id, CancellationToken.None);
        _Nodes = [.. (await inventory.GetNodesAsync(datacenter, CancellationToken.None)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal)];
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private string Path(string node, string suffix) => $"/api/datacenters/{_Test.Id}/nodes/{node}/hardware{suffix}";

    private async Task<NodeHardwareSpecs> SpecsAsync(string node)
    {
        using var response = await _Client.GetAsync(Path(node, "/specs"));
        var raw = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), raw);
        return System.Text.Json.JsonSerializer.Deserialize<ApiResponse<NodeHardwareSpecs>>(raw, ApiFactory.Json)!.Data!;
    }

    [Test]
    public async Task GetSpecs_WhenNoManagementCard_ShouldReadCpuAndDisksAndLeaveTheRamTypeEmpty()
    {
        var specs = await SpecsAsync(_Nodes[0]);

        Assert.Multiple(() =>
        {
            Assert.That(specs.Cpu!.Model, Does.Contain("EPYC"));
            Assert.That(specs.Cpu.CurrentMhz, Is.GreaterThan(0));
            Assert.That(specs.Ram!.TotalBytes, Is.GreaterThan(0));
            Assert.That(specs.Ram.Type, Is.Null);
            Assert.That(specs.Disks!.Single(d => d.Name == "nvme0n1").Kind, Is.EqualTo("NVMe"));
            Assert.That(specs.Disks!.Where(d => d.Name.StartsWith("sd", StringComparison.Ordinal)).Select(d => d.Kind), Is.All.EqualTo("SATA ou SAS"));
        });
    }

    [Test]
    public async Task GetSpecs_WhenCardSaved_ShouldReadTheRamTypeAndRefineTheDisks()
    {
        var node = _Nodes[1];
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = "mot-de-passe-idrac" };
        var saved = await _Client.PutAsJsonAsync(Path(node, "/card"), card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());

        var specs = await SpecsAsync(node);

        Assert.Multiple(() =>
        {
            Assert.That((specs.Ram!.Type, specs.Ram.SpeedMtPerSecond, specs.Ram.Modules), Is.EqualTo(("DDR4", (int?)3200, (int?)8)), "deux emplacements vides ignorés");
            Assert.That(specs.Disks!.Where(d => d.Name.StartsWith("sd", StringComparison.Ordinal)).Select(d => d.Kind), Is.All.EqualTo("SATA"));
            Assert.That(specs.Disks!.Single(d => d.Name == "nvme0n1").Kind, Is.EqualTo("NVMe"));
        });
    }

    [Test]
    public async Task GetSpecs_WhenCardUnreadable_ShouldStillAnswerWithoutRamType()
    {
        var node = _Nodes[2];
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = "mauvais" };
        var saved = await _Client.PutAsJsonAsync(Path(node, "/card"), card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var specs = await SpecsAsync(node);

        Assert.Multiple(() =>
        {
            Assert.That(specs.Ram!.Type, Is.Null);
            Assert.That(specs.Cpu, Is.Not.Null);
        });
    }
}
