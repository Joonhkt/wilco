using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Page of a node, "map" view: intensity of the VM tiles, level of a storage, cluster map, nearest certificate.</summary>
[TestFixture]
public sealed class NodePlanRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks (5)", () => ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks(5)),
            ("ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks (8)", () => ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks(8)),
            ("ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks (9)", () => ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks(9)),
            ("ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap (1)", () => ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap(1)),
            ("ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap (2)", () => ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap(2)),
            ("ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap (3)", () => ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap(3)),
            ("ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap (5)", () => ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap(5)),
            ("ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap (9)", () => ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap(9)),
            ("Now_WhenTheNodeIsOfflineOrWithoutStats_ShouldSayUnknownRatherThanZero", Now_WhenTheNodeIsOfflineOrWithoutStats_ShouldSayUnknownRatherThanZero),
            ("GuestsTile_WhenTheCallerSeesPartOfTheNode_ShouldCountTheWholeNodeAndTheirShare", GuestsTile_WhenTheCallerSeesPartOfTheNode_ShouldCountTheWholeNodeAndTheirShare),
            ("TopCpu_ShouldRankByVcpuAtPeakAndFillBarsWithTheShareOfItsVcpus", TopCpu_ShouldRankByVcpuAtPeakAndFillBarsWithTheShareOfItsVcpus),
            ("ClusterLinks_WhenUpToFourNodes_ShouldLinkEveryPairThenOnlyTheRing", ClusterLinks_WhenUpToFourNodes_ShouldLinkEveryPairThenOnlyTheRing),
            ("ClusterLayout_WhenThreeNodes_ShouldKeepTheNameOrderAndOnlyEnlargeTheCurrentOne", ClusterLayout_WhenThreeNodes_ShouldKeepTheNameOrderAndOnlyEnlargeTheCurrentOne),
            ("ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap (2)", () => ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap(2)),
            ("ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap (3)", () => ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap(3)),
            ("ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap (4)", () => ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap(4)),
            ("NearestExpiry_WhenSeveralCertificates_ShouldGiveTheOneThatExpiresFirst", NearestExpiry_WhenSeveralCertificates_ShouldGiveTheOneThatExpiresFirst),
            ("ClusterLayout_WhenTheCurrentNodeIsUnknown_ShouldStartWithTheFirstOneUnhighlighted", ClusterLayout_WhenTheCurrentNodeIsUnknown_ShouldStartWithTheFirstOneUnhighlighted),
            ("ClusterLayout_WhenAnotherNodeIsOpened_ShouldKeepEveryNodeAtTheSamePlace", ClusterLayout_WhenAnotherNodeIsOpened_ShouldKeepEveryNodeAtTheSamePlace),
            ("TopRam_ShouldUseThePeakFractionOfTheAllocatedRam", TopRam_ShouldUseThePeakFractionOfTheAllocatedRam),
            ("""StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel (0.40, "ok")""", () => StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel(0.40, "ok")),
            ("""StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel (0.85, "warning")""", () => StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel(0.85, "warning")),
            ("""StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel (0.949, "warning")""", () => StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel(0.949, "warning")),
            ("""StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel (0.95, "critical")""", () => StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel(0.95, "critical")),
            ("StorageLevel_WhenThresholdsAreUnset_ShouldStayOk", StorageLevel_WhenThresholdsAreUnset_ShouldStayOk),
            ("ClusterLayout_WhenNamesHaveNumbers_ShouldSortThemNaturally", ClusterLayout_WhenNamesHaveNumbers_ShouldSortThemNaturally),
            ("NearestExpiry_WhenNoDate_ShouldBeNull", NearestExpiry_WhenNoDate_ShouldBeNull),
            ("ClusterLayout_WhenNoNode_ShouldBeEmpty", ClusterLayout_WhenNoNode_ShouldBeEmpty),
            ("""ShortDevice_ShouldDropTheDevPrefix ("/dev/nvme0n1", "nvme0n1")""", () => ShortDevice_ShouldDropTheDevPrefix("/dev/nvme0n1", "nvme0n1")),
            ("""ShortDevice_ShouldDropTheDevPrefix ("/dev/sda", "sda")""", () => ShortDevice_ShouldDropTheDevPrefix("/dev/sda", "sda")),
            ("""ShortDevice_ShouldDropTheDevPrefix ("sdb", "sdb")""", () => ShortDevice_ShouldDropTheDevPrefix("sdb", "sdb")),
            ("""Svg_ShouldUseADotWhateverTheCulture (12.5, "12.5")""", () => Svg_ShouldUseADotWhateverTheCulture(12.5, "12.5")),
            ("""Svg_ShouldUseADotWhateverTheCulture (130.0, "130")""", () => Svg_ShouldUseADotWhateverTheCulture(130.0, "130")),
            ("""Svg_ShouldUseADotWhateverTheCulture (0.123, "0.12")""", () => Svg_ShouldUseADotWhateverTheCulture(0.123, "0.12")));

        void ClusterLayout_WhenManyNodes_ShouldKeepEachNameOffTheOtherDisks(int count)
        {
            var nodes = Enumerable.Range(1, count).Select(i => $"metzh{i}").ToList();

            foreach (var current in nodes)
            {
                var spots = NodePlanRules.ClusterLayout(nodes, current);
                var names = spots.Select(NodePlanRules.NameBox).ToList();
                for (var i = 0; i < spots.Count; i++)
                {
                    var (left, top, right, bottom) = names[i];
                    var hidden = spots.Where(other => other != spots[i] && other.X + other.Radius > left && other.X - other.Radius < right &&
                                                      other.Y + other.Radius > top && other.Y - other.Radius < bottom).Select(o => o.Name).ToList();
                    var crossed = names.Where((other, j) => j != i && other.Left < right && other.Right > left && other.Top < bottom && other.Bottom > top).ToList();
                    Assert.That(hidden, Is.Empty, $"nom de {spots[i].Name} sous un autre nœud (fiche de {current})");
                    Assert.That(crossed, Is.Empty, $"nom de {spots[i].Name} sur un autre nom (fiche de {current})");
                    Assert.That(left >= 0 && right <= NodePlanRules.MapWidth && top >= 0 && bottom <= NodePlanRules.MapHeight, Is.True,
                        $"nom de {spots[i].Name} hors du plan");
                }
            }
        }

        void ClusterLayout_WhateverTheClusterSize_ShouldKeepDisksAndNamesInsideTheMapWithoutOverlap(int count)
        {
            var nodes = Enumerable.Range(1, count).Select(i => $"pve-node-{i:00}").ToList();

            var spots = NodePlanRules.ClusterLayout(nodes, "pve-01");

            Assert.Multiple(() =>
            {
                Assert.That(spots, Has.Count.EqualTo(count));
                Assert.That(spots.All(s => s.X - s.Radius >= 0 && s.X + s.Radius <= NodePlanRules.MapWidth), Is.True, "dans la largeur");
                Assert.That(spots.All(s => s.Y - s.Radius >= 0 && s.Y + s.Radius + 12 <= NodePlanRules.MapHeight), Is.True, "dans la hauteur, nom compris");
                for (var i = 0; i < spots.Count; i++)
                {
                    for (var j = i + 1; j < spots.Count; j++)
                    {
                        var distance = Math.Sqrt(Math.Pow(spots[i].X - spots[j].X, 2) + Math.Pow(spots[i].Y - spots[j].Y, 2));
                        Assert.That(distance, Is.GreaterThan(spots[i].Radius + spots[j].Radius), $"{spots[i].Name} et {spots[j].Name} se touchent");
                    }
                }
            });
        }

        void Now_WhenTheNodeIsOfflineOrWithoutStats_ShouldSayUnknownRatherThanZero()
        {
            var offline = new NodeSummary { DatacenterId = "dc", DatacenterName = "DC", Name = "pve3", Status = "offline", MemTotal = 128L << 30, CpuCores = 64 };
            var blind = new NodeSummary { DatacenterId = "dc", DatacenterName = "DC", Name = "pve2", Status = "online", StatsUnavailable = true };
            var up = new NodeSummary { DatacenterId = "dc", DatacenterName = "DC", Name = "pve1", Status = "online", CpuUsage = 0.2, MemUsed = 32L << 30, MemTotal = 128L << 30, CpuCores = 64 };

            Assert.Multiple(() =>
            {
                Assert.That(NodePlanRules.Now(offline, null), Is.EqualTo(((double?)null, (long?)null, 128L << 30, 64)), "fiche d'un nœud hors ligne : « — », pas 0 %");
                Assert.That(NodePlanRules.Now(blind, null).Cpu, Is.Null);
                Assert.That(NodePlanRules.Now(up, null), Is.EqualTo(((double?)0.2, (long?)(32L << 30), 128L << 30, 64)));
                Assert.That(NodePlanRules.Now(up, new NodeStatusDto { CpuUsage = 0.5, MemUsed = 1, MemTotal = 2, Threads = 8 }), Is.EqualTo(((double?)0.5, (long?)1, 2L, 8)),
                    "le statut lu à l'instant d'abord");
            });
        }

        // Page of a member "5 VM and CT, including 1 of yours", like the wizard and the Datacenters card.
        void GuestsTile_WhenTheCallerSeesPartOfTheNode_ShouldCountTheWholeNodeAndTheirShare()
        {
            var node = new NodeSummary { DatacenterId = "dc", DatacenterName = "DC", Name = "pve2", Status = "online", GuestCount = 5, RunningGuestCount = 3 };

            Assert.Multiple(() =>
            {
                Assert.That(NodePlanRules.GuestsTile(node, false, 1, 1), Is.EqualTo((5, 3, (int?)1)));
                Assert.That(NodePlanRules.GuestsTile(node, true, 4, 2), Is.EqualTo((4, 2, (int?)null)), "datacenter entier : ses VM, jamais « à vous »");
            });
        }

        void TopCpu_ShouldRankByVcpuAtPeakAndFillBarsWithTheShareOfItsVcpus()
        {
            GuestSummary Vm(int id, double? peak, double now, int cores, bool template = false) => new()
            {
                DatacenterId = "dc1", DatacenterName = "Paris", VmId = id, Name = $"vm{id}", Status = "running", CpuPeak = peak, CpuUsage = now,
                CpuCores = cores, IsTemplate = template
            };

            var top = NodePlanRules.TopCpu([Vm(1, 0.5, 0.1, 4), Vm(2, null, 0.25, 16), Vm(3, 0.9, 0.9, 8, template: true), Vm(4, 0, 0, 2)], 5);

            Assert.Multiple(() =>
            {
                Assert.That(top.Select(t => t.Guest.VmId), Is.EqualTo(new[] { 2, 1 }), "4 vCPU contre 2 ; ni modèle ni VM sans charge");
                Assert.That(top.Select(t => t.Ratio), Is.EqualTo(new[] { 0.25, 0.5 }), "4 vCPU sur 16, 2 sur 4");
            });
        }

        void ClusterLinks_WhenUpToFourNodes_ShouldLinkEveryPairThenOnlyTheRing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodePlanRules.ClusterLinks(1), Is.Empty);
                Assert.That(NodePlanRules.ClusterLinks(2), Is.EqualTo(new[] { (0, 1) }));
                Assert.That(NodePlanRules.ClusterLinks(3), Is.EqualTo(new[] { (0, 1), (0, 2), (1, 2) }));
                Assert.That(NodePlanRules.ClusterLinks(4), Has.Count.EqualTo(6));
                Assert.That(NodePlanRules.ClusterLinks(6), Is.EqualTo(new[] { (0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (5, 0) }));
            });
        }

        void ClusterLayout_WhenThreeNodes_ShouldKeepTheNameOrderAndOnlyEnlargeTheCurrentOne()
        {
            var spots = NodePlanRules.ClusterLayout(["pve-03", "pve-01", "pve-02"], "pve-02");

            Assert.Multiple(() =>
            {
                Assert.That(spots.Select(s => s.Name), Is.EqualTo(new[] { "pve-01", "pve-02", "pve-03" }));
                Assert.That(spots.Single(s => s.Current).Name, Is.EqualTo("pve-02"));
                Assert.That(spots[1].Radius, Is.GreaterThan(spots[0].Radius));
                Assert.That(spots[0].X, Is.LessThan(NodePlanRules.MapWidth / 2), "le premier par nom en bas à gauche");
            });
        }

        void ClusterLayout_WhenNamesAreLong_ShouldKeepEachWholeNameInsideTheMap(int count)
        {
            var nodes = Enumerable.Range(1, count).Select(i => $"pve-node-{i:00}").ToList();

            var names = NodePlanRules.ClusterLayout(nodes, nodes[0]).Select(NodePlanRules.NameBox).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(names.All(n => n.Right - n.Left >= 10 * 7), Is.True, "toute la largeur du nom");
                Assert.That(names.All(n => n.Left >= 0 && n.Right <= NodePlanRules.MapWidth), Is.True, "aucun nom rogné");
            });
        }

        void NearestExpiry_WhenSeveralCertificates_ShouldGiveTheOneThatExpiresFirst()
        {
            var nearest = NodePlanRules.NearestExpiry(
            [
                new NodeCertificateDto { Filename = "pve-root-ca.pem", DaysLeft = 3400 },
                new NodeCertificateDto { Filename = "pveproxy-ssl.pem", DaysLeft = 12 },
                new NodeCertificateDto { Filename = "sans-date.pem" }
            ]);

            Assert.That(nearest?.Filename, Is.EqualTo("pveproxy-ssl.pem"));
        }

        void ClusterLayout_WhenTheCurrentNodeIsUnknown_ShouldStartWithTheFirstOneUnhighlighted()
        {
            var spots = NodePlanRules.ClusterLayout(["a", "b"], "z");

            Assert.Multiple(() =>
            {
                Assert.That(spots.Select(s => s.Name), Is.EqualTo(new[] { "a", "b" }));
                Assert.That(spots.Select(s => s.Current), Has.All.False);
            });
        }

        void ClusterLayout_WhenAnotherNodeIsOpened_ShouldKeepEveryNodeAtTheSamePlace()
        {
            string[] nodes = ["pve-node-11", "pve-node-12", "pve-node-13", "pve-node-19"];

            var places = nodes.Select(current => NodePlanRules.ClusterLayout(nodes, current).ToDictionary(s => s.Name, s => (s.X, s.Y))).ToList();

            Assert.That(places.Skip(1), Has.All.EqualTo(places[0]));
        }

        void TopRam_ShouldUseThePeakFractionOfTheAllocatedRam()
        {
            var a = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 1, Name = "a", MemPeak = 0.5, MemTotal = 16L << 30, MemUsed = 1L << 30 };
            var b = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 2, Name = "b", MemTotal = 32L << 30, MemUsed = 4L << 30 };

            Assert.That(NodePlanRules.TopRam([a, b], 1).Single().Guest.VmId, Is.EqualTo(1), "8 Gio au plus haut contre 4 Gio à l'instant");
        }

        void StorageLevel_WhenRatioCrossesTheHealthThresholds_ShouldGiveItsLevel(double ratio, string expected) =>
            Assert.That(NodePlanRules.StorageLevel(ratio, 85, 95), Is.EqualTo(expected));

        void StorageLevel_WhenThresholdsAreUnset_ShouldStayOk() =>
            Assert.That(NodePlanRules.StorageLevel(0.99, 0, 0), Is.EqualTo("ok"));

        void ClusterLayout_WhenNamesHaveNumbers_ShouldSortThemNaturally() =>
            Assert.That(NodePlanRules.ClusterLayout(["pve-node-11", "pve-node-2", "pve-node-1"], "pve-node-2").Select(s => s.Name), Is.EqualTo(new[] { "pve-node-1", "pve-node-2", "pve-node-11" }));

        void NearestExpiry_WhenNoDate_ShouldBeNull() =>
            Assert.That(NodePlanRules.NearestExpiry([new NodeCertificateDto { Filename = "a.pem" }]), Is.Null);

        void ClusterLayout_WhenNoNode_ShouldBeEmpty() => Assert.That(NodePlanRules.ClusterLayout([], "pve"), Is.Empty);

        void ShortDevice_ShouldDropTheDevPrefix(string devPath, string expected) => Assert.That(NodePlanRules.ShortDevice(devPath), Is.EqualTo(expected));

        void Svg_ShouldUseADotWhateverTheCulture(double value, string expected) => Assert.That(NodePlanRules.Svg(value), Is.EqualTo(expected));
    }
}
