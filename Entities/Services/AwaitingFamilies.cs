using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Families hidden from the banner of up-to-date machines waiting for a fix in the Vulnerabilities report: "?hide-awaiting=vm,lxc,docker,noeud".
///     One badge per family (VM, LXC, Docker, nodes), never added up; a click hides or shows the family. Pure core, tested.
/// </summary>
public sealed record AwaitingFamilies(IReadOnlySet<GuestFamily> Hidden)
{
    /// <summary>Order of the badges and name of each family in the address.</summary>
    public static IReadOnlyList<(GuestFamily Family, string Key)> Order { get; } =
        [(GuestFamily.Vm, "vm"), (GuestFamily.Lxc, "lxc"), (GuestFamily.Docker, "docker"), (GuestFamily.Node, "noeud")];

    public static AwaitingFamilies None { get; } = new(new HashSet<GuestFamily>());

    public bool Hides(GuestFamily family) => Hidden.Contains(family);

    /// <summary>Family hidden if it is shown, shown if it is hidden.</summary>
    public AwaitingFamilies Toggle(GuestFamily family)
    {
        var next = Hidden.ToHashSet();
        if (!next.Remove(family))
            next.Add(family);
        return new AwaitingFamilies(next);
    }

    /// <summary>Address value: null when nothing is hidden, otherwise the hidden families ("vm,docker").</summary>
    public string? Key => Hidden.Count == 0 ? null : string.Join(',', Order.Where(o => Hidden.Contains(o.Family)).Select(o => o.Key));

    /// <summary>Families of an address ("vm,lxc"); missing or unknown: nothing hidden.</summary>
    public static AwaitingFamilies Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return None;
        var keys = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(k => k.ToLowerInvariant()).ToHashSet();
        return new AwaitingFamilies(Order.Where(o => keys.Contains(o.Key)).Select(o => o.Family).ToHashSet());
    }
}
