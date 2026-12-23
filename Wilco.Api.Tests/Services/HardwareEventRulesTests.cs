using System.Text.Json;
using Wilco.Connecteur.Bmc;

namespace Wilco.Api.Tests.Services;

/// <summary>Event log of the management card, IPMI records (SEL) and Redfish entries.</summary>
[TestFixture]
public sealed class HardwareEventRulesTests
{
    private static byte[] Record(uint stamp, byte sensorType, byte sensor, byte eventDirType, byte data1) =>
        [0x01, 0x00, 0x02, (byte)stamp, (byte)(stamp >> 8), (byte)(stamp >> 16), (byte)(stamp >> 24), 0x20, 0x00, 0x04, sensorType, sensor, eventDirType, data1, 0xFF, 0xFF];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RedfishEntries_WhenUnordered_ShouldGiveTheNewestFirstAndKeepTheCount", RedfishEntries_WhenUnordered_ShouldGiveTheNewestFirstAndKeepTheCount),
            ("IpmiRecord_WhenThresholdCrossedOrCleared_ShouldNameTheThresholdAndTheSeverity", IpmiRecord_WhenThresholdCrossedOrCleared_ShouldNameTheThresholdAndTheSeverity),
            ("IpmiRecord_WhenPowerSupplyLostItsInput_ShouldSayItWithItsDate", IpmiRecord_WhenPowerSupplyLostItsInput_ShouldSayItWithItsDate),
            ("PickLogService_WhenSeveralLogs_ShouldPreferTheSelThenTheIml", PickLogService_WhenSeveralLogs_ShouldPreferTheSelThenTheIml),
            ("IpmiRecord_WhenTimestampIsBeforeCardInitOrRecordTooShort_ShouldHaveNoDateOrBeNull", IpmiRecord_WhenTimestampIsBeforeCardInitOrRecordTooShort_ShouldHaveNoDateOrBeNull),
            ("IpmiRecord_WhenSensorTypeIsUnknown_ShouldStillGiveALine", IpmiRecord_WhenSensorTypeIsUnknown_ShouldStillGiveALine));

        void RedfishEntries_WhenUnordered_ShouldGiveTheNewestFirstAndKeepTheCount()
        {
            using var json = JsonDocument.Parse("""
                { "Members": [
                  { "Created": "2026-10-01T10:00:00+00:00", "Message": "Old", "Severity": "OK" },
                  { "Created": "2026-10-03T10:00:00+00:00", "Message": "Newest", "Severity": "Critical" },
                  { "@odata.id": "/redfish/v1/x/1" },
                  { "Created": "2026-10-02T10:00:00+00:00", "Message": "Middle", "Severity": "Warning" } ] }
                """);

            var entries = HardwareEventRules.RedfishEntries(json.RootElement, 2);

            Assert.That(entries.Select(e => e.Text), Is.EqualTo(new[] { "Newest", "Middle" }));
            Assert.That(entries[0].Severity, Is.EqualTo("Critical"));
        }

        void IpmiRecord_WhenThresholdCrossedOrCleared_ShouldNameTheThresholdAndTheSeverity()
        {
            var critical = HardwareEventRules.IpmiRecord(Record(1_790_000_000, 0x01, 0x30, 0x01, 0x09))!;
            var cleared = HardwareEventRules.IpmiRecord(Record(1_790_000_000, 0x01, 0x30, 0x81, 0x09))!;

            Assert.That(critical.Text, Is.EqualTo("Temperature #0x30: Upper Critical going high"));
            Assert.That(critical.Severity, Is.EqualTo("Critical"));
            Assert.That(cleared.Text, Does.EndWith("(deasserted)"));
            Assert.That(cleared.Severity, Is.Null);
        }

        void IpmiRecord_WhenPowerSupplyLostItsInput_ShouldSayItWithItsDate()
        {
            var entry = HardwareEventRules.IpmiRecord(Record(1_790_000_000, 0x08, 0x31, 0x6F, 0x03));

            Assert.That(entry, Is.Not.Null);
            Assert.That(entry!.Text, Is.EqualTo("Power Supply #0x31: Power Supply AC lost"));
            Assert.That(entry.When, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_790_000_000)));
        }

        void PickLogService_WhenSeveralLogs_ShouldPreferTheSelThenTheIml()
        {
            Assert.That(HardwareEventRules.PickLogService(["/redfish/v1/Managers/iDRAC.Embedded.1/LogServices/Lclog", "/redfish/v1/Managers/iDRAC.Embedded.1/LogServices/Sel"]),
                Does.EndWith("/Sel"));
            Assert.That(HardwareEventRules.PickLogService(["/redfish/v1/Systems/1/LogServices/Event", "/redfish/v1/Systems/1/LogServices/IML"]), Does.EndWith("/IML"));
            Assert.That(HardwareEventRules.PickLogService([]), Is.Null);
        }

        void IpmiRecord_WhenTimestampIsBeforeCardInitOrRecordTooShort_ShouldHaveNoDateOrBeNull()
        {
            Assert.That(HardwareEventRules.IpmiRecord(Record(0x00001000, 0x0C, 0x08, 0x6F, 0x01))!.When, Is.Null);
            Assert.That(HardwareEventRules.IpmiRecord(Record(0x00001000, 0x0C, 0x08, 0x6F, 0x01))!.Text, Does.Contain("Uncorrectable ECC"));
            Assert.That(HardwareEventRules.IpmiRecord(new byte[8]), Is.Null);
        }

        void IpmiRecord_WhenSensorTypeIsUnknown_ShouldStillGiveALine()
        {
            Assert.That(HardwareEventRules.IpmiRecord(Record(1_790_000_000, 0xC3, 0x01, 0x6F, 0x02))!.Text, Is.EqualTo("Sensor type 0xC3 #0x01: event 2"));
        }
    }
}
