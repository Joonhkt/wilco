extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using WilcoWeb::Wilco.Shared.Components.Widgets;

namespace Wilco.Api.Tests.Web;

/// <summary>Dashboard: what the shared readings say about what they could not read, and the counts they give to the widgets.</summary>
[TestFixture]
public sealed class DashboardDataTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    private static NodeSummary Node(string name) => new() { DatacenterId = "dc-1", DatacenterName = "Labo", Name = name, Status = "online", MemUsed = 4, MemTotal = 8, CpuCores = 4 };

    private static IProxmoxApiClient Api()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var labo = new DatacenterHealth { Datacenter = new DatacenterRef("dc-1", "Labo", DatacenterProtection.Test), Reachable = true };
        api.GetDashboardAsync(Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(ApiResponse<DashboardDto>.Ok(new DashboardDto { Datacenters = [labo], Nodes = [Node("pve1"), Node("pve2")] })));
        return api;
    }

    [Test]
    public async Task RamTrend_WhenOneNodeFails_ShouldReportPartialRead()
    {
        var api = Api();
        var points = Enumerable.Range(0, 5).Select(i => new NodeRrdPointDto { Time = _Now.AddDays(-i), MemUsed = 4, MemTotal = 8 }).ToList();
        api.GetNodeRrdAsync("dc-1", "pve1", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(ApiResponse<IReadOnlyList<NodeRrdPointDto>>.Ok(points)));
        api.GetNodeRrdAsync("dc-1", "pve2", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(ApiResponse<IReadOnlyList<NodeRrdPointDto>>.Fail("PROXMOX_ERROR", "nœud illisible")));
        WidgetPlacement[] widgets = [new() { Id = "t", Type = DashboardCatalog.RamTrend }];
        var data = new DashboardData();

        await data.LoadAsync(api, widgets, null, slow: true, readsInventory: true, _Now);
        var key = DashboardData.TrendKey(null, DashboardCatalog.Find(DashboardCatalog.RamTrend)!.Value(widgets[0], DashboardCatalog.TimeframeKey));

        Assert.Multiple(() =>
        {
            Assert.That(data.Trends[key].Success, Is.True, "la courbe se dessine avec les nœuds lus");
            Assert.That(data.TrendMissing.GetValueOrDefault(key), Is.EqualTo(new[] { "Labo / pve2" }), "le nœud laissé de côté est nommé avec son datacenter (deux datacenters ont souvent un « pve1 »)");
        });
    }

    [Test]
    public async Task RamTrend_WhenEveryNodeIsRead_ShouldReportNothingMissing()
    {
        var api = Api();
        var points = Enumerable.Range(0, 5).Select(i => new NodeRrdPointDto { Time = _Now.AddDays(-i), MemUsed = 4, MemTotal = 8 }).ToList();
        api.GetNodeRrdAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(ApiResponse<IReadOnlyList<NodeRrdPointDto>>.Ok(points)));
        WidgetPlacement[] widgets = [new() { Id = "t", Type = DashboardCatalog.RamTrend }];
        var data = new DashboardData();

        await data.LoadAsync(api, widgets, null, slow: true, readsInventory: true, _Now);

        Assert.That(data.TrendMissing.Values.SelectMany(v => v), Is.Empty);
    }

    [Test]
    public async Task Failures24_WhenKeyFiguresAreShown_ShouldTakeTheCountOfTheOngoingWidget()
    {
        var api = Api();
        api.GetTaskFailuresAsync(24, Arg.Any<CancellationToken>()).Returns(Task.FromResult(ApiResponse<int>.Ok(412)));
        WidgetPlacement[] widgets = [new() { Id = "k", Type = DashboardCatalog.KeyFigures }];
        var data = new DashboardData();

        await data.LoadAsync(api, widgets, null, slow: true, readsInventory: true, _Now);

        Assert.That(data.Failures24?.Data, Is.EqualTo(412), "le compte de la Santé et de « En cours » : direct et archive sur toute la fenêtre, pas les 300 tâches chargées");
    }
}
