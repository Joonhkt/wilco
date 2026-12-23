using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the inventory views: the "All" tab (the VMs of all datacenters), and the default view without the hosts, where the
///     node of each VM only appears on hover over its row.
/// </summary>
public static class InventoryViewRules
{
    /// <summary>"All" tab: value kept by the browser and in the state of the "Back" button.</summary>
    public const string All = "*";

    /// <summary>Browser preference for the view grouped by host ("By host"); missing: the view without the hosts.</summary>
    public const string ByHostPreference = "host";

    /// <summary>Preference of the "Side by side" trial view (narrowed list on the left, VM page on the right).</summary>
    public const string SideBySidePreference = "side";

    /// <summary>Preference of the "Panel" trial view (full list, VM page that opens on the right over it).</summary>
    public const string PanelPreference = "panel";

    /// <summary>View read back from the browser preference: words separated by "-" ("host-side", old words "hote", "cote", "panneau" still read); missing or unknown: the full page list.</summary>
    public static InventoryView ViewOf(string? preference)
    {
        var view = InventoryView.List;
        foreach (var word in (preference ?? "").Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            view = word switch
            {
                ByHostPreference or "hote" => view | InventoryView.ByHost,
                SideBySidePreference or "cote" => WithLayout(view, InventoryView.SideBySide),
                PanelPreference or "panneau" => WithLayout(view, InventoryView.Panel),
                _ => view
            };
        return view;
    }

    /// <summary>View at opening: that of the address (?view=, shared link, reload) prevails, otherwise the one remembered by the browser (like the tab).</summary>
    public static InventoryView StartView(string? link, string? remembered) => ViewOf(string.IsNullOrEmpty(link) ? remembered : link);

    /// <summary>Value kept by the browser for a view; empty for the full page list.</summary>
    public static string PreferenceOf(InventoryView view) => string.Join('-', new[]
    {
        view.HasFlag(InventoryView.ByHost) ? ByHostPreference : null,
        view.HasFlag(InventoryView.SideBySide) ? SideBySidePreference : null,
        view.HasFlag(InventoryView.Panel) && !view.HasFlag(InventoryView.SideBySide) ? PanelPreference : null
    }.Where(word => word is not null));

    /// <summary>
    ///     Page open after a view change (grouping or layout): it stays open, same VM, as long as the new view shows it
    ///     within the page (Side by side, Panel); in full page it has no room anymore and closes.
    /// </summary>
    public static T? OpenedAfterViewChange<T>(T? opened, InventoryView newView) where T : struct => OpensSheetInPage(newView) ? opened : null;

    /// <summary>Views where a click on a VM opens its page within the page, without changing address (Side by side or Panel, grouped or not).</summary>
    public static bool OpensSheetInPage(InventoryView view) => (view & (InventoryView.SideBySide | InventoryView.Panel)) != 0;

    /// <summary>Layout alone (full page, side by side or panel): the grouping by node is set aside.</summary>
    public static InventoryView LayoutOf(InventoryView view) => view & (InventoryView.SideBySide | InventoryView.Panel);

    /// <summary>Same layout, grouping by node set or removed.</summary>
    public static InventoryView WithGrouping(InventoryView view, bool byHost) =>
        byHost ? view | InventoryView.ByHost : view & ~InventoryView.ByHost;

    /// <summary>Same grouping, layout replaced (<see cref="InventoryView.List" />: the full page).</summary>
    public static InventoryView WithLayout(InventoryView view, InventoryView layout) =>
        (view & InventoryView.ByHost) | (layout & (InventoryView.SideBySide | InventoryView.Panel));

    /// <summary>
    ///     Tab displayed at opening: that of the state kept when coming back from a VM page, then of the link (?dc=), then the one remembered by
    ///     the browser, if it still exists; otherwise "All" when there are several datacenters, the only one otherwise, nothing without a datacenter.
    /// </summary>
    /// <param name="restored">Tab of the kept state ("Back" button).</param>
    /// <param name="link">Datacenter of the link (?dc=).</param>
    /// <param name="remembered">Tab remembered by the browser.</param>
    /// <param name="known">Datacenters of the page.</param>
    public static string StartTab(string? restored, string? link, string? remembered, IReadOnlyList<string> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        foreach (var candidate in new[] { restored, link, remembered })
        {
            if (candidate == All ? known.Count > 1 : candidate is not null && known.Contains(candidate))
                return candidate!;
        }

        return known.Count switch
        {
            0 => "",
            1 => known[0],
            _ => All
        };
    }

    /// <summary>Where the VM is, on hover over its row in the view without the hosts: its node, preceded by its datacenter in "All".</summary>
    public static string Where(bool all, string datacenter, string node) => all ? $"{datacenter} · {node}" : node;

    /// <summary>Separator of the group keys of "All": absent from a node name as from a datacenter identifier.</summary>
    private const char GroupSeparator = '\u001F';

    /// <summary>
    ///     Key of a group of the "By host" view (folded state): the node, preceded by its datacenter in "All", where two nodes with the same name
    ///     stay distinct.
    /// </summary>
    public static string GroupKey(bool all, string datacenterId, string node) => all ? $"{datacenterId}{GroupSeparator}{node}" : node;

    /// <summary>Title of a group of the "By host" view: the node, "Datacenter › node" in "All".</summary>
    public static string GroupLabel(bool all, string datacenter, string node) => all ? $"{datacenter} › {node}" : node;

    /// <summary>
    ///     Groups of the "By host" view: one per node (per datacenter and node in "All"), datacenters in the order of the tabs then nodes
    ///     by name; the VMs keep the received order (table sort).
    /// </summary>
    /// <param name="items">Already sorted VMs.</param>
    /// <param name="all">"All" tab.</param>
    /// <param name="datacenterOf">Datacenter of a VM.</param>
    /// <param name="nodeOf">Node of a VM.</param>
    /// <param name="datacenterName">Displayed name of a datacenter.</param>
    /// <param name="datacenterOrder">Datacenters in the order of the tabs (an unknown one comes last).</param>
    public static IReadOnlyList<InventoryGroup<T>> Groups<T>(IEnumerable<T> items, bool all, Func<T, string> datacenterOf, Func<T, string> nodeOf,
        Func<string, string> datacenterName, IReadOnlyList<string> datacenterOrder)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(datacenterOf);
        ArgumentNullException.ThrowIfNull(nodeOf);
        ArgumentNullException.ThrowIfNull(datacenterName);
        ArgumentNullException.ThrowIfNull(datacenterOrder);
        return items.GroupBy(i => (Datacenter: all ? datacenterOf(i) : "", Node: nodeOf(i)))
            .OrderBy(g => Rank(datacenterOrder, g.Key.Datacenter))
            .ThenBy(g => g.Key.Datacenter, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Node, StringComparer.Ordinal)
            .Select(g => new InventoryGroup<T>(GroupKey(all, g.Key.Datacenter, g.Key.Node),
                GroupLabel(all, all ? datacenterName(g.Key.Datacenter) : "", g.Key.Node), [.. g]))
            .ToList();
    }

