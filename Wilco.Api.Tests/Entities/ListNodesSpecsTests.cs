using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>list_nodes of the MCP server: CPU, RAM and disk lines added after the node line, without changing the old one.</summary>
[TestFixture]
public sealed class ListNodesSpecsTests
{
    private static readonly NodeSummary Pve1 = new() { DatacenterId = "dc1", Name = "pve1", DatacenterName = "Paris", CpuUsage = 0.25 };

    private static NodeHardwareSpecs Full(bool card) => new()
    {
        Cpu = new NodeCpuSpecs { Model = "Intel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz", Sockets = 2, Cores = 10, Threads = 40, NominalMhz = 2200, CurrentMhz = 2194.8 },
        Ram = card
            ? new NodeRamSpecs { TotalBytes = 256L << 30, Type = "DDR5", SpeedMtPerSecond = 4800, Modules = 16 }
            : new NodeRamSpecs { TotalBytes = 256L << 30 },
        Disks =
        [
            new NodeDiskSpecs { Name = "nvme0n1", Kind = "NVMe", SizeBytes = 1_920_383_410_176, Model = "Micron_7450" },
            new NodeDiskSpecs { Name = "sda", Kind = "SATA", SizeBytes = 480_103_981_056, Model = "SAMSUNG MZ7LH480" }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ListNodes_WhenSpecsRead_ShouldKeepTheOldLineFirstAndAddCpuRamAndDisks", ListNodes_WhenSpecsRead_ShouldKeepTheOldLineFirstAndAddCpuRamAndDisks),
            ("ListNodes_WhenSpecsUnread_ShouldGiveTheOldLineAlone", ListNodes_WhenSpecsUnread_ShouldGiveTheOldLineAlone),
            ("ListNodes_WhenValuesAbsent_ShouldWriteDashes", ListNodes_WhenValuesAbsent_ShouldWriteDashes),
            ("ListNodes_WhenNoManagementCard_ShouldSayTheRamTypeIsUnknown", ListNodes_WhenNoManagementCard_ShouldSayTheRamTypeIsUnknown));

        void ListNodes_WhenSpecsRead_ShouldKeepTheOldLineFirstAndAddCpuRamAndDisks()
        {
            var old = InfraMcpRules.Node(Pve1);

            var lines = InfraMcpRules.Node(Pve1, Full(card: true)).Split(Environment.NewLine);

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Length.EqualTo(4));
                Assert.That(lines[0], Is.EqualTo(old), "la ligne existante n'a pas changé");
                Assert.That(lines[1], Is.EqualTo("CPU : Intel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz, 2 × 10 cœurs, 40 threads, 2,2 GHz nominale, 2195 MHz lue"));
                Assert.That(lines[2], Is.EqualTo("RAM : 256 Gio, DDR5 4800 MT/s, 16 barrettes"));
                Assert.That(lines[3], Is.EqualTo("Disques : nvme0n1 NVMe 1,7 To (Micron_7450) ; sda SATA 447,1 Go (SAMSUNG MZ7LH480)"));
            });
        }

        void ListNodes_WhenSpecsUnread_ShouldGiveTheOldLineAlone()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InfraMcpRules.Node(Pve1, null), Is.EqualTo(InfraMcpRules.Node(Pve1)));
                Assert.That(InfraMcpRules.Node(Pve1, new NodeHardwareSpecs()), Is.EqualTo(InfraMcpRules.Node(Pve1)), "aucune partie lue : aucune ligne");
            });
        }

        void ListNodes_WhenValuesAbsent_ShouldWriteDashes()
        {
            var specs = new NodeHardwareSpecs { Cpu = new NodeCpuSpecs { Sockets = 1, Cores = 8, Threads = 16 }, Disks = [new NodeDiskSpecs { Name = "sda", SizeBytes = 480_103_981_056 }] };

            var text = InfraMcpRules.Node(Pve1, specs);

            Assert.That(text, Does.Contain("CPU : —, 1 × 8 cœurs, 16 threads, — nominale, — lue").And.Contain("Disques : sda — 447,1 Go"));
        }

        void ListNodes_WhenNoManagementCard_ShouldSayTheRamTypeIsUnknown() =>
            Assert.That(InfraMcpRules.Node(Pve1, Full(card: false)), Does.Contain("RAM : 256 Gio, type — (pas d'IPMI)"));
    }
}
