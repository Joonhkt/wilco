using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Filter of the VM list of a scheduled backup.</summary>
public enum BackupPickFilter
{
    All,
    Checked,
    NeverBackedUp
}

/// <summary>
///     VMs of a "Selected" scheduled backup (pure core, tested): search by name, number or tag (case-insensitive), counted
///     filters (all, ticked, never backed up), templates left out, one VM per number, in number order.
/// </summary>
public static class BackupJobPickRules
{
    /// <summary>VMs offered (except templates) that match the search; empty: all.</summary>
    public static IReadOnlyList<GuestSummary> Matching(IEnumerable<GuestSummary> guests, string? query)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var words = GuestSearchRules.Words(query);
        return
        [
            .. guests.Where(g => !g.IsTemplate).GroupBy(g => g.VmId).Select(g => g.First())
                .Where(g => words.All(word => GuestSearchRules.Matches(g, word)))
                .OrderBy(g => g.VmId)
        ];
    }

    /// <summary>VMs of the filter among <paramref name="matching" />; "never backed up" without a reading of the backups: none.</summary>
    public static IReadOnlyList<GuestSummary> Shown(IReadOnlyList<GuestSummary> matching, BackupPickFilter filter, IReadOnlySet<int> picked,
        IReadOnlySet<int>? neverBackedUp)
    {
        ArgumentNullException.ThrowIfNull(matching);
        ArgumentNullException.ThrowIfNull(picked);
        return filter switch
        {
            BackupPickFilter.Checked => [.. matching.Where(g => picked.Contains(g.VmId))],
            BackupPickFilter.NeverBackedUp => neverBackedUp is null ? [] : [.. matching.Where(g => neverBackedUp.Contains(g.VmId))],
            _ => matching
        };
    }

    /// <summary>
    ///     Numbers of the VMs without any backup according to the reading of the datacenter's backups (missing from the reading: none either); null
    ///     if it failed.
    /// </summary>
    public static IReadOnlySet<int>? NeverBackedUp(IEnumerable<GuestSummary> guests, DatacenterBackupsDto? backups)
    {
        ArgumentNullException.ThrowIfNull(guests);
        if (backups is not { Error: null })
            return null;
        var backedUp = backups.Guests.Where(s => s.LastBackup is not null).Select(s => s.VmId).ToHashSet();
        return guests.Where(g => !g.IsTemplate && !backedUp.Contains(g.VmId)).Select(g => g.VmId).ToHashSet();
    }

    /// <summary>
    ///     Narrows the list by node, type (VM or CT) and state; an empty set does not filter; all criteria
    ///     are combined.
    /// </summary>
    public static IReadOnlyList<GuestSummary> Narrow(IReadOnlyList<GuestSummary> matching, IReadOnlySet<string> nodes, IReadOnlySet<GuestType> types,
        IReadOnlySet<string> states)
    {
        ArgumentNullException.ThrowIfNull(matching);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(states);
        return
        [
            .. matching.Where(g => (nodes.Count == 0 || nodes.Contains(g.Node)) && (types.Count == 0 || types.Contains(g.Type))
                                   && (states.Count == 0 || states.Contains(g.Status)))
        ];
    }

    /// <summary>
    ///     Ticked numbers (excluded or selected) that are no longer in the datacenter (VM deleted, other datacenter): kept in the list, never
    ///     lost silently. Templates count as present.
    /// </summary>
    public static IReadOnlyList<int> Missing(IEnumerable<int> picked, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(picked);
        ArgumentNullException.ThrowIfNull(guests);
        var known = guests.Select(g => g.VmId).ToHashSet();
        return [.. picked.Where(id => !known.Contains(id)).Distinct().Order()];
    }

    /// <summary>"Tick the N": the displayed VMs not ticked yet (0: button hidden).</summary>
    public static IReadOnlyList<int> ToCheck(IReadOnlyList<GuestSummary> shown, IReadOnlySet<int> picked)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(picked);
        return [.. shown.Select(g => g.VmId).Where(id => !picked.Contains(id))];
    }

    /// <summary>"Name (VMID) · node" of a VM; "VM 105 (not found)" if it is no longer in the datacenter.</summary>
    public static string Line(int vmId, IReadOnlyDictionary<int, GuestSummary> byId) =>
        byId.TryGetValue(vmId, out var guest)
            ? $"{(guest.Name.Length > 0 ? guest.Name : "VM " + vmId.ToString(CultureInfo.InvariantCulture))} ({vmId.ToString(CultureInfo.InvariantCulture)}) · {guest.Node}"
            : Localization.Text.T("VM {0} (introuvable)", vmId.ToString(CultureInfo.InvariantCulture));

    /// <summary>The VMs of a scheduled backup, one per line in number order, the first one of each number if a number is duplicated.</summary>
    public static IReadOnlyList<string> Lines(IEnumerable<int> vmIds, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(guests);
        var byId = guests.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First());
        return [.. vmIds.Distinct().Order().Select(id => Line(id, byId))];
    }
}
