using System.Text.Json;
using Wilco.Api.Services;
using Wilco.Demo;

namespace Wilco.Api.Tests.Services;

/// <summary>Synthetic demo history (dashboard): plausible, one snapshot per day, consistent from one day to the next.</summary>
[TestFixture]
public sealed class DashboardDemoSeederTests
{
    private static readonly DateOnly _Today = new(2026, 10, 3);

    private static readonly IReadOnlyList<DatacenterUsageSample> _Infra =
    [
        new("dc1", "Paris DC1", true, 600L << 30, 1024L << 30, 700L << 30, 10L << 40, 20L << 40),
        new("dc2", "Lyon Lab", false, 0, 0, 0, 0, 0)
    ];

    private static IReadOnlyList<UsageSnapshotData> Contents(IEnumerable<global::Wilco.Api.Data.UsageSnapshotRow> rows) =>
        rows.Select(r => JsonSerializer.Deserialize<UsageSnapshotData>(r.DataJson, UsageSnapshotData.Json)!).ToList();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Synthesize_ShouldGrowTowardsTodayAndKeepCountsConsistent", Synthesize_ShouldGrowTowardsTodayAndKeepCountsConsistent),
            ("Synthesize_ShouldGiveOneSnapshotPerDayForTheLast90DaysBeforeToday", Synthesize_ShouldGiveOneSnapshotPerDayForTheLast90DaysBeforeToday),
            ("Synthesize_WithoutLabo_ShouldUseAPlausibleBase", Synthesize_WithoutLabo_ShouldUseAPlausibleBase),
            ("StopAsync_WhenTheHostStopsAfterDisposingIt_ShouldNotThrow", StopAsync_WhenTheHostStopsAfterDisposingIt_ShouldNotThrow),
            ("Synthesize_ShouldBeReproducible", Synthesize_ShouldBeReproducible));

        void Synthesize_ShouldGrowTowardsTodayAndKeepCountsConsistent()
        {
            var data = Contents(DashboardDemoSeeder.Synthesize(_Today, _Infra, 10, 5, 80 * 1024));
            var labo = data.Select(d => d.Labo!).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(labo[0].RamMb, Is.LessThan(labo[^1].RamMb), "usage en hausse sur trois mois");
                Assert.That(labo[^1].RamMb, Is.InRange(70 * 1024, 90 * 1024), "aboutit à l'état réel de la démo");
                Assert.That(labo.Select(l => l.Deleted), Has.All.GreaterThanOrEqualTo(0));
                Assert.That(labo.Select(l => l.Environments), Has.All.GreaterThanOrEqualTo(1));
                Assert.That(data.Select(d => d.Datacenters.Select(dc => dc.Id)), Has.All.EqualTo(new[] { "dc1" }), "un datacenter injoignable n'a pas d'historique");
            });
        }

        void Synthesize_ShouldGiveOneSnapshotPerDayForTheLast90DaysBeforeToday()
        {
            var rows = DashboardDemoSeeder.Synthesize(_Today, _Infra, 10, 5, 80 * 1024);

            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(90));
                Assert.That(rows.Select(r => r.Day), Is.Unique.And.Ordered);
                Assert.That(rows[0].Day, Is.EqualTo(_Today.AddDays(-90)));
                Assert.That(rows[^1].Day, Is.EqualTo(_Today.AddDays(-1)), "l'instantané du jour est pris par le service, pas inventé");
            });
        }

        void Synthesize_WithoutLabo_ShouldUseAPlausibleBase()
        {
            var labo = Contents(DashboardDemoSeeder.Synthesize(_Today, [], 0, 0, 0)).Select(d => d.Labo!).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(labo[^1].Environments, Is.InRange(9, 15), "12 environnements de base");
                Assert.That(labo[^1].People, Is.GreaterThan(0));
                Assert.That(labo[^1].RamMb, Is.GreaterThan(0));
            });
        }

        void StopAsync_WhenTheHostStopsAfterDisposingIt_ShouldNotThrow()
        {
            // Host stopped a second time after the services are released (end of the API, WebApplicationFactory): no fatal stop.
            var seeder = new DashboardDemoSeeder(Substitute.For<Microsoft.EntityFrameworkCore.IDbContextFactory<global::Wilco.Api.Data.WilcoDbContext>>(),
                Substitute.For<IRightsService>(), Substitute.For<IDashboardLayoutService>(), Substitute.For<global::Wilco.Api.Data.IDatacenterRepository>(),
                Substitute.For<IInventoryService>(), Microsoft.Extensions.Options.Options.Create(new global::Wilco.Api.Configuration.WilcoOptions()),
                TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<DashboardDemoSeeder>.Instance);
            seeder.Dispose();

            Assert.That(() => seeder.StopAsync(CancellationToken.None), Throws.Nothing);
        }

        void Synthesize_ShouldBeReproducible()
        {
            var first = DashboardDemoSeeder.Synthesize(_Today, _Infra, 10, 5, 80 * 1024).Select(r => r.DataJson).ToList();
            var second = DashboardDemoSeeder.Synthesize(_Today, _Infra, 10, 5, 80 * 1024).Select(r => r.DataJson).ToList();

            Assert.That(second, Is.EqualTo(first), "graine fixe : la démo montre toujours la même histoire");
        }
    }
}
