using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Running VM that will not be able to leave the node for lack of RAM elsewhere, pure core, tested: before launch (the plan
///     detects it) as during the job (the migration is refused anyway), the same three-choice question, never a silent failure:
///     "Continue and move it anyway" (host with most free room, reserve ignored), "Continue and shut it down during the update",
///     "Stop the update".
/// </summary>
public static class MaintenanceStuckRules
{
    /// <summary>Identifiers of the choices (answer of a waiting step, wizard buttons).</summary>
    public const string Move = "move";

    public const string Shutdown = "shutdown";
    public const string Stop = "stop";

    /// <summary>Ignore the VM: it stays running on the node, the maintenance goes on without it.</summary>
    public const string Ignore = "ignore";

    /// <summary>
    ///     VM to ask the question for: running, staying for lack of room; neither shut down by choice, nor moved anyway, nor moved by
    ///     HA, and with no other reason to stay than insufficient RAM elsewhere (a local-disk VM only has shutting down or stopping).
    /// </summary>
    public static IReadOnlyList<MaintenanceGuestDto> Stuck(IEnumerable<MaintenanceGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g is { Status: "running", Migratable: false, ShutdownChosen: false, StayChosen: false, HaMoved: false, ForceTarget: not null })];
    }

    /// <summary>
    ///     Running VM that cannot leave and that no host can hold (local disk, device, no RAM anywhere): outside the question
    ///     (<see cref="Stuck" />), but named alongside so that the counts match ("docker-demo1: shut down or stop only").
    /// </summary>
    public static IReadOnlyList<MaintenanceGuestDto> NoHost(IEnumerable<MaintenanceGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g is { Status: "running", Migratable: false, ShutdownChosen: false, StayChosen: false, HaMoved: false, ForceTarget: null })];
    }

    /// <summary>
    ///     Choices offered for a VM: move anyway only if there is a host where it physically fits (<paramref name="target" />).
    ///     The words about the update only when the maintenance includes one (<paramref name="withUpdate" />). Held by snapshots alone
    ///     (<paramref name="snapshots" />, named by the question): deleting them lets it leave.
    /// </summary>
    public static IReadOnlyList<JobManualChoiceDto> Choices(string? target, bool withUpdate = true, bool snapshots = false) =>
    [
        .. snapshots ? new[] { new JobManualChoiceDto(MaintenanceBlockerRules.DeleteSnapshots, Messages.Maintenance_Stuck_Snapshots, "bi-camera", Danger: true) } : [],
        .. target is null ? [] : new[] { new JobManualChoiceDto(Move, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Stuck_Move, target), "bi-arrow-right-circle") },
        new JobManualChoiceDto(Shutdown, withUpdate ? Messages.Maintenance_Stuck_Shutdown : Messages.Maintenance_Stuck_ShutdownNoUpdate, "bi-power", Danger: true),
        new JobManualChoiceDto(Ignore, Messages.Maintenance_Stuck_Ignore, "bi-skip-end-fill"),
        new JobManualChoiceDto(Stop, withUpdate ? Messages.Maintenance_Stuck_Stop : Messages.Maintenance_Stuck_StopNoUpdate, "bi-stop-circle", Danger: true)
    ];

    /// <summary>
    ///     Choice made in the wizard for a blocked VM, applied to the lists of the request: "move anyway", "shut down" or
    ///     "ignore" (left running on the node, never touched) keep the plan launchable; only "stop" stops it (nothing is launched).
    /// </summary>
    /// <returns>True if the plan is stopped ("Stop").</returns>
    public static bool Apply(string choice, int vmId, ICollection<int> moveAnyway, ICollection<int> shutdown, ICollection<int> runningStay)
    {
        ArgumentNullException.ThrowIfNull(moveAnyway);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(runningStay);
        switch (choice)
        {
            case Move:
                runningStay.Remove(vmId);
                shutdown.Remove(vmId);
                if (!moveAnyway.Contains(vmId))
                    moveAnyway.Add(vmId);
                return false;
            case Shutdown:
                runningStay.Remove(vmId);
                moveAnyway.Remove(vmId);
                if (!shutdown.Contains(vmId))
                    shutdown.Add(vmId);
                return false;
            case Ignore:
                moveAnyway.Remove(vmId);
                shutdown.Remove(vmId);
                if (!runningStay.Contains(vmId))
                    runningStay.Add(vmId);
                return false;
            default:
                return true;
        }
    }

    /// <summary>Sentence of the requested stop ("Stop" answer): "Update" only when the maintenance includes one.</summary>
    public static string StoppedText(string vmName, string node, bool withUpdate) =>
        string.Format(CultureInfo.CurrentCulture, withUpdate ? Messages.Maintenance_Stuck_Stopped : Messages.Maintenance_Stuck_StoppedNoUpdate, vmName, node);

    /// <summary>Instruction of the question asked during the job: the VM, its node, the refusal from Proxmox or from the reserve.</summary>
    public static string Instruction(string vmName, string node, string refusal) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Stuck_Instruction, vmName, node, refusal);

    /// <summary>
    ///     Another node takes the VM by itself, without a question: only after a RAM refusal (known refused nodes); after a failed
    ///     migration (tries exhausted), always the question.
    /// </summary>
    /// <param name="failed">The migration failed (task in error), this is not a RAM refusal.</param>
    /// <param name="tried">Nodes already tried.</param>
    public static bool ElsewhereAlone(bool failed, int tried) => !failed && tried > 0;

    /// <summary>
    ///     Nodes ruled out for "Move anyway": those excluded by the request; after a failed migration, also the node that just
    ///     failed (a RAM refusal leaves it in: "anyway" ignores the reserve).
    /// </summary>
    public static IReadOnlyList<string> ForceExcluded(IEnumerable<string> excluded, IEnumerable<string> tried, bool failed) =>
        [.. excluded.Union(failed ? tried : [], StringComparer.Ordinal)];

    /// <summary>
    ///     Running VM that the evacuation, recomputed at launch, does not move, does not shut down and does not keep running (no more target:
    ///     other nodes filled in the meantime, VM started since the preview): never a silent absence. A host can hold it
    ///     (reserve ignored) → its migration, with the question if the reserve refuses it; otherwise → a failed step that says why. Nothing
    ///     for a VM that HA maintenance will move.
    /// </summary>
    /// <param name="running">Running VM.</param>
    /// <param name="handled">Already dealt with: leaves, is shut down, or stays running by choice.</param>
    /// <param name="haMoves">The HA maintenance that follows will move it.</param>
    /// <param name="forceTarget">Host where it fits, reserve ignored.</param>
    public static LeftBehindStep LeftBehind(bool running, bool handled, bool haMoves, string? forceTarget) =>
        !running || handled || haMoves ? LeftBehindStep.None : forceTarget is not null ? LeftBehindStep.Ask : LeftBehindStep.Refuse;

    /// <summary>
    ///     Running VM held by RAM alone that the pass tries to migrate (host that holds it, reserve ignored) instead of leaving it: the same rule as
    ///     <see cref="LeftBehind" />, read by the checks and the launch summary (never "will stay" announced, then it leaves).
    /// </summary>
    public static bool Tried(bool running, MaintenanceBlocker blocker, string? forceTarget) =>
        blocker == MaintenanceBlocker.NoRoom && LeftBehind(running, false, false, forceTarget) == LeftBehindStep.Ask;

    /// <summary>
    ///     The same VM when the node shuts down or restarts (full cycle): the pass does not try it, the "VMs that cannot migrate" check refuses
    ///     the launch while nothing is chosen; the wizard asks the question before launch (the choice is offered), never
    ///     "stays" or "blocks" decided silently.
    /// </summary>
    public static bool Asked(bool nodeGoesDown, bool running, MaintenanceBlocker blocker, string? forceTarget) =>
        nodeGoesDown && Tried(running, blocker, forceTarget);
}

/// <summary>Step of a VM left by the evacuation (see <see cref="MaintenanceStuckRules.LeftBehind" />).</summary>
public enum LeftBehindStep
{
    /// <summary>Nothing to add.</summary>
    None,

    /// <summary>Migrate it to the host that holds it, the question asked if the reserve refuses it.</summary>
    Ask,

    /// <summary>Failed step, with the reason.</summary>
    Refuse
}
