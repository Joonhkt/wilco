using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Bar of a node's package update (pure core, tested): percentage and label "37 / 112 packages · configuring pve-manager"
///     taken from <see cref="NodeUpgradeDto" /> (read by <see cref="AptProgressParser" />). Unknown output: "running" and the last
///     line read.
/// </summary>
public static class NodeUpgradeProgress
{
    /// <summary>Fraction of the bar; null when unknown (the bar is then indeterminate).</summary>
    public static double? Fraction(NodeUpgradeDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Fraction;
    }

    /// <summary>Whole percentage (halves round up), 99 at most; null when the fraction is unknown.</summary>
    public static int? Percent(NodeUpgradeDto state) =>
        Fraction(state) is { } fraction ? Math.Min(99, (int)Math.Round(fraction * 100, MidpointRounding.AwayFromZero)) : null;

    /// <summary>"37 / 112 packages · configuring pve-manager"; without a total read, "running" and the last line.</summary>
    public static string Label(NodeUpgradeDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Total <= 0)
            return state.LastLine is { Length: > 0 } last ? T("en cours · {0}", last) : T("en cours");
        var count = T("{0} / {1} paquets", state.Done, state.Total);
        return Action(state) is { Length: > 0 } action ? $"{count} · {action}" : count;
    }

    private static string Action(NodeUpgradeDto state) => (state.Phase, state.Package) switch
    {
        (NodeUpgradePhase.Preparing, _) => T("préparation"),
        (NodeUpgradePhase.Downloading, { Length: > 0 } name) => T("téléchargement de {0}", name),
        (NodeUpgradePhase.Downloading, _) => T("téléchargement"),
        (NodeUpgradePhase.Unpacking, { Length: > 0 } name) => T("dépaquetage de {0}", name),
        (NodeUpgradePhase.Unpacking, _) => T("dépaquetage"),
        (NodeUpgradePhase.Configuring, { Length: > 0 } name) => T("configuration de {0}", name),
        (NodeUpgradePhase.Configuring, _) => T("configuration"),
        (NodeUpgradePhase.Triggers, { Length: > 0 } name) => T("déclencheurs de {0}", name),
        (NodeUpgradePhase.Triggers, _) => T("déclencheurs"),
        (NodeUpgradePhase.Kernel, _) => T("noyau et initramfs"),
        _ => ""
    };
}
