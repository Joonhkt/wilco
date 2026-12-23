using System.Globalization;
using System.Text.Json;
using Entities.Models;

namespace Wilco.Connecteur.Bmc;

/// <summary>
///     Event log of a host's card, pure core: IPMI record (SEL, 16 bytes) as one readable line, the way
///     ipmitool does (technical text of the card, in English like the Redfish messages), sorted Redfish entries (LogServices). Read-only.
/// </summary>
internal static class HardwareEventRules
{
    /// <summary>SEL timestamp under this threshold: time elapsed since the card was powered on, not a date (IPMI 2.0, 37.1).</summary>
    private const uint PreInitTimestamp = 0x20000000;

    private static readonly Dictionary<byte, string> _SensorTypes = new()
    {
        [0x01] = "Temperature", [0x02] = "Voltage", [0x03] = "Current", [0x04] = "Fan", [0x05] = "Physical Security", [0x06] = "Platform Security",
        [0x07] = "Processor", [0x08] = "Power Supply", [0x09] = "Power Unit", [0x0A] = "Cooling Device", [0x0B] = "Other Units", [0x0C] = "Memory",
        [0x0D] = "Drive Slot", [0x0F] = "System Firmware Progress", [0x10] = "Event Logging Disabled", [0x11] = "Watchdog 1", [0x12] = "System Event",
        [0x13] = "Critical Interrupt", [0x14] = "Button", [0x19] = "Chip Set", [0x1B] = "Cable / Interconnect", [0x1D] = "System Boot Initiated",
        [0x1F] = "OS Boot", [0x20] = "OS Critical Stop", [0x21] = "Slot / Connector", [0x22] = "System ACPI Power State", [0x23] = "Watchdog 2",
        [0x25] = "Entity Presence", [0x28] = "Management Subsystem Health", [0x29] = "Battery", [0x2B] = "Version Change", [0x2C] = "FRU State"
    };

    private static readonly string[] _Thresholds =
    [
        "Lower Non-critical going low", "Lower Non-critical going high", "Lower Critical going low", "Lower Critical going high",
        "Lower Non-recoverable going low", "Lower Non-recoverable going high", "Upper Non-critical going low", "Upper Non-critical going high",
        "Upper Critical going low", "Upper Critical going high", "Upper Non-recoverable going low", "Upper Non-recoverable going high"
    ];

    /// <summary>"sensor-specific" offsets (event type 0x6F) most useful after a crash or a power cut.</summary>
    private static readonly Dictionary<(byte Type, int Offset), string> _Specific = new()
    {
        [(0x05, 0)] = "General Chassis intrusion",
        [(0x07, 0)] = "IERR", [(0x07, 1)] = "Thermal Trip", [(0x07, 7)] = "Presence detected",
        [(0x08, 0)] = "Presence detected", [(0x08, 1)] = "Failure detected", [(0x08, 2)] = "Predictive failure", [(0x08, 3)] = "Power Supply AC lost",
        [(0x08, 4)] = "AC lost or out-of-range", [(0x08, 5)] = "AC out-of-range, but present", [(0x08, 6)] = "Configuration error",
        [(0x09, 0)] = "Power off/down", [(0x09, 1)] = "Power cycle", [(0x09, 4)] = "AC lost", [(0x09, 5)] = "Soft power control failure",
        [(0x09, 6)] = "Failure detected", [(0x09, 7)] = "Predictive failure",
        [(0x0C, 0)] = "Correctable ECC", [(0x0C, 1)] = "Uncorrectable ECC", [(0x0C, 2)] = "Parity", [(0x0C, 3)] = "Memory Scrub Failed",
        [(0x0C, 4)] = "Memory Device Disabled", [(0x0C, 5)] = "Correctable ECC logging limit reached", [(0x0C, 6)] = "Presence detected",
        [(0x0C, 7)] = "Configuration error", [(0x0C, 10)] = "Critical Overtemperature",
        [(0x0D, 0)] = "Drive Present", [(0x0D, 1)] = "Drive Fault", [(0x0D, 2)] = "Predictive Failure", [(0x0D, 7)] = "Rebuild in progress",
        [(0x10, 0)] = "Correctable memory error logging disabled", [(0x10, 1)] = "Event logging disabled", [(0x10, 2)] = "Log area reset/cleared",
        [(0x10, 3)] = "All event logging disabled", [(0x10, 4)] = "Log full", [(0x10, 5)] = "Log almost full",
        [(0x12, 0)] = "System Reconfigured", [(0x12, 1)] = "OEM System boot event", [(0x12, 2)] = "Undetermined system hardware failure",
        [(0x12, 5)] = "Timestamp Clock Sync",
        [(0x13, 0)] = "Front Panel NMI", [(0x13, 4)] = "PCI PERR", [(0x13, 5)] = "PCI SERR", [(0x13, 7)] = "Bus Correctable error",
        [(0x13, 8)] = "Bus Uncorrectable error", [(0x13, 9)] = "Fatal NMI",
        [(0x14, 0)] = "Power Button pressed", [(0x14, 2)] = "Reset Button pressed",
        [(0x1D, 0)] = "Initiated by power up", [(0x1D, 1)] = "Initiated by hard reset", [(0x1D, 2)] = "Initiated by warm reset",
        [(0x20, 0)] = "Stop during OS load", [(0x20, 1)] = "Run-time critical stop",
        [(0x23, 0)] = "Timer expired", [(0x23, 1)] = "Hard reset", [(0x23, 2)] = "Power down", [(0x23, 3)] = "Power cycle"
    };

