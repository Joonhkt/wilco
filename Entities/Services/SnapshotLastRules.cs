using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Roll back to the last snapshot", "… and delete it", "Delete the latest snapshot" (▾ menu of the Snapshot button of the VM page and
///     of the grouped bar of the Inventory), pure core, tested: the latest is the one that "current" has as parent (the most recent of the tree,
///     not necessarily the most recently dated); without a readable "current", the most recently dated.
/// </summary>
public static class SnapshotLastRules
{
    /// <summary>
    ///     Name of the snapshot of the current state taken before a rollback: "avant-retour-JJMM-HHMM" (local time); if it already exists
    ///     (two rollbacks within the same minute), "-2", "-3"…
    /// </summary>
    public static string BeforeRollbackName(DateTimeOffset localNow, IEnumerable<string> existing)
    {
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        var name = "avant-retour-" + localNow.ToString("ddMM-HHmm", System.Globalization.CultureInfo.InvariantCulture);
        var candidate = name;
        for (var n = 2; taken.Contains(candidate); n++)
            candidate = $"{name}-{n}";
        return candidate;
    }

    /// <summary>
    ///     Is a disk of the VM on a ZFS storage? Proxmox only rolls back to the most recent snapshot there: the "before the
    ///     rollback" snapshot would become the most recent one and make the rollback fail.
    /// </summary>
    public static bool OnZfs(IEnumerable<GuestDisk> disks, IEnumerable<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(storages);
        var zfs = storages.Where(s => s.Type == "zfspool").Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);
        return disks.Any(d => !d.IsCdrom && d.Storage is not null && zfs.Contains(d.Storage));
    }

    /// <summary>Name of the "latest" snapshot of the tree read from Proxmox ("current" included); null if there is none.</summary>
    /// <param name="entries">Name, parent and date of each entry, "current" included.</param>
    public static string? LatestName(IEnumerable<(string Name, string? Parent, DateTimeOffset? Created)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var real = list.Where(e => e.Name != "current").ToList();
        if (real.Count == 0)
            return null;
        if (list.FirstOrDefault(e => e.Name == "current").Parent is { Length: > 0 } parent && real.Any(e => e.Name == parent))
            return parent;
        return real.OrderByDescending(e => e.Created ?? DateTimeOffset.MinValue).ThenBy(e => e.Name, StringComparer.Ordinal).First().Name;
    }

    /// <summary>The latest snapshot of a list read by the API (marked <see cref="SnapshotDto.Latest" />, otherwise the most recent); null if the
    /// list is empty.</summary>
    public static SnapshotDto? Last(IReadOnlyList<SnapshotDto>? snapshots)
    {
        if (snapshots is not { Count: > 0 })
            return null;
        return snapshots.FirstOrDefault(s => s.Latest)
               ?? snapshots.OrderByDescending(s => s.Created ?? DateTimeOffset.MinValue).ThenBy(s => s.Name, StringComparer.Ordinal).First();
    }

    /// <summary>The rule that designates the "latest" snapshot, stated in the action window.</summary>
    public static string Rule => Messages.Snapshot_Last_Rule;

    /// <summary>Reason to grey out the menu choices: list not read yet, or no snapshot; null if they are possible.</summary>
    public static string? Unavailable(IReadOnlyList<SnapshotDto>? snapshots) =>
        snapshots is null ? Messages.Snapshot_Last_Unread : snapshots.Count == 0 ? Messages.Snapshot_Last_None : null;

    /// <summary>Menu header: "Latest: avant-maj · 24/10 09:12" (the person's time), or "No snapshot".</summary>
    public static string Header(SnapshotDto? last) => last is null
        ? Messages.Snapshot_Last_NoneHeader
        : string.Format(CultureInfo.CurrentCulture, Messages.Snapshot_Last_Header, last.Name, last.Created is { } at ? DisplayFormat.ShortDateTime(at) : "—");

    /// <summary>Permission to delete a snapshot, required in addition to that of taking one or rolling back to it.</summary>
    public static bool Deletes(SnapshotLastAction action) => action != SnapshotLastAction.Rollback;

    /// <summary>The action rolls back to the snapshot (and the VM loses its current state).</summary>
    public static bool RollsBack(SnapshotLastAction action) => action != SnapshotLastAction.Delete;

    /// <summary>Text to retype for several VMs (the VM name for a single one), like "Delete": "roll back 6 VMs".</summary>
    public static string ConfirmText(IReadOnlyList<string> names, SnapshotLastAction action)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 1)
            return names[0];
        var format = action switch
        {
            SnapshotLastAction.Rollback => Messages.Snapshot_Last_ConfirmRollback,
            SnapshotLastAction.RollbackDelete => Messages.Snapshot_Last_ConfirmRollbackDelete,
            _ => Messages.Snapshot_Last_ConfirmDelete
        };
        return string.Format(CultureInfo.CurrentCulture, format, names.Count);
    }

    /// <summary>
    ///     The plan read again at launch is the one seen in the window: same VMs, same latest snapshot for each (a snapshot taken or removed
    ///     in the meantime changes the latest one, the job is then refused).
    /// </summary>
    public static bool SameAsSeen(IReadOnlyList<SnapshotLastItemDto> seen, IReadOnlyList<SnapshotLastItemDto> current) =>
        seen.Select(Key).ToHashSet(StringComparer.Ordinal).SetEquals(current.Select(Key));

    private static string Key(SnapshotLastItemDto item) => $"{item.DatacenterId}\n{item.VmId}\n{item.Snapshot}";

    /// <summary>Typed text matches (common rule <see cref="ConfirmNameRules" />).</summary>
    public static bool Confirmed(string? typed, IReadOnlyList<string> names, SnapshotLastAction action) =>
        ConfirmNameRules.Matches(typed, ConfirmText(names, action));

    /// <summary>Ticked VM, with its snapshots read.</summary>
    public sealed record Input(string DatacenterId, int VmId, string Name, bool Running, bool Template, IReadOnlyList<SnapshotDto> Snapshots);

    /// <summary>
    ///     Latest snapshot of each ticked VM: those that have one (in VM order), and those left aside with the reason
    ///     (template: Proxmox does not roll it back; no snapshot).
    /// </summary>
    public static BulkSnapshotLastPlanDto Plan(IEnumerable<Input> guests, SnapshotLastAction action)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var items = new List<SnapshotLastItemDto>();
        var skipped = new List<SnapshotLastSkippedDto>();
        foreach (var guest in guests.OrderBy(g => g.VmId))
        {
            if (guest.Template && RollsBack(action))
                skipped.Add(new SnapshotLastSkippedDto(guest.DatacenterId, guest.VmId, guest.Name, Messages.Snapshot_Last_Template));
            else if (Last(guest.Snapshots) is not { } last)
                skipped.Add(new SnapshotLastSkippedDto(guest.DatacenterId, guest.VmId, guest.Name, Messages.Snapshot_Last_None));
            else
                items.Add(new SnapshotLastItemDto
                {
                    DatacenterId = guest.DatacenterId, VmId = guest.VmId, Name = guest.Name, Snapshot = last.Name, Created = last.Created,
                    IncludesRam = last.IncludesRam, Running = guest.Running
                });
        }

        return new BulkSnapshotLastPlanDto { Items = items, Skipped = skipped };
    }
}
