using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of "Free" (storage-full): kept and deletable backups, space to free to get back below the warning
///     threshold, preselection, occupancy after, and the ticked list sent back with the action (the API refuses if it has changed).
/// </summary>
public static class StorageReclaimRules
{
    /// <summary>Kept: the most recent (unprotected) of its VM.</summary>
    public const string KeptLatest = "latest";

    /// <summary>Kept: protected in Proxmox.</summary>
    public const string KeptProtected = "protected";

    /// <summary>Kept: no known VM (nothing says another one replaces it).</summary>
    public const string KeptOrphan = "orphan";

    /// <summary>
    ///     Splits the backups: never offered are a protected one, one without a VM, nor the most recent unprotected one of each VM (kept, with their
    ///     reason); the others are deletable, oldest first. <paramref name="knownVmIds" />: the VMs of the datacenter; a storage
    ///     shared with another cluster carries backups of VMs with the same number that are unrelated: those of a VM unknown here are kept
    ///     as "no known VM" (null: all known).
    /// </summary>
    public static (IReadOnlyList<ReclaimBackupDto> Items, IReadOnlyList<ReclaimBackupDto> Kept) Split(IEnumerable<ReclaimBackupDto> backups,
        IReadOnlySet<int>? knownVmIds = null)
    {
        ArgumentNullException.ThrowIfNull(backups);
        var all = backups.ToList();
        bool Known(ReclaimBackupDto b) => b.VmId is > 0 && (knownVmIds is null || knownVmIds.Contains(b.VmId.Value));
        var latest = all.Where(b => b.Protected is false && Known(b)).GroupBy(b => b.VmId!.Value)
            .Select(g => g.OrderByDescending(b => b.CTime).ThenByDescending(b => b.VolId, StringComparer.Ordinal).First().VolId)
            .ToHashSet(StringComparer.Ordinal);
        var kept = new List<ReclaimBackupDto>();
        var items = new List<ReclaimBackupDto>();
        foreach (var backup in all)
        {
            var reason = backup.Protected ? KeptProtected : !Known(backup) ? KeptOrphan : latest.Contains(backup.VolId) ? KeptLatest : null;
            if (reason is null)
                items.Add(backup with { Kept = null });
            else
                kept.Add(backup with { Kept = reason });
        }

        return ([.. items.OrderBy(b => b.CTime).ThenBy(b => b.VolId, StringComparer.Ordinal)],
            [.. kept.OrderBy(b => b.Kept == KeptLatest ? 0 : 1).ThenBy(b => b.VmId ?? int.MaxValue).ThenByDescending(b => b.CTime)]);
    }

    /// <summary>
    ///     Backups of a VM with the same number but from another cluster (shared storage): the number is known on both sides, only the notes
    ///     ("{{guestname}}" by default) tell them apart. If some backups of a number carry the name of our VM, those whose notes are
    ///     filled without this name are foreign (to be treated as "no known VM"); otherwise nothing can be asserted and nothing is discarded.
    /// </summary>
    public static IReadOnlySet<string> Foreign(IEnumerable<(string VolId, int? VmId, string? Notes)> backups, IReadOnlyDictionary<int, string> names)
    {
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(names);
        var foreign = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in backups.Where(b => b.VmId is { } id && names.ContainsKey(id)).GroupBy(b => b.VmId!.Value))
        {
            var name = names[group.Key];
            bool Mine(string? notes) => NamesGuest(notes, name);
            if (!group.Any(b => Mine(b.Notes)))
                continue;
            foreach (var b in group.Where(b => !string.IsNullOrWhiteSpace(b.Notes) && !Mine(b.Notes)))
                foreign.Add(b.VolId);
        }

        return foreign;
    }

    /// <summary>The notes contain the name as a whole word ("web" is not in "web-prod" nor "web01"); case ignored.</summary>
    private static bool NamesGuest(string? notes, string name)
    {
        if (notes is null || name.Length == 0)
            return false;
        static bool InName(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.';
        for (var at = notes.IndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0; at = notes.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + name.Length;
            if ((at == 0 || !InName(notes[at - 1])) && (end == notes.Length || !InName(notes[end])))
                return true;
        }

        return false;
    }

    /// <summary>Bytes to free so that occupancy gets back (strictly) below the threshold; 0: already below.</summary>
    public static long Need(long used, long total, int warningPercent)
    {
        if (total <= 0)
            return 0;
        var limit = total * (warningPercent / 100.0);
        return used < limit ? 0 : (long)Math.Floor(used - limit) + 1;
    }

    /// <summary>Preselection: oldest first, just enough to free <paramref name="need" />; nothing if there is nothing to free.</summary>
    public static IReadOnlyList<string> Preselect(IEnumerable<ReclaimBackupDto> items, long need)
    {
        ArgumentNullException.ThrowIfNull(items);
        var picked = new List<string>();
        long freed = 0;
        foreach (var item in items.OrderBy(b => b.CTime).ThenBy(b => b.VolId, StringComparer.Ordinal))
        {
            if (freed >= need)
                break;
            picked.Add(item.VolId);
            freed += item.Size;
        }

        return picked;
    }

    /// <summary>Occupancy (0 to 1) once <paramref name="freed" /> bytes are freed.</summary>
    public static double After(long used, long total, long freed) => total <= 0 ? 0 : Math.Clamp((double)(used - freed) / total, 0, 1);

    /// <summary>Ticked volumes sent back with the action (<c>HealthFixDto.Shown</c>): one per line, in order, without duplicates.</summary>
    public static string Format(IEnumerable<string> volIds) => string.Join('\n', volIds.Distinct(StringComparer.Ordinal));

    public static IReadOnlyList<string> Parse(string? shown) =>
        [.. (shown ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     Ticked list still valid: not empty, and each ticked volume is still deletable in the list read again (neither gone, nor become the
    ///     most recent of its VM, nor protected); otherwise the action is refused.
    /// </summary>
    public static bool StillValid(IReadOnlyCollection<string> checkedVolIds, IEnumerable<ReclaimBackupDto> items)
    {
        ArgumentNullException.ThrowIfNull(checkedVolIds);
        var current = items.Select(i => i.VolId).ToHashSet(StringComparer.Ordinal);
        return checkedVolIds.Count > 0 && checkedVolIds.All(current.Contains);
    }

    /// <summary>Backup of a container (vzdump-lxc, PBS "ct/"): the audit files it under the container.</summary>
    public static bool IsContainer(string volId) =>
        volId.Contains("vzdump-lxc-", StringComparison.Ordinal) || volId.Contains("backup/ct/", StringComparison.Ordinal);
}