    /// <summary>
    ///     A SEL record (16 bytes: id, type, timestamp, generator, sensor type and number, event direction and type, data) as
    ///     one dated line; a timestamp from before the card was initialized has no date. Null: record too short.
    /// </summary>
    public static HardwareEventDto? IpmiRecord(ReadOnlySpan<byte> record)
    {
        if (record.Length < 16)
            return null;
        var type = record[2];
        if (type >= 0xE0)
            return new HardwareEventDto { Text = "OEM record (no timestamp)" };
        var stamp = (uint)(record[3] | record[4] << 8 | record[5] << 16 | record[6] << 24);
        DateTimeOffset? when = stamp >= PreInitTimestamp ? DateTimeOffset.FromUnixTimeSeconds(stamp) : null;
        if (type >= 0xC0)
            return new HardwareEventDto { When = when, Text = "OEM record" };
        var sensorType = record[10];
        var sensor = record[11];
        var deasserted = (record[12] & 0x80) != 0;
        var eventType = record[12] & 0x7F;
        var offset = record[13] & 0x0F;
        var name = _SensorTypes.TryGetValue(sensorType, out var known) ? known : $"Sensor type 0x{sensorType:X2}";
        var what = eventType switch
        {
            0x01 when offset < _Thresholds.Length => _Thresholds[offset],
            0x6F when _Specific.TryGetValue((sensorType, offset), out var text) => text,
            _ => $"event {offset.ToString(CultureInfo.InvariantCulture)}"
        };
        var severity = eventType == 0x01 ? offset is >= 2 and <= 5 or >= 8 ? "Critical" : "Warning" : null;
        return new HardwareEventDto
        {
            When = when, Text = $"{name} #0x{sensor:X2}: {what}{(deasserted ? " (deasserted)" : "")}", Severity = deasserted ? null : severity
        };
    }

    /// <summary>
    ///     Redfish log to read among those of the card (<c>LogServices/…</c> links): the SEL (iDRAC, most of them), otherwise the IML or IEL of an
    ///     iLO, otherwise the first. Null: no log.
    /// </summary>
    public static string? PickLogService(IReadOnlyList<string> services)
    {
        foreach (var wanted in (string[])["Sel", "IML", "IEL"])
            if (services.FirstOrDefault(s => s.TrimEnd('/').EndsWith("/" + wanted, StringComparison.OrdinalIgnoreCase)) is { } found)
                return found;
        return services.Count > 0 ? services[0] : null;
    }

    /// <summary>Entries of a Redfish log (expanded Members: Created, Message, Severity), most recent first, <paramref name="count" /> at most.</summary>
    public static IReadOnlyList<HardwareEventDto> RedfishEntries(JsonElement entries, int count)
    {
        if (entries.ValueKind != JsonValueKind.Object || !entries.TryGetProperty("Members", out var members) || members.ValueKind != JsonValueKind.Array)
            return [];
        var read = new List<HardwareEventDto>();
        foreach (var entry in members.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || RedfishJson.Text(entry, "Message") is not { Length: > 0 } message)
                continue;
            DateTimeOffset? when = DateTimeOffset.TryParse(RedfishJson.Text(entry, "Created"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created)
                ? created
                : null;
            read.Add(new HardwareEventDto { When = when, Text = message.Trim(), Severity = RedfishJson.Text(entry, "Severity") is "OK" ? null : RedfishJson.Text(entry, "Severity") });
        }

        return [.. read.OrderByDescending(e => e.When ?? DateTimeOffset.MinValue).Take(Math.Max(1, count))];
    }
}
