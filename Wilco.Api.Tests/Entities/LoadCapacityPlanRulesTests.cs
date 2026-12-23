using Entities.Models;
using Entities.Resources;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LoadCapacityPlanRulesTests
{
    private static LoadCapacityDto Capacity() => new()
    {
        Concurrency =
        [
            new LoadConcurrencyDto { Node = null, Threads = 64, HostThreadsP95 = 48 },
            new LoadConcurrencyDto { Node = "pve1", Threads = 32, HostThreadsP95 = 30 },
            new LoadConcurrencyDto { Node = "pve2", Threads = 32, HostThreadsP95 = 18 }
        ],
        N1 = new LoadN1Dto { Node = "pve1", CpuUsedP95 = 48 },
        Health = [new LoadNodeHealthDto { Node = "pve1", CpuModel = "Xeon Gold 6330" }, new LoadNodeHealthDto { Node = "pve2" }]
    };

    private static readonly LoadCpuTargetDto _Epyc = new() { Node = "pve1", Model = "EPYC 7543P", Cores = 32, Threads = 64 };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Snapshot_WhenCapacityRead_ShouldKeepAggregatesOnly", Snapshot_WhenCapacityRead_ShouldKeepAggregatesOnly),
            ("Compare_WhenReferenceStored_ShouldGiveReferenceAndCurrentPerMeasure", Compare_WhenReferenceStored_ShouldGiveReferenceAndCurrentPerMeasure),
            ("Projection_WhenTargetThreadsSet_ShouldRecomputeChargeMarginAndN1", Projection_WhenTargetThreadsSet_ShouldRecomputeChargeMarginAndN1),
            ("Apply_WhenTargetSet_ShouldFillTargetThreadsAndHealth", Apply_WhenTargetSet_ShouldFillTargetThreadsAndHealth),
            ("Projection_WhenN1LoadAboveCpuThresholdButWithinThreads_ShouldFitLikeTheN1Tile", Projection_WhenN1LoadAboveCpuThresholdButWithinThreads_ShouldFitLikeTheN1Tile),
            ("Projection_WhenNoTarget_ShouldBeNull", Projection_WhenNoTarget_ShouldBeNull));

        void Snapshot_WhenCapacityRead_ShouldKeepAggregatesOnly()
        {
            var dc = new LoadDatacenterDto
            {
                DatacenterId = "a", DatacenterName = "A",
                Capacity = new LoadCapacityDto
                {
                    Axes = [new LoadFillDto { Axis = LoadAxis.Cpu, P95 = 55 }, new LoadFillDto { Axis = LoadAxis.Iowait, P95 = 3 }],
                    Hosts = [new LoadCapacityHostDto { Node = "pve1", Axes = [new LoadFillDto { Axis = LoadAxis.Ram, P95 = 81 }] }]
                }
            };

            var snapshot = LoadCapacityPlanRules.Snapshot(dc);

            Assert.Multiple(() =>
            {
                Assert.That((snapshot.Cluster.CpuP95, snapshot.Cluster.IowaitP95, snapshot.Cluster.RamP95), Is.EqualTo(((double?)55, (double?)3, (double?)null)));
                Assert.That(snapshot.Nodes.Single().Figures.RamP95, Is.EqualTo(81));
                Assert.That(snapshot.Cluster.Limits, Is.Zero);
            });
        }

        void Compare_WhenReferenceStored_ShouldGiveReferenceAndCurrentPerMeasure()
        {
            var before = new LoadCapacitySnapshot(new LoadSnapshotFigures(60, 70, 4, 2, 3), [new LoadSnapshotNode("pve1", new LoadSnapshotFigures(80, 75, 6, 3, 2))]);
            var now = new LoadCapacitySnapshot(new LoadSnapshotFigures(45, 70.04, 2, 1, 1), [new LoadSnapshotNode("pve2", new LoadSnapshotFigures(40, 50, 1, 0, 0))]);
            var saved = new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);

            var reference = LoadCapacityPlanRules.Compare(new LoadStoredReference(saved, "jules@example.com", "month", "MAX", before), now);

            var cpu = reference.Rows.Single(r => r.Node is null && r.Measure == Messages.Load_Reference_Cpu);
            Assert.Multiple(() =>
            {
                Assert.That(reference.SavedAt, Is.EqualTo(saved));
                Assert.That((cpu.Reference, cpu.Current), Is.EqualTo(((double?)60, (double?)45)));
                Assert.That(reference.Rows.Single(r => r.Node is null && r.Measure == Messages.Load_Reference_Ram).Current, Is.EqualTo(70), "arrondi au dixième");
                Assert.That(reference.Rows.Single(r => r.Node is null && r.Measure == Messages.Load_Reference_Limits).Reference, Is.EqualTo(3));
                Assert.That(reference.Rows.Where(r => r.Node == "pve1").All(r => r.Current is null), Is.True, "nœud retiré : courant inconnu");
                Assert.That(reference.Rows.Where(r => r.Node == "pve2").All(r => r.Reference is null), Is.True, "nœud ajouté : référence inconnue");
                Assert.That(reference.Rows.Any(r => r.Node is not null && r.Measure == Messages.Load_Reference_Limits), Is.False);
            });
        }

        void Projection_WhenTargetThreadsSet_ShouldRecomputeChargeMarginAndN1()
        {
            var projection = LoadCapacityPlanRules.Projection(Capacity(), new Dictionary<string, LoadCpuTargetDto> { ["pve1"] = _Epyc });

            Assert.That(projection, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(projection!.Threads, Is.EqualTo(64));
                Assert.That(projection.TargetThreads, Is.EqualTo(96), "nœud sans cible : ses threads actuels");
                Assert.That(projection.Percent, Is.EqualTo(75).Within(0.01));
                Assert.That(projection.TargetPercent, Is.EqualTo(50).Within(0.01));
                Assert.That(projection.Margin, Is.EqualTo(28.8).Within(0.01), "96 × 80 % − 48");
                Assert.That(projection.N1Node, Is.EqualTo("pve1"));
                Assert.That(projection.N1Percent, Is.EqualTo(150).Within(0.01), "48 threads sur les 32 de pve2");
                Assert.That(projection.N1Fits, Is.False);
            });
        }

        void Apply_WhenTargetSet_ShouldFillTargetThreadsAndHealth()
        {
            var dc = new LoadDatacenterDto { DatacenterId = "a", DatacenterName = "A", Capacity = Capacity() };

            var capacity = LoadCapacityPlanRules.Apply(dc, [_Epyc], null).Capacity!;

            Assert.Multiple(() =>
            {
                Assert.That(capacity.CpuSplit.TargetThreads, Is.EqualTo(96));
                Assert.That(capacity.Health.Single(h => h.Node == "pve1").CpuTarget, Is.EqualTo("EPYC 7543P"));
                Assert.That(capacity.Health.Single(h => h.Node == "pve2").CpuTarget, Is.Null);
                Assert.That(capacity.CpuTargets, Has.Count.EqualTo(1));
                Assert.That(capacity.Reference, Is.Null);
            });
        }

        void Projection_WhenN1LoadAboveCpuThresholdButWithinThreads_ShouldFitLikeTheN1Tile()
        {
            var capacity = Capacity() with { N1 = new LoadN1Dto { Node = "pve1", CpuUsedP95 = 28 } };

            var projection = LoadCapacityPlanRules.Projection(capacity, new Dictionary<string, LoadCpuTargetDto> { ["pve1"] = _Epyc });

            Assert.That(projection!.N1Percent, Is.EqualTo(87.5).Within(0.01), "28 threads sur les 32 de pve2, au-dessus du seuil CPU");
            Assert.That(projection.N1Fits, Is.True, "même règle que la tuile : les threads utilisés tiennent dans les threads restants");
        }

        void Projection_WhenNoTarget_ShouldBeNull() =>
            Assert.That(LoadCapacityPlanRules.Projection(Capacity(), new Dictionary<string, LoadCpuTargetDto>()), Is.Null);
    }
}
