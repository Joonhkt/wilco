using Wilco.Connecteur.Bmc;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Reading of a host's hardware from the Redfish (DMTF) resources: memory modules of Systems/{id}/Memory, disks of
///     Systems/{id}/Storage/{n} ("Drives" links). Pure core, never a write.
/// </summary>
internal static class RedfishInventory
{
    /// <summary>A memory module (Memory/{n}): MemoryDeviceType, OperatingSpeedMhz (MT/s), CapacityMiB, Status.State.</summary>
    public static MemoryModuleReading MemoryModule(JsonElement memory) => new(
        RedfishJson.Text(memory, "MemoryDeviceType"),
        Number(memory, "OperatingSpeedMhz") is { } speed ? (int)Math.Round(speed) : null,
        Number(memory, "CapacityMiB") is { } capacity ? (long)capacity : null,
        memory.ValueKind == JsonValueKind.Object && memory.TryGetProperty("Status", out var status) ? RedfishJson.Text(status, "State") : null,
        RedfishJson.Text(memory, "DeviceLocator"));

    /// <summary>A disk (Drive): SerialNumber, Model, Protocol, MediaType, CapacityBytes.</summary>
    public static DriveReading Drive(JsonElement drive) => new(
        RedfishJson.Text(drive, "SerialNumber"), RedfishJson.Text(drive, "Model"), RedfishJson.Text(drive, "Protocol"), RedfishJson.Text(drive, "MediaType"),
        Number(drive, "CapacityBytes") is { } bytes ? (long)bytes : null);

    /// <summary>Links of a controller's disks (Storage/{n}, ""Drives": [{ "@odata.id": … }]").</summary>
    public static IReadOnlyList<string> DriveLinks(JsonElement storage) =>
        storage.ValueKind == JsonValueKind.Object && storage.TryGetProperty("Drives", out var drives) && drives.ValueKind == JsonValueKind.Array
            ? [.. drives.EnumerateArray().Select(d => RedfishJson.Text(d, "@odata.id")).OfType<string>()]
            : [];

    /// <summary>
    ///     Power (Chassis/{id}/Power): instantaneous consumption, average and peak of the card's window (<c>PowerControl[0].PowerMetrics</c>), capacity =
    ///     that of the smallest unit (<c>PowerCapacityWatts</c>: a server's units are redundant), otherwise that of <c>PowerControl</c>. Null if the card gives nothing readable.
    /// </summary>
    public static NodePowerSpecs? Power(JsonElement power)
    {
        if (power.ValueKind != JsonValueKind.Object)
            return null;
        var control = power.TryGetProperty("PowerControl", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 ? list[0] : default;
        var metrics = control.ValueKind == JsonValueKind.Object && control.TryGetProperty("PowerMetrics", out var m) ? m : default;
        var supplies = power.TryGetProperty("PowerSupplies", out var psu) && psu.ValueKind == JsonValueKind.Array
            ? psu.EnumerateArray().Select(s => Number(s, "PowerCapacityWatts")).OfType<double>().Where(w => w > 0).ToList()
            : [];
        var reading = new NodePowerSpecs
        {
            CurrentWatts = Number(control, "PowerConsumedWatts"), AverageWatts = Number(metrics, "AverageConsumedWatts"), PeakWatts = Number(metrics, "MaxConsumedWatts"),
            CapacityWatts = supplies.Count > 0 ? supplies.Min() : Number(control, "PowerCapacityWatts") is > 0 and var capacity ? capacity : null,
            IntervalMinutes = Number(metrics, "IntervalInMin") is > 0 and var interval ? (int)Math.Round(interval) : null
        };
        return reading.CurrentWatts is null && reading.AverageWatts is null && reading.PeakWatts is null && reading.CapacityWatts is null ? null : reading;
    }

    private static double? Number(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }
}
