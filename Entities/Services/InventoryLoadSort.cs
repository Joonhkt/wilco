using Entities.Models;

namespace Entities.Services;

/// <summary>
///     CPU and RAM sorts of the VM inventory (pure core, tested): allocated, used in absolute terms, 24 h max. Stopped VMs, templates and VMs of
///     an unreachable node (nothing configured read) stay at the bottom of the "used" and "24 h max" sorts, in both directions.
/// </summary>
public static class InventoryLoadSort
{
    /// <summary>Allocated: configured vCPUs.</summary>
    public static double CpuAllocated(GuestSummary g) => g.CpuCores;

    /// <summary>Allocated: configured RAM, in bytes.</summary>
    public static double MemAllocated(GuestSummary g) => g.MemTotal;

    /// <summary>Used: busy vCPUs (usage × vCPU), null if there is nothing to compare.</summary>
    public static double? CpuUsed(GuestSummary g) => Comparable(g) ? g.CpuUsage * g.CpuCores : null;

    /// <summary>Used: occupied RAM, in bytes, null if there is nothing to compare.</summary>
    public static double? MemUsed(GuestSummary g) => Comparable(g) && g.MemTotal > 0 ? g.MemUsed : null;

    /// <summary>24 h max: vCPUs (without a reading, the current usage), null if there is nothing to compare.</summary>
    public static double? CpuMax(GuestSummary g) => Comparable(g) ? (g.CpuPeak ?? g.CpuUsage) * g.CpuCores : null;

    /// <summary>24 h max: RAM in bytes (without a reading, the current usage), null if there is nothing to compare.</summary>
    public static double? MemMax(GuestSummary g) =>
        Comparable(g) && g.MemTotal > 0 ? (g.MemPeak ?? DisplayFormat.Ratio(g.MemUsed, g.MemTotal)) * g.MemTotal : null;

    /// <summary>Sort key: the value, or what it takes to stay at the bottom whatever the direction.</summary>
    public static double Key(double? value, bool descending) => value ?? (descending ? -1 : double.MaxValue);

    private static bool Comparable(GuestSummary g) => g.IsRunning && !g.IsTemplate && g.CpuCores > 0;
}
