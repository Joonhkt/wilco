using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class GuestLiveParserTests
{
    private static readonly DateTimeOffset _At = new(2026, 10, 7, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenQemuStatus_ShouldReadNicsPerTapAndBlockstatPerDisk", Parse_WhenQemuStatus_ShouldReadNicsPerTapAndBlockstatPerDisk),
            ("Parse_WhenContainerOrStoppedVm_ShouldGiveNothingPerInterfaceOrDisk", Parse_WhenContainerOrStoppedVm_ShouldGiveNothingPerInterfaceOrDisk));

        void Parse_WhenQemuStatus_ShouldReadNicsPerTapAndBlockstatPerDisk()
        {
            // Extrait de GET /nodes/pve1/qemu/5011/status/current (Proxmox VE 9).
            using var json = JsonDocument.Parse("""
                {
                  "status": "running", "vmid": 5011, "netin": 12345, "netout": 678,
                  "nics": { "tap5011i0": { "netin": 12000, "netout": 600 }, "tap5011i1": { "netin": 345, "netout": 78 } },
                  "blockstat": {
                    "scsi0": { "rd_operations": 1500, "wr_operations": 820, "rd_bytes": 61440000, "wr_bytes": "8192000", "flush_operations": 12,
                               "rd_total_time_ns": 900000, "idle_time_ns": 15000, "timed_stats": [] },
                    "ide2": { "rd_operations": 4, "wr_operations": 0, "rd_bytes": 2048, "wr_bytes": 0 }
                  }
                }
                """);

            var live = GuestLiveParser.Parse(json.RootElement, _At, container: false);

            Assert.Multiple(() =>
            {
                Assert.That(live.ReadAt, Is.EqualTo(_At));
                Assert.That(live.Nics, Is.EqualTo(new[] { new NicCounters("net0", 12000, 600), new NicCounters("net1", 345, 78) }));
                Assert.That(live.DisksSupported, Is.True);
                Assert.That(live.Disks, Does.Contain(new DiskCounters("scsi0", 1500, 820, 61440000, 8192000)));
                Assert.That(live.Disks.Select(d => d.Key), Is.EqualTo(new[] { "scsi0", "ide2" }));
            });
        }

        void Parse_WhenContainerOrStoppedVm_ShouldGiveNothingPerInterfaceOrDisk()
        {
            using var lxc = JsonDocument.Parse("""{ "status": "running", "netin": 1000, "netout": 20, "diskread": 0 }""");
            using var stopped = JsonDocument.Parse("""{ "status": "stopped", "qmpstatus": "stopped" }""");

            var container = GuestLiveParser.Parse(lxc.RootElement, _At, container: true);
            var vm = GuestLiveParser.Parse(stopped.RootElement, _At, container: false);

            Assert.Multiple(() =>
            {
                Assert.That(container.Nics, Is.Empty);
                Assert.That(container.DisksSupported, Is.False);
                Assert.That(vm.Nics, Is.Empty);
                Assert.That(vm.DisksSupported, Is.False);
            });
        }
    }
}
