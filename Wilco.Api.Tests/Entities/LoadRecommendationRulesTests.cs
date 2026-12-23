using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports › Load › Recommendations: each rule, its thresholds, the missing data, sorting and counts.</summary>
[TestFixture]
public sealed class LoadRecommendationRulesTests
{
    private static readonly LoadRecommendationThresholds _Thresholds = new();

    private static LoadDatacenterDto Dc(LoadCephDto? ceph = null, IReadOnlyList<LoadHostDto>? hosts = null, IReadOnlyList<LoadCpuGuestDto>? guests = null,
        IReadOnlyList<LoadMemoryNodeDto>? memory = null, string[]? nodes = null) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Prod", Ceph = ceph ?? new LoadCephDto(), Hosts = hosts ?? [], CpuGuests = guests ?? [], MemoryNodes = memory ?? [],
        Nodes = [.. (nodes ?? []).Select(n => new LoadVcpuDto { Node = n })]
    };

    private static LoadCephDto Ceph(IReadOnlyList<LoadCephHostDto>? hosts = null, IReadOnlyList<LoadCephPoolDto>? pools = null, IReadOnlyList<LoadCephOsdDto>? osds = null) =>
        new() { Installed = true, Health = "HEALTH_OK", Hosts = hosts ?? [], Pools = pools ?? [], Osds = osds ?? [] };

    private static LoadCephHostDto CephHost(string name, int osds, double fill) => new() { Name = name, Osds = osds, Total = 1000, Used = (long)(fill * 1000) };

    private static IReadOnlyList<LoadRecommendation> Run(LoadDatacenterDto dc, LoadRecommendationThresholds? thresholds = null, bool allNodes = true)
    {
        using var _ = new CultureScope("fr-FR");
        return LoadRecommendationRules.Compute(dc, thresholds ?? _Thresholds, allNodes);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compute_WhenRamGapAboveHealthThreshold_ShouldProposeTheRebalanceTool", Compute_WhenRamGapAboveHealthThreshold_ShouldProposeTheRebalanceTool),
            ("Compute_WhenVmsHaveMoreVcpusThanPeak_ShouldCountThemAndNameTheBiggestGain", Compute_WhenVmsHaveMoreVcpusThanPeak_ShouldCountThemAndNameTheBiggestGain),
            ("Compute_WhenSeveralRules_ShouldPutTheMostImportantFirstAndDoneLast", Compute_WhenSeveralRules_ShouldPutTheMostImportantFirstAndDoneLast),
            ("Compute_WhenPoolOnMixedClassesWithoutDeviceClass_ShouldAskForOneRulePerClass", Compute_WhenPoolOnMixedClassesWithoutDeviceClass_ShouldAskForOneRulePerClass),
            ("Compute_WhenCephHostsAboveThreshold_ShouldNameThemWithTheNearfullMargin", Compute_WhenCephHostsAboveThreshold_ShouldNameThemWithTheNearfullMargin),
            ("Compute_WhenThreeCopiesOnThreeOsdHostsAndOneNodeWithoutOsd_ShouldAskForOsdsThere", Compute_WhenThreeCopiesOnThreeOsdHostsAndOneNodeWithoutOsd_ShouldAskForOsdsThere),
            ("Names_WhenSeveral_ShouldJoinWithCommasAndEt", Names_WhenSeveral_ShouldJoinWithCommasAndEt),
            ("Compute_WhenRamGapUnderThresholdOrOneNode_ShouldProduceNothing", Compute_WhenRamGapUnderThresholdOrOneNode_ShouldProduceNothing),
            ("Compute_WhenOsdLatencyHigh_ShouldNameTheSlowOsd", Compute_WhenOsdLatencyHigh_ShouldNameTheSlowOsd),
            ("Compute_WhenThreeCopiesOnFourOsdHosts_ShouldBeDone", Compute_WhenThreeCopiesOnFourOsdHosts_ShouldBeDone),
            ("Compute_WhenNodeFilterSet_ShouldNotJudgeNodesWithoutOsd", Compute_WhenNodeFilterSet_ShouldNotJudgeNodesWithoutOsd),
            ("Compute_WhenNodeIowaitAboveThreshold_ShouldNameTheWorstNode", Compute_WhenNodeIowaitAboveThreshold_ShouldNameTheWorstNode),
            ("Compute_WhenEveryPoolHasItsClass_ShouldBeDone", Compute_WhenEveryPoolHasItsClass_ShouldBeDone),
            ("Compute_WhenCephUnreadable_ShouldProduceNothing", Compute_WhenCephUnreadable_ShouldProduceNothing),
            ("Compute_WhenSingleDeviceClass_ShouldProduceNoClassRecommendation", Compute_WhenSingleDeviceClass_ShouldProduceNoClassRecommendation),
            ("Compute_WhenOsdLatencyUnderThreshold_ShouldProduceNothing", Compute_WhenOsdLatencyUnderThreshold_ShouldProduceNothing),
            ("Compute_WhenCephHostsBelowThreshold_ShouldProduceNothing", Compute_WhenCephHostsBelowThreshold_ShouldProduceNothing),
            ("Compute_WhenCephThresholdSettingLowered_ShouldUseIt", Compute_WhenCephThresholdSettingLowered_ShouldUseIt),
            ("Compute_WhenIowaitMissing_ShouldProduceNothing", Compute_WhenIowaitMissing_ShouldProduceNothing),
            ("NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin (2.6, 25, 4)", () => NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin(2.6, 25, 4)),
            ("NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin (0, 25, 1)", () => NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin(0, 25, 1)),
            ("NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin (4.0, 0, 4)", () => NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin(4.0, 0, 4)),
            ("NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin (3.9, 25, 5)", () => NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin(3.9, 25, 5)),
            ("Compute_WhenDatacenterUnreadable_ShouldProduceNothing", Compute_WhenDatacenterUnreadable_ShouldProduceNothing),
            ("Compute_WhenNoCpuData_ShouldProduceNothing", Compute_WhenNoCpuData_ShouldProduceNothing));

        void Compute_WhenRamGapAboveHealthThreshold_ShouldProposeTheRebalanceTool()
        {
            var dc = Dc(memory:
            [
                new LoadMemoryNodeDto { Node = "pve-node-11", HostTotal = 100, HostPeak = 80 }, new LoadMemoryNodeDto { Node = "pve-node-19", HostTotal = 100, HostPeak = 64 }
            ]);

            var rec = Run(dc).Single(r => r.Id == "ram-spread");

            Assert.Multiple(() =>
            {
                Assert.That(rec.Finding, Does.Contain("16"));
                Assert.That(rec.Gesture, Does.Contain("pve-node-11 vers pve-node-19"));
                Assert.That(rec.Link.Kind, Is.EqualTo(LoadRecLinkKind.Tool));
                Assert.That(rec.Link.Target, Is.EqualTo(ToolIds.Rebalance));
            });
        }

        void Compute_WhenVmsHaveMoreVcpusThanPeak_ShouldCountThemAndNameTheBiggestGain()
        {
            var dc = Dc(guests:
            [
                new LoadCpuGuestDto { VmId = 1, Name = "vm-win1", VCpus = 8, PeakCores = 2.6 }, new LoadCpuGuestDto { VmId = 2, Name = "db-demo1", VCpus = 4, PeakCores = 1 },
                new LoadCpuGuestDto { VmId = 3, Name = "web-demo1", VCpus = 4, PeakCores = 3.9 }, new LoadCpuGuestDto { VmId = 4, Name = "mono", VCpus = 1, PeakCores = 0.1 }
            ]);

            var rec = Run(dc).Single(r => r.Id == "vcpu");

            Assert.Multiple(() =>
            {
                Assert.That(rec.Axis, Is.EqualTo(LoadRecAxis.Cpu));
                Assert.That(rec.Finding, Does.StartWith("2 VM avec plus de vCPU"));
                Assert.That(rec.Gesture, Does.Contain("vm-win1 de 8 à 4"));
            });
        }

        void Compute_WhenSeveralRules_ShouldPutTheMostImportantFirstAndDoneLast()
        {
            var hosts = new[] { "a", "b", "c", "d" }.Select(n => CephHost(n, 2, 0.3)).ToList();
            hosts[0] = CephHost("a", 2, 0.9);
            var dc = Dc(Ceph(hosts, [new LoadCephPoolDto { Name = "vm", Size = 3 }]), guests: [new LoadCpuGuestDto { VmId = 1, Name = "x", VCpus = 8, PeakCores = 1 }]);
            var report = new LoadReportDto { Datacenters = [dc] };

            var all = LoadRecommendationRules.Compute(report);

            Assert.Multiple(() =>
            {
                Assert.That(all.Select(r => r.Id), Is.EqualTo(new[] { "ceph-full", "vcpu", "ceph-copies" }));
                Assert.That(LoadRecommendationRules.Counts(all), Is.EqualTo((2, 1)));
                Assert.That(LoadRecommendationRules.ByAxis(all).Select(a => a.Axis), Is.EqualTo(new[] { LoadRecAxis.Cpu, LoadRecAxis.Storage }));
            });
        }

        void Compute_WhenPoolOnMixedClassesWithoutDeviceClass_ShouldAskForOneRulePerClass()
        {
            var ceph = Ceph(pools: [new LoadCephPoolDto { Name = "vm", Size = 3 }],
                osds: [new LoadCephOsdDto { Name = "osd.0", DeviceClass = "nvme" }, new LoadCephOsdDto { Name = "osd.1", DeviceClass = "ssd" }]);
            ceph = ceph with { Hosts = [CephHost("a", 1, 0.1)] };

            var rec = Run(Dc(ceph)).Single(r => r.Id == "ceph-classes");

            Assert.Multiple(() =>
            {
                Assert.That(rec.Axis, Is.EqualTo(LoadRecAxis.Configuration));
                Assert.That(rec.State, Is.EqualTo(LoadRecState.Todo));
                Assert.That(rec.Finding, Does.Contain("pool vm").And.Contain("nvme et ssd"));
            });
        }

        void Compute_WhenCephHostsAboveThreshold_ShouldNameThemWithTheNearfullMargin()
        {
            var dc = Dc(Ceph([CephHost("pve-node-11", 3, 0.76), CephHost("pve-node-12", 3, 0.5), CephHost("pve-node-13", 3, 0.74)]), nodes: ["pve-node-11", "pve-node-12", "pve-node-13", "pve-node-19"]);

            var rec = Run(dc).Single(r => r.Id == "ceph-full");

            Assert.Multiple(() =>
            {
                Assert.That(rec.Axis, Is.EqualTo(LoadRecAxis.Storage));
                Assert.That(rec.Finding, Does.Contain("pve-node-11 et pve-node-13").And.Contain("76").And.Contain("85"));
                Assert.That(rec.Gesture, Does.Contain("pve-node-19"));
                Assert.That(rec.Link, Is.EqualTo(new LoadRecLink(LoadRecLinkKind.Section, LoadRecommendationRules.SectionCeph, "Voir Ceph")));
            });
        }

        void Compute_WhenThreeCopiesOnThreeOsdHostsAndOneNodeWithoutOsd_ShouldAskForOsdsThere()
        {
            var dc = Dc(Ceph([CephHost("pve-node-11", 2, 0.3), CephHost("pve-node-12", 2, 0.3), CephHost("pve-node-13", 2, 0.3)], [new LoadCephPoolDto { Name = "vm", Size = 3 }]),
                nodes: ["pve-node-11", "pve-node-12", "pve-node-13", "pve-node-19"]);

            var rec = Run(dc).Single(r => r.Id == "ceph-copies");

            Assert.Multiple(() =>
            {
                Assert.That(rec.State, Is.EqualTo(LoadRecState.Todo));
                Assert.That(rec.Gesture, Does.Contain("Ajouter des OSD sur pve-node-19"));
            });
        }

        void Names_WhenSeveral_ShouldJoinWithCommasAndEt()
        {
            using var _ = new CultureScope("fr-FR");

            Assert.Multiple(() =>
            {
                Assert.That(LoadRecommendationRules.Names(["a"]), Is.EqualTo("a"));
                Assert.That(LoadRecommendationRules.Names(["a", "b"]), Is.EqualTo("a et b"));
                Assert.That(LoadRecommendationRules.Names(["a", "b", "c"]), Is.EqualTo("a, b et c"));
            });
        }

        void Compute_WhenRamGapUnderThresholdOrOneNode_ShouldProduceNothing()
        {
            var close = Dc(memory: [new LoadMemoryNodeDto { Node = "a", HostTotal = 100, HostPeak = 50 }, new LoadMemoryNodeDto { Node = "b", HostTotal = 100, HostPeak = 55 }]);
            var alone = Dc(memory: [new LoadMemoryNodeDto { Node = "a", HostTotal = 100, HostPeak = 90 }]);

            Assert.Multiple(() =>
            {
                Assert.That(Run(close), Is.Empty);
                Assert.That(Run(alone), Is.Empty);
            });
        }

        void Compute_WhenOsdLatencyHigh_ShouldNameTheSlowOsd()
        {
            var ceph = Ceph(osds: [new LoadCephOsdDto { Name = "osd.4", Host = "pve-node-12", CommitLatencyMs = 45.5 }, new LoadCephOsdDto { Name = "osd.1", CommitLatencyMs = 3 }]) with
            {
                Hosts = [CephHost("pve-node-12", 1, 0.1)]
            };

            var rec = Run(Dc(ceph)).Single(r => r.Id == "ceph-latency");

            Assert.That(rec.Finding, Does.Contain("osd.4 (pve-node-12)").And.Contain("45,5"));
        }

        void Compute_WhenThreeCopiesOnFourOsdHosts_ShouldBeDone()
        {
            var hosts = new[] { "a", "b", "c", "d" }.Select(n => CephHost(n, 2, 0.3)).ToList();

            var rec = Run(Dc(Ceph(hosts, [new LoadCephPoolDto { Name = "vm", Size = 3 }]), nodes: ["a", "b", "c", "d"])).Single(r => r.Id == "ceph-copies");

            Assert.That(rec.State, Is.EqualTo(LoadRecState.Done));
        }

        void Compute_WhenNodeFilterSet_ShouldNotJudgeNodesWithoutOsd()
        {
            var dc = Dc(Ceph([CephHost("pve-node-11", 2, 0.3), CephHost("pve-node-12", 2, 0.3), CephHost("pve-node-13", 2, 0.3)], [new LoadCephPoolDto { Name = "vm", Size = 3 }]),
                nodes: ["pve-node-19"]);

            Assert.That(Run(dc, allNodes: false), Is.Empty);
        }

        void Compute_WhenNodeIowaitAboveThreshold_ShouldNameTheWorstNode()
        {
            var dc = Dc(hosts: [new LoadHostDto { Node = "pve-node-19", IowaitPeak = 0.5 }, new LoadHostDto { Node = "pve-node-12", IowaitPeak = 0.31 }, new LoadHostDto { Node = "pve-node-11", IowaitPeak = 0.1 }]);

            var rec = Run(dc).Single(r => r.Id == "iowait");

            Assert.That(rec.Finding, Does.StartWith("pve-node-19 : attente E/S jusqu'à 50").And.Contain("2 nœuds"));
        }

        void Compute_WhenEveryPoolHasItsClass_ShouldBeDone()
        {
            var ceph = Ceph(pools: [new LoadCephPoolDto { Name = "fast", Size = 3, DeviceClass = "nvme" }, new LoadCephPoolDto { Name = "slow", Size = 3, DeviceClass = "ssd" }],
                osds: [new LoadCephOsdDto { Name = "osd.0", DeviceClass = "nvme" }, new LoadCephOsdDto { Name = "osd.1", DeviceClass = "ssd" }]) with { Hosts = [CephHost("a", 1, 0.1)] };

            Assert.That(Run(Dc(ceph)).Single(r => r.Id == "ceph-classes").State, Is.EqualTo(LoadRecState.Done));
        }

        void Compute_WhenCephUnreadable_ShouldProduceNothing()
        {
            var dc = Dc(new LoadCephDto { Installed = true, Error = "injoignable", Hosts = [CephHost("pve-node-11", 3, 0.9)] });

            Assert.That(Run(dc), Is.Empty);
        }

        void Compute_WhenSingleDeviceClass_ShouldProduceNoClassRecommendation()
        {
            var ceph = Ceph(pools: [new LoadCephPoolDto { Name = "vm", Size = 3 }], osds: [new LoadCephOsdDto { Name = "osd.0", DeviceClass = "ssd" }]) with { Hosts = [CephHost("a", 1, 0.1)] };

            Assert.That(Run(Dc(ceph)).Any(r => r.Id == "ceph-classes"), Is.False);
        }

        void Compute_WhenOsdLatencyUnderThreshold_ShouldProduceNothing()
        {
            var ceph = Ceph(osds: [new LoadCephOsdDto { Name = "osd.1", CommitLatencyMs = 3 }]) with { Hosts = [CephHost("a", 1, 0.1)] };

            Assert.That(Run(Dc(ceph)), Is.Empty);
        }

        void Compute_WhenCephHostsBelowThreshold_ShouldProduceNothing() =>
            Assert.That(Run(Dc(Ceph([CephHost("pve-node-11", 3, 0.69)]))).Where(r => r.Id == "ceph-full"), Is.Empty);

        void Compute_WhenCephThresholdSettingLowered_ShouldUseIt() =>
            Assert.That(Run(Dc(Ceph([CephHost("pve-node-11", 3, 0.55)])), new LoadRecommendationThresholds { CephFullPercent = 50 }).Any(r => r.Id == "ceph-full"), Is.True);

        void Compute_WhenIowaitMissing_ShouldProduceNothing() =>
            Assert.That(Run(Dc(hosts: [new LoadHostDto { Node = "pve-node-19" }])), Is.Empty);

        void NeededVcpus_WhenPeakAndMarginGiven_ShouldRoundUpWithTheMargin(double peak, int margin, int expected) =>
            Assert.That(LoadRecommendationRules.NeededVcpus(peak, margin), Is.EqualTo(expected));

        void Compute_WhenDatacenterUnreadable_ShouldProduceNothing() =>
            Assert.That(LoadRecommendationRules.Compute(new LoadDatacenterDto { DatacenterId = "x", DatacenterName = "x", Error = "illisible" }, _Thresholds), Is.Empty);

        void Compute_WhenNoCpuData_ShouldProduceNothing() => Assert.That(Run(Dc()), Is.Empty);
    }
}
