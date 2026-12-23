using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>RAM ring of a plan: the share added on the node where the VM arrives, the share freed on the one it leaves.</summary>
[TestFixture]
public sealed class RamRingArcsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenAVmLeaves_ShouldShowTheFreedPartBetweenAfterAndBefore", Of_WhenAVmLeaves_ShouldShowTheFreedPartBetweenAfterAndBefore),
            ("Of_WhenAVmArrives_ShouldShowTheAddedPartBetweenBeforeAndAfter", Of_WhenAVmArrives_ShouldShowTheAddedPartBetweenBeforeAndAfter),
            ("Of_WhenNothingChanges_ShouldDrawNoChangeArc", Of_WhenNothingChanges_ShouldDrawNoChangeArc),
            ("Of_WhenOutOfRange_ShouldClampToTheRing", Of_WhenOutOfRange_ShouldClampToTheRing),
            ("ChangeBytes_WhenTheCapacityIsKnown_ShouldGiveTheFreedBytes", ChangeBytes_WhenTheCapacityIsKnown_ShouldGiveTheFreedBytes));

        // PO screenshot: pve-node-19 79.5% → 73.1%, the freed share was hidden under the before value.
        void Of_WhenAVmLeaves_ShouldShowTheFreedPartBetweenAfterAndBefore()
        {
            var arcs = RamRingArcs.Of(0.795, 0.731);
            Assert.Multiple(() =>
            {
                Assert.That(arcs.Kept, Is.EqualTo(0.731).Within(1e-9));
                Assert.That(arcs.ChangeFrom, Is.EqualTo(0.731).Within(1e-9));
                Assert.That(arcs.Freed, Is.EqualTo(0.064).Within(1e-9));
                Assert.That(arcs.Added, Is.Zero);
            });
        }

        void Of_WhenAVmArrives_ShouldShowTheAddedPartBetweenBeforeAndAfter()
        {
            var arcs = RamRingArcs.Of(0.664, 0.695);
            Assert.Multiple(() =>
            {
                Assert.That(arcs.Kept, Is.EqualTo(0.664).Within(1e-9));
                Assert.That(arcs.Added, Is.EqualTo(0.031).Within(1e-9));
                Assert.That(arcs.Freed, Is.Zero);
            });
        }

        void Of_WhenNothingChanges_ShouldDrawNoChangeArc()
        {
            var arcs = RamRingArcs.Of(0.735, 0.7352);
            Assert.That((arcs.Added, arcs.Freed), Is.EqualTo((0d, 0d)));
        }

        void Of_WhenOutOfRange_ShouldClampToTheRing()
        {
            var arcs = RamRingArcs.Of(1.4, double.NaN);
            Assert.Multiple(() =>
            {
                Assert.That(arcs.Kept, Is.Zero);
                Assert.That(arcs.Freed, Is.EqualTo(1));
            });
        }

        void ChangeBytes_WhenTheCapacityIsKnown_ShouldGiveTheFreedBytes() =>
            Assert.That((RamRingArcs.Of(0.5, 0.25).ChangeBytes(64L << 30), RamRingArcs.Of(0.5, 0.25).ChangeBytes(0)), Is.EqualTo((16L << 30, 0L)));
    }
}
