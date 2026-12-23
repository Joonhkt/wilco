using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the bulk actions of the inventory: buttons allowed according to the state of the checked VMs, VMs of each targeted datacenter
///     in the confirmation window, and typed input required when the action touches production.
/// </summary>
public static class InventoryBulkRules
{
    /// <summary>Names shown under a targeted datacenter, the others summed up as "+N".</summary>
    public const int ShownNames = 5;

    /// <summary>
    ///     VM targeted by a bulk HA action: outside HA to put it under HA, never a template (Proxmox refuses it); under HA to take it
    ///     out of it or change its state.
    /// </summary>
    public static bool HaEligible(GuestSummary guest, bool adding)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return adding ? guest is { HaState: null, IsTemplate: false } : guest.HaState is not null;
    }

    /// <summary>Checked VMs on which the action makes sense (not a template, not already in the target state).</summary>
    public static IReadOnlyList<GuestSummary> Runnable(PowerAction action, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => GuestPowerRules.IsAllowed(action, g.Type, g.Status, null, g.IsTemplate))];
    }

    /// <summary>Button of the bulk bar enabled: at least one free checked VM lends itself to it ("Start" grayed out if all are already running).</summary>
    public static bool IsAllowed(PowerAction action, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Any(g => !GuestLockRules.IsBusyLock(g.Lock) && GuestPowerRules.IsAllowed(action, g.Type, g.Status, null, g.IsTemplate));
    }

    /// <summary>Checked VMs that lend themselves to the action ("Start the 2 stopped ones" among 3 checked).</summary>
    public static int CountAllowed(PowerAction action, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Count(g => !GuestLockRules.IsBusyLock(g.Lock) && GuestPowerRules.IsAllowed(action, g.Type, g.Status, null, g.IsTemplate));
    }

    /// <summary>
    ///     Checked lines that the list no longer shows (search, filter): they stay targeted, the bar and the window say so (a VM
    ///     checked then hidden must not go without a sign).
    /// </summary>
    public static IReadOnlyList<T> Hidden<T>(IEnumerable<T> selected, Func<T, bool> isShown)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(isShown);
        return [.. selected.Where(item => !isShown(item))];
    }

    /// <summary>Text left when the VM has no known address (stopped, agent silent) in the copied list.</summary>
    public const string NoValue = "—";

    /// <summary>
    ///     List of the checked VMs to paste into a ticket or an email: one line per VM, "name, number, IP, datacenter › node"; the IP is
    ///     <see cref="NoValue" /> when it is not known.
    /// </summary>
    public static string CopyText(IEnumerable<GuestSummary> guests, Func<GuestSummary, string?> ip)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(ip);
        return string.Join('\n', guests.Select(g =>
            string.Join(", ", g.Name, g.VmId.ToString(CultureInfo.InvariantCulture), string.IsNullOrWhiteSpace(ip(g)) ? NoValue : ip(g),
                $"{g.DatacenterName} › {g.Node}")));
    }

    /// <summary>Nodes shown to the right of "VM" in the bulk bar.</summary>
    public const int ShownNodes = 3;

    /// <summary>
    ///     Targeted nodes, to the right of "VM" in the bulk bar: distinct names separated by commas; beyond
    ///     <paramref name="shown" />, the first ones then "+ N" ("pve-demo1, pve-demo2, pve-demo3, + 2"). Empty if no node.
    /// </summary>
    public static string NodeNames(IEnumerable<string> nodes, int shown = ShownNodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var distinct = nodes.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();
        var kept = Math.Max(1, shown);
        return distinct.Count <= kept
            ? string.Join(", ", distinct)
            : $"{string.Join(", ", distinct.Take(kept))}, + {(distinct.Count - kept).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>"2 of them hidden" under the number of the bulk bar; null if everything checked is displayed.</summary>
    public static string? HiddenNote(int hidden) => hidden switch
    {
        <= 0 => null,
        1 => Messages.Ui_Bulk_HiddenOne,
        _ => string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_HiddenMany, hidden)
    };

    /// <summary>Line of the confirmation window: how many targeted VMs are hidden, and which ones; null if there is none.</summary>
    public static string? HiddenTargets(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_HiddenTargets, names.Count, Names(names));
    }

    /// <summary>Targeted VMs grouped by datacenter (order of the tabs): their number and names, for the card of each datacenter.</summary>
    /// <param name="items">Targeted VMs.</param>
    /// <param name="datacenterOf">Datacenter of a VM.</param>
    /// <param name="nameOf">Name of a VM.</param>
    /// <param name="datacenterOrder">Datacenters in the order of the tabs.</param>
    /// <param name="shown">Names shown before "+N".</param>
    public static IReadOnlyList<BulkTargetGroup> Groups<T>(IEnumerable<T> items, Func<T, string> datacenterOf, Func<T, string> nameOf,
        IReadOnlyList<string> datacenterOrder, int shown = ShownNames)
    {
        ArgumentNullException.ThrowIfNull(nameOf);
        return [.. InventoryViewRules.ByDatacenter(items, datacenterOf, datacenterOrder)
            .Select(g => new BulkTargetGroup(g.DatacenterId, g.Items.Count, Names([.. g.Items.Select(nameOf)], shown)))];
    }

    /// <summary>Names, one per line (<see cref="ObjectList" />); beyond <paramref name="shown" />, the first ones then "+N".</summary>
    public static string Names(IReadOnlyList<string> names, int shown = ShownNames)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count <= shown)
            return ObjectList.Lines(names);
        return ObjectList.Lines([.. names.Take(Math.Max(1, shown)), $"+{(names.Count - Math.Max(1, shown)).ToString(CultureInfo.InvariantCulture)}"]);
    }

    /// <summary>Free checked VMs, and those a task keeps busy (Proxmox lock): excluded from bulk actions, the confirmation says so.</summary>
    public static (List<GuestSummary> Free, List<GuestSummary> Locked) SplitLocked(IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var all = guests.ToList();
        return (all.Where(g => !GuestLockRules.IsBusyLock(g.Lock)).ToList(), all.Where(g => GuestLockRules.IsBusyLock(g.Lock)).ToList());
    }

    /// <summary>Line of the confirmation that names the busy VMs left aside.</summary>
    public static string LockedLeftOut(IReadOnlyList<GuestSummary> locked)
    {
        ArgumentNullException.ThrowIfNull(locked);
        return string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_LockedLeftOut, locked.Count, ObjectList.Block(Names([.. locked.Select(g => g.Name)])));
    }

    /// <summary>Warning of a bulk action ("cuts the power…"), empty if the action has none.</summary>
    public static List<string> GroupWarnings(PowerAction action) => ActionWords.Warning(action, group: true) is { Length: > 0 } w ? [w] : [];

    /// <summary>Summary toast of a bulk action, short: "2 actions started.", followed by "1 failed." only if there are any.</summary>
    public static string Summary(int succeeded, int failed)
    {
        var launched = succeeded > 0 || failed == 0
            ? Words.Format(succeeded, Messages.Ui_Bulk_LaunchedOne, Messages.Ui_Bulk_Launched)
            : null;
        var failures = failed > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Failed, failed) : null;
        return string.Join(" ", new[] { launched, failures }.Where(p => p is not null));
    }

    /// <summary>End of a bulk action without failure: "3 actions completed" (the "started" toast becomes this one).</summary>
    public static string Ended(int count) =>
        Words.Format(count, Messages.Ui_Bulk_EndedOne, Messages.Ui_Bulk_Ended);

    /// <summary>
    ///     Tooltip of the Back up panel: one task per VM and the compression from the defaults of the targeted datacenter (zstd when nothing is set);
    ///     with several datacenters, each keeps its own.
    /// </summary>
    public static string BackupTaskHint(bool singleDatacenter, string? compression) =>
        singleDatacenter
            ? Entities.Localization.Text.T("Une tâche vzdump par VM, compression {0} (sauf vers un PBS).", compression?.ToLowerInvariant() ?? "zstd")
            : Entities.Localization.Text.T("Une tâche vzdump par VM, compression par défaut de chaque datacenter (sauf vers un PBS).");
}

/// <summary>VMs of a datacenter targeted by a bulk action.</summary>
/// <param name="DatacenterId">Datacenter.</param>
/// <param name="Count">Number of VMs.</param>
/// <param name="Names">Their names (the first ones, then "+N").</param>
public sealed record BulkTargetGroup(string DatacenterId, int Count, string Names);
