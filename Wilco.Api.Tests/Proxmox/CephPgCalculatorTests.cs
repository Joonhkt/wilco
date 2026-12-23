using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     PG calculation: pools without a ratio at their real occupancy, 16 PG minimum in
///     powers of 2, steps and backfill for a sharp increase, OSDs counted per CRUSH rule.
/// </summary>
[TestFixture]
public sealed class CephPgCalculatorTests
{
    private const long Tib = 1L << 40;

    // 3 hosts: 2 SSDs and 1 HDD each; one SSD out.
    private static readonly CephPgOsd[] _Osds =
    [
        Osd(0, "pve1", "ssd"), Osd(1, "pve1", "ssd"), Osd(2, "pve1", "hdd", total: 4 * Tib),
        Osd(3, "pve2", "ssd"), Osd(4, "pve2", "ssd", @in: false), Osd(5, "pve2", "hdd", total: 4 * Tib),
        Osd(6, "pve3", "ssd"), Osd(7, "pve3", "ssd"), Osd(8, "pve3", "hdd", total: 4 * Tib)
    ];

    private static readonly CephCrushRule[] _Rules =
    [
        new(0, "replicated_rule", [new CephCrushTake("default", null)]),
        new(1, "replicated_ssd", [new CephCrushTake("default", "ssd")]),
        new(2, "replicated_hdd", [new CephCrushTake("default", "hdd")]),
        new(3, "pve1_only", [new CephCrushTake("pve1", null)])
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compute_ShouldCountOsdsOfTheCrushRuleNotAllClasses", Compute_ShouldCountOsdsOfTheCrushRuleNotAllClasses),
            ("Compute_WhenSameOsdsAndRatio_ShouldKeepRealUsageOfPoolWithoutRatio", Compute_WhenSameOsdsAndRatio_ShouldKeepRealUsageOfPoolWithoutRatio),
            ("Compute_WhenRuleUnknownOrWithoutOsd_ShouldFallBackOrGiveNoRecommendation", Compute_WhenRuleUnknownOrWithoutOsd_ShouldFallBackOrGiveNoRecommendation),
            ("Recommended_ShouldAlwaysBeAPowerOfTwo", Recommended_ShouldAlwaysBeAPowerOfTwo),
            ("Compute_WhenTargetBytesLargerThanUsage_ShouldReserveThem", Compute_WhenTargetBytesLargerThanUsage_ShouldReserveThem),
            ("BackfillBytes_ShouldEstimateTheShareOfDataMoved", BackfillBytes_ShouldEstimateTheShareOfDataMoved),
            ("Shares_WhenOnePoolHasTargetRatio_ShouldNotDropOtherPoolsToZero", Shares_WhenOnePoolHasTargetRatio_ShouldNotDropOtherPoolsToZero),
            ("Shares_WhenNoRatio_ShouldUseUsageOrEqualPartsWhenEmpty", Shares_WhenNoRatio_ShouldUseUsageOrEqualPartsWhenEmpty),
            ("Recommended_WhenShareIsZero_ShouldGiveTheDocumentedMinimum", Recommended_WhenShareIsZero_ShouldGiveTheDocumentedMinimum),
            ("Steps_ShouldDoubleFromTheNextPowerOfTwoUpToTheRecommendation", Steps_ShouldDoubleFromTheNextPowerOfTwoUpToTheRecommendation),
            ("Shares_WhenSeveralRatios_ShouldSplitTheRestByRatioButNeverBelowRealUsage", Shares_WhenSeveralRatios_ShouldSplitTheRestByRatioButNeverBelowRealUsage),
            ("Compute_WhenRuleTakesAHostBucket_ShouldCountOnlyItsOsds", Compute_WhenRuleTakesAHostBucket_ShouldCountOnlyItsOsds),
            ("Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour (32, 32, CephPgAdvice.Ok)", () => Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(32, 32, CephPgAdvice.Ok)),
            ("Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour (32, 64, CephPgAdvice.Increase)", () => Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(32, 64, CephPgAdvice.Increase)),
            ("Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour (32, 128, CephPgAdvice.StrongIncrease)", () => Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(32, 128, CephPgAdvice.StrongIncrease)),
            ("Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour (32, 512, CephPgAdvice.StrongIncrease)", () => Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(32, 512, CephPgAdvice.StrongIncrease)),
            ("Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour (128, 64, CephPgAdvice.Decrease)", () => Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(128, 64, CephPgAdvice.Decrease)),
            ("Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour (128, 0, CephPgAdvice.Unknown)", () => Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(128, 0, CephPgAdvice.Unknown)));

