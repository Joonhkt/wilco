using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Services;

/// <summary>Ceph view kept: a failed read is not served as the last one, nor does it empty the page when a readable view exists.</summary>
[TestFixture]
public sealed class CephServiceTests
{
    private const string Token = "wilco@pve!wilco";
    private const string Secret = "11111111-2222-3333-4444-555555555555";

    [Test]
    public async Task AllRules() =>
        await Scenarios.RunAsync(
            ("GetOverviewAsync_WhenTheLastReadFailed_ShouldReadAgainInsteadOfServingTheError", GetOverviewAsync_WhenTheLastReadFailed_ShouldReadAgainInsteadOfServingTheError),
            ("GetPageOverviewAsync_WhenARereadFailsAfterAReadableView_ShouldServeTheLastViewAtOnce", GetPageOverviewAsync_WhenARereadFailsAfterAReadableView_ShouldServeTheLastViewAtOnce),
            ("GetOverviewAsync_WhenARereadFailsAfterAReadableView_ShouldReturnTheErrorNotTheOldView", GetOverviewAsync_WhenARereadFailsAfterAReadableView_ShouldReturnTheErrorNotTheOldView));

    private static async Task GetOverviewAsync_WhenTheLastReadFailed_ShouldReadAgainInsteadOfServingTheError()
    {
        var record = TestData.Datacenter();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        inventory.GetNodesAsync(record, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<NodeSummary>>(new ProxmoxApiException("PROXMOX_UNREACHABLE", "lent", 502, null, null, "test")));
        var service = Service(inventory, Substitute.For<IProxmoxClientFactory>());

        var background = await service.GetOverviewAsync(record.Id, true, CancellationToken.None);
        var opened = await service.GetOverviewAsync(record.Id, false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(background.Error, Is.Not.Null);
            Assert.That(opened.Error, Is.Not.Null);
        });
        await inventory.Received(2).GetNodesAsync(record, Arg.Any<CancellationToken>());
    }

    // Ceph pages nearly empty ~10 s after pve-demo3 is stopped; rule: the last view right away.
    private static async Task GetPageOverviewAsync_WhenARereadFailsAfterAReadableView_ShouldServeTheLastViewAtOnce()
    {
        await using var fake = FakePveApp.Build(new FakePveOptions { ClusterName = "pve-test", TokenId = Token, TokenSecret = Secret, Seed = 1 },
            configure: builder => builder.WebHost.UseTestServer());
        await fake.StartAsync();
        var (record, inventory, service) = Readable(fake);

        var readable = await service.GetOverviewAsync(record.Id, true, CancellationToken.None);
        inventory.GetNodesAsync(record, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<NodeSummary>>(new ProxmoxApiException("PROXMOX_UNREACHABLE", "nœud arrêté", 502, null, null, "test")));
        var reread = await service.GetPageOverviewAsync(record.Id, true, CancellationToken.None);
        var opened = await service.GetPageOverviewAsync(record.Id, false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That((readable.Available, readable.Error), Is.EqualTo((true, (string?)null)));
            Assert.That((reread.Available, reread.CheckedAt), Is.EqualTo((true, readable.CheckedAt)), "relecture en échec : la dernière vue reste");
            Assert.That(reread.Unread, Has.Count.GreaterThan(0).And.Some.Contains("nœud arrêté"));
            Assert.That((opened.Available, opened.CheckedAt), Is.EqualTo((true, readable.CheckedAt)), "ouverture : la dernière vue lisible tout de suite");
        });
    }

    // A guard (pg_num, Destroy, orphan OSD) or a job wait never takes the previous view for "Ceph read again".
    private static async Task GetOverviewAsync_WhenARereadFailsAfterAReadableView_ShouldReturnTheErrorNotTheOldView()
    {
        await using var fake = FakePveApp.Build(new FakePveOptions { ClusterName = "pve-test", TokenId = Token, TokenSecret = Secret, Seed = 1 },
            configure: builder => builder.WebHost.UseTestServer());
        await fake.StartAsync();
        var (record, inventory, service) = Readable(fake);

        var readable = await service.GetOverviewAsync(record.Id, true, CancellationToken.None);
        inventory.GetNodesAsync(record, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<NodeSummary>>(new ProxmoxApiException("PROXMOX_UNREACHABLE", "nœud arrêté", 502, null, null, "test")));
        var reread = await service.GetOverviewAsync(record.Id, true, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(readable.Error, Is.Null);
            Assert.That(reread.Error, Is.Not.Null, "relecture exigée en échec : l'erreur, pas la vue d'avant");
        });
    }

    private static (DatacenterRecord Record, IInventoryService Inventory, CephService Service) Readable(WebApplication fake)
    {
        var record = TestData.Datacenter();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(record.Id, Arg.Any<CancellationToken>()).Returns(record);
        IReadOnlyList<NodeSummary> nodes = [new() { DatacenterId = record.Id, DatacenterName = "pve-test", Name = "pve-node-01", Status = "online" }];
        inventory.GetNodesAsync(record, Arg.Any<CancellationToken>()).Returns(nodes);
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(record).Returns(_ => DirectProxmox.Client(
            new ProxmoxConnection { DatacenterId = record.Id, DatacenterName = "pve-test", ApiUrl = "http://fake-pve.test:8006", TokenId = Token, TokenSecret = Secret },
            new HttpClient(fake.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://fake-pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover(["http://fake-pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(10)));
        return (record, inventory, Service(inventory, clients));
    }

    private static CephService Service(IInventoryService inventory, IProxmoxClientFactory clients) =>
        new(Substitute.For<IDatacenterRepository>(), inventory, clients, Substitute.For<IAccessContext>(), Substitute.For<ISettingsService>(),
            Substitute.For<ITaskTracker>(), Substitute.For<IAuditService>(), new CephNodeMemory(), Substitute.For<IJobRunner>(), TimeProvider.System,
            NullLogger<CephService>.Instance);
}
