using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Availability (SLA) end to end with the fake Proxmox: the passes of the connection check are recorded as
///     intervals; a node outage, then its return, give an outage to that node only; the report and the tile of a page read it.
/// </summary>
[TestFixture]
public sealed class AvailabilityIntegrationTests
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
    public async Task Availability_WhenANodeIsCutThenComesBack_ShouldCountOneOutageForItAlone()
    {
        var connectivity = _Factory.Services.GetRequiredService<IConnectivityService>();
        var pbs = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/pbs", ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]));
        await connectivity.CheckAllAsync(CancellationToken.None);
        var before = await GetAsync<AvailabilityReportDto>($"/api/availability?id={_Datacenter.Id}");
        var node = before.Rows.First(r => r.Kind == AvailabilityKind.Node).Node!;

        _Factory.FakePveState.PowerOff(node);
        try
        {
            await Task.Delay(50);
            await connectivity.CheckAllAsync(CancellationToken.None);
            await Task.Delay(50);
        }
        finally
        {
            _Factory.FakePveState.PowerOn(node);
        }

        await connectivity.CheckAllAsync(CancellationToken.None);
        var report = await GetAsync<AvailabilityReportDto>("/api/availability");
        var mine = report.Rows.Where(r => r.Id == _Datacenter.Id).ToList();
        var cut = mine.Single(r => r.Kind == AvailabilityKind.Node && r.Node == node);
        var cluster = mine.Single(r => r.Kind == AvailabilityKind.Cluster);
        var others = mine.Where(r => r.Kind == AvailabilityKind.Node && r.Node != node).ToList();
        var backup = report.Rows.Single(r => r.Id == pbs.Id);

        Assert.Multiple(() =>
        {
            Assert.That(before.Rows.Select(r => r.Id), Is.All.EqualTo(_Datacenter.Id), "?id= : un seul datacenter (tuile d'une fiche)");
            Assert.That(report.Objective, Is.EqualTo(99.9), "objectif par défaut");
            Assert.That(cut.Days30.Outages, Is.EqualTo(1), "une coupure, puis le retour");
            Assert.That(cut.Days30.Percent, Is.LessThan(100));
            Assert.That(cut.Days30.DownSeconds, Is.GreaterThanOrEqualTo(0));
            Assert.That(cut.Days30.Since, Is.Not.Null, "mesure mise en service dans la période");
            Assert.That(cut.Months12.Outages, Is.EqualTo(1));
            Assert.That(cluster.Days30.Percent, Is.EqualTo(100), "quorum tenu à deux nœuds sur trois");
            Assert.That(cluster.Name, Is.EqualTo(_Datacenter.Name));
            Assert.That(others, Has.Count.EqualTo(2));
            Assert.That(others.Select(o => o.Days30.Outages), Is.All.Zero);
            Assert.That(backup.Kind, Is.EqualTo(AvailabilityKind.Pbs));
            Assert.That(backup.Days30.Percent, Is.EqualTo(100));
        });
        await _Client.DeleteAsync($"/api/pbs/{pbs.Id}");
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object content)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Content = JsonContent.Create(content, options: ApiFactory.Json);
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
