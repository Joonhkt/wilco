using Entities.Models;
namespace Entities.Services;

/// <summary>Target step of an action window.</summary>
public enum ArmingPhase
{
    /// <summary>Nothing to arm (test datacenter, exempt action): the action is offered.</summary>
    None,

    /// <summary>Arming being read: the action stays grayed out.</summary>
    Loading,

    /// <summary>Locked: read-only and "Arm"; no code, no action, only "Close" in the footer.</summary>
    ReadOnly,

    /// <summary>"Arm" clicked: the code in the target, "Cancel" and "Confirm: action" in the footer (arms then acts in one go).</summary>
    Code,

    /// <summary>Production datacenter already armed: "armed until 15:42", the action directly.</summary>
    Armed
}

/// <summary>Pure core of arming in an action window (OperationTargetCard, DetailDialog, ConfirmDialog). Tested.</summary>
public static class ArmingPhases
{
    /// <summary>
    ///     Target card locked (read-only, "Arm" inline): the action requires arming and the reading does not say "armed".
    ///     A missing reading (API restarting, timeout, 5xx) locks: the screen does not lie, the API refuses anyway.
    /// </summary>
    public static bool Locked(bool armingRequired, ArmingStatusDto? read) => armingRequired && read?.IsArmed != true;

    /// <param name="armingRequired">The action requires arming (false: allowlist, datacenter without a target).</param>
    /// <param name="production">Production datacenter (the only one to show "armed").</param>
    /// <param name="loading">Arming being read.</param>
    /// <param name="locked">Arming re-read: locked.</param>
    /// <param name="codeRequested">"Arm" clicked.</param>
    /// <param name="timedArming">
    ///     Arming with a known duration (code typed, whatever the datacenter): "armed until HH:MM" rather than a code that vanishes silently.
    /// </param>
    public static ArmingPhase Of(bool armingRequired, bool production, bool loading, bool locked, bool codeRequested, bool timedArming = false) =>
        !armingRequired ? ArmingPhase.None
        : loading ? ArmingPhase.Loading
        : locked ? codeRequested ? ArmingPhase.Code : ArmingPhase.ReadOnly
        : production || timedArming ? ArmingPhase.Armed
        : ArmingPhase.None;

    /// <summary>
    ///     Footer of a window with one or more targets: read-only as long as one target is (arm everything before acting), code as soon as one
    ///     target is waiting for its own, otherwise the usual footer (<see cref="ArmingPhase.None" />).
    /// </summary>
    public static ArmingPhase Footer(IEnumerable<ArmingPhase> phases)
    {
        ArgumentNullException.ThrowIfNull(phases);
        var list = phases.ToList();
        return list.Contains(ArmingPhase.ReadOnly) ? ArmingPhase.ReadOnly
            : list.Contains(ArmingPhase.Code) ? ArmingPhase.Code
            : ArmingPhase.None;
    }

    /// <summary>
    ///     Wait before re-reading an arming at its end (one second later, the API has seen it expire): an open window or badge no longer says
    ///     "armed" once the time has passed. Null without an end time (nothing to watch); already past: re-read within the second.
    /// </summary>
    public static TimeSpan? ExpiryCheck(DateTimeOffset? until, DateTimeOffset now) =>
        until is { } end ? (end > now ? end - now : TimeSpan.Zero) + TimeSpan.FromSeconds(1) : null;
}
