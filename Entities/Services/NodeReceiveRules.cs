using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of "can this node receive a VM?": a node in maintenance receives nothing, whether it is Proxmox HA maintenance
///     (local HA agent, LRM, in "maintenance": <c>ha-manager crm-command node-maintenance enable</c>) or a maintenance in progress
///     in the application (maintenance wizard, evacuation). Shared by the "in maintenance" badges (inventory, Datacenters, cluster
///     map, node page) and by placement (Migrate…, bulk migration, evacuate, rebalance, restore, clone, lab), API included.
/// </summary>
public static class NodeReceiveRules
{
    /// <summary>
    ///     Date and author shown for the evacuated VMs of a node: the oldest evacuation, and its author only if it is the author of all
    ///     of them; otherwise none (the date and author of the last one do not apply to the others). Null, null without evacuation.
    /// </summary>
    public static (DateTimeOffset? At, string? By) Evacuation(IReadOnlyCollection<(DateTimeOffset At, string By)> evacuations)
    {
        ArgumentNullException.ThrowIfNull(evacuations);
        if (evacuations.Count == 0)
            return (null, null);
        var by = evacuations.Select(e => e.By).Distinct(StringComparer.Ordinal).ToList();
        return (evacuations.Min(e => e.At), by.Count == 1 ? by[0] : null);
    }

    /// <summary>Names shown in the return banner before "and N others" (a single line).</summary>
    public const int BannerNames = 2;

    /// <summary>
    ///     Start of the "evacuated VMs" banner of the node page: "vm-win1 evacuated to pve-demo3" for a single one, "a, b and 3 others
    ///     evacuated" otherwise (two names first); without a known name, only the count ("2 VMs evacuated").
    /// </summary>
    public static string EvacuatedBanner(int count, IReadOnlyList<PendingReturnGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        if (guests.Count == 0)
            return Words.N(count, T("VM évacuée"), T("VM évacuées"));
        if (guests.Count == 1)
            return T("{0} évacuée vers {1}", guests[0].Name, guests[0].Node);
        var names = string.Join(", ", guests.Take(BannerNames).Select(g => g.Name));
        var rest = guests.Count - BannerNames;
        return rest > 0 ? T("{0} et {1} évacuées", names, Words.N(rest, T("autre"), T("autres"))) : T("{0} évacuées", string.Join(T(" et "), guests.Select(g => g.Name)));
    }

    /// <summary>Tooltip of the banner: all the VMs, one per line ("vm-win1 (104) → pve-demo3"); null without a known VM.</summary>
    public static string? EvacuatedTooltip(IReadOnlyList<PendingReturnGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Count == 0 ? null : string.Join('\n', guests.Select(g => $"{g.Name} ({g.VmId}) → {g.Node}"));
    }

    /// <summary>LRM state of a node in HA maintenance.</summary>
    public const string LrmMaintenance = "maintenance";

    /// <summary>
    ///     Reason why the node is in maintenance ("in maintenance ("Update of pve2")", "in HA maintenance"), null if it is not. The
    ///     application's maintenance takes precedence (it says which one).
    /// </summary>
    public static string? Maintenance(string node, string? lrmState, IReadOnlyDictionary<string, string>? activeTitles)
    {
        if (activeTitles is not null && activeTitles.TryGetValue(node, out var title))
            return string.Format(CultureInfo.CurrentCulture, Messages.Placement_NodeInMaintenance, title);
        return string.Equals(lrmState, LrmMaintenance, StringComparison.Ordinal) ? Messages.Placement_NodeHaMaintenance : null;
    }

    /// <summary>The node can receive a VM: it is in maintenance neither for HA nor for the application.</summary>
    public static bool CanReceive(string node, string? lrmState, IReadOnlyDictionary<string, string>? activeTitles) =>
        Maintenance(node, lrmState, activeTitles) is null;

    /// <summary>
    ///     Nodes that cannot receive VMs, with the reason: application maintenance in progress (<paramref name="activeTitles" />:
    ///     node → job title) or HA maintenance (<paramref name="haMaintenance" />). <paramref name="source" /> (evacuated node) is not
    ///     listed.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Unavailable(string? source, IReadOnlyDictionary<string, string> activeTitles,
        IReadOnlyCollection<string> haMaintenance)
    {
        var unavailable = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in haMaintenance.Concat(activeTitles.Keys).Where(n => !string.Equals(n, source, StringComparison.Ordinal)))
        {
            if (Maintenance(node, haMaintenance.Contains(node) ? LrmMaintenance : null, activeTitles) is { } reason)
                unavailable[node] = reason;
        }

        return unavailable;
    }

    /// <summary>Nodes of a view, each with its maintenance reason (<see cref="NodeSummary.Maintenance" />), based on HA and the application.</summary>
    public static IReadOnlyList<NodeSummary> Mark(IReadOnlyList<NodeSummary> nodes, IReadOnlyDictionary<string, string> lrm,
        IReadOnlyDictionary<string, string>? activeTitles) =>
        nodes.Select(n => n with { Maintenance = Maintenance(n.Name, lrm.GetValueOrDefault(n.Name), activeTitles) }).ToList();
}
