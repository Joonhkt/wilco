using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Disk actions from Health: faulty disk and free disks of a pool, SMART figures and estimated end of life.</summary>
[TestFixture]
public sealed class DiskFixRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ZfsPool_WhenDegraded_ShouldNameTheFaultedLeafAndRefuseUnstableOrSmallSpares", ZfsPool_WhenDegraded_ShouldNameTheFaultedLeafAndRefuseUnstableOrSmallSpares),
            ("WornDisk_WhenSmartIsRead_ShouldGiveTheFiguresAndAnEndOfLifeAtTheAverageRate", WornDisk_WhenSmartIsRead_ShouldGiveTheFiguresAndAnEndOfLifeAtTheAverageRate));

        void ZfsPool_WhenDegraded_ShouldNameTheFaultedLeafAndRefuseUnstableOrSmallSpares()
        {
            var tree = new[] { ("tank", "DEGRADED", false), ("mirror-0", "DEGRADED", false), ("sda", "ONLINE", true), ("ata-WD_X-part1", "FAULTED", true) };
            Assert.Multiple(() =>
            {
                Assert.That(DiskFixRules.Faulted(tree), Is.EqualTo("ata-WD_X-part1"), "la feuille, jamais le miroir dégradé");
                Assert.That(DiskFixRules.Faulted(new[] { ("tank", "ONLINE", false), ("sda", "ONLINE", true) }), Is.Null);
                Assert.That(DiskFixRules.CanOnline("FAULTED"), Is.True);
                Assert.That(DiskFixRules.CanOnline("REMOVED"), Is.False, "un disque retiré ne se rouvre pas par zpool clear");
                Assert.That(DiskFixRules.Names("ata-WD_X-part1", "/dev/sdc", "/dev/disk/by-id/ata-WD_X"), Is.True);
                Assert.That(DiskFixRules.Names("sdc3", "/dev/sdc", null), Is.True);
                Assert.That(DiskFixRules.Names("nvme0n1p3", "/dev/nvme0n1", null), Is.True);
                Assert.That(DiskFixRules.Names("sdcd", "/dev/sdc", null), Is.False);
                Assert.That(DiskFixRules.Names("ata-WD_XY", "/dev/sdc", "/dev/disk/by-id/ata-WD_X"), Is.False);
                Assert.That(DiskFixRules.SpareRefusal("/dev/disk/by-id/ata-NEW", 4_000, 4_000), Is.Null);
                Assert.That(DiskFixRules.SpareRefusal("/dev/disk/by-id/ata-NEW", 2_000, 4_000), Is.Not.Null);
                Assert.That(DiskFixRules.SpareRefusal(null, 4_000, 4_000), Is.Not.Null, "jamais sans nom stable");
                Assert.That(DiskFixRules.ReplacePath(DiskFixRules.Replace("/dev/disk/by-id/ata-NEW")), Is.EqualTo("/dev/disk/by-id/ata-NEW"));
                Assert.That(DiskFixRules.ReplacePath(DiskFixRules.Online), Is.Null);
            });
        }

        void WornDisk_WhenSmartIsRead_ShouldGiveTheFiguresAndAnEndOfLifeAtTheAverageRate()
        {
            var ata = DiskFixRules.SmartFigures([("Reallocated_Sector_Ct", "24"), ("Power_On_Hours", "26280 (1095 0 0)"), ("Total_LBAs_Written", "1000")], null);
            var nvme = DiskFixRules.SmartFigures([], "Percentage Used: 86%\nData Units Written:   1,000 [512 MB]\nPower On Hours:  2,400\n");
            var today = new DateOnly(2026, 11, 1);
            Assert.Multiple(() =>
            {
                Assert.That(ata, Is.EqualTo(((long?)24, (long?)512_000, (long?)26280)));
                Assert.That(nvme, Is.EqualTo(((long?)null, (long?)512_000_000, (long?)2400)));
                // 90% worn in 100 days: 0.9% per day, 10% left → 12 days.
                Assert.That(DiskFixRules.EndOfLife(10, 2400, today), Is.EqualTo(today.AddDays(12)));
                Assert.That(DiskFixRules.EndOfLife(100, 2400, today), Is.Null, "aucune usure : pas de date");
                Assert.That(DiskFixRules.EndOfLife(99, 2400, today), Is.Null, "au-delà de dix ans");
                Assert.That(DiskFixRules.EndOfLife(10, null, today), Is.Null);
            });
        }
    }

    [TestCase("sdap1", "/dev/sda", false)]
    [TestCase("sdap", "/dev/sda", false)]
    [TestCase("sda1", "/dev/sda", true)]
    [TestCase("nvme0n12", "/dev/nvme0n1", false)]
    [TestCase("nvme0n1p2", "/dev/nvme0n1", true)]
    [TestCase("nvme0n1", "/dev/nvme0n1", true)]
    [TestCase("nvme0n12p1", "/dev/nvme0n1", false)]
    [TestCase("nvme0n12p1", "/dev/nvme0n12", true)]
    public void Names_WhenKernelNameIsPrefixOfAnotherDisk_ShouldBeFalse(string vdev, string devPath, bool expected) =>
        Assert.That(DiskFixRules.Names(vdev, devPath, null), Is.EqualTo(expected));
}
