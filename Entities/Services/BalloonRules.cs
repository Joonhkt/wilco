using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Dynamic RAM (balloon) of a QEMU VM, pure core. The balloon only gives RAM back if the minimum memory is below the memory, if the host
///     is above ~80% (pvestatd then inflates the balloons, gradually) and if the guest has the driver. The "reclaimable RAM" is only a
///     displayed estimate: never count it as free RAM in a placement or a capacity.
/// </summary>
public static class BalloonRules
{
    /// <summary>"RAM not reclaimable" Health check.</summary>
    public const string HealthCheck = "balloon-unused";

    public const long MinimumFloorMb = 256;

    /// <summary>Weight of the dynamic RAM ("shares"): the Proxmox default and its maximum.</summary>
    public const int DefaultShares = 1000, MaxShares = 50000;

    private const long Gib = 1024;

    /// <summary>Where to find the Windows driver (VirtIO Balloon and the "Balloon" service).</summary>
    public const string DriverUrl = "https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/stable-virtio/";

    /// <summary>The driver responds: <c>ballooninfo</c> is an object with at least one field (Proxmox puts none without statistics).</summary>
    public static bool HasStats(System.Text.Json.JsonElement? info) =>
        info is { ValueKind: System.Text.Json.JsonValueKind.Object } value && value.EnumerateObject().Any();

    public static BalloonState State(BalloonReading? reading, bool running)
    {
        if (reading is null || reading.MemoryMb <= 0)
            return BalloonState.Unknown;
        if (reading.BalloonMb == 0)
            return BalloonState.Disabled;
        if (reading.BalloonMb is null || reading.BalloonMb >= reading.MemoryMb)
            return BalloonState.NoMargin;
        return running && !reading.HasStats ? BalloonState.NoDriver : BalloonState.Active;
    }

    /// <summary>Suggested minimum memory: (used × factor + margin) rounded to the GB, bounded between 25% and 100% of the memory.</summary>
    public static long ProposedMinimumMb(long memoryMb, long usedBytes, int coefficientPercent, long marginMb)
    {
        var usedMb = usedBytes / ByteUnits.Mib;
        var wanted = usedMb * coefficientPercent / 100.0 + marginMb;
        var rounded = (long)Math.Round(wanted / Gib, MidpointRounding.AwayFromZero) * Gib;
        // Small VM: rounding to the GB reaches the whole RAM although the need stays below it (1 GB: 1024 MB, nothing reclaimable); round in 256 MB steps.
        if (rounded >= memoryMb && wanted < memoryMb)
            rounded = (long)Math.Ceiling(wanted / MinimumFloorMb) * MinimumFloorMb;
        var low = (long)Math.Ceiling(memoryMb * 0.25);
        return Math.Clamp(rounded, Math.Min(low, memoryMb), memoryMb);
    }

    /// <summary>
    ///     Estimated reclaimable RAM (bytes) = allocated − max(used + margin, minimum); 0 if negative. Displayed estimate only:
    ///     given back gradually, and only when the host is above ~80%.
    /// </summary>
    public static long ReclaimableBytes(long allocatedBytes, long usedBytes, long marginMb, long minimumMb = 0) =>
        Math.Max(0, allocatedBytes - Math.Max(usedBytes + marginMb * ByteUnits.Mib, minimumMb * ByteUnits.Mib));

    /// <summary>Same rule for the balloon window and Health: the configured minimum (balloon) counts if it was read and is positive.</summary>
    public static long ReclaimableBytes(long allocatedBytes, long usedBytes, long marginMb, long? balloonMb) =>
        ReclaimableBytes(allocatedBytes, usedBytes, marginMb, balloonMb is > 0 ? balloonMb.Value : 0);

    /// <summary>Valid minimum: from 256 MB to the memory (≤ memory).</summary>
    public static bool IsValidMinimum(long minimumMb, long memoryMb) => minimumMb >= MinimumFloorMb && minimumMb <= memoryMb;

    /// <summary>Can the balloon be forced now? Driver present (statistics), valid target, never below the configured minimum.</summary>
    public static bool CanForce(BalloonState state, long targetMb, long memoryMb, long minimumMb = 0) =>
        state == BalloonState.Active && IsValidMinimum(targetMb, memoryMb) && targetMb >= minimumMb;
}
