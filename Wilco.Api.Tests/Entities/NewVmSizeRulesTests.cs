using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"New VM" sizes moved out of the page: bounds, added RAM, node fill, vCPU ring.</summary>
[TestFixture]
public sealed class NewVmSizeRulesTests
{
    private static readonly NewVmNodeDto _Node = new() { Name = "pve1", MemTotal = 64L << 30, MemUsed = 16L << 30 };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeMemoryRefusal_WhenRamFitsOrNodeUnknown_ShouldBeNull", NodeMemoryRefusal_WhenRamFitsOrNodeUnknown_ShouldBeNull),
            ("ExtraDisksRefusal_WhenNoExtraDiskOrFirstNotPlaced_ShouldBeNull", ExtraDisksRefusal_WhenNoExtraDiskOrFirstNotPlaced_ShouldBeNull),
            ("ExtraDisksRefusal_WhenAllFit_ShouldBeNull", ExtraDisksRefusal_WhenAllFit_ShouldBeNull),
            ("ExtraDisksRefusal_WhenStorageSharedByDisksIsTooSmall_ShouldRefuseLikeTheStorageCheck", ExtraDisksRefusal_WhenStorageSharedByDisksIsTooSmall_ShouldRefuseLikeTheStorageCheck),
            ("ExtraDisksRefusal_WhenStorageNotOnTheNode_ShouldSaySo", ExtraDisksRefusal_WhenStorageNotOnTheNode_ShouldSaySo),
            ("ExtraDisksRefusal_WhenSeriesOf3_ShouldMultiplySpace", ExtraDisksRefusal_WhenSeriesOf3_ShouldMultiplySpace),
            ("Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds (4, 4)", () => Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(4, 4)),
            ("Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds (1, 1)", () => Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(1, 1)),
            ("Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds (16, 16)", () => Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(16, 16)),
            ("Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds (0, null)", () => Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(0, null)),
            ("Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds (17, null)", () => Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(17, null)),
            ("Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds (null, null)", () => Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(null, null)),
            ("AddedMemoryBytes_WhenLxc_ShouldCountMegabytes", AddedMemoryBytes_WhenLxc_ShouldCountMegabytes),
            ("AddedMemoryBytes_WhenVm_ShouldCountGigabytes (8, 8L << 30)", () => AddedMemoryBytes_WhenVm_ShouldCountGigabytes(8, 8L << 30)),
            ("AddedMemoryBytes_WhenVm_ShouldCountGigabytes (null, 0L)", () => AddedMemoryBytes_WhenVm_ShouldCountGigabytes(null, 0L)),
            ("MemFraction_WhenNothingAdded_ShouldGiveTheUsedPart", MemFraction_WhenNothingAdded_ShouldGiveTheUsedPart),
            ("MemFraction_WhenAdding_ShouldCountTheNewRam", MemFraction_WhenAdding_ShouldCountTheNewRam),
            ("MemFraction_WhenRamUnknown_ShouldBeNull", MemFraction_WhenRamUnknown_ShouldBeNull),
            ("NodeMemoryRefusal_WhenRamTooBig_ShouldNameTheNode", NodeMemoryRefusal_WhenRamTooBig_ShouldNameTheNode),
            ("""CpuTone_WhenRatioGiven_ShouldFollowTheSettings (2.9, "ok")""", () => CpuTone_WhenRatioGiven_ShouldFollowTheSettings(2.9, "ok")),
            ("""CpuTone_WhenRatioGiven_ShouldFollowTheSettings (3.0, "warn")""", () => CpuTone_WhenRatioGiven_ShouldFollowTheSettings(3.0, "warn")),
            ("""CpuTone_WhenRatioGiven_ShouldFollowTheSettings (4.0, "refused")""", () => CpuTone_WhenRatioGiven_ShouldFollowTheSettings(4.0, "refused")));

        void NodeMemoryRefusal_WhenRamFitsOrNodeUnknown_ShouldBeNull()
        {
            Assert.That(NewVmSizeRules.NodeMemoryRefusal(_Node, 64L << 30), Is.Null);
            Assert.That(NewVmSizeRules.NodeMemoryRefusal(null, 1L << 40), Is.Null);
            Assert.That(NewVmSizeRules.NodeMemoryRefusal(new NewVmNodeDto(), 1L << 40), Is.Null);
        }

        void ExtraDisksRefusal_WhenNoExtraDiskOrFirstNotPlaced_ShouldBeNull()
        {
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(_Storages, "local-lvm", 500, []), Is.Null);
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(_Storages, null, 32, [new NewVmDiskRequest("ceph", 10)]), Is.Null);
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(_Storages, "local-lvm", null, [new NewVmDiskRequest("ceph", 10)]), Is.Null);
        }

        void ExtraDisksRefusal_WhenAllFit_ShouldBeNull() =>
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(_Storages, "local-lvm", 32, [new NewVmDiskRequest("local-lvm", 28), new NewVmDiskRequest("ceph", 400)]),
                Is.Null);

        void ExtraDisksRefusal_WhenStorageSharedByDisksIsTooSmall_ShouldRefuseLikeTheStorageCheck() =>
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(_Storages, "local-lvm", 32, [new NewVmDiskRequest("local-lvm", 30)]),
                Is.EqualTo(NewVmRules.StorageRefusal(_Storages[0], 62)));

        void ExtraDisksRefusal_WhenStorageNotOnTheNode_ShouldSaySo() =>
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(_Storages, "local-lvm", 32, [new NewVmDiskRequest("nfs", 10)]),
                Is.EqualTo(Messages.NewVm_Error_StorageUnavailable));

        void ExtraDisksRefusal_WhenSeriesOf3_ShouldMultiplySpace()
        {
            // local-lvm: 300 GB free; 32 GB + 200 GB per VM fits for one VM, not for three.
            var storages = new[] { new NewVmStorageDto { Storage = "local-lvm", Total = 400L << 30, Used = 100L << 30 } };
            var extra = new[] { new NewVmDiskRequest("local-lvm", 200) };
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(storages, "local-lvm", 32, extra, 1), Is.Null);
            Assert.That(NewVmSizeRules.ExtraDisksRefusal(storages, "local-lvm", 32, extra, 3), Is.EqualTo(NewVmRules.StorageRefusal(storages[0], 696)));
        }

        void Within_WhenValueGiven_ShouldKeepItOnlyInsideTheBounds(int? value, int? expected) =>
            Assert.That(NewVmSizeRules.Within(value, 1, 16), Is.EqualTo(expected));

        void AddedMemoryBytes_WhenLxc_ShouldCountMegabytes() =>
            Assert.That(NewVmSizeRules.AddedMemoryBytes(true, 2048, 8), Is.EqualTo(2048L << 20));

        void AddedMemoryBytes_WhenVm_ShouldCountGigabytes(int? memoryGb, long expected) =>
            Assert.That(NewVmSizeRules.AddedMemoryBytes(false, 2048, memoryGb), Is.EqualTo(expected));

        void MemFraction_WhenNothingAdded_ShouldGiveTheUsedPart() =>
            Assert.That(NewVmSizeRules.MemFraction(_Node), Is.EqualTo(0.25));

        void MemFraction_WhenAdding_ShouldCountTheNewRam() =>
            Assert.That(NewVmSizeRules.MemFraction(_Node, 16L << 30), Is.EqualTo(0.5));

        void MemFraction_WhenRamUnknown_ShouldBeNull() =>
            Assert.That(NewVmSizeRules.MemFraction(new NewVmNodeDto { MemUsed = 5 }, 10), Is.Null);

        void NodeMemoryRefusal_WhenRamTooBig_ShouldNameTheNode() =>
            Assert.That(NewVmSizeRules.NodeMemoryRefusal(_Node, 65L << 30), Is.EqualTo($"RAM plus grande que celle de pve1 ({DisplayFormat.Bytes(64L << 30)})"));

        void CpuTone_WhenRatioGiven_ShouldFollowTheSettings(double ratio, string expected) =>
            Assert.That(NewVmSizeRules.CpuTone(ratio, new NewVmDefaultsDto { CpuRatioWarning = 3, CpuRatioFull = 4 }), Is.EqualTo(expected));
    }

    private static readonly NewVmStorageDto[] _Storages =
    [
        new() { Storage = "local-lvm", Node = "pve1", Total = 100L << 30, Used = 40L << 30 },
        new() { Storage = "ceph", Node = "pve1", Total = 500L << 30 }
    ];
}
