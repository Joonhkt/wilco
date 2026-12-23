using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Reduce RAM" (Health): 30-day peak, proposed value (peak + margin), no proposal without enough days of measurements.</summary>
[TestFixture]
public sealed class RamReductionRulesTests
{
    private const long Gb = 1L << 30;
    private static readonly DateTimeOffset _Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private static List<(DateTimeOffset, double?)> Month(int days, double usedGb, double peakGb) =>
        [.. Enumerable.Range(0, days * 2).Select(i => (_Now.AddHours(-i * 12), (double?)(i == 7 ? peakGb : usedGb) * Gb))];

    private static GuestSummary Guest(long allocatedGb, long usedGb, GuestType type = GuestType.Qemu) =>
        new() { DatacenterId = "dc", DatacenterName = "Lyon Lab", VmId = 104, Name = "app-web-02", Type = type, Node = "pve-lyon-2", MemTotal = allocatedGb * Gb, MemUsed = usedGb * Gb, Status = "running" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Row_WhenThirtyDaysOfData_ShouldProposePeakPlusMarginRoundedUpToTheGb", () =>
            {
                var row = RamReductionRules.Row(Guest(32, 8), RamReductionRules.Read(Month(30, 8, 11.4), _Now, 30), 40, 30);
                Assert.Multiple(() =>
                {
                    Assert.That(row.ProposedBytes, Is.EqualTo(16 * Gb));
                    Assert.That(row.Reason, Is.Null);
                    Assert.That(row.PeakBytes, Is.EqualTo((long)(11.4 * Gb)));
                    Assert.That(row.Hot, Is.False);
                });
            }),
            ("Row_WhenLessThanTheRequiredDays_ShouldProposeNothing", () =>
            {
                var row = RamReductionRules.Row(Guest(16, 6), RamReductionRules.Read(Month(7, 6, 7), _Now, 30), 40, 30);
                Assert.Multiple(() =>
                {
                    Assert.That(row.ProposedBytes, Is.Null);
                    Assert.That(row.Reason, Is.EqualTo(RamReductionRules.NoHistory));
                    Assert.That(row.DaysOfData, Is.LessThan(30));
                });
            }),
            ("Row_WhenThePeakPlusMarginReachesTheAllocation_ShouldSayNothingToReduce", () =>
            {
                var row = RamReductionRules.Row(Guest(16, 14), RamReductionRules.Read(Month(30, 14, 14.8), _Now, 30), 40, 30);
                Assert.That(row.Reason, Is.EqualTo(RamReductionRules.Nothing));
            }),
            ("Row_WhenAContainer_ShouldApplyHot", () =>
            {
                var row = RamReductionRules.Row(Guest(8, 1, GuestType.Lxc), RamReductionRules.Read(Month(30, 1, 2), _Now, 30), 40, 30);
                Assert.That(row, Has.Property(nameof(RamReductionRowDto.Hot)).True.And.Property(nameof(RamReductionRowDto.ProposedBytes)).EqualTo(3 * Gb));
            }),
            ("Read_WhenTheVmIdWasReusedByANewVm_ShouldOnlyCountMeasuresSinceItsCreation", () =>
            {
                // Number 108 reused by a VM created 5 min ago: the Proxmox history is that of the old one.
                var row = RamReductionRules.Row(Guest(4, 1), RamReductionRules.Read(Month(13, 1, 3), _Now, 30, _Now.AddMinutes(-5)), 40, 30);
                Assert.Multiple(() =>
                {
                    Assert.That(row.Reason, Is.EqualTo(RamReductionRules.NoHistory));
                    Assert.That(row.PeakBytes, Is.EqualTo(1 * Gb), "seul le point de la VM actuelle, pas le pic de 3 Go de l'ancienne");
                    Assert.That(row.DaysOfData, Is.EqualTo(1));
                });
            }),
            ("Used_WhenProxmoxMeasuresMoreThanTheAllocation_ShouldCapAtTheAllocation", () =>
            {
                // vm-win1: 8.1 GB peak for 4 GB assigned (memory of the QEMU process seen from the host).
                Assert.Multiple(() =>
                {
                    Assert.That(RamReductionRules.Used(8.1 * Gb, 4.0 * Gb), Is.EqualTo(4.0 * Gb));
                    Assert.That(RamReductionRules.Used(2.0 * Gb, 4.0 * Gb), Is.EqualTo(2.0 * Gb));
                    Assert.That(RamReductionRules.Used(2.0 * Gb, null), Is.EqualTo(2.0 * Gb));
                });
            }),
            ("Propose_ShouldNeverGoBelowTheRamInUseNow", () => Assert.That(RamReductionRules.Propose(2 * Gb, 40, 6 * Gb), Is.EqualTo(6 * Gb))),
            ("IsReduction_ShouldRefuseAnIncreaseAndAValueUnderTheRamInUse", () =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(RamReductionRules.IsReduction(16 * 1024, 32 * Gb, 8 * Gb), Is.True);
                    Assert.That(RamReductionRules.IsReduction(32 * 1024, 32 * Gb, 8 * Gb), Is.False);
                    Assert.That(RamReductionRules.IsReduction(4 * 1024, 32 * Gb, 8 * Gb), Is.False);
                });
            }));
    }
}
