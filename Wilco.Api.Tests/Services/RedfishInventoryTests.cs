using System.Text.Json;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Memory modules and disks read from Redfish resources in the real format (iDRAC, iLO).</summary>
[TestFixture]
public sealed class RedfishInventoryTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MemoryModule_WhenSlotAbsent_ShouldKeepOnlyTheState", MemoryModule_WhenSlotAbsent_ShouldKeepOnlyTheState),
            ("Drive_WhenDriveRead_ShouldGiveSerialModelProtocolMediaAndSize", Drive_WhenDriveRead_ShouldGiveSerialModelProtocolMediaAndSize),
            ("MemoryModule_WhenDimmRead_ShouldGiveTypeSpeedCapacityAndState", MemoryModule_WhenDimmRead_ShouldGiveTypeSpeedCapacityAndState),
            ("DriveLinks_WhenStorageRead_ShouldGiveEachDriveLink", DriveLinks_WhenStorageRead_ShouldGiveEachDriveLink));

        void MemoryModule_WhenSlotAbsent_ShouldKeepOnlyTheState()
        {
            var module = RedfishInventory.MemoryModule(Parse("""{ "Id": "DIMM.Socket.A9", "Status": { "State": "Absent", "Health": null } }"""));

            Assert.Multiple(() =>
            {
                Assert.That(module.DeviceType, Is.Null);
                Assert.That(module.SpeedMtPerSecond, Is.Null);
                Assert.That(module.CapacityMiB, Is.Null);
                Assert.That(module.State, Is.EqualTo("Absent"));
            });
        }

        void Drive_WhenDriveRead_ShouldGiveSerialModelProtocolMediaAndSize()
        {
            var drive = RedfishInventory.Drive(Parse("""
                { "SerialNumber": "S4ABC", "Model": "SAMSUNG MZ7LH480", "Protocol": "SAS", "MediaType": "SSD", "CapacityBytes": 480103981056 }
                """));

            Assert.That((drive.Serial, drive.Model, drive.Protocol, drive.MediaType, drive.CapacityBytes),
                Is.EqualTo(("S4ABC", "SAMSUNG MZ7LH480", "SAS", "SSD", (long?)480103981056)));
        }

        void MemoryModule_WhenDimmRead_ShouldGiveTypeSpeedCapacityAndState()
        {
            var module = RedfishInventory.MemoryModule(Parse("""
                { "Id": "DIMM.Socket.A1", "CapacityMiB": 32768, "MemoryDeviceType": "DDR5", "OperatingSpeedMhz": 4800, "Status": { "State": "Enabled", "Health": "OK" } }
                """));

            Assert.That((module.DeviceType, module.SpeedMtPerSecond, module.CapacityMiB, module.State), Is.EqualTo(("DDR5", (int?)4800, (long?)32768, "Enabled")));
        }

        void DriveLinks_WhenStorageRead_ShouldGiveEachDriveLink()
        {
            var links = RedfishInventory.DriveLinks(Parse("""{ "Drives": [ { "@odata.id": "/redfish/v1/Systems/1/Storage/Drives/0" }, { "@odata.id": "/redfish/v1/Systems/1/Storage/Drives/1" } ] }"""));

            Assert.That(links, Is.EqualTo(new[] { "/redfish/v1/Systems/1/Storage/Drives/0", "/redfish/v1/Systems/1/Storage/Drives/1" }));
            Assert.That(RedfishInventory.DriveLinks(Parse("{}")), Is.Empty);
        }
    }
}