        void Compute_ShouldCountOsdsOfTheCrushRuleNotAllClasses()
        {
            var pools = new[]
            {
                new CephPgPool("vm-ssd", 3, 32, 1 * Tib, Rule: "replicated_ssd"),
                new CephPgPool("bulk-hdd", 3, 32, 3 * Tib, Rule: "replicated_hdd")
            };

            var byRule = CephPgCalculator.Compute(pools, _Osds, _Rules, 0, 8);
            var allClasses = CephPgCalculator.Compute(pools, _Osds, null, 0, 8);

            Assert.Multiple(() =>
            {
                Assert.That(byRule.Select(r => r.Osds), Is.EqualTo(new[] { 5, 3 }), "SSD « in » d'un cote, HDD de l'autre");
                Assert.That(byRule.Select(r => r.DeviceClass), Is.EqualTo(new[] { "ssd", "hdd" }));
                Assert.That(byRule.Select(r => r.Share), Is.EqualTo(new[] { 1.0, 1.0 }), "seul pool de ses OSD");
                Assert.That(byRule.Select(r => r.Recommended), Is.EqualTo(new[] { 128, 128 }));
                Assert.That(byRule.All(r => r.ByRule), Is.True);
                Assert.That(allClasses.Select(r => r.Osds), Is.EqualTo(new[] { 8, 8 }), "sans regles : tous les OSD « in »");
                Assert.That(allClasses.Select(r => r.Recommended), Is.EqualTo(new[] { 64, 256 }));
                Assert.That(allClasses.All(r => !r.ByRule), Is.True);
            });
        }

        void Compute_WhenSameOsdsAndRatio_ShouldKeepRealUsageOfPoolWithoutRatio()
        {
            // Demo case: two pools on the same 12 OSDs (63 TiB), ceph-bulk with a ratio of 0.6.
            var osds = Enumerable.Range(0, 12).Select(i => new CephPgOsd(i, ["default", $"n{i / 4}"], "ssd", true, 63 * Tib / 12)).ToList();
            var results = CephPgCalculator.Compute(
            [
                new CephPgPool("ceph-vm", 3, 128, 12 * Tib, Rule: "replicated_ssd"),
                new CephPgPool("ceph-bulk", 3, 32, 27 * Tib, TargetRatio: 0.6, Rule: "replicated_ssd")
            ], osds, _Rules, 0, 12);

            Assert.Multiple(() =>
            {
                Assert.That(results[0].Recommended, Is.EqualTo(64), "plus jamais 0 : 19 % des 400 PG");
                Assert.That(results[0].Advice, Is.EqualTo(CephPgAdvice.Decrease));
                Assert.That(results[1].Recommended, Is.EqualTo(256));
                Assert.That(results[1].Advice, Is.EqualTo(CephPgAdvice.StrongIncrease));
                Assert.That(results[1].Steps, Is.EqualTo(new[] { 64, 128, 256 }));
                Assert.That(results[1].BackfillBytes, Is.EqualTo((long)(27 * Tib * 0.875)));
            });
        }

        void Compute_WhenRuleUnknownOrWithoutOsd_ShouldFallBackOrGiveNoRecommendation()
        {
            var results = CephPgCalculator.Compute(
            [
                new CephPgPool("mystery", 3, 32, Tib, Rule: "deleted_rule"),
                new CephPgPool("nvme", 3, 32, Tib, Rule: "replicated_nvme")
            ], _Osds, [.. _Rules, new CephCrushRule(9, "replicated_nvme", [new CephCrushTake("default", "nvme")])], 0, 8);

            Assert.Multiple(() =>
            {
                Assert.That((results[0].Osds, results[0].ByRule), Is.EqualTo((8, false)), "regle introuvable : tous les OSD");
                Assert.That((results[1].Osds, results[1].Recommended, results[1].Advice), Is.EqualTo((0, 0, CephPgAdvice.Unknown)), "aucun OSD nvme");
            });
        }

        void Recommended_ShouldAlwaysBeAPowerOfTwo()
        {
            for (var osds = 1; osds <= 64; osds++)
            {
                foreach (var share in new[] { 0.0, 0.01, 0.13, 0.5, 0.77, 1.0 })
                {
                    var pg = CephPgCalculator.Recommended(osds, 3, share);
                    Assert.That(pg >= 16 && (pg & (pg - 1)) == 0, Is.True, $"{osds} OSD, part {share} : {pg}");
                }
            }
        }

