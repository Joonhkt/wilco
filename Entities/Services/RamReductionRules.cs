using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of "Reduce RAM": the measure of the last 30 days (peak, average, maximum per day) and the offered value,
///     peak + set margin, rounded up to the next GB, never below the used RAM; without enough days of measures, no offer.
/// </summary>
public static class RamReductionRules
{
    public const string NoHistory = "no-history";
    public const string Nothing = "nothing";

    private const long Gb = 1L << 30;

    /// <summary>Reading of a used RAM history: peak, average, days covered and maximum per day (from oldest to newest).</summary>
    public sealed record Reading(long? Peak, long? Average, int Days, IReadOnlyList<long> Daily);

    /// <remarks>
    ///     Only the measures made since <paramref name="since" /> (creation of the current VM, <see cref="GuestCreationRules" />) count:
    ///     Proxmox keeps the history by number, that of a deleted VM passes to the next one with the same number.
    /// </remarks>
    public static Reading Read(IEnumerable<(DateTimeOffset Time, double? Used)> points, DateTimeOffset now, int windowDays, DateTimeOffset? since = null)
    {
        var used = points.Where(p => p.Used is > 0 && p.Time <= now && p.Time > now.AddDays(-windowDays - 1) && (since is not { } s || p.Time >= s))
            .OrderBy(p => p.Time).ToList();
        if (used.Count == 0)
            return new Reading(null, null, 0, []);
        var days = Math.Max(1, (int)Math.Round((now - used[0].Time).TotalDays, MidpointRounding.AwayFromZero));
        var daily = used.GroupBy(p => p.Time.UtcDateTime.Date).OrderBy(g => g.Key).Select(g => (long)g.Max(p => p.Used!.Value)).ToList();
        return new Reading((long)used.Max(p => p.Used!.Value), (long)used.Average(p => p.Used!.Value), days, daily);
    }

    /// <summary>
    ///     Used RAM of a history point, at most the RAM assigned at that time: without a balloon, Proxmox measures the memory of the QEMU process
    ///     seen from the host (QEMU overhead, video memory included), which sometimes exceeds the assigned one; this surplus is not a need of the VM.
    /// </summary>
    public static double? Used(double? mem, double? maxMem) => mem is { } m && maxMem is > 0 ? Math.Min(m, maxMem.Value) : mem;

    /// <summary>Peak + <paramref name="marginPercent" />, rounded up to the next GB, at least 1 GB and never below the RAM used now.</summary>
    public static long Propose(long peak, int marginPercent, long usedNow)
    {
        var wanted = Math.Max(peak * (100 + marginPercent) / 100, usedNow);
        return Math.Max(1, (wanted + Gb - 1) / Gb) * Gb;
    }

    /// <summary>Line of a VM: measure, offer or the reason for its absence (not enough days, nothing to reduce).</summary>
    public static RamReductionRowDto Row(GuestSummary guest, Reading reading, int marginPercent, int minDays)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(reading);
        var allocated = guest.MemTotal;
        var row = new RamReductionRowDto
        {
            VmId = guest.VmId, Name = guest.Name, Type = guest.Type, AllocatedBytes = allocated, PeakBytes = reading.Peak, AverageBytes = reading.Average,
            DaysOfData = reading.Days, Hot = guest.Type == GuestType.Lxc, Daily = reading.Daily
        };
        if (reading.Peak is not { } peak || reading.Days < minDays)
            return row with { Reason = NoHistory };
        var proposed = Propose(peak, marginPercent, (long)guest.MemUsed);
        return proposed >= allocated ? row with { Reason = Nothing } : row with { ProposedBytes = proposed };
    }

    /// <summary>Acceptable new RAM (MB): a real reduction, and not below the RAM used now.</summary>
    public static bool IsReduction(long newMb, long allocatedBytes, long usedBytes) =>
        newMb > 0 && (newMb << 20) < allocatedBytes && (newMb << 20) >= usedBytes;
}
