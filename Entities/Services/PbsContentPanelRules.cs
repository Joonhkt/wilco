using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Sortable columns of the table of groups of a PBS datastore.</summary>
public enum PbsGroupSort
{
    Group,
    Vm,
    Last,
    Count,
    Size,
    Owner
}

/// <summary>
///     Pure core of the content of a PBS datastore (code-behind <c>PbsContentPanel.razor.cs</c>): values of the "Owner" filter, search
///     text, group sorting, displayed age, pill of the last restore test. Tested.
/// </summary>
public static class PbsContentPanelRules
{
    /// <summary>Value of the "Inconsistent owner" filter.</summary>
    public const string OwnerMismatch = "*incoherent*";

    /// <summary>Owner of a group, and "inconsistent owner" if it is.</summary>
    public static IEnumerable<string> OwnerValues(PbsGroupDto group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.Owner is { } owner)
            yield return owner;
        if (group.OwnerAlert is not null)
            yield return OwnerMismatch;
    }

    /// <summary>True if the only filtered owner is "inconsistent".</summary>
    public static bool OnlyOwnerMismatch(IReadOnlySet<string> owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        return owners.Count == 1 && owners.Contains(OwnerMismatch);
    }

    /// <summary>Free search (already trimmed): empty keeps everything, otherwise a piece of the type, ID, namespace, comment, owner or VM.</summary>
    public static bool MatchesSearch(PbsGroupDto group, string search)
    {
        ArgumentNullException.ThrowIfNull(group);
        return search.Length == 0
               || $"{group.BackupType}/{group.BackupId} {group.Namespace} {group.Comment} {group.Owner} {group.Match.Name} {group.Match.DatacenterName}"
                   .Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A click on a column sorts it in ascending order, except Snapshots and Size (largest first).</summary>
    public static bool DescendingFirst(PbsGroupSort key) => key is PbsGroupSort.Count or PbsGroupSort.Size;

    /// <summary>Groups sorted on a column, then by type and by ID (numeric on the left).</summary>
    public static List<PbsGroupDto> Sorted(IEnumerable<PbsGroupDto> groups, PbsGroupSort key, bool descending)
    {
        ArgumentNullException.ThrowIfNull(groups);
        IOrderedEnumerable<PbsGroupDto> sorted = key switch
        {
            PbsGroupSort.Vm => Order(groups, g => g.Match.Name ?? "￿", descending),
            PbsGroupSort.Last => Order(groups, g => g.LastBackup ?? DateTimeOffset.MinValue, descending),
            PbsGroupSort.Count => Order(groups, g => g.Count, descending),
            PbsGroupSort.Size => Order(groups, g => g.LastSize ?? -1, descending),
            PbsGroupSort.Owner => Order(groups, g => g.Owner ?? "", descending),
            _ => Order(groups, g => g.Namespace, descending)
        };
        return sorted.ThenBy(g => g.BackupType, StringComparer.Ordinal).ThenBy(g => g.BackupId.PadLeft(12), StringComparer.Ordinal).ToList();
    }

    private static IOrderedEnumerable<PbsGroupDto> Order<TKey>(IEnumerable<PbsGroupDto> groups, Func<PbsGroupDto, TKey> key, bool descending) =>
        descending ? groups.OrderByDescending(key) : groups.OrderBy(key);

    /// <summary>Age of the last backup: less than 1 h, in hours up to 48 h, then in days.</summary>
    public static string Age(TimeSpan age) =>
        age.TotalHours < 1 ? T("il y a moins d'1 h")
        : age.TotalHours < 48 ? T("il y a {0} h", (int)age.TotalHours)
        : T("il y a {0} j", (int)age.TotalDays);

    /// <summary>Ticked boxes (keys "namespace|vm/101"): everything is ticked if all the displayed rows already are.</summary>
    public static bool AllSelected(IEnumerable<PbsGroupDto> rows, IReadOnlySet<string> selected)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(selected);
        return rows.All(g => selected.Contains(g.Key));
    }

    /// <summary>Table columns: 9 with the "…" menu (operate the PBS), 8 otherwise.</summary>
    public static int Columns(bool canOperate) => canOperate ? 9 : 8;

    /// <summary>Key of the "…" menu of a backup in the detail of a group.</summary>
    public static string SnapshotMenuKey(PbsSnapshotDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return $"snapshot|{snapshot.Time.ToUnixTimeSeconds()}";
    }

    /// <summary>Origin link of the jobs launched from this datastore (their end rereads the content).</summary>
    public static string JobOrigin(string serverId, string store) =>
        $"/pbs/{Uri.EscapeDataString(serverId)}?store={Uri.EscapeDataString(store)}";

    /// <summary>Groups that remain after a deletion is launched (the deleted ones leave the list at once).</summary>
    public static List<PbsGroupDto> WithoutGroups(IEnumerable<PbsGroupDto> groups, IEnumerable<PbsGroupDto> gone)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(gone);
        var keys = gone.Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return [.. groups.Where(g => !keys.Contains(g.Key))];
    }

    /// <summary>Class of the pill of the last restore test.</summary>
    public static string TestBadgeClass(PbsRestoreTestStatus status) => status switch
    {
        PbsRestoreTestStatus.Ok => "badge-success",
        PbsRestoreTestStatus.Failed => "badge-danger",
        _ => "badge-secondary"
    };

    /// <summary>Icon of the pill of the last restore test.</summary>
    public static string TestBadgeIcon(PbsRestoreTestStatus status) => status switch
    {
        PbsRestoreTestStatus.Ok => "bi-check-circle",
        PbsRestoreTestStatus.Failed => "bi-x-circle",
        _ => "bi-hourglass-split"
    };

    /// <summary>Text of the pill of the last restore test.</summary>
    public static string TestBadgeText(PbsRestoreTestStatus status) => status switch
    {
        PbsRestoreTestStatus.Ok => T("Restauration testée"),
        PbsRestoreTestStatus.Failed => T("Test en échec"),
        _ => T("Test en cours")
    };
}
