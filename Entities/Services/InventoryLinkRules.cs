namespace Entities.Services;

/// <summary>"New VM…" requested by a link (?new=1): wait, open the window or give up.</summary>
public enum NewVmLinkStep
{
    /// <summary>The window of the requested datacenter is not rendered yet.</summary>
    Wait,

    /// <summary>The window of the requested datacenter is ready.</summary>
    Open,

    /// <summary>
    ///     Unknown datacenter or not the displayed one, or "VM creation" function missing: the request is dropped (it will never open
    ///     later, nor for another datacenter).
    /// </summary>
    Drop
}

/// <summary>
///     Pure core of the links received by the already open inventory (right-click menu: "Inventory", "Node VMs", "New VM…"):
///     Blazor keeps the same page, its address is read again at each link. A value is only applied when it arrives in the address: one
///     already applied (same link, or address rewritten by the page) does not undo a tab or a filter chosen since.
/// </summary>
public static class InventoryLinkRules
{
    /// <summary>
    ///     Tab to display for the link (?dc=); null: stay (no datacenter, already applied, already displayed, or unknown).
    /// </summary>
    /// <param name="requested">Datacenter of the address.</param>
    /// <param name="applied">Datacenter of the address already applied (null: none).</param>
    /// <param name="current">Displayed datacenter.</param>
    /// <param name="known">Datacenters of the page.</param>
    public static string? SwitchTo(string? requested, string? applied, string current, IEnumerable<string> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return IsNew(requested, applied) && requested != current && known.Contains(requested, StringComparer.Ordinal) ? requested : null;
    }

    /// <summary>
    ///     Node filter (?node=) to apply; null: keep the displayed filter (same link as the last applied one, or parameter removed by
    ///     the page after a change of the filter).
    /// </summary>
    public static string? NodeToApply(string? node, string? applied) => IsNew(node, applied) ? node : null;

    /// <summary>
    ///     Search (?q=, "/inventory?q=web" link) to put in the field, without surrounding spaces; null: keep the displayed search (no
    ///     term, or same link as the last applied one).
    /// </summary>
    public static string? SearchToApply(string? query, string? applied) =>
        IsNew(query, applied) && query.Trim() is { Length: > 0 } term ? term : null;

    /// <summary>
    ///     What follows a "New VM…" link, page loaded and link already applied: the window only opens for the requested datacenter
    ///     (<paramref name="requested" />, otherwise the displayed one), displayed, with the function, and its window rendered.
    /// </summary>
    /// <param name="requested">Datacenter of the link (?dc=), null: the displayed one.</param>
    /// <param name="displayed">Displayed datacenter.</param>
    /// <param name="known">Datacenters of the page.</param>
    /// <param name="canCreate">"VM creation" function on the displayed datacenter (never in "view as").</param>
    /// <param name="dialogDatacenter">Datacenter of the rendered window (null: none).</param>
    public static NewVmLinkStep NewVm(string? requested, string displayed, IEnumerable<string> known, bool canCreate, string? dialogDatacenter)
    {
        ArgumentNullException.ThrowIfNull(known);
        var target = string.IsNullOrEmpty(requested) ? displayed : requested;
        if (string.IsNullOrEmpty(target) || target != displayed || !known.Contains(target, StringComparer.Ordinal) || !canCreate)
            return NewVmLinkStep.Drop;
        return dialogDatacenter == target ? NewVmLinkStep.Open : NewVmLinkStep.Wait;
    }

    private static bool IsNew([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value, string? applied) =>
        !string.IsNullOrEmpty(value) && value != applied;

    /// <summary>
    ///     Filters and search of the inventory written into the address: going back, a reload or a copied link give back
    ///     the same list. An empty value removes its parameter (null); several values are joined by commas, sorted.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Query(string datacenter, string search, InventoryTypes types, IEnumerable<string> statuses,
        IEnumerable<string> haStates, IEnumerable<string> nodes, IEnumerable<string> tags, IEnumerable<string> vnets,
        IEnumerable<string>? pools = null, IEnumerable<string>? oses = null, string? view = null) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dc"] = NullIfEmpty(datacenter),
            ["q"] = NullIfEmpty(search.Trim().Length == 0 ? "" : search),
            ["type"] = types.Key,
            ["status"] = Join(statuses),
            ["ha"] = Join(haStates),
            ["node"] = Join(nodes),
            ["pool"] = Join((pools ?? []).Select(WithNone)),
            ["os"] = Join((oses ?? []).Select(WithNone)),
            ["tag"] = Join(tags.Select(WithNone)),
            ["vnet"] = Join(vnets.Select(WithNone)),
            ["view"] = NullIfEmpty(view)
        };

    /// <summary>
    ///     "(no tag)", "(no VNet)" and "(no pool)" in the address: their empty value becomes "-" there (a Proxmox tag or VNet never
    ///     starts with a hyphen); empty, it disappeared and a reload showed everything.
    /// </summary>
    public const string NoneValue = "-";

    /// <summary>Tags, VNets or pools of an address (?tag=web,-): "-" becomes again the empty value of "(no tag)", "(no VNet)", "(no pool)".</summary>
    public static IReadOnlySet<string> ListOf(string? value) =>
        SelectionRules.ParseList(value).Select(v => v == NoneValue ? "" : v).ToHashSet(StringComparer.Ordinal);

    private static string WithNone(string value) => value.Length == 0 ? NoneValue : value;

    /// <summary>Type boxes of an address (?type=vm,lxc; old single values included); all for a missing or unknown value.</summary>
    public static InventoryTypes TypesOf(string? value) => InventoryTypes.Parse(value);

    private static string? Join(IEnumerable<string> values)
    {
        var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).Order(StringComparer.Ordinal).ToList();
        return list.Count == 0 ? null : string.Join(',', list);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
