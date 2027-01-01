using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Delete the snapshots" of a maintenance, pure core, tested: only the snapshots that the person saw are deleted. One taken since keeps all
///     those of its VM, which stays on its node with the reason (deleting the others would lose them without letting the VM leave).
/// </summary>
public static class MaintenanceSnapshotRules
{
    /// <summary>The deletion is asked for this VM: for all of them, or for this one.</summary>
    public static bool Asked(bool all, IEnumerable<int>? chosen, int vmId) => all || chosen?.Contains(vmId) == true;

    /// <summary>At least one deletion is asked: the names seen go with the request.</summary>
    public static bool AnyAsked(bool all, IReadOnlyCollection<int> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        return all || chosen.Count > 0;
    }

    /// <summary>Answer "delete its snapshots then move it" given to the question of a job: this VM, and the names the question gave.</summary>
    public static MaintenanceRequest With(MaintenanceRequest request, int vmId, IReadOnlyList<string> shown)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request with
        {
            DeleteSnapshotVmIds = [.. request.DeleteSnapshotVmIds.Where(id => id != vmId), vmId],
            SnapshotsSeen = new Dictionary<int, IReadOnlyList<string>>(request.SnapshotsSeen ?? new Dictionary<int, IReadOnlyList<string>>()) { [vmId] = shown }
        };
    }

    /// <summary>Snapshots shown, per VM, sent with the launch: a VM without a blocking snapshot is left out, one listed twice counts once.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<string>> Seen(IEnumerable<(int VmId, IReadOnlyList<string> Snapshots)> guests) =>
        guests.Where(g => g.Snapshots.Count > 0).GroupBy(g => g.VmId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.SelectMany(x => x.Snapshots).Distinct(StringComparer.Ordinal)]);

    /// <summary>Current snapshots of the VM that were not shown; none if nothing was given to compare.</summary>
    public static IReadOnlyList<string> Unseen(int vmId, IReadOnlyList<string> current, IReadOnlyDictionary<int, IReadOnlyList<string>>? seen) =>
        seen is null ? [] : [.. current.Except(seen.GetValueOrDefault(vmId) ?? [], StringComparer.Ordinal)];

    /// <summary>The snapshots that hold back the VM may be deleted: asked, and all seen.</summary>
    public static bool MayDelete(bool asked, int vmId, IReadOnlyList<string> current, IReadOnlyDictionary<int, IReadOnlyList<string>>? seen) =>
        asked && current.Count > 0 && Unseen(vmId, current, seen).Count == 0;

    /// <summary>Why the VM stays although the deletion was asked: its snapshots taken since, named; null otherwise.</summary>
    public static string? UnseenReason(bool asked, int vmId, IReadOnlyList<string> current, IReadOnlyDictionary<int, IReadOnlyList<string>>? seen) =>
        asked && Unseen(vmId, current, seen) is { Count: > 0 } taken
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Snapshots_Unseen, ObjectList.Block(taken))
            : null;
}
