using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Max 24 h": CPU, RAM, disk and storage at their highest over the configured period, read in the background, per item and for totals.</summary>
[TestFixture]
public sealed class DashboardPeaksIntegrationTests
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
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        // Background read of histories (at startup, the datacenter did not exist yet): done here, without waiting for the interval.
        await _Factory.Services.GetRequiredService<UsagePeakRefresher>().RefreshAsync(force: true, CancellationToken.None);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Dashboard_ShouldGivePeaksAboveOrEqualToTheCurrentLoad()
    {
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>("/api/dashboard", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(dashboard.PeakHours, Is.EqualTo(24));
            Assert.That(dashboard.Nodes, Has.All.Matches<NodeSummary>(n => n is not null && n.CpuPeak is > 0 and <= 1 && n.MemPeak is > 0 and <= 1));
            Assert.That(dashboard.Datacenters.Single().CpuPeak, Is.GreaterThan(0));
            Assert.That(dashboard.Totals.CpuPeak, Is.GreaterThanOrEqualTo(dashboard.Totals.CpuUsage * 0.99));
            Assert.That(dashboard.Totals.MemPeak, Is.GreaterThan(0));
            Assert.That(dashboard.Totals.StoragePeak, Is.GreaterThan(0));
            Assert.That(dashboard.Guests.Where(g => g is { IsRunning: true, IsTemplate: false }), Has.All.Matches<GuestSummary>(g => g is not null && g.CpuPeak is > 0 && g.MemPeak is > 0));
        });
    }

    [Test]
    public async Task Overview_ShouldGiveTheStoragesAndDiskPeaks()
    {
        var overview = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{_Datacenter.Id}/overview", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(overview.Storages.Where(s => s is { Active: true, Total: > 0 }), Has.All.Matches<StorageSummary>(s => s is not null && s.UsedPeak is > 0 and <= 1));
            Assert.That(overview.Nodes.Where(n => n.Online), Has.All.Matches<NodeSummary>(n => n is not null && n.DiskPeak is > 0 and <= 1));
            Assert.That(overview.Totals.CpuPeak, Is.EqualTo(overview.Health.CpuPeak));
        });
    }

    [Test]
    public async Task Dashboard_WhenPeriodChangedInTheSettings_ShouldAnnounceIt()
    {
        await _Client.PutAsJsonAsync($"/api/settings/{InterfaceSettings.PeakHours.Key}", new SettingUpdateRequest { Value = "12" });

        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>("/api/dashboard", ApiFactory.Json))!.Data!;
        await _Client.DeleteAsync($"/api/settings/{InterfaceSettings.PeakHours.Key}");

        Assert.That(dashboard.PeakHours, Is.EqualTo(12));
    }
}
