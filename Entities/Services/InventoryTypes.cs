using Entities.Models;

namespace Entities.Services;

/// <summary>Type box of the inventory.</summary>
public enum InventoryType
{
    Templates,
    Vm,
    Lxc,
    Docker
}

/// <summary>
///     Types shown by the inventory: four boxes, Templates, VM, LXC and Docker, all checked by default
///     (everything is displayed). Each box unchecks on its own, a double-click keeps it alone; the last checked one does not uncheck. Pure core,
///     tested.
/// </summary>
public sealed record InventoryTypes(bool Templates = true, bool Vm = true, bool Lxc = true, bool Docker = true)
{
    /// <summary>Order of the boxes and name of each one in the address (?type=modeles,vm).</summary>
    public static IReadOnlyList<(InventoryType Type, string Key)> Order { get; } =
        [(InventoryType.Templates, "templates"), (InventoryType.Vm, "vm"), (InventoryType.Lxc, "lxc"), (InventoryType.Docker, "docker")];

    public static InventoryTypes All { get; } = new();

    public bool IsAll => Templates && Vm && Lxc && Docker;

    public bool Has(InventoryType type) => type switch
    {
        InventoryType.Templates => Templates,
        InventoryType.Vm => Vm,
        InventoryType.Lxc => Lxc,
        _ => Docker
    };

    /// <summary>The VM or the LXC container itself is shown: a template through the Templates box, otherwise through that of its type.</summary>
    public bool Keeps(GuestType type, bool template) => template ? Templates : type == GuestType.Lxc ? Lxc : Vm;

    /// <summary>Toggled box; the last checked one stays checked (an empty list would show nothing).</summary>
    public InventoryTypes Toggle(InventoryType type)
    {
        var next = With(type, !Has(type));
        return Order.Any(o => next.Has(o.Type)) ? next : this;
    }

    /// <summary>This box alone (double-click).</summary>
    public static InventoryTypes Only(InventoryType type) =>
        new(type == InventoryType.Templates, type == InventoryType.Vm, type == InventoryType.Lxc, type == InventoryType.Docker);

    /// <summary>Address value: null when everything is checked, otherwise the checked boxes ("vm,lxc").</summary>
    public string? Key => IsAll ? null : string.Join(',', Order.Where(o => Has(o.Type)).Select(o => o.Key));

    /// <summary>
    ///     Boxes of an address or of a kept choice: "vm,lxc"; the old single values "vm", "lxc", "docker"; missing or
    ///     unknown: all.
    /// </summary>
    public static InventoryTypes Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return All;
        var keys = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(k => k.ToLowerInvariant())
            .Select(k => k == "modeles" ? "templates" : k).ToHashSet(); // "modeles": old word, still kept by some browsers
        var types = Order.Where(o => keys.Contains(o.Key)).Select(o => o.Type).ToList();
        if (types.Count == 0)
            return All;
        return new InventoryTypes(types.Contains(InventoryType.Templates), types.Contains(InventoryType.Vm), types.Contains(InventoryType.Lxc),
            types.Contains(InventoryType.Docker));
    }

    private InventoryTypes With(InventoryType type, bool on) => type switch
    {
        InventoryType.Templates => this with { Templates = on },
        InventoryType.Vm => this with { Vm = on },
        InventoryType.Lxc => this with { Lxc = on },
        _ => this with { Docker = on }
    };
}
