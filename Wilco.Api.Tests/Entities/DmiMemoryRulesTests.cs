using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Memory modules read by "dmi-memory" (dmidecode -t memory): slots, sizes, types, speeds; incomplete reading: nothing.</summary>
[TestFixture]
public sealed class DmiMemoryRulesTests
{
    private const long Gio = 1024L * 1024 * 1024;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenServerWithEmptySlots_ShouldKeepEverySlotInOrder", Parse_WhenServerWithEmptySlots_ShouldKeepEverySlotInOrder),
            ("Parse_WhenVirtualMachine_ShouldLeaveTypeAndSpeedEmpty", Parse_WhenVirtualMachine_ShouldLeaveTypeAndSpeedEmpty),
            ("Parse_WhenUnitsAreMegabytesAndTerabytes_ShouldGiveBytes", Parse_WhenUnitsAreMegabytesAndTerabytes_ShouldGiveBytes),
            ("Parse_WhenOutputIsMissingOrCut_ShouldBeNull", Parse_WhenOutputIsMissingOrCut_ShouldBeNull),
            ("ToReadings_ShouldFeedTheRamRuleLikeRedfish", ToReadings_ShouldFeedTheRamRuleLikeRedfish));

        static string Wrap(string body) => $"dmi-begin\n{body}\ndmi-end\n";

        static string Device(string locator, string size, string type = "DDR4", string speed = "3200 MT/s", string configured = "2933 MT/s") =>
            $"Memory Device\n\tSize: {size}\n\tForm Factor: DIMM\n\tLocator: {locator}\n\tBank Locator: P0 CHANNEL A\n\tType: {type}\n\tSpeed: {speed}\n\tConfigured Memory Speed: {configured}";

        void Parse_WhenServerWithEmptySlots_ShouldKeepEverySlotInOrder()
        {
            var body = "Physical Memory Array\n\tNumber Of Devices: 4\n" + Device("DIMM_A1", "32 GB") + "\n" + Device("DIMM_A2", "No Module Installed", "Unknown", "Unknown", "Unknown")
                       + "\n" + Device("DIMM_B1", "32 GB") + "\n" + Device("DIMM_B2", "Not Installed", "Unknown", "Unknown", "Unknown");

            var slots = DmiMemoryRules.Parse(Wrap(body))!;

            Assert.Multiple(() =>
            {
                Assert.That(slots.Select(s => s.Locator), Is.EqualTo(new[] { "DIMM_A1", "DIMM_A2", "DIMM_B1", "DIMM_B2" }));
                Assert.That(slots.Select(s => s.Populated), Is.EqualTo(new[] { true, false, true, false }));
                Assert.That(slots[0], Is.EqualTo(new MemorySlot("DIMM_A1", true, 32 * Gio, "DDR4", 3200, 2933)));
                Assert.That(slots[1], Is.EqualTo(new MemorySlot("DIMM_A2", false, null, null, null, null)));
            });
        }

        void Parse_WhenVirtualMachine_ShouldLeaveTypeAndSpeedEmpty()
        {
            var slots = DmiMemoryRules.Parse(Wrap("Memory Device\n\tSize: 16384 MB\n\tLocator: DIMM 0\n\tType: RAM\n\tSpeed: Unknown\n\tConfigured Memory Speed: Unknown"))!;

            Assert.That(slots, Is.EqualTo(new[] { new MemorySlot("DIMM 0", true, 16 * Gio, null, null, null) }));
        }

        void Parse_WhenUnitsAreMegabytesAndTerabytes_ShouldGiveBytes()
        {
            var slots = DmiMemoryRules.Parse(Wrap("Memory Device\n\tSize: 1 TB\n\tBank Locator: BANK 0\n\tType: DDR5\n\tSpeed: 4800 MHz\nMemory Device\n\tSize: 8192 MB\n\tType: Other"))!;

            Assert.Multiple(() =>
            {
                Assert.That(slots[0], Is.EqualTo(new MemorySlot("BANK 0", true, 1024 * Gio, "DDR5", 4800, null)));
                Assert.That(slots[1], Is.EqualTo(new MemorySlot("Slot 2", true, 8 * Gio, null, null, null)));
            });
        }

        void Parse_WhenOutputIsMissingOrCut_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DmiMemoryRules.Parse(null), Is.Null);
                Assert.That(DmiMemoryRules.Parse(""), Is.Null);
                Assert.That(DmiMemoryRules.Parse("dmi-begin\n" + Device("DIMM_A1", "32 GB")), Is.Null, "pas de balise de fin");
                Assert.That(DmiMemoryRules.Parse(Wrap("")), Is.Empty, "balises sans barrette");
            });
        }

        void ToReadings_ShouldFeedTheRamRuleLikeRedfish()
        {
            var slots = DmiMemoryRules.Parse(Wrap(Device("DIMM_A1", "32 GB") + "\n" + Device("DIMM_A2", "32 GB") + "\n" + Device("DIMM_B1", "No Module Installed", "Unknown", "Unknown", "Unknown")))!;

            var ram = NodeSpecsRules.Ram(64 * Gio, DmiMemoryRules.ToReadings(slots), "ssh");

            Assert.Multiple(() =>
            {
                Assert.That(ram.Type, Is.EqualTo("DDR4"));
                Assert.That(ram.SpeedMtPerSecond, Is.EqualTo(2933), "vitesse de fonctionnement d'abord");
                Assert.That(ram.Modules, Is.EqualTo(2));
                Assert.That(ram.SlotsTotal, Is.EqualTo(3));
                Assert.That(ram.Source, Is.EqualTo("ssh"));
                Assert.That(ram.Slots![2], Is.EqualTo(new NodeRamSlot { Locator = "DIMM_B1" }));
            });
        }
    }
}
