using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DatacenterMapTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static NodeSummary Node(string name, long used, long total, string status = "online") => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris DC1", Name = name, Status = status, MemUsed = used * Gb, MemTotal = total * Gb
    };

    private static HealthFindingDto Finding(HealthSeverity severity, string? link = null, params string[] itemLinks) => new()
    {
        Severity = severity, Category = "Nœud", Title = $"{severity} {link}", Link = link,
        Items = itemLinks.Select(l => new HealthItemDto { Label = "x", Link = l }).ToList()
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FindingsOf_WhenLinksTargetTheNodePage_ShouldKeepThemWorstFirst", FindingsOf_WhenLinksTargetTheNodePage_ShouldKeepThemWorstFirst),
            ("NodeLevel_WhenRamOrFindingsOrState_ShouldGiveTheWorst", NodeLevel_WhenRamOrFindingsOrState_ShouldGiveTheWorst),
            ("Writers_WhenStoragesTargetTheServer_ShouldGiveActiveDatacenters", Writers_WhenStoragesTargetTheServer_ShouldGiveActiveDatacenters),
            ("Ram_WhenANodeIsOffline_ShouldCountOnlineNodes", Ram_WhenANodeIsOffline_ShouldCountOnlineNodes),
            ("ColumnsAndWeight_WhenNodesVary_ShouldGrowUpToThreeColumns", ColumnsAndWeight_WhenNodesVary_ShouldGrowUpToThreeColumns),
            ("RowSizes_WhenWidthIsShort_ShouldBalanceRowsAndNeverLeaveALoneTile", RowSizes_WhenWidthIsShort_ShouldBalanceRowsAndNeverLeaveALoneTile),
            ("Spans_WhenRowsDiffer_ShouldGiveEachTileTheShareOfItsRow", Spans_WhenRowsDiffer_ShouldGiveEachTileTheShareOfItsRow),
            ("HasLongName_WhenANameExceedsTheTileFont_ShouldAskForWiderTiles", HasLongName_WhenANameExceedsTheTileFont_ShouldAskForWiderTiles),
            ("ShowsNodeLoss_WhenSingleNode_ShouldHideTheVerdict", ShowsNodeLoss_WhenSingleNode_ShouldHideTheVerdict));

        void FindingsOf_WhenLinksTargetTheNodePage_ShouldKeepThemWorstFirst()
        {
            var node = AppLinks.Node("dc1", "pve-1");
            var findings = new[]
            {
                Finding(HealthSeverity.Warning, node + "?tab=updates"),
                Finding(HealthSeverity.Critical, "/health", node),
                Finding(HealthSeverity.Critical, AppLinks.Node("dc1", "pve-10")),
                Finding(HealthSeverity.Warning, AppLinks.Node("dc2", "pve-1")),
                Finding(HealthSeverity.Info, null)
            };

            var mine = DatacenterMap.FindingsOf(findings, "dc1", "pve-1");

            Assert.Multiple(() =>
            {
                Assert.That(mine.Select(f => f.Severity), Is.EqualTo(new[] { HealthSeverity.Critical, HealthSeverity.Warning }));
                Assert.That(mine.Select(f => f.Link), Is.EqualTo(new[] { "/health", node + "?tab=updates" }), "pve-10 et l'autre datacenter ne comptent pas");
            });
        }

        void NodeLevel_WhenRamOrFindingsOrState_ShouldGiveTheWorst()
        {
            var calm = Node("a", 50, 100);
            var full = Node("b", 85, 100);

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterMap.NodeLevel(calm, 0.8, []), Is.EqualTo(MapLevel.Ok));
                Assert.That(DatacenterMap.NodeLevel(calm, 0.8, [Finding(HealthSeverity.Info)]), Is.EqualTo(MapLevel.Ok), "une information ne colore pas");
                Assert.That(DatacenterMap.NodeLevel(full, 0.8, []), Is.EqualTo(MapLevel.Warning), "RAM au-dessus du seuil");
                Assert.That(DatacenterMap.NodeLevel(calm, 0.8, [Finding(HealthSeverity.Warning)]), Is.EqualTo(MapLevel.Warning));
                Assert.That(DatacenterMap.NodeLevel(full, 0.8, [Finding(HealthSeverity.Critical)]), Is.EqualTo(MapLevel.Critical));
                Assert.That(DatacenterMap.NodeLevel(Node("c", 0, 100, "offline"), 0.8, []), Is.EqualTo(MapLevel.Critical), "hors ligne");
                Assert.That(DatacenterMap.RamOver(Node("d", 80, 100), 0.8), Is.False, "au seuil : pas au-dessus");
            });
        }

        void Writers_WhenStoragesTargetTheServer_ShouldGiveActiveDatacenters()
        {
            var server = new PbsOverviewDto
            {
                Server = new DatacenterDto { Id = "pbs1", Name = "pbs-paris", ApiUrl = "https://pbs:8007", TokenId = "t" },
                Writers =
                [
                    new PbsWriterDto { DatacenterId = "dc1", DatacenterName = "Paris", Storage = "pbs", Datastore = "backup" },
                    new PbsWriterDto { DatacenterId = "dc1", DatacenterName = "Paris", Storage = "pbs-archive", Datastore = "archive" },
                    new PbsWriterDto { DatacenterId = "dc2", DatacenterName = "Lyon", Storage = "pbs", Datastore = "backup" },
                    new PbsWriterDto { DatacenterId = "dc3", DatacenterName = "Metz", Storage = "old", Datastore = "backup", Disabled = true }
                ]
            };

            Assert.That(DatacenterMap.Writers(server), Is.EquivalentTo(new[] { "dc1", "dc2" }));
        }

        void Ram_WhenANodeIsOffline_ShouldCountOnlineNodes()
        {
            var (used, total, fraction) = DatacenterMap.Ram([Node("a", 64, 128), Node("b", 32, 128), Node("c", 100, 128, "offline")]);

            Assert.Multiple(() =>
            {
                Assert.That(used, Is.EqualTo(96 * Gb));
                Assert.That(total, Is.EqualTo(256 * Gb));
                Assert.That(fraction, Is.EqualTo(0.375).Within(1e-9));
                Assert.That(DatacenterMap.Ram([]).Fraction, Is.Zero);
            });
        }

        void RowSizes_WhenWidthIsShort_ShouldBalanceRowsAndNeverLeaveALoneTile()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterMap.RowSizes(1, 4), Is.EqualTo(new[] { 1 }), "un hôte seul : une tuile normale");
                Assert.That(DatacenterMap.RowSizes(4, 4), Is.EqualTo(new[] { 4 }));
                Assert.That(DatacenterMap.RowSizes(4, 3), Is.EqualTo(new[] { 2, 2 }), "4 : 2 + 2, pas 3 + 1");
                Assert.That(DatacenterMap.RowSizes(5, 3), Is.EqualTo(new[] { 3, 2 }));
                Assert.That(DatacenterMap.RowSizes(5, 4), Is.EqualTo(new[] { 3, 2 }), "5 : 3 + 2, pas 4 + 1");
                Assert.That(DatacenterMap.RowSizes(7, 4), Is.EqualTo(new[] { 4, 3 }));
                Assert.That(DatacenterMap.RowSizes(7, 3), Is.EqualTo(new[] { 3, 2, 2 }));
                Assert.That(DatacenterMap.RowSizes(8, 4), Is.EqualTo(new[] { 4, 4 }));
                Assert.That(DatacenterMap.RowSizes(8, 3), Is.EqualTo(new[] { 3, 3, 2 }));
                Assert.That(DatacenterMap.RowSizes(3, 2), Is.EqualTo(new[] { 1, 1, 1 }), "deux par rangée laisserait une tuile seule : une colonne");
                Assert.That(DatacenterMap.RowSizes(0, 4), Is.EqualTo(new[] { 1 }));
                for (var nodes = 2; nodes <= 24; nodes++)
                {
                    for (var perRow = 1; perRow <= DatacenterMap.MaxPerRow; perRow++)
                    {
                        var rows = DatacenterMap.RowSizes(nodes, perRow);
                        Assert.That(rows.Sum(), Is.EqualTo(nodes));
                        Assert.That(rows.Max(), Is.LessThanOrEqualTo(perRow));
                        Assert.That(rows.All(r => 12 % r == 0), Is.True, $"{nodes} hôtes sur {perRow} : rangées de {string.Join("+", rows)}");
                        if (perRow > 1)
                            Assert.That(rows.Min(), Is.GreaterThan(1).Or.EqualTo(rows.Max()), $"{nodes} hôtes sur {perRow} : tuile seule dans {string.Join("+", rows)}");
                    }
                }
            });
        }

        void Spans_WhenRowsDiffer_ShouldGiveEachTileTheShareOfItsRow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterMap.Spans(5, 3), Is.EqualTo(new[] { 4, 4, 4, 6, 6 }), "3 + 2 sur une grille de douze");
                Assert.That(DatacenterMap.Spans(4, 3), Is.EqualTo(new[] { 6, 6, 6, 6 }));
                Assert.That(DatacenterMap.Spans(1, 4), Is.EqualTo(new[] { 12 }));
            });
        }

        void HasLongName_WhenANameExceedsTheTileFont_ShouldAskForWiderTiles()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterMap.HasLongName(["pve1", "pve-host12"]), Is.False);
                Assert.That(DatacenterMap.HasLongName(["pve1", "pve-cluster-a1"]), Is.True);
                Assert.That(DatacenterMap.HasLongName([]), Is.False);
            });
        }

        void ColumnsAndWeight_WhenNodesVary_ShouldGrowUpToThreeColumns()
        {
            Assert.Multiple(() =>
            {
                Assert.That(new[] { 0, 1, 2, 3, 7 }.Select(DatacenterMap.Columns), Is.EqualTo(new[] { 1, 1, 2, 3, 3 }));
                Assert.That(DatacenterMap.Weight(1), Is.EqualTo(1.7));
                Assert.That(DatacenterMap.Weight(2), Is.EqualTo(2.4));
                Assert.That(DatacenterMap.Weight(5), Is.EqualTo(3.1));
                Assert.That(new[] { DatacenterMap.IsTall([]), DatacenterMap.IsTall([Node("a", 1, 2)]), DatacenterMap.IsTall(null) }, Is.EqualTo(new[] { false, true, true }),
                    "sans nœud visible, pas de deuxième rangée");
            });
        }

        void ShowsNodeLoss_WhenSingleNode_ShouldHideTheVerdict()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterMap.ShowsNodeLoss(1), Is.False);
                Assert.That(DatacenterMap.ShowsNodeLoss(2), Is.True);
            });
        }
    }
}