        void Compute_WhenTargetBytesLargerThanUsage_ShouldReserveThem()
        {
            // 1 TiB of planned data (3 TiB raw): the pool counts for 3 TiB, not for its current 10 GiB; the other one has a ratio.
            var results = CephPgCalculator.Compute(
            [
                new CephPgPool("future", 3, 16, 10L << 30, TargetBytes: Tib, RawUsedRate: 3, Rule: "replicated_ssd"),
                new CephPgPool("rest", 3, 16, Tib, TargetRatio: 1, Rule: "replicated_ssd")
            ], _Osds, _Rules, 0, 8);
            var capacity = 5.0 * 2 * Tib;

            Assert.That(results[0].Share, Is.EqualTo(3 * Tib / capacity).Within(1e-9));
        }

        void BackfillBytes_ShouldEstimateTheShareOfDataMoved()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPgCalculator.BackfillBytes(32, 512, 9 * Tib), Is.EqualTo((long)(9 * Tib * (1 - (32.0 / 512)))), "32 → 512 sur 9 Tio");
                Assert.That(CephPgCalculator.BackfillBytes(128, 64, 4 * Tib), Is.EqualTo(2 * Tib), "fusion de PG");
                Assert.That(CephPgCalculator.BackfillBytes(32, 128, 0), Is.Zero, "pool vide : rien a recopier");
                Assert.That(CephPgCalculator.BackfillBytes(64, 64, Tib), Is.Zero);
            });
        }

        void Shares_WhenOnePoolHasTargetRatio_ShouldNotDropOtherPoolsToZero()
        {
            // Example: ceph-vm (12 TiB raw, without a ratio) and ceph-bulk (27 TiB raw, ratio 0.6) on 63 TiB.
            var shares = CephPgCalculator.Shares([(null, 12 * Tib), (0.6, 27 * Tib)], 63 * Tib);

            Assert.Multiple(() =>
            {
                Assert.That(shares[0], Is.EqualTo(12.0 / 63).Within(1e-9), "occupation reelle, comme l'autoscaler de Ceph");
                Assert.That(shares[1], Is.EqualTo(1 - (12.0 / 63)).Within(1e-9), "le pool a ratio prend le reste");
            });
        }

        void Shares_WhenNoRatio_ShouldUseUsageOrEqualPartsWhenEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPgCalculator.Shares([(null, 25), (0.0, 75)], 1000), Is.EqualTo(new[] { 0.25, 0.75 }), "ratio 0 = pas de ratio");
                Assert.That(CephPgCalculator.Shares([(null, 0), (null, 0)], 1000), Is.EqualTo(new[] { 0.5, 0.5 }));
                Assert.That(CephPgCalculator.Shares([], 1000), Is.Empty);
            });
        }

        void Recommended_WhenShareIsZero_ShouldGiveTheDocumentedMinimum()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPgCalculator.Recommended(12, 3, 0), Is.EqualTo(CephPgCalculator.MinPgPerPool));
                Assert.That(CephPgCalculator.MinPgPerPool, Is.EqualTo(16));
                Assert.That(CephPgCalculator.Recommended(12, 0, 0.5), Is.Zero, "replication inconnue");
            });
        }

        void Steps_ShouldDoubleFromTheNextPowerOfTwoUpToTheRecommendation()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPgCalculator.Steps(32, 512), Is.EqualTo(new[] { 64, 128, 256, 512 }), "paliers jusqu'à la cible");
                Assert.That(CephPgCalculator.Steps(100, 512), Is.EqualTo(new[] { 128, 256, 512 }));
                Assert.That(CephPgCalculator.Steps(64, 32), Is.Empty);
            });
        }

        void Shares_WhenSeveralRatios_ShouldSplitTheRestByRatioButNeverBelowRealUsage()
        {
            // Remainder: 1 - 0.1 = 0.9, split 1:3 between the ratios; the second already occupies 50% (> 0.9 × 0.25).
            var shares = CephPgCalculator.Shares([(null, 10), (0.75, 5), (0.25, 50)], 100);

            Assert.That(shares, Is.EqualTo(new[] { 0.1, 0.675, 0.5 }).Within(1e-9));
        }

        void Compute_WhenRuleTakesAHostBucket_ShouldCountOnlyItsOsds()
        {
            var result = CephPgCalculator.Compute([new CephPgPool("local", 2, 16, Tib, Rule: "pve1_only")], _Osds, _Rules, 0, 8).Single();

            Assert.That((result.Osds, result.DeviceClass), Is.EqualTo((3, (string?)null)));
        }

        void Advise_ShouldFlagFactorTwoAndStrongIncreaseFromFactorFour(int current, int recommended, CephPgAdvice expected) =>
            Assert.That(CephPgCalculator.Advise(current, recommended), Is.EqualTo(expected));
    }

    private static CephPgOsd Osd(int id, string host, string deviceClass, bool @in = true, long total = 2 * Tib) =>
        new(id, ["default", host], deviceClass, @in, total);
}
