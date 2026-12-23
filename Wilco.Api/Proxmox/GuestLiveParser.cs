using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Instant counters of GET /nodes/{node}/qemu/{vmid}/status/current: "nics" (per node tap: { "tap100i0": { netin, netout } },
///     bytes accumulated since startup) and "blockstat" (per disk: { "scsi0": { rd_operations, wr_operations, rd_bytes, wr_bytes… } }).
///     A container has neither (only its netin / netout totals): nothing per interface, no disk.
/// </summary>
internal static class GuestLiveParser
{
    public static GuestLiveDto Parse(JsonElement status, DateTimeOffset readAt, bool container)
    {
        var nics = new List<NicCounters>();
        if (!container && status.ValueKind == JsonValueKind.Object && status.TryGetProperty("nics", out var nicMap) && nicMap.ValueKind == JsonValueKind.Object)
        {
            foreach (var nic in nicMap.EnumerateObject())
            {
                if (GuestLiveRates.NicKey(nic.Name) is { } key && nic.Value.ValueKind == JsonValueKind.Object)
                    nics.Add(new NicCounters(key, Counter(nic.Value, "netin"), Counter(nic.Value, "netout")));
            }
        }

        var disks = new List<DiskCounters>();
        var supported = !container && status.ValueKind == JsonValueKind.Object && status.TryGetProperty("blockstat", out var blockMap)
                                   && blockMap.ValueKind == JsonValueKind.Object;
        if (supported)
        {
            foreach (var disk in status.GetProperty("blockstat").EnumerateObject().Where(d => d.Value.ValueKind == JsonValueKind.Object))
            {
                disks.Add(new DiskCounters(disk.Name, Counter(disk.Value, "rd_operations"), Counter(disk.Value, "wr_operations"),
                    Counter(disk.Value, "rd_bytes"), Counter(disk.Value, "wr_bytes")));
            }
        }

        return new GuestLiveDto { ReadAt = readAt, DisksSupported = supported, Nics = nics, Disks = disks };
    }

    /// <summary>Integer counter (Proxmox writes it as a number, sometimes as text); 0 if missing.</summary>
    private static long Counter(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => n,
            JsonValueKind.Number => (long)value.GetDouble(),
            JsonValueKind.String when long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var s) => s,
            _ => 0
        } : 0;
}
