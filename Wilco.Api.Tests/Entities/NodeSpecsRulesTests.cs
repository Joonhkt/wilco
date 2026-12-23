using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Hardware of a host: nominal processor frequency, kind of disks, RAM type and speed through the management card.</summary>
[TestFixture]
public sealed class NodeSpecsRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Ram_WhenModulesAbsentOrDisabled_ShouldIgnoreThem", Ram_WhenModulesAbsentOrDisabled_ShouldIgnoreThem),
            ("FindDrive_WhenSerialMatches_ShouldTakeThatDriveAndWhenModelIsAmbiguousNone", FindDrive_WhenSerialMatches_ShouldTakeThatDriveAndWhenModelIsAmbiguousNone),
            ("Ram_WhenNoCard_ShouldKeepOnlyTheTotal", Ram_WhenNoCard_ShouldKeepOnlyTheTotal),
            ("Cpu_WhenStatusRead_ShouldKeepTheNominalAndTheCurrentFrequency", Cpu_WhenStatusRead_ShouldKeepTheNominalAndTheCurrentFrequency),
            ("Build_WhenSdNvmeAndHddDisks_ShouldGiveEachItsKindSortedByName", Build_WhenSdNvmeAndHddDisks_ShouldGiveEachItsKindSortedByName),
            ("DiskKind_WhenSdDiskWithoutCard_ShouldSaySataOrSasAndHddForARotatingDisk", DiskKind_WhenSdDiskWithoutCard_ShouldSaySataOrSasAndHddForARotatingDisk),
            ("DiskKind_WhenCardSaysSasOrSata_ShouldRefineTheSdDisk", DiskKind_WhenCardSaysSasOrSata_ShouldRefineTheSdDisk),
            ("Ram_WhenModulesDiffer_ShouldTakeTheMostCommonTypeAndSpeed", Ram_WhenModulesDiffer_ShouldTakeTheMostCommonTypeAndSpeed),
            ("Build_WhenCardSaysSasForAnSdDisk_ShouldWriteSas", Build_WhenCardSaysSasForAnSdDisk_ShouldWriteSas),
            ("Build_WhenNothingRead_ShouldGiveNullParts", Build_WhenNothingRead_ShouldGiveNullParts),
            ("""NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz ("Intel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz", 2200d)""", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz("Intel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz", 2200d)),
            ("""NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz ("Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz", 2400d)""", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz("Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz", 2400d)),
            ("""NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz ("Intel(R) Core(TM) i7-8700 CPU @ 3,20 GHz", 3200d)""", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz("Intel(R) Core(TM) i7-8700 CPU @ 3,20 GHz", 3200d)),
            ("""NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz ("Intel(R) Xeon(R) Gold 6130 CPU @ 2.10GHz", 2100d)""", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz("Intel(R) Xeon(R) Gold 6130 CPU @ 2.10GHz", 2100d)),
            ("""NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz ("AMD EPYC 7313P 16-Core Processor", null)""", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz("AMD EPYC 7313P 16-Core Processor", null)),
            ("""NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz ("", null)""", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz("", null)),
            ("NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz (null, null)", () => NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz(null, null)),
            ("DiskKind_WhenNvmePath_ShouldBeNvme", DiskKind_WhenNvmePath_ShouldBeNvme));

        void Ram_WhenModulesAbsentOrDisabled_ShouldIgnoreThem()
        {
            MemoryModuleReading[] modules =
            [
                new("DDR5", 4800, 32768, "Enabled"), new("DDR5", 4800, 32768, "Enabled"), new(null, null, null, "Absent"), new("DDR4", 2133, 16384, "Absent"),
                new("DDR4", 2133, 16384, "Disabled")
            ];

            var ram = NodeSpecsRules.Ram(64L << 30, modules);

            Assert.Multiple(() =>
            {
                Assert.That(ram.Type, Is.EqualTo("DDR5"));
                Assert.That(ram.SpeedMtPerSecond, Is.EqualTo(4800));
                Assert.That(ram.Modules, Is.EqualTo(2));
            });
        }

        void FindDrive_WhenSerialMatches_ShouldTakeThatDriveAndWhenModelIsAmbiguousNone()
        {
            DriveReading[] drives =
            [
                new("AAA", "SAMSUNG X", "SATA", "SSD", 1), new("BBB", "SAMSUNG X", "SAS", "SSD", 1), new("CCC", "KIOXIA Y", "SAS", "SSD", 1), new("DDD", "KIOXIA Y", "SAS", "SSD", 1)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSpecsRules.FindDrive(drives, " bbb ", "SAMSUNG X")?.Protocol, Is.EqualTo("SAS"), "numéro de série");
                Assert.That(NodeSpecsRules.FindDrive(drives, "ZZZ", "SAMSUNG X"), Is.Null, "même modèle, deux protocoles");
                Assert.That(NodeSpecsRules.FindDrive(drives, null, "KIOXIA Y")?.Protocol, Is.EqualTo("SAS"), "même modèle, même protocole");
                Assert.That(NodeSpecsRules.FindDrive(null, "AAA", "SAMSUNG X"), Is.Null);
            });
        }

        void Ram_WhenNoCard_ShouldKeepOnlyTheTotal()
        {
            var ram = NodeSpecsRules.Ram(64L << 30, null);

            Assert.Multiple(() =>
            {
                Assert.That(ram.TotalBytes, Is.EqualTo(64L << 30));
                Assert.That(ram.Type, Is.Null);
                Assert.That(ram.SpeedMtPerSecond, Is.Null);
                Assert.That(ram.Modules, Is.Null);
            });
        }

        void Cpu_WhenStatusRead_ShouldKeepTheNominalAndTheCurrentFrequency()
        {
            var cpu = NodeSpecsRules.Cpu(new NodeStatusDto { CpuModel = "Intel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz", Sockets = 2, Cores = 10, Threads = 40, Mhz = 2194.8 });

            Assert.Multiple(() =>
            {
                Assert.That(cpu.NominalMhz, Is.EqualTo(2200d));
                Assert.That(cpu.CurrentMhz, Is.EqualTo(2194.8));
                Assert.That((cpu.Sockets, cpu.Cores, cpu.Threads), Is.EqualTo((2, 10, 40)));
            });
        }

        void Build_WhenSdNvmeAndHddDisks_ShouldGiveEachItsKindSortedByName()
        {
            PveDiskReading[] disks =
            [
                new("/dev/sdb", "hdd", "WDC WD40", "W1", 4_000_787_030_016), new("/dev/nvme0n1", "nvme", "Micron_7450", "M1", 960_197_124_096),
                new("/dev/sda", "ssd", "SAMSUNG MZ7LH480", "S1", 480_103_981_056)
            ];

            var specs = NodeSpecsRules.Build(new NodeStatusDto { MemTotal = 64L << 30 }, disks, null, null);

            Assert.That(specs.Disks!.Select(d => (d.Name, d.Kind)), Is.EqualTo(new[] { ("nvme0n1", "NVMe"), ("sda", "SATA ou SAS"), ("sdb", "HDD") }));
        }

        void DiskKind_WhenSdDiskWithoutCard_ShouldSaySataOrSasAndHddForARotatingDisk()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSpecsRules.DiskKind("/dev/sda", "ssd", null), Is.EqualTo("SATA ou SAS"));
                Assert.That(NodeSpecsRules.DiskKind("/dev/sdb", "unknown", null), Is.EqualTo("SATA ou SAS"));
                Assert.That(NodeSpecsRules.DiskKind("/dev/sdc", "hdd", null), Is.EqualTo("HDD"));
            });
        }

        void DiskKind_WhenCardSaysSasOrSata_ShouldRefineTheSdDisk()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSpecsRules.DiskKind("/dev/sda", "ssd", new DriveReading("S1", "M", "SAS", "SSD", 1)), Is.EqualTo("SAS"));
                Assert.That(NodeSpecsRules.DiskKind("/dev/sdb", "ssd", new DriveReading("S2", "M", "sata", "SSD", 1)), Is.EqualTo("SATA"));
                Assert.That(NodeSpecsRules.DiskKind("/dev/sdc", "ssd", new DriveReading("S3", "M", "NVMe", "SSD", 1)), Is.EqualTo("NVMe"));
            });
        }

        void Ram_WhenModulesDiffer_ShouldTakeTheMostCommonTypeAndSpeed()
        {
            MemoryModuleReading[] modules =
            [
                new("DDR4", 3200, 32768, "Enabled"), new("DDR4", 3200, 32768, "Enabled"), new("DDR4", 2933, 32768, "Enabled")
            ];

            var ram = NodeSpecsRules.Ram(96L << 30, modules);

            Assert.That((ram.Type, ram.SpeedMtPerSecond, ram.Modules), Is.EqualTo(("DDR4", 3200, 3)));
        }

        void Build_WhenCardSaysSasForAnSdDisk_ShouldWriteSas()
        {
            PveDiskReading[] disks = [new("/dev/sda", "ssd", "SAMSUNG MZ7LH480", "S1", 480_103_981_056)];
            DriveReading[] drives = [new("S1", "SAMSUNG MZ7LH480", "SAS", "SSD", 480_103_981_056)];

            Assert.That(NodeSpecsRules.Build(null, disks, null, drives).Disks![0].Kind, Is.EqualTo("SAS"));
        }

        void Build_WhenNothingRead_ShouldGiveNullParts()
        {
            var specs = NodeSpecsRules.Build(null, null, null, null);

            Assert.That((specs.Cpu, specs.Ram, specs.Disks), Is.EqualTo(((NodeCpuSpecs?)null, (NodeRamSpecs?)null, (IReadOnlyList<NodeDiskSpecs>?)null)));
        }

        void NominalMhz_WhenModelCarriesGhz_ShouldReadItInMhz(string? model, double? expected) =>
            Assert.That(NodeSpecsRules.NominalMhz(model), Is.EqualTo(expected));

        void DiskKind_WhenNvmePath_ShouldBeNvme() =>
            Assert.That(NodeSpecsRules.DiskKind("/dev/nvme0n1", "nvme", null), Is.EqualTo("NVMe"));
    }
}
