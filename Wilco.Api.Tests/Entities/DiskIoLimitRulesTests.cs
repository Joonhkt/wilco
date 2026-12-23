using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>I/O cap of a disk (Health): mbps_rd, mbps_wr, iops_rd, iops_wr options of a real Proxmox disk line, suggested value.</summary>
[TestFixture]
public sealed class DiskIoLimitRulesTests
{
    private const string Line = "ceph-ssd:vm-201-disk-0,discard=on,iothread=1,size=200G";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithLimits_ShouldAppendTheOptionsAndKeepTheRestOfTheLine", () =>
            {
                var line = DiskIoLimitRules.WithLimits(Line, new IoLimitsDto { MbpsRead = 40, MbpsWrite = 40, IopsRead = 1800, IopsWrite = 1800 });
                Assert.That(line, Is.EqualTo(Line + ",mbps_rd=40,mbps_wr=40,iops_rd=1800,iops_wr=1800"));
            }),
            ("WithLimits_WhenAFieldIsEmpty_ShouldRemoveThatCapOnly", () =>
            {
                var capped = Line + ",mbps_rd=40,mbps_wr=40,iops_rd=1800";
                var line = DiskIoLimitRules.WithLimits(capped, new IoLimitsDto { MbpsRead = 40 });
                Assert.That(line, Is.EqualTo(Line + ",mbps_rd=40"));
                Assert.That(DiskIoLimitRules.WithLimits(capped, new IoLimitsDto()), Is.EqualTo(Line));
            }),
            ("Parse_ShouldReadTheCapsOfTheLine", () =>
            {
                var limits = DiskIoLimitRules.Parse(Line + ",mbps_rd=40,iops_wr=1800");
                Assert.That(limits, Is.EqualTo(new IoLimitsDto { MbpsRead = 40, IopsWrite = 1800 }));
                Assert.That(DiskIoLimitRules.Parse(Line).HasAny, Is.False);
            }),
            ("Propose_ShouldTakeThePercentOfTheAverageAndNothingUnderOneMegabyte", () =>
            {
                var mb = 1_048_576d;
                Assert.That(DiskIoLimitRules.Propose(57 * mb, 27 * mb, 70), Is.EqualTo(new IoLimitsDto { MbpsRead = 40, MbpsWrite = 19 }));
                Assert.That(DiskIoLimitRules.Propose(0.4 * mb, 0.2 * mb, 70), Is.Null);
            }),
            ("Invalid_ShouldRefuseAThroughputOrAnOperationRateOutOfBounds", () =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(DiskIoLimitRules.Invalid(new IoLimitsDto { MbpsRead = 40, IopsRead = 100 }), Is.Null);
                    Assert.That(DiskIoLimitRules.Invalid(new IoLimitsDto { MbpsRead = 0 }), Is.EqualTo("mbps"));
                    Assert.That(DiskIoLimitRules.Invalid(new IoLimitsDto { IopsWrite = 5 }), Is.EqualTo("iops"));
                });
            }),
            ("TryReadField_ShouldReadEmptyAsNoCapAndRefuseAText", () =>
            {
                // "-5", "0" or a text read as empty removed the cap.
                Assert.Multiple(() =>
                {
                    Assert.That(DiskIoLimitRules.TryReadField(" ", out var empty) && empty is null, Is.True);
                    Assert.That(DiskIoLimitRules.TryReadField("50", out var fifty) && fifty == 50, Is.True);
                    Assert.That(DiskIoLimitRules.TryReadField("-5", out var negative) && DiskIoLimitRules.Invalid(new IoLimitsDto { MbpsRead = negative }) == "mbps", Is.True);
                    Assert.That(DiskIoLimitRules.TryReadField("abc", out _), Is.False);
                    Assert.That(DiskIoLimitRules.TryReadField("1.5", out _), Is.False);
                });
            }),
            ("IsEligible_ShouldSkipCdromCloudInitAndUnusedDisks", () =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(DiskIoLimitRules.IsEligible(new GuestDisk { Key = "scsi0", Storage = "ceph-ssd" }), Is.True);
                    Assert.That(DiskIoLimitRules.IsEligible(new GuestDisk { Key = "ide2", Storage = "local", IsCdrom = true }), Is.False);
                    Assert.That(DiskIoLimitRules.IsEligible(new GuestDisk { Key = "unused0", Storage = "local", IsUnused = true }), Is.False);
                });
            }));
    }
}
