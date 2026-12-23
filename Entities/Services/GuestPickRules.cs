using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     VM selection of the VM picker of the action scheduler: search (name, number, tag), state filter (empty = all), node filter
///     (empty = all), "check all" of the visible VMs and toggle of one VM (only the toggle is also used by the Inventory). The search is
///     that of <see cref="GuestSearchRules" />.
/// </summary>
public static class GuestPickRules
{
    /// <summary>State filter: empty = all, <see cref="GuestStatuses.Running" /> = running, otherwise stopped (everything that is not running).</summary>
    public static bool MatchesState(GuestSummary guest, string? state) =>
        string.IsNullOrEmpty(state) || (state == GuestStatuses.Running ? guest.IsRunning : !guest.IsRunning);

    /// <summary>Node filter: empty = all, otherwise the exact name.</summary>
    public static bool MatchesNode(GuestSummary guest, string? node) => string.IsNullOrEmpty(node) || guest.Node == node;

    /// <summary>
    ///     VMs retained by the three filters, in the order received; the search is that of the Inventory (word by word, case ignored).
    /// </summary>
    public static IReadOnlyList<GuestSummary> Visible(IEnumerable<GuestSummary> guests, string? search, string? state, string? node) =>
        [.. guests.Where(g => MatchesState(g, state) && MatchesNode(g, node)
                              && GuestSearchRules.Words(search).All(word => GuestSearchRules.Matches(g, word)))];

    /// <summary>
    ///     Filters of the VM picker, the same as the Inventory: status, HA, node, tags and VNet with multiple choice (empty = all).
    /// </summary>
    public sealed class Filters
    {
        public string Search { get; set; } = "";

        public IReadOnlySet<string> Statuses { get; set; } = new HashSet<string>();

        public IReadOnlySet<string> Ha { get; set; } = new HashSet<string>();

        public IReadOnlySet<string> Nodes { get; set; } = new HashSet<string>();

        public IReadOnlySet<string> Tags { get; set; } = new HashSet<string>();

        public IReadOnlySet<string> Vnets { get; set; } = new HashSet<string>();

        /// <summary>No filter set (search included).</summary>
        public bool IsEmpty => string.IsNullOrWhiteSpace(Search) && Statuses.Count + Ha.Count + Nodes.Count + Tags.Count + Vnets.Count == 0;
    }

    /// <summary>
    ///     VMs retained by the search and the filters of the Inventory: status (with "pending config" and missing agent), HA, node, tags,
    ///     VNet. <paramref name="agentGaps" /> and <paramref name="vnets" /> are read by the Network report (absent VM: nothing to filter on).
    /// </summary>
    public static IReadOnlyList<GuestSummary> Visible(IEnumerable<GuestSummary> guests, Filters filters,
        IReadOnlyDictionary<int, string?>? agentGaps = null, IReadOnlyDictionary<int, IReadOnlyList<string>>? vnets = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(filters);
        var words = GuestSearchRules.Words(filters.Search);
        return [.. guests.Where(g =>
            words.All(word => GuestSearchRules.Matches(g, word))
            && SelectionRules.MatchesAny<string>(filters.Statuses, InventoryFigures.StatusValues(g, agentGaps?.GetValueOrDefault(g.VmId)))
            && SelectionRules.MatchesAny<string>(filters.Ha, InventoryFilterRules.HaValues(HaLevelOf(g)))
            && SelectionRules.Matches<string>(filters.Nodes, g.Node)
            && SelectionRules.MatchesAny<string>(filters.Tags, InventoryFilterRules.TagValues(g.Tags))
            && SelectionRules.MatchesAny<string>(filters.Vnets, InventoryFilterRules.VnetValues(vnets?.GetValueOrDefault(g.VmId) ?? [])))];
    }

    /// <summary>HA level of a VM from its HA state (like the Inventory without an overview); null: not under HA.</summary>
    public static HaLevel? HaLevelOf(GuestSummary guest) => guest.HaState is { } state ? InventoryFigures.Level(state, null) : null;

    /// <summary>"Check all" is checked: at least one visible VM, and all of them selected.</summary>
    public static bool AllChecked(IReadOnlyCollection<GuestSummary> visible, IReadOnlySet<int> selected) =>
        visible.Count > 0 && visible.All(g => selected.Contains(g.VmId));

    /// <summary>Checks (or unchecks) all visible VMs; the VMs selected outside the filters stay selected.</summary>
    public static void CheckAll(ISet<int> selected, IEnumerable<GuestSummary> visible, bool on)
    {
        foreach (var guest in visible)
        {
            if (on)
                selected.Add(guest.VmId);
            else
                selected.Remove(guest.VmId);
        }
    }

    /// <summary>Toggles a VM: removed if it was selected, added otherwise.</summary>
    public static void Toggle<TKey>(ISet<TKey> selected, TKey key)
    {
        if (!selected.Remove(key))
            selected.Add(key);
    }
}
