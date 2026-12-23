using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>RAM budget shared by placements: usable RAM, RAM to absorb, reasons of a candidate, ranking.</summary>
[TestFixture]
public sealed class MemoryBudgetTests
{
    private const long Gib = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rank_ShouldRecommendTheFreestAllowedNodeFirst", Rank_ShouldRecommendTheFreestAllowedNodeFirst),
            ("Candidate_WhenFitsButOvercommitted_ShouldSayOvercommit", Candidate_WhenFitsButOvercommitted_ShouldSayOvercommit),
            ("Candidate_WhenRamUnknown_ShouldNeverFit", Candidate_WhenRamUnknown_ShouldNeverFit),
            ("Candidate_WhenNothingArrives_ShouldGiveNoRamReason", Candidate_WhenNothingArrives_ShouldGiveNoRamReason),
            ("Candidate_WhenNothingArrivesAboveTheReserve_ShouldStillFit", Candidate_WhenNothingArrivesAboveTheReserve_ShouldStillFit),
            ("Rank_WhenFreestNodeNeedsColdMigration_ShouldRecommendAHotCapableNodeFirst", Rank_WhenFreestNodeNeedsColdMigration_ShouldRecommendAHotCapableNodeFirst),
            ("Usable_ShouldKeepTheReserveFree", Usable_ShouldKeepTheReserveFree),
            ("Need_WhenUsedKnown_ShouldTakeTheHostFootprintRam", () => Need(3L, 8L, 8L)),
            ("Need_WhenUsedUnknown_ShouldTakeTheConfiguredRam", () => Need(0L, 8L, 8L)),
            ("Need_WhenConfiguredUnknown_ShouldTakeTheUsedRam", () => Need(3L, 0L, 3L)));

        void Rank_ShouldRecommendTheFreestAllowedNodeFirst()
        {
            var full = MemoryBudget.Candidate(new PlacementNode("pve1", true, 60 * Gib, 64 * Gib), Gib, null, true, true, [], 10);
            var busy = MemoryBudget.Candidate(new PlacementNode("pve2", true, 30 * Gib, 64 * Gib), Gib, null, true, true, [], 10);
            var free = MemoryBudget.Candidate(new PlacementNode("pve3", true, 10 * Gib, 64 * Gib), Gib, null, true, true, [], 10);

            var ranked = MemoryBudget.Rank([full, busy, free]);

            Assert.Multiple(() =>
            {
                Assert.That(ranked.Select(c => c.Node), Is.EqualTo(new[] { "pve3", "pve2", "pve1" }));
                Assert.That(ranked.Select(c => c.Recommended), Is.EqualTo(new[] { true, false, false }));
            });
        }

        void Rank_WhenFreestNodeNeedsColdMigration_ShouldRecommendAHotCapableNodeFirst()
        {
            var freeButOtherCpu = MemoryBudget.Candidate(new PlacementNode("pve3", true, 10 * Gib, 64 * Gib), Gib, null, true, true, [], 10) with { CpuDiffers = true };
            var busySameCpu = MemoryBudget.Candidate(new PlacementNode("pve2", true, 30 * Gib, 64 * Gib), Gib, null, true, true, [], 10);

            var ranked = MemoryBudget.Rank([freeButOtherCpu, busySameCpu]);
            var reranked = MemoryBudget.Rank(ranked);

            Assert.Multiple(() =>
            {
                Assert.That(ranked.Select(c => c.Node), Is.EqualTo(new[] { "pve2", "pve3" }));
                Assert.That(reranked.Count(c => c.Recommended), Is.EqualTo(1));
                Assert.That(MemoryBudget.Rank([freeButOtherCpu]).Single().Recommended, Is.True);
            });
        }

        void Candidate_WhenFitsButOvercommitted_ShouldSayOvercommit()
        {
            // 40 GiB used + 10 GiB real arriving: fits under 90% of 64 GiB; but 40 + 30 GiB configured exceed the 64 GiB.
            var candidate = MemoryBudget.Candidate(new PlacementNode("pve2", true, 40 * Gib, 64 * Gib), 10 * Gib, 30 * Gib, wantsRoom: true, allowed: true, [], 10);

            Assert.Multiple(() =>
            {
                Assert.That(candidate.Fits, Is.True);
                Assert.That(candidate.Reasons, Has.Count.EqualTo(1));
                Assert.That(candidate.MemUsageAfter, Is.EqualTo(50.0 / 64).Within(1e-9));
            });
        }

        void Candidate_WhenRamUnknown_ShouldNeverFit()
        {
            var candidate = MemoryBudget.Candidate(new PlacementNode("pve2", true, 0, 0), Gib, Gib, wantsRoom: true, allowed: true, [], 10);

            Assert.Multiple(() =>
            {
                Assert.That(candidate is { Fits: false, MemUnknown: true }, Is.True);
                Assert.That(candidate.Reasons, Has.Count.EqualTo(1));
            });
        }

        void Candidate_WhenNothingArrives_ShouldGiveNoRamReason()
        {
            var candidate = MemoryBudget.Candidate(new PlacementNode("pve2", true, 63 * Gib, 64 * Gib), 0, null, wantsRoom: false, allowed: false, [], 10);

            Assert.That(candidate.Reasons, Is.Empty);
        }

        void Candidate_WhenNothingArrivesAboveTheReserve_ShouldStillFit()
        {
            var candidate = MemoryBudget.Candidate(new PlacementNode("pve2", true, 55 * Gib, 64 * Gib), 0, null, wantsRoom: false, allowed: true, [], 20);

            Assert.That(candidate.Fits, Is.True);
        }

        void Usable_ShouldKeepTheReserveFree() => Assert.That(MemoryBudget.Usable(100 * Gib, 20), Is.EqualTo(80 * Gib));

        void Need(long used, long max, long expected) => Assert.That(MemoryBudget.Need(used, max), Is.EqualTo(expected));
    }
}
