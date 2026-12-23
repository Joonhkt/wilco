using Entities.Models;

namespace Entities.Services;

/// <summary>An evacuation note awaiting return (origin node, when, by whom).</summary>
public sealed record EvacuationNote(int VmId, string SourceNode, DateTimeOffset At, string By);

/// <summary>"VMs moved off their node by a maintenance" (page badge, "Evacuated" tile of the Inventory), pure core, tested.</summary>
public static class EvacuatedRules
{
    /// <summary>
    ///     The notes whose VM really is elsewhere than on its origin node: a VM already back (by hand), deleted or without a known
    ///     node is not "evacuated". One note per VM (the most recent), sorted by VM number.
    /// </summary>
    /// <param name="notes">Notes of the datacenter not brought back.</param>
    /// <param name="currentNodes">Current node of each VM of the datacenter (VM number → node).</param>
    public static IReadOnlyList<EvacuatedGuestDto> Away(IEnumerable<EvacuationNote> notes, IReadOnlyDictionary<int, string> currentNodes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(currentNodes);
        return [.. notes
            .OrderByDescending(n => n.At)
            .DistinctBy(n => n.VmId)
            .Where(n => currentNodes.TryGetValue(n.VmId, out var now) && now != n.SourceNode)
            .OrderBy(n => n.VmId)
            .Select(n => new EvacuatedGuestDto { VmId = n.VmId, SourceNode = n.SourceNode, CurrentNode = currentNodes[n.VmId], At = n.At, By = n.By })];
    }
}
