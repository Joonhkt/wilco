using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>RAM assigned on a node: running VMs only, strict threshold, biggest VMs first.</summary>
[TestFixture]
public sealed class RamAssignedRulesTests
{
    private const long Gb = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Title_WhenOnlyOverALowerThreshold_ShouldNotSayMoreRamThanItHas", Title_WhenOnlyOverALowerThreshold_ShouldNotSayMoreRamThanItHas),
            ("Over_WhenRunningVmsExceedThePhysicalRam_ShouldReportTheNodeWithItsLargestVms", Over_WhenRunningVmsExceedThePhysicalRam_ShouldReportTheNodeWithItsLargestVms),
            ("Over_WhenManyVms_ShouldKeepOnlyTheLargestFewAndSortNodesByName", Over_WhenManyVms_ShouldKeepOnlyTheLargestFewAndSortNodesByName),
            ("Over_WhenStoppedVmsOrTemplatesWouldExceed_ShouldIgnoreThem", Over_WhenStoppedVmsOrTemplatesWouldExceed_ShouldIgnoreThem),
            ("Over_WhenTheNodeIsOfflineOrWithoutStats_ShouldSkipIt", Over_WhenTheNodeIsOfflineOrWithoutStats_ShouldSkipIt),
            ("Title_WhenOverThePhysicalRam_ShouldSayThePromisedPercentBeyondOneHundred", Title_WhenOverThePhysicalRam_ShouldSayThePromisedPercentBeyondOneHundred),
            ("Over_WhenExactlyAtTheThreshold_ShouldNotWarn", Over_WhenExactlyAtTheThreshold_ShouldNotWarn));

        void Title_WhenOnlyOverALowerThreshold_ShouldNotSayMoreRamThanItHas()
        {
            // Threshold set to 50%: 77% promised is not "more RAM given than it has".
            var over = RamAssignedRules.Over([Node("pve1", 100)], [Vm(1, "big", "pve1", 77)], 0.5).Single();
            var beyond = RamAssignedRules.Over([Node("pve2", 252)], [Vm(1, "big", "pve2", 272)], 0.5).Single();

            Assert.Multiple(() =>
            {
                Assert.That(RamAssignedRules.Title(over, 50), Is.EqualTo("pve1 : RAM promise 77 % : au-delà du seuil de 50 %"));
                Assert.That(RamAssignedRules.Detail(over), Is.EqualTo(Messages.Health_NodeRamAssignedThresholdDetail));
                Assert.That(RamAssignedRules.Title(beyond, 50), Is.EqualTo("pve2 : RAM promise 108 % : plus de RAM donnée aux VM qu'il n'en a"));
                Assert.That(RamAssignedRules.Detail(beyond), Is.EqualTo(Messages.Health_NodeRamAssignedDetail));
            });
        }

        void Over_WhenRunningVmsExceedThePhysicalRam_ShouldReportTheNodeWithItsLargestVms()
        {
            NodeSummary[] nodes = [Node("pve2", 252)];
            GuestSummary[] guests = [Vm(1, "big", "pve2", 128), Vm(2, "db", "pve2", 96), Vm(3, "web", "pve2", 48)];

            var over = RamAssignedRules.Over(nodes, guests, 1.0).Single();

            Assert.Multiple(() =>
            {
                Assert.That((over.Node, over.Assigned, over.Physical), Is.EqualTo(("pve2", 272 * Gb, 252 * Gb)));
                Assert.That(over.Ratio, Is.EqualTo(272.0 / 252).Within(1e-9));
                Assert.That(over.Largest.Select(g => g.Name), Is.EqualTo(new[] { "big", "db", "web" }));
            });
        }

        void Over_WhenManyVms_ShouldKeepOnlyTheLargestFewAndSortNodesByName()
        {
            var guests = Enumerable.Range(1, 8).Select(i => Vm(i, $"vm{i}", i % 2 == 0 ? "b" : "a", 10 + i)).ToList();

            var over = RamAssignedRules.Over([Node("b", 16), Node("a", 16)], guests, 1.0);

            Assert.Multiple(() =>
            {
                Assert.That(over.Select(o => o.Node), Is.EqualTo(new[] { "a", "b" }));
                Assert.That(over[1].Largest, Has.Count.EqualTo(4));
                Assert.That(over[0].Largest[0].Name, Is.EqualTo("vm7"));
            });
        }

        void Over_WhenStoppedVmsOrTemplatesWouldExceed_ShouldIgnoreThem()
        {
            GuestSummary[] guests = [Vm(1, "a", "pve1", 60), Vm(2, "stopped", "pve1", 200, running: false), Vm(3, "tpl", "pve1", 200, template: true)];

            Assert.That(RamAssignedRules.Over([Node("pve1", 64)], guests, 1.0), Is.Empty);
        }

        void Over_WhenTheNodeIsOfflineOrWithoutStats_ShouldSkipIt()
        {
            GuestSummary[] guests = [Vm(1, "a", "down", 500), Vm(2, "b", "blind", 500)];

            Assert.That(RamAssignedRules.Over([Node("down", 64, online: false), Node("blind", 64, stats: false)], guests, 1.0), Is.Empty);
        }

        void Title_WhenOverThePhysicalRam_ShouldSayThePromisedPercentBeyondOneHundred()
        {
            var over = RamAssignedRules.Over([Node("pve2", 252)], [Vm(1, "big", "pve2", 272)], 1.0).Single();

            Assert.That(RamAssignedRules.Title(over), Is.EqualTo("pve2 : RAM promise 108 % : plus de RAM donnée aux VM qu'il n'en a"));
        }

        void Over_WhenExactlyAtTheThreshold_ShouldNotWarn()
        {
            Assert.That(RamAssignedRules.Over([Node("pve1", 64)], [Vm(1, "a", "pve1", 64)], 1.0), Is.Empty);
        }
    }

    private static NodeSummary Node(string name, long ramGb, bool online = true, bool stats = true) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", Name = name, Status = online ? "online" : "offline", MemTotal = ramGb * Gb,
        StatsUnavailable = !stats
    };

    private static GuestSummary Vm(int id, string name, string node, long ramGb, bool running = true, bool template = false) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", VmId = id, Name = name, Node = node, Status = running ? "running" : "stopped",
        MemTotal = ramGb * Gb, IsTemplate = template
    };
}
