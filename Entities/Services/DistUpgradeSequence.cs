using Entities.Resources;

namespace Entities.Services;

/// <summary>Steps of the version upgrade of a Debian VM, in order.</summary>
public enum VmUpgradeStep
{
    Checks,
    Snapshot,
    Upgrade,
    Reboot,
    After
}

/// <summary>Steps of "Upgrade to 9" of a node, in order (node maintenance).</summary>
public enum NodeUpgradeStep
{
    Validate,
    Evacuate,
    Pve8to9,
    Repos,
    DistUpgrade,
    Reboot,
    Checks,
    Return
}

/// <summary>Where an upgrade stands: current step (or the last one), stopped on a failure, or finished.</summary>
public sealed record DistSequenceState<TStep>(int Index, bool Stopped, TStep? Failed, bool Done) where TStep : struct, Enum;

/// <summary>
///     Sequence of a version upgrade (invariant "never anything next after a failure"): each successful step moves to the next, the
///     first failure stops everything (no more steps) and says what to do; the system is touched from the upgrade (VM) or the repositories (node) on,
///     rollback to the snapshot is only offered from there. Pure: the services follow these decisions.
/// </summary>
public static class DistUpgradeSequence
{
    public static IReadOnlyList<VmUpgradeStep> VmSteps { get; } = Enum.GetValues<VmUpgradeStep>();
    public static IReadOnlyList<NodeUpgradeStep> NodeSteps { get; } = Enum.GetValues<NodeUpgradeStep>();

    public static DistSequenceState<TStep> Start<TStep>() where TStep : struct, Enum => new(0, false, null, false);

    /// <summary>Step to do now; null if the upgrade is stopped or finished.</summary>
    public static TStep? Current<TStep>(DistSequenceState<TStep> state) where TStep : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(state);
        var steps = Enum.GetValues<TStep>();
        return state.Stopped || state.Done || state.Index >= steps.Length ? null : steps[state.Index];
    }

    /// <summary>After the current step: successful, the next one (or finished); failed, stopped on it. Stopped or finished: unchanged.</summary>
    public static DistSequenceState<TStep> Advance<TStep>(DistSequenceState<TStep> state, bool succeeded) where TStep : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(state);
        if (Current(state) is not { } step)
            return state;
        if (!succeeded)
            return state with { Stopped = true, Failed = step };
        var next = state.Index + 1;
        return state with { Index = next, Done = next >= Enum.GetValues<TStep>().Length };
    }

    /// <summary>The VM system may have changed (upgrade launched): rollback to the snapshot is offered.</summary>
    public static bool Touched(VmUpgradeStep step) => step >= VmUpgradeStep.Upgrade;

    /// <summary>The node may have changed (repositories rewritten or packages installed).</summary>
    public static bool Touched(NodeUpgradeStep step) => step >= NodeUpgradeStep.Repos;

    /// <summary>What to do next when this step of a VM failed.</summary>
    public static string NextSteps(VmUpgradeStep failed) => failed switch
    {
        VmUpgradeStep.Checks or VmUpgradeStep.Snapshot => Messages.Dist_Next_Untouched,
        VmUpgradeStep.Upgrade => Messages.Dist_Next_Upgrade,
        VmUpgradeStep.Reboot => Messages.Dist_Next_Reboot,
        _ => Messages.Dist_Next_After
    };

    /// <summary>What to do next when this step of a node failed.</summary>
    public static string NextSteps(NodeUpgradeStep failed) => failed switch
    {
        NodeUpgradeStep.Validate or NodeUpgradeStep.Evacuate or NodeUpgradeStep.Pve8to9 => Messages.Dist_NodeNext_Untouched,
        NodeUpgradeStep.Repos => Messages.Dist_NodeNext_Repos,
        NodeUpgradeStep.DistUpgrade => Messages.Dist_NodeNext_Upgrade,
        NodeUpgradeStep.Reboot => Messages.Dist_NodeNext_Reboot,
        _ => Messages.Dist_NodeNext_After
    };
}