    /// <summary>Checked VMs grouped by datacenter, in the order of the tabs: one target (and its arming) per targeted datacenter.</summary>
    /// <param name="items">Checked VMs.</param>
    /// <param name="datacenterOf">Datacenter of a VM.</param>
    /// <param name="datacenterOrder">Datacenters in the order of the tabs (an unknown one comes last).</param>
    public static IReadOnlyList<(string DatacenterId, IReadOnlyList<T> Items)> ByDatacenter<T>(IEnumerable<T> items, Func<T, string> datacenterOf,
        IReadOnlyList<string> datacenterOrder)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(datacenterOf);
        ArgumentNullException.ThrowIfNull(datacenterOrder);
        return items.GroupBy(datacenterOf, StringComparer.Ordinal)
            .OrderBy(g => Rank(datacenterOrder, g.Key))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, (IReadOnlyList<T>)[.. g]))
            .ToList();
    }

    /// <summary>
    ///     Displayed datacenters that do not answer (stopped or slow): the chosen tab, or all of them in "All". Empty list of a datacenter that is
    ///     down: the page says so, rather than "Nothing matches the filters".
    /// </summary>
    public static IReadOnlyList<DatacenterHealth> Unreachable(IEnumerable<DatacenterHealth> datacenters, string? shown)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        return [.. datacenters.Where(d => !d.Reachable && (shown == All || d.Datacenter.Id == shown))];
    }

    /// <summary>Datacenter common to all the checked VMs (bulk migration possible), null if there are several or none.</summary>
    public static string? SingleDatacenter(IEnumerable<string> datacenterIds)
    {
        ArgumentNullException.ThrowIfNull(datacenterIds);
        var distinct = datacenterIds.Distinct(StringComparer.Ordinal).Take(2).ToList();
        return distinct.Count == 1 ? distinct[0] : null;
    }

    private static int Rank(IReadOnlyList<string> order, string datacenterId)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i], datacenterId, StringComparison.Ordinal))
                return i;
        }

        return int.MaxValue;
    }
}

/// <summary>Group of the "By host" view: key (folded state), displayed title and VMs of the node.</summary>
/// <param name="Key">Key of the group (<see cref="InventoryViewRules.GroupKey" />).</param>
/// <param name="Label">Displayed title.</param>
/// <param name="Items">VMs of the node, in the received order.</param>
public sealed record InventoryGroup<T>(string Key, string Label, IReadOnlyList<T> Items);

/// <summary>
///     Views of the inventory, two settings that combine: the grouping (<see cref="ByHost" /> set or not: the VMs under their node)
///     and the layout (full page, <see cref="SideBySide" /> or <see cref="Panel" />, the VM page within the page).
/// </summary>
[Flags]
public enum InventoryView
{
    List = 0,
    ByHost = 1,
    SideBySide = 2,
    Panel = 4
}
