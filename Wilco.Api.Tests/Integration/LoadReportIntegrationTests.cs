using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Load and optimization" report end to end with the fake Proxmox: JSON, zip of the raw data, refused parameters.</summary>
[TestFixture]
public sealed class LoadReportIntegrationTests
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

    [Test]
    public async Task LoadReport_WhenReadOnTheFakeProxmox_ShouldGiveOneBlockWithNodesGuestsAndTheRealStep()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<LoadReportDto>>($"/api/reports/load?datacenter={_Datacenter.Id}&timeframe=hour&cf=MAX", ApiFactory.Json);

        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        var report = body!.Data!;
        var block = report.Datacenters.Single();
        Assert.Multiple(() =>
        {
            Assert.That(report.Timeframe, Is.EqualTo("hour"));
            Assert.That(block.DatacenterId, Is.EqualTo(_Datacenter.Id));
            Assert.That(block.Error, Is.Null);
            Assert.That(block.Nodes, Is.Not.Empty);
            Assert.That(block.StepSeconds, Is.EqualTo(60), "pas réel renvoyé par la RRD");
            Assert.That(block.GuestsRead, Is.GreaterThan(0));
            Assert.That(block.Cluster.UpperBound, Is.True);
            Assert.That(block.Hosts, Is.Not.Empty);
            Assert.That(block.Hosts[0].Cpu.Peak, Is.Not.Null, "PSI du faux Proxmox");
            Assert.That(block.MemoryNodes[0].KsmSharedBytes, Is.Not.Null, "KSM lue sur le statut du nœud");
            Assert.That(block.Heatmap, Is.Not.Empty);
        });
    }

    [Test]
    public async Task LoadReportRaw_WhenAsked_ShouldGiveTheZipWithTheFiveFiles()
    {
        using var response = await _Client.GetAsync($"/api/reports/load/raw?datacenter={_Datacenter.Id}&timeframe=hour&cf=AVERAGE");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var archive = new ZipArchive(await response.Content.ReadAsStreamAsync());
        Assert.Multiple(() =>
        {
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/zip"));
            Assert.That(archive.Entries.Select(e => e.FullName).Order(),
                Is.EqualTo(new[] { "ceph.csv", "inventaire.csv", "node-metrics.csv", "source.txt", "vm-metrics.csv" }));
        });
    }

    [Test]
    public async Task LoadReport_WhenTheVmNumberWasReused_ShouldDropTheMeasuresFromBeforeItsCreation()
    {
        // Proxmox keeps history per number; a VM just born has no measurement of its own (the earlier ones belong to the old VM).
        var first = await _Client.GetFromJsonAsync<ApiResponse<LoadReportDto>>($"/api/reports/load?datacenter={_Datacenter.Id}&timeframe=day&cf=AVERAGE", ApiFactory.Json);
        var reused = first!.Data!.Datacenters.Single().MemoryGuests.First(g => g.Status == "running").VmId;
        await _Factory.Services.GetRequiredService<IAuditRepository>().InsertAsync(new AuditRecord
        {
            Timestamp = DateTimeOffset.UtcNow, UserId = "dev", UserEmail = "dev", Action = AuditActions.VmCreate, EntityType = AuditEntityTypes.VirtualMachine,
            EntityId = reused.ToString(System.Globalization.CultureInfo.InvariantCulture), EntityName = "neuve", DatacenterId = _Datacenter.Id, DatacenterName = "Paris",
            Success = true
        }, CancellationToken.None);

        var body = await _Client.GetFromJsonAsync<ApiResponse<LoadReportDto>>($"/api/reports/load?datacenter={_Datacenter.Id}&timeframe=week&cf=AVERAGE", ApiFactory.Json);

        var block = body!.Data!.Datacenters.Single();
        Assert.Multiple(() =>
        {
            Assert.That(block.MemoryGuests, Is.Not.Empty, "les autres VM gardent leurs mesures");
            Assert.That(block.MemoryGuests.Select(g => g.VmId), Does.Not.Contain(reused));
        });
    }

    [TestCase("/api/reports/load")]
    [TestCase("/api/reports/load/raw")]
    public async Task LoadReport_WhenTheCallerCannotReadTheInventory_ShouldBeRefused(string url)
    {
        await using var factory = new ApiFactory(roles: UserRoles.WilcoWeb);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "ni le rapport ni son zip sans le droit de lire l'inventaire");
    }

    [TestCase("timeframe=decade")]
    [TestCase("cf=MEDIAN")]
    public async Task LoadReport_WhenAParameterIsNotAllowed_ShouldBeRefused(string query)
    {
        using var response = await _Client.GetAsync($"/api/reports/load?{query}");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task LoadReport_WhenTheDatacenterIsUnknown_ShouldBeNotFound()
    {
        using var response = await _Client.GetAsync("/api/reports/load?datacenter=inconnu");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
}
