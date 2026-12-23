using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Page of a node: "Disks" line of the specifications (grouping by type and size, binary unit of the table), orphan OSD.</summary>
[TestFixture]
public sealed class NodeDiskSummaryTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsOrphanOsd_WhenDiskIsMarkedForAnOsdMissingFromCeph_ShouldFlagIt", IsOrphanOsd_WhenDiskIsMarkedForAnOsdMissingFromCeph_ShouldFlagIt),
            ("DiskUse_ShouldSayTheSameOnTileAndTable", DiskUse_ShouldSayTheSameOnTileAndTable),
            ("DiskSummary_WhenDisksShareTypeAndSize_ShouldGroupThemMostNumerousFirst", DiskSummary_WhenDisksShareTypeAndSize_ShouldGroupThemMostNumerousFirst),
            ("""DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable (2_000_398_934_016L, "1,8 To")""", () => DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(2_000_398_934_016L, "1,8 To")),
            ("""DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable (1_920_383_410_176L, "1,7 To")""", () => DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(1_920_383_410_176L, "1,7 To")),
            ("""DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable (8_001_563_222_016L, "7,3 To")""", () => DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(8_001_563_222_016L, "7,3 To")),
            ("""DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable (500_107_862_016L, "465,8 Go")""", () => DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(500_107_862_016L, "465,8 Go")),
            ("""DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable (64_000_000L, "61,0 Mo")""", () => DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(64_000_000L, "61,0 Mo")),
            ("""DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable (0L, "?")""", () => DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(0L, "?")),
            ("DiskSummary_WhenGroupsAreAsNumerous_ShouldPutTheBiggestFirst", DiskSummary_WhenGroupsAreAsNumerous_ShouldPutTheBiggestFirst),
            ("""DiskKind_ShouldNameTheDiskType ("nvme", "NVMe")""", () => DiskKind_ShouldNameTheDiskType("nvme", "NVMe")),
            ("""DiskKind_ShouldNameTheDiskType ("ssd", "SSD")""", () => DiskKind_ShouldNameTheDiskType("ssd", "SSD")),
            ("""DiskKind_ShouldNameTheDiskType ("hdd", "HDD")""", () => DiskKind_ShouldNameTheDiskType("hdd", "HDD")),
            ("""DiskKind_ShouldNameTheDiskType ("usb", "USB")""", () => DiskKind_ShouldNameTheDiskType("usb", "USB")),
            ("""DiskKind_ShouldNameTheDiskType (null, "disque")""", () => DiskKind_ShouldNameTheDiskType(null, "disque")),
            ("""DiskKind_ShouldNameTheDiskType ("unknown", "disque")""", () => DiskKind_ShouldNameTheDiskType("unknown", "disque")),
            ("DiskSummary_WhenNoDisk_ShouldBeEmpty", DiskSummary_WhenNoDisk_ShouldBeEmpty));

        void IsOrphanOsd_WhenDiskIsMarkedForAnOsdMissingFromCeph_ShouldFlagIt()
        {
            var disks = new NodeDisksDto { CephInstalled = true, Osds = [new CephOsdDto { Id = 3, Name = "osd.3", Status = "up" }] };

            Assert.Multiple(() =>
            {
                Assert.That(NodePlanRules.IsOrphanOsd(Disk("sdb", "ssd", 1) with { OsdId = 7 }, disks), Is.True, "osd.7 absent de Ceph");
                Assert.That(NodePlanRules.IsOrphanOsd(Disk("sda", "ssd", 1) with { OsdId = 3 }, disks), Is.False, "osd.3 bien là");
                Assert.That(NodePlanRules.IsOrphanOsd(Disk("sdc", "ssd", 1), disks), Is.False, "disque sans OSD");
                Assert.That(NodePlanRules.IsOrphanOsd(Disk("sdb", "ssd", 1) with { OsdId = 7 }, disks with { CephError = "illisible" }), Is.False,
                    "Ceph illisible : on ne sait pas");
            });
        }

        void DiskUse_ShouldSayTheSameOnTileAndTable()
        {
            var disks = new NodeDisksDto { CephInstalled = true, Osds = [new CephOsdDto { Id = 3, Name = "osd.3", Status = "up" }] };

            Assert.Multiple(() =>
            {
                Assert.That(NodePlanRules.DiskUse(Disk("sdb", "ssd", 1) with { OsdId = 8 }, disks), Is.EqualTo("OSD orphelin (osd.8)"));
                Assert.That(NodePlanRules.DiskUse(Disk("sda", "ssd", 1) with { OsdId = 3 }, disks), Is.EqualTo("osd.3"));
                Assert.That(NodePlanRules.DiskUse(Disk("sdc", "ssd", 1), disks), Is.EqualTo("libre"));
                Assert.That(NodePlanRules.DiskUse(Disk("sdd", "ssd", 1) with { Used = "ZFS" }, disks), Is.EqualTo("ZFS"));
            });
        }

        void DiskSummary_WhenDisksShareTypeAndSize_ShouldGroupThemMostNumerousFirst()
        {
            var disks = new[]
            {
                Disk("sda", "ssd", 480_103_981_056), Disk("nvme0n1", "nvme", 2_000_398_934_016), Disk("nvme1n1", "nvme", 2_000_398_934_016),
                Disk("nvme2n1", "nvme", 2_000_398_934_016), Disk("nvme3n1", "nvme", 2_000_398_934_016), Disk("sdb", "ssd", 480_103_981_056),
                Disk("sdc", "hdd", 8_001_563_222_016)
            };

            Assert.That(NodePlanRules.DiskSummary(disks), Is.EqualTo("4 × NVMe 1,8 To · 2 × SSD 447,1 Go · 1 × HDD 7,3 To"));
        }

        void DiskSize_ShouldGiveTheSizeInTheBinaryUnitsOfTheDiskTable(long bytes, string expected) =>
            Assert.Multiple(() =>
            {
                Assert.That(NodePlanRules.DiskSize(bytes), Is.EqualTo(expected));
                if (bytes > 0)
                    Assert.That(NodePlanRules.DiskSize(bytes), Is.EqualTo(DisplayFormat.Bytes(bytes)), "même taille que le tableau des disques");
            });

        void DiskSummary_WhenGroupsAreAsNumerous_ShouldPutTheBiggestFirst() =>
            Assert.That(NodePlanRules.DiskSummary([Disk("sda", "ssd", 480_103_981_056), Disk("sdb", "hdd", 8_001_563_222_016)]),
                Is.EqualTo("1 × HDD 7,3 To · 1 × SSD 447,1 Go"));

        void DiskKind_ShouldNameTheDiskType(string? type, string expected) => Assert.That(NodePlanRules.DiskKind(type), Is.EqualTo(expected));

        void DiskSummary_WhenNoDisk_ShouldBeEmpty() => Assert.That(NodePlanRules.DiskSummary([]), Is.Empty);
    }

    private static NodeDiskDto Disk(string device, string type, long size) => new() { DevPath = $"/dev/{device}", Type = type, Size = size };
}
