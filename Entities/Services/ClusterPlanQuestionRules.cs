using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     The question "shut down X during step N?" asked right from the plan: a step that is impossible because running VMs have no room
///     gets the question in full (the plan, "Validate" and the refusal of "Launch" ask it the same way) instead of a blunt refusal
///     "Shut down these VMs…". Pure core: null when the step has no VM without room to offer.
/// </summary>
public static class ClusterPlanQuestionRules
{
    /// <summary>
    ///     The step is flagged as blocked in its header (desktop and phone): shutdown offered, impossible step, or unreadable RAM of a
    ///     node; otherwise the header only says what leaves.
    /// </summary>
    public static bool ShowsStuck(ClusterPlanStepDto step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.ShutdownSuggestion.Count > 0 || step.Verdict == ClusterPlanVerdict.Impossible || step.RamUnreadable;
    }

    /// <summary>Question sentence for a step (VMs without room named, step number), null if there is no VM to offer.</summary>
    public static string? Question(ClusterPlanStepDto? step)
    {
        if (step is not { Verdict: ClusterPlanVerdict.Impossible, ShutdownSuggestion.Count: > 0 })
            return null;
        var names = step.Guests.Where(g => step.ShutdownSuggestion.Contains(g.VmId)).Select(g => g.Name).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
            return null;
        return string.Format(CultureInfo.CurrentCulture, names.Count == 1 ? Messages.ClusterPlan_ShutdownQuestionOne : Messages.ClusterPlan_ShutdownQuestionMany,
            names.Count == 1 ? names[0] : ObjectList.Block(names), step.Number);
    }
}
