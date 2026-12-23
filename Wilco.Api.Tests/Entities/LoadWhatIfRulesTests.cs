using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LoadWhatIfRulesTests
{
    private const double Gib = 1073741824d;

    private static LoadCapacityDto Capacity(bool withN1 = true) => new()
    {
        Thresholds = new LoadCapacityThresholds { CpuPercent = 80, RamPercent = 75 },
        Axes =
        [
            new LoadFillDto { Axis = LoadAxis.Cpu, P95 = 40, Used = 80, Total = 200 },
            new LoadFillDto { Axis = LoadAxis.Ram, P95 = 50, Used = 500 * Gib, Total = 1000 * Gib },
            new LoadFillDto { Axis = LoadAxis.Storage, P95 = 30, Used = 3, Total = 10 }
        ],
        N1 = withN1
            ? new LoadN1Dto
            {
                Node = "pve2", CpuUsedP95 = 80, ThreadsLeft = 150, VcpuRunning = 160, RamLeft = 800 * Gib, RamAllocatedRunning = 450 * Gib, Fits = true
            }
            : null
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Simulate_WhenVmsAreAdded_ShouldProjectRamFullyAndCpuByCurrentUsePerVcpu", Simulate_WhenVmsAreAdded_ShouldProjectRamFullyAndCpuByCurrentUsePerVcpu),
            ("Simulate_WhenTheLostNodeLeavesTooLittle_ShouldNotFit", Simulate_WhenTheLostNodeLeavesTooLittle_ShouldNotFit),
            ("Simulate_WhenNoN1AndNothingExceeds_ShouldSayTheClusterHolds", Simulate_WhenNoN1AndNothingExceeds_ShouldSayTheClusterHolds),
            ("Simulate_WhenNoVcpuMeasureExists_ShouldCountEachVcpuAsAFullThread", Simulate_WhenNoVcpuMeasureExists_ShouldCountEachVcpuAsAFullThread),
            ("Simulate_WhenInputIsEmpty_ShouldReturnNull", Simulate_WhenInputIsEmpty_ShouldReturnNull),
            ("""Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold (101d, 80, "bad")""", () => Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold(101d, 80, "bad")),
            ("""Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold (90d, 80, "warn")""", () => Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold(90d, 80, "warn")),
            ("""Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold (80d, 80, "ok")""", () => Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold(80d, 80, "ok")),
            ("""Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold (null, 80, "ok")""", () => Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold(null, 80, "ok")));

        void Simulate_WhenVmsAreAdded_ShouldProjectRamFullyAndCpuByCurrentUsePerVcpu()
        {
            // 10 VMs of 8 vCPUs and 32 GB: RAM +320 GB; CPU +80 vCPUs x (80 threads / 160 vCPUs) = +40 threads.
            var result = LoadWhatIfRules.Simulate(Capacity(), new LoadWhatIfInput(10, 8, 32))!;

            Assert.Multiple(() =>
            {
                Assert.That(result.Axis(LoadAxis.Ram)!.After, Is.EqualTo(82).Within(0.001));
                Assert.That(result.Axis(LoadAxis.Ram)!.Tone, Is.EqualTo("warn"));
                Assert.That(result.Axis(LoadAxis.Cpu)!.After, Is.EqualTo(60).Within(0.001));
                Assert.That(result.Axis(LoadAxis.Cpu)!.Tone, Is.EqualTo("ok"));
                Assert.That(result.Axes.Select(a => a.Axis), Is.EqualTo(new[] { LoadAxis.Cpu, LoadAxis.Ram }));
                Assert.That(result.Limiting, Is.EqualTo(LoadAxis.Ram));
            });
        }

        void Simulate_WhenTheLostNodeLeavesTooLittle_ShouldNotFit()
        {
            // N-1 : RAM (450 + 320) / 800 = 96 % (warn), CPU (80 + 40) / 150 = 80 % ; 20 VM : RAM 1090/800 > 100 %.
            var small = LoadWhatIfRules.Simulate(Capacity(), new LoadWhatIfInput(10, 8, 32))!;
            var big = LoadWhatIfRules.Simulate(Capacity(), new LoadWhatIfInput(20, 8, 32))!;

            Assert.Multiple(() =>
            {
                Assert.That(small.N1!.RamPercent, Is.EqualTo(96.25).Within(0.001));
                Assert.That(small.N1.Fits, Is.True);
                Assert.That(big.N1!.Fits, Is.False);
                Assert.That(LoadWhatIfRules.Summary(big), Does.Contain("Sans pve2"));
            });
        }

        void Simulate_WhenNoN1AndNothingExceeds_ShouldSayTheClusterHolds()
        {
            var result = LoadWhatIfRules.Simulate(Capacity(false), new LoadWhatIfInput(1, 2, 4))!;

            Assert.Multiple(() =>
            {
                Assert.That(result.N1, Is.Null);
                Assert.That(result.Limiting, Is.Null);
                Assert.That(LoadWhatIfRules.Summary(result), Is.EqualTo("Le cluster tient."));
            });
        }

        void Simulate_WhenNoVcpuMeasureExists_ShouldCountEachVcpuAsAFullThread()
        {
            // Without N1: 10 VMs x 8 vCPUs = 80 more threads out of 200: (80 + 80) / 200 = 80%, not above the threshold.
            var result = LoadWhatIfRules.Simulate(Capacity(false), new LoadWhatIfInput(10, 8, 1))!;

            Assert.That(result.Axis(LoadAxis.Cpu)!.After, Is.EqualTo(80).Within(0.001));
        }

        void Simulate_WhenInputIsEmpty_ShouldReturnNull()
        {
            Assert.That(LoadWhatIfRules.Simulate(Capacity(), new LoadWhatIfInput(0, 8, 32)), Is.Null);
        }

        void Tone_WhenPercentIsGiven_ShouldClassifyAgainstTheThreshold(double? percent, int threshold, string expected)
        {
            Assert.That(LoadWhatIfRules.Tone(percent, threshold), Is.EqualTo(expected));
        }
    }
}
