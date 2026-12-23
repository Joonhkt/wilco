using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>End-of-return check of a node: "12 of 12 VMs back on pve2", or the list of the missing ones. Pure core, tested.</summary>
public static class MaintenanceReturnCheck
{
    /// <summary>
    ///     Sentence of the check. <paramref name="expected" />: VMs that were waiting to return at the start; <paramref name="missing" />: those
    ///     still on another node at the end ("name (VMID)") without an HA rule keeping them there; <paramref name="held" />: those
    ///     that an HA rule keeps elsewhere (named, with its preferred node). The second result says whether a warning is needed.
    /// </summary>
    public static (string Message, bool Warn) Summary(int expected, IReadOnlyList<string> missing, string node, IReadOnlyList<ReturnHeld>? held = null)
    {
        ArgumentNullException.ThrowIfNull(missing);
        held ??= [];
        var back = Math.Max(0, expected - missing.Count - held.Count);
        // "1 VM sur 1 revenue" (defect 6): the French participle follows the number of VMs that came back.
        var all = back <= 1 ? Messages.Maintenance_ReturnCheck_AllOne : Messages.Maintenance_ReturnCheck_All;
        if (missing.Count == 0 && held.Count == 0)
            return (string.Format(CultureInfo.CurrentCulture, all, back, expected, node), false);
        var head = missing.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, back <= 1 ? Messages.Maintenance_ReturnCheck_MissingOne : Messages.Maintenance_ReturnCheck_Missing, back, expected, node, ObjectList.Block(missing))
            : string.Format(CultureInfo.CurrentCulture, all, back, expected, node);
        if (held.Count == 0)
            return (head, true);
        var kept = ObjectList.Block(held.Select(h => string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_ReturnCheck_HeldItem, h.Guest, h.Rule, h.Preferred)));
        return ($"{head}\n{string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_ReturnCheck_Held, kept)}", true);
    }
}

/// <summary>VM that an HA rule keeps away from the recovered node: "name (VMID)", the rule ("HA rule "x"") and the node it prefers.</summary>
public sealed record ReturnHeld(string Guest, string Rule, string Preferred);
