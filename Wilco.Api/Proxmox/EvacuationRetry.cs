using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>Difference between the evacuation plan and the actual place of a VM after HA maintenance.</summary>
internal sealed record EvacuationDeviation(int VmId, string Name, string Expected, string Actual);

/// <summary>
///     Failover for the update of a node (pure core, tested): wilco carries the evacuation through itself, HA no longer decides in its
///     place. Next node on a RAM refusal, VMs under HA that block HA maintenance, difference from the plan, local-disk migrations one by one,
///     retry after a QEMU timeout.
/// </summary>
internal static class EvacuationRetry
{
    /// <summary>Definitive Proxmox refusals, which a new attempt does not change (incompatible storage, snapshot, local disk or resource).</summary>
    private static readonly string[] _Certain =
        ["cannot migrate from storage type", "snapshot", "is not available on node", "can't migrate local", "local cdrom", "no such storage", TaskExitRules.InterruptedBySignal];

    /// <summary>
    ///     Next node with room for the VM (same reserve as the plan), the freest after its arrival: allowed by Proxmox, online,
    ///     RAM known, neither the source, nor an already refused node, nor an unavailable node (maintenance, excluded). null: none.
    /// </summary>
    public static string? NextTarget(IEnumerable<MigrationCandidate> candidates, string source, IReadOnlyCollection<string> tried,
        IReadOnlyCollection<string> unavailable, long need, int reservePercent) =>
        candidates
            .Where(c => c is { Online: true, Allowed: true, MemUnknown: false } && c.MemTotal > 0 && c.Node != source && !tried.Contains(c.Node)
                        && !unavailable.Contains(c.Node))
            .Where(c => c.MemUsed + need <= MemoryBudget.Usable(c.MemTotal, reservePercent))
            .OrderBy(c => (double)(c.MemUsed + need) / c.MemTotal)
            .ThenBy(c => c.Node, StringComparer.Ordinal)
            .Select(c => c.Node)
            .FirstOrDefault();

    /// <summary>
    ///     VMs under HA still running on the node: as long as there are some, no HA maintenance (HA would move them according to its own
    ///     choices); wilco moves them first itself.
    /// </summary>
    public static IReadOnlyList<GuestSummary> HaStillOnNode(IEnumerable<GuestSummary> guests, string node) =>
        [.. guests.Where(g => g.Node == node && g is { IsRunning: true, IsTemplate: false } && HaEvacuationRules.Managed(g)).OrderBy(g => g.VmId)];

    /// <summary>Evacuated VMs that are no longer on the node where the plan put them (moved by HA); a vanished VM is not a difference.</summary>
    /// <param name="planned">Evacuated VMs and recorded destination node.</param>
    /// <param name="guests">VMs of the datacenter, read again.</param>
    public static IReadOnlyList<EvacuationDeviation> Deviations(IEnumerable<(int VmId, string Expected)> planned, IEnumerable<GuestSummary> guests)
    {
        var byId = guests.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First());
        return
        [
            .. planned.Where(p => byId.TryGetValue(p.VmId, out var g) && !string.IsNullOrEmpty(p.Expected) && g.Node != p.Expected)
                .Select(p => new EvacuationDeviation(p.VmId, byId[p.VmId].Name, p.Expected, byId[p.VmId].Node))
                .OrderBy(d => d.VmId)
        ];
    }

    /// <summary>Evacuation migration that copies local disks: only one at a time (disk mirroring saturates the disks).</summary>
    public static bool OneAtATime(bool evacuate, int localDisks) => evacuate && localDisks > 0;

    /// <summary>
    ///     Failed evacuation migration retried (same rule as stopping VMs, 3 attempts by default): failed task, attempt
    ///     <paramref name="attempt" /> (1 = the first) below the total <paramref name="attempts" />, and not a definitive Proxmox refusal
    ///     (incompatible storage, snapshot) that a new attempt would not change; QEMU's "got timeout" (heavy disk load) is retried.
    /// </summary>
    public static bool Retry(TaskState state, string? reason, int attempt, long attempts) =>
        state == TaskState.Error && attempt < attempts && !Certain(reason);

    /// <summary>Definitive Proxmox refusal (<see cref="_Certain" />): no new attempt.</summary>
    public static bool Certain(string? reason) => reason is not null && _Certain.Any(c => reason.Contains(c, StringComparison.OrdinalIgnoreCase));

    /// <summary>Failure that lowers the local disk parallelism by one step: any failure the retry handles, so not a definitive refusal.</summary>
    public static bool LowersParallelism(string? reason) => !Certain(reason);

    /// <summary>Short reason of a failed attempt, for the "attempt 2 of 3: …" line: its first line, at most <paramref name="max" /> characters.</summary>
    public static string Short(string? reason, int max = 120)
    {
        var line = (reason ?? "").Split('\n', 2)[0].Trim();
        return line.Length <= max ? line : line[..max].TrimEnd();
    }
}
