using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryLoadSortTests
{
    private static GuestSummary Vm(string status = "running", int cores = 4, double cpu = 0.5, long mem = 8L << 30, long used = 2L << 30, double? cpuPeak = null, double? memPeak = null) =>
        new() { DatacenterId = "dc", DatacenterName = "dc", Status = status, CpuCores = cores, CpuUsage = cpu, MemTotal = mem, MemUsed = used, CpuPeak = cpuPeak, MemPeak = memPeak };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UsedAndMax_WhenStopped_ShouldBeNull", UsedAndMax_WhenStopped_ShouldBeNull),
            ("Key_WhenNoValue_ShouldStayAtTheBottomWhicheverTheDirection (true)", () => Key_WhenNoValue_ShouldStayAtTheBottomWhicheverTheDirection(true)),
            ("Key_WhenNoValue_ShouldStayAtTheBottomWhicheverTheDirection (false)", () => Key_WhenNoValue_ShouldStayAtTheBottomWhicheverTheDirection(false)),
            ("CpuUsed_WhenRunning_ShouldBeUsageTimesCores", CpuUsed_WhenRunning_ShouldBeUsageTimesCores),
            ("CpuMax_WhenPeakKnown_ShouldUsePeakTimesCores", CpuMax_WhenPeakKnown_ShouldUsePeakTimesCores),
            ("CpuMax_WhenPeakUnknown_ShouldFallBackOnCurrentUsage", CpuMax_WhenPeakUnknown_ShouldFallBackOnCurrentUsage),
            ("MemMax_WhenPeakKnown_ShouldUsePeakTimesTotal", MemMax_WhenPeakKnown_ShouldUsePeakTimesTotal),
            ("UsedAndMax_WhenTemplate_ShouldBeNull", UsedAndMax_WhenTemplate_ShouldBeNull),
            ("UsedAndMax_WhenNodeUnreachable_ShouldBeNull", UsedAndMax_WhenNodeUnreachable_ShouldBeNull));

        void UsedAndMax_WhenStopped_ShouldBeNull()
        {
            var stopped = Vm("stopped");
            Assert.Multiple(() =>
            {
                Assert.That(InventoryLoadSort.CpuUsed(stopped), Is.Null);
                Assert.That(InventoryLoadSort.MemUsed(stopped), Is.Null);
                Assert.That(InventoryLoadSort.CpuMax(stopped), Is.Null);
                Assert.That(InventoryLoadSort.MemMax(stopped), Is.Null);
            });
        }

        void Key_WhenNoValue_ShouldStayAtTheBottomWhicheverTheDirection(bool descending)
        {
            var items = new[] { Vm("stopped"), Vm(cpu: 0.1), Vm(cpu: 0.9) };
            var sorted = TableSort.Sort(items, g => InventoryLoadSort.Key(InventoryLoadSort.CpuUsed(g), descending), descending);
            Assert.That(sorted[^1].IsRunning, Is.False);
        }

        void CpuUsed_WhenRunning_ShouldBeUsageTimesCores() =>
            Assert.That(InventoryLoadSort.CpuUsed(Vm()), Is.EqualTo(2.0));

        void CpuMax_WhenPeakKnown_ShouldUsePeakTimesCores() =>
            Assert.That(InventoryLoadSort.CpuMax(Vm(cpuPeak: 0.8)), Is.EqualTo(3.2).Within(1e-9));

        void CpuMax_WhenPeakUnknown_ShouldFallBackOnCurrentUsage() =>
            Assert.That(InventoryLoadSort.CpuMax(Vm()), Is.EqualTo(2.0));

        void MemMax_WhenPeakKnown_ShouldUsePeakTimesTotal() =>
            Assert.That(InventoryLoadSort.MemMax(Vm(memPeak: 0.5)), Is.EqualTo(4.0 * (1L << 30)));

        void UsedAndMax_WhenTemplate_ShouldBeNull() =>
            Assert.That(InventoryLoadSort.CpuUsed(Vm() with { IsTemplate = true }), Is.Null);

        void UsedAndMax_WhenNodeUnreachable_ShouldBeNull() =>
            Assert.That(InventoryLoadSort.MemMax(Vm(cores: 0, mem: 0)), Is.Null);
    }
}

[TestFixture]
public sealed class TableSortCycleTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Next_WhenAnotherColumnWasSorted_ShouldStartAtFirstMode", Next_WhenAnotherColumnWasSorted_ShouldStartAtFirstMode),
            ("Next_WhenNothingSortedYet_ShouldStartAtFirstMode", Next_WhenNothingSortedYet_ShouldStartAtFirstMode),
            ("Next_WhenSameColumn_ShouldMoveToNextMode", Next_WhenSameColumn_ShouldMoveToNextMode),
            ("Next_WhenLastMode_ShouldComeBackToFirst", Next_WhenLastMode_ShouldComeBackToFirst));

        void Next_WhenAnotherColumnWasSorted_ShouldStartAtFirstMode() =>
            Assert.That(TableSortCycle.Next("CPU_5", "Nom_2", 3, 5), Is.EqualTo(0));

        void Next_WhenNothingSortedYet_ShouldStartAtFirstMode() =>
            Assert.That(TableSortCycle.Next("CPU_5", null, 0, 5), Is.EqualTo(0));

        void Next_WhenSameColumn_ShouldMoveToNextMode() =>
            Assert.That(TableSortCycle.Next("CPU_5", "CPU_5", 1, 5), Is.EqualTo(2));

        void Next_WhenLastMode_ShouldComeBackToFirst() =>
            Assert.That(TableSortCycle.Next("CPU_5", "CPU_5", 4, 5), Is.EqualTo(0));
    }
}
