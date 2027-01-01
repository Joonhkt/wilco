using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Reports home: tiles served from the last reads, whatever the request culture; Ceph "not read" is not "no Ceph".</summary>
[TestFixture]
public sealed class ReportsSummaryTilesTests
{
    private static readonly DatacenterRecord _Datacenter = new() { Id = "dc1", Name = "Paris", ApiUrl = "https://pve1:8006", TokenId = "t@pve!x", TokenSecret = "SECRET" };

    [Test]
    public async Task CapacityKey_WhenEnglishCulture_ShouldEqualFrenchKey()
    {
        var (service, _, _) = Create();
        using (new CultureScope("fr-FR"))
            await service.CapacityAsync("dc1", true, CancellationToken.None);

        ReportsSummaryDto summary;
        using (new CultureScope("en-US"))
            summary = await service.GetSummaryAsync(CancellationToken.None);

        Assert.That(summary.Capacity, Is.Not.Null, "la lecture faite en français est retrouvée par une requête en anglais");
    }

    [Test]
    public async Task CephTile_WhenNotRead_ShouldNotSayNoCeph()
    {
        var (service, tools, ceph) = Create();
        await service.CapacityAsync("dc1", true, CancellationToken.None);

        var before = await service.GetSummaryAsync(CancellationToken.None);
        await service.CephAsync("dc1", true, CancellationToken.None);
        var after = await service.GetSummaryAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(before.Ceph, Is.Null);
            Assert.That(before.CephUnread, Is.True, "Ceph pas encore lu : la tuile attend, elle ne dit pas « Pas de Ceph »");
            Assert.That(after.Ceph, Is.Null, "datacenter lu sans Ceph");
            Assert.That(after.CephUnread, Is.False, "lu sans Ceph : « Pas de Ceph » reste dit");
            Assert.That(tools.ReceivedCalls().Count(), Is.EqualTo(1));
            Assert.That(ceph.ReceivedCalls().Count(), Is.EqualTo(1));
        });
    }

    private static (ReportsService Service, IToolsService Tools, ICephService Ceph) Create()
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([_Datacenter]));
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(Task.FromResult<DatacenterRecord?>(_Datacenter));
        var servers = Substitute.For<IPbsServerRepository>();
        servers.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
        var tools = Substitute.For<IToolsService>();
        tools.CapacityAsync("dc1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(new CapacityReportDto { Datacenter = new DatacenterRef("dc1", "Paris", default) }));
        var ceph = Substitute.For<ICephService>();
        ceph.GetReportAsync("dc1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(new CephReportDto { Datacenter = new DatacenterRef("dc1", "Paris", default), Available = false }));
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var network = Substitute.For<INetworkService>();
        network.GetReportAsync(false, Arg.Any<CancellationToken>()).Returns(Task.FromException<NetworkReportDto>(new InvalidOperationException("pas lu")));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(10);
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        settings.GetDecimal(Arg.Any<SettingDefinition>()).Returns(1.5);
        var service = new ReportsService(datacenters, tools, servers, Substitute.For<IPbsService>(), Substitute.For<IPbsScope>(), Substitute.For<IInventoryService>(), ceph, network, access,
            Substitute.For<IJobRunner>(), settings, Substitute.For<IHealthDecisionRepository>(), TimeProvider.System, NullLogger<ReportsService>.Instance);
        return (service, tools, ceph);
    }
}
