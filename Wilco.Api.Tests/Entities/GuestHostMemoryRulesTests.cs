using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Footprint of a VM on the host: typical cases (pve-demo2 at 86% for 3.7 GB "used" by its VMs).</summary>
[TestFixture]
public sealed class GuestHostMemoryRulesTests
{
    private const long Gib = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Footprint_WhenInventoryGuests_ShouldCountRunningVmsAtTheirAllocationAndContainersAtTheirUse", Footprint_WhenInventoryGuests_ShouldCountRunningVmsAtTheirAllocationAndContainersAtTheirUse),
            ("NodeSplit_WhenCephNodeWithVms_ShouldLeaveTheSystemShare", NodeSplit_WhenCephNodeWithVms_ShouldLeaveTheSystemShare),
            ("Footprint_WhenWindowsWithoutBalloon_ShouldTakeTheAllocatedRam", Footprint_WhenWindowsWithoutBalloon_ShouldTakeTheAllocatedRam),
            ("Footprint_WhenStopped_ShouldBeZero", Footprint_WhenStopped_ShouldBeZero),
            ("Footprint_WhenContainer_ShouldTakeTheUsedRam", Footprint_WhenContainer_ShouldTakeTheUsedRam),
            ("Footprint_WhenAllocatedUnknown_ShouldTakeTheUsedRam", Footprint_WhenAllocatedUnknown_ShouldTakeTheUsedRam),
            ("NodeSplit_WhenTheHostSwaps_ShouldNeverGoNegative", NodeSplit_WhenTheHostSwaps_ShouldNeverGoNegative));

        void Footprint_WhenInventoryGuests_ShouldCountRunningVmsAtTheirAllocationAndContainersAtTheirUse()
        {
            GuestSummary Guest(GuestType type, string status) => new()
                { DatacenterId = "labo", DatacenterName = "Labo", Type = type, Status = status, MemUsed = 1 * Gib, MemTotal = 4 * Gib };
            Assert.Multiple(() =>
            {
                Assert.That(GuestHostMemoryRules.Footprint(Guest(GuestType.Qemu, "running")), Is.EqualTo(4 * Gib));
                Assert.That(GuestHostMemoryRules.Footprint(Guest(GuestType.Qemu, "paused")), Is.EqualTo(4 * Gib));
                Assert.That(GuestHostMemoryRules.Footprint(Guest(GuestType.Qemu, "stopped")), Is.Zero);
                Assert.That(GuestHostMemoryRules.Footprint(Guest(GuestType.Lxc, "running")), Is.EqualTo(1 * Gib));
            });
        }

        void NodeSplit_WhenCephNodeWithVms_ShouldLeaveTheSystemShare()
        {
            // pve-demo1: 12.2 GB used, vm-win1 (4 GB) and guac-demo (2 GB): 6.2 GB of system, cache and Ceph OSD.
            var (guests, others) = GuestHostMemoryRules.NodeSplit(12_200_000_000, [4_000_000_000, 2_000_000_000]);
            Assert.Multiple(() =>
            {
                Assert.That(guests, Is.EqualTo(6_000_000_000));
                Assert.That(others, Is.EqualTo(6_200_000_000));
            });
        }

        void Footprint_WhenWindowsWithoutBalloon_ShouldTakeTheAllocatedRam() =>
            Assert.That(GuestHostMemoryRules.Footprint(true, 1_800_000_000, 8 * Gib), Is.EqualTo(8 * Gib));

        void Footprint_WhenStopped_ShouldBeZero() =>
            Assert.That(GuestHostMemoryRules.Footprint(false, 1 * Gib, 4 * Gib), Is.Zero);

        void Footprint_WhenContainer_ShouldTakeTheUsedRam() =>
            Assert.That(GuestHostMemoryRules.Footprint(true, 300_000_000, 2 * Gib, container: true), Is.EqualTo(300_000_000));

        void Footprint_WhenAllocatedUnknown_ShouldTakeTheUsedRam() =>
            Assert.That(GuestHostMemoryRules.Footprint(true, 1 * Gib, 0), Is.EqualTo(1 * Gib));

        void NodeSplit_WhenTheHostSwaps_ShouldNeverGoNegative() =>
            Assert.That(GuestHostMemoryRules.NodeSplit(13_400_000_000, [15_000_000_000]).Others, Is.Zero);
    }
}
