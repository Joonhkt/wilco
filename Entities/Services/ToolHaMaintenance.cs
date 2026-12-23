using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>"HA maintenance" box of a tool in the wizard: shown or not, tickable, ticked by default, and what it will do (on hover).</summary>
/// <param name="Visible">The box is offered.</param>
/// <param name="Enabled">It can be ticked.</param>
/// <param name="Default">Ticked by default.</param>
/// <param name="Hint">What it will do, or why it is greyed out.</param>
public sealed record ToolHaOffer(bool Visible, bool Enabled, bool Default, string? Hint)
{
    /// <summary>No box.</summary>
    public static ToolHaOffer Hidden { get; } = new(false, false, false, null);
}

/// <summary>Leading "HA maintenance" step of a tool job.</summary>
public enum ToolHaStep
{
    /// <summary>Not requested, or tool without HA maintenance: no step.</summary>
    None,

    /// <summary>Put the node into HA maintenance (manual action, like "Prepare" in the maintenance assistant).</summary>
    Enable,

    /// <summary>Take the node out of HA maintenance (manual action, like "Check" in the maintenance assistant).</summary>
    Disable,

    /// <summary>Entry requested, but the node is already in it: a step that says so.</summary>
    AlreadyOn,

    /// <summary>Entry requested, but no VM of the node is under HA: a step that says so (like the maintenance assistant).</summary>
    NotNeeded,

    /// <summary>Exit requested, but the node is not in HA maintenance: a step that says so.</summary>
    NotInMaintenance
}

/// <summary>
///     HA maintenance of the Evacuate and Bring back tools (pure core, tested): the box offered in the assistant, and the step the API puts
///     at the head of the job. Evacuate: box unchecked by default, greyed out if the node is already in it or carries no VM under HA. Bring
///     back: box offered only if the node is in HA maintenance, then checked by default. The API always revalidates against the current state.
/// </summary>
public static class ToolHaMaintenance
{

    /// <summary>Box of the tool for this node, based on its preview (null until it is loaded: box greyed out, without a hint).</summary>
    public static ToolHaOffer Offer(string? tool, string? node, ToolPreviewDto? preview)
    {
        if (string.IsNullOrEmpty(node))
            return ToolHaOffer.Hidden;
        return tool switch
        {
            ToolIds.Evacuate when preview is null => new ToolHaOffer(true, false, false, null),
            ToolIds.Evacuate when preview.NodeHaMaintenance => new ToolHaOffer(true, false, false, F(Messages.ToolHa_AlreadyOn, node)),
            ToolIds.Evacuate when !preview.NodeHaManaged => new ToolHaOffer(true, false, false, F(Messages.Maintenance_HaNone, node)),
            ToolIds.Evacuate => new ToolHaOffer(true, true, false, F(Messages.ToolHa_EnableHint, node)),
            ToolIds.ReturnGuests when preview is { NodeHaMaintenance: true } => new ToolHaOffer(true, true, true, F(Messages.ToolHa_DisableHint, node)),
            _ => ToolHaOffer.Hidden
        };
    }

    /// <summary>Effective value of the box: the person's choice if there is one, otherwise the default; never checked if greyed out.</summary>
    public static bool Effective(ToolHaOffer offer, bool? chosen) => offer is { Visible: true, Enabled: true } && (chosen ?? offer.Default);

    /// <summary>Head step of the job, based on the state read again at launch.</summary>
    /// <param name="tool">Tool.</param>
    /// <param name="requested">Box checked.</param>
    /// <param name="nodeHaMaintenance">The node is in HA maintenance.</param>
    /// <param name="haManaged">The node carries VMs managed by HA.</param>
    public static ToolHaStep Step(string tool, bool requested, bool nodeHaMaintenance, bool haManaged)
    {
        if (!requested)
            return ToolHaStep.None;
        return tool switch
        {
            ToolIds.Evacuate when nodeHaMaintenance => ToolHaStep.AlreadyOn,
            ToolIds.Evacuate when !haManaged => ToolHaStep.NotNeeded,
            ToolIds.Evacuate => ToolHaStep.Enable,
            ToolIds.ReturnGuests when nodeHaMaintenance => ToolHaStep.Disable,
            ToolIds.ReturnGuests => ToolHaStep.NotInMaintenance,
            _ => ToolHaStep.None
        };
    }

    /// <summary>
    ///     Is the wanted HA maintenance state of the node observed on the cluster? Read from the state of the local HA agent (LRM) of each node
    ///     (cluster/ha/status/current, "maintenance mode" → "maintenance"): in maintenance, or out of it (known state, other than maintenance).
    ///     HA unreadable or node absent: nothing is observed (the step waits for "Done" or "Skip").
    /// </summary>
    /// <param name="lrmStates">LRM state per node ("active", "idle", "maintenance"…), null if HA is unreadable.</param>
    /// <param name="node">Node.</param>
    /// <param name="maintenance">Wanted state: in maintenance (entry) or out of it (exit).</param>
    public static bool Seen(IReadOnlyDictionary<string, string>? lrmStates, string node, bool maintenance) =>
        lrmStates is not null && lrmStates.TryGetValue(node, out var state)
                              && (maintenance ? state == LrmMaintenance : state is not (LrmMaintenance or "unknown"));

    /// <summary>LRM state of a node in HA maintenance.</summary>
    public const string LrmMaintenance = "maintenance";
}
