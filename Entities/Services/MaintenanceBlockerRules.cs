using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     VMs that cannot migrate during a node maintenance (pure core, tested): why it stays, what will happen to it and the only choices
///     really possible. By default nothing is chosen and the maintenance is refused.
/// </summary>
public static class MaintenanceBlockerRules
{
    /// <summary>"Remove the CD then migrate".</summary>
    public const string Eject = "eject";

    /// <summary>"Leave: blocks the maintenance": the VM choices are removed.</summary>
    public const string Block = "block";

    /// <summary>
    ///     The reason holding a VM, the strongest first: a device blocks even without a CD, a CD can be removed, a snapshot can be deleted,
    ///     a lock can be lifted, the RAM can be found elsewhere; otherwise the placement (HA group, affinity, refused nodes).
    /// </summary>
    public static MaintenanceBlocker Classify(bool migratable, IReadOnlyCollection<string> localResources, IReadOnlyCollection<string> localCds, bool ejectChosen,
        IReadOnlyCollection<string> snapshots, bool deleteSnapshots, bool locked, bool noRoom)
    {
        ArgumentNullException.ThrowIfNull(localResources);
        ArgumentNullException.ThrowIfNull(localCds);
        ArgumentNullException.ThrowIfNull(snapshots);
        return migratable ? MaintenanceBlocker.None
            : localResources.Count > 0 ? MaintenanceBlocker.LocalDevice
            : localCds.Count > 0 && !ejectChosen ? MaintenanceBlocker.LocalCd
            : snapshots.Count > 0 && !deleteSnapshots ? MaintenanceBlocker.Snapshots
            : locked ? MaintenanceBlocker.Locked
            : noRoom ? MaintenanceBlocker.NoRoom
            : MaintenanceBlocker.Placement;
    }

    /// <summary>Does the CD hold the VM: local ISO mounted and "Remove the CD" not chosen.</summary>
    public static bool CdBlocks(IReadOnlyCollection<string> localCds, bool ejectChosen) => localCds is { Count: > 0 } && !ejectChosen;

    /// <summary>Short label of the reason ("Host device").</summary>
    public static string Label(MaintenanceBlocker blocker) => blocker switch
    {
        MaintenanceBlocker.LocalDevice => Messages.Maintenance_Blocker_LocalDevice,
        MaintenanceBlocker.LocalCd => Messages.Maintenance_Blocker_LocalCd,
        MaintenanceBlocker.Snapshots => Messages.Maintenance_Blocker_Snapshots,
        MaintenanceBlocker.Locked => Messages.Maintenance_Blocker_Locked,
        MaintenanceBlocker.NoRoom => Messages.Maintenance_Blocker_NoRoom,
        MaintenanceBlocker.Placement => Messages.Maintenance_Blocker_Placement,
        _ => ""
    };

    /// <summary>
    ///     Choices really possible for a held running VM: "Remove the CD then migrate" for a local CD, "Move anyway" if there
    ///     is a host where it fits, then always "Shut down" and ONE "Leave" (running if the node stays on, blocking if it goes down), except for a VM that
    ///     the pass tries without a choice (<paramref name="tried" />: nothing chosen blocks, the question comes if the reserve refuses it). Node shut down
    ///     or restarted (<paramref name="asked" />, the choice is offered): move anyway, shut down or leave and block, never
    ///     "leave running" on a node that stops: applies to any held VM as soon as the node shuts down or restarts
    ///     (<paramref name="nodeGoesDown" />, full cycle, VM without a host: "Leave running" and "Leave: blocks" side by side).
    /// </summary>
    public static IReadOnlyList<string> Choices(MaintenanceBlocker blocker, bool hasForceTarget, bool tried = false, bool asked = false, bool nodeGoesDown = false)
    {
        var choices = AllChoices(blocker, hasForceTarget, tried, asked);
        // A single "Leave": node going down, "Leave" blocks (nothing stays running on it); node
        // staying on, "Leave" keeps it running and nothing blocks (the check is only a warning).
        return [.. choices.Where(c => c != (nodeGoesDown ? MaintenanceStuckRules.Ignore : Block))];
    }

    private static IReadOnlyList<string> AllChoices(MaintenanceBlocker blocker, bool hasForceTarget, bool tried, bool asked) => blocker switch
    {
        MaintenanceBlocker.None => [],
        MaintenanceBlocker.LocalCd => [Eject, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, Block],
        MaintenanceBlocker.NoRoom when hasForceTarget && tried => [MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore],
        MaintenanceBlocker.NoRoom when hasForceTarget && asked => [MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, Block],
        MaintenanceBlocker.NoRoom when hasForceTarget => [MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, Block],
        _ => [MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, Block]
    };

    /// <summary>
    ///     What will happen, according to the choices; "Shut down all VMs that cannot migrate" applies to those without a choice.
    ///     A VM for which the choice is asked remains a question as long as "Leave: blocks the maintenance" is not chosen (<paramref name="blockChosen" />).
    /// </summary>
    /// <param name="guest">The held VM.</param>
    /// <param name="shutdownAll">"VMs that cannot migrate: shut them down".</param>
    /// <param name="blockChosen">"Leave: blocks" chosen for this VM.</param>
    /// <param name="nodeGoesDown">
    ///     The node shuts down or restarts (by default: yes). Otherwise ("Evacuate" alone) nothing chosen blocks: the VM stays, the evacuation is
    ///     partial (<see cref="MaintenanceBlockerOutcome.StaysPartial" />), as the verdict, the test and "Run" say.
    /// </param>
    public static MaintenanceBlockerOutcome Outcome(MaintenanceGuestDto guest, bool shutdownAll, bool blockChosen = false, bool nodeGoesDown = true)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.EjectCd ? MaintenanceBlockerOutcome.EjectThenMigrate
            : guest.MoveAnyway ? MaintenanceBlockerOutcome.MovedAnyway
            : guest.StayChosen ? MaintenanceBlockerOutcome.StaysRunning
            : guest.ShutdownChosen ? MaintenanceBlockerOutcome.ShutDown
            : guest.RetriedAtTurn ? MaintenanceBlockerOutcome.Retried
            : shutdownAll ? MaintenanceBlockerOutcome.ShutDown
            : guest.Tried ? MaintenanceBlockerOutcome.Tried
            : guest.ChoiceAsked && !blockChosen ? MaintenanceBlockerOutcome.Asked
            : nodeGoesDown ? MaintenanceBlockerOutcome.Blocks
            : MaintenanceBlockerOutcome.StaysPartial;
    }

    /// <summary>What will happen, in words.</summary>
    public static string OutcomeText(MaintenanceBlockerOutcome outcome) => outcome switch
    {
        MaintenanceBlockerOutcome.ShutDown => Messages.Maintenance_Outcome_ShutDown,
        MaintenanceBlockerOutcome.StaysRunning => Messages.Maintenance_Outcome_StaysRunning,
        MaintenanceBlockerOutcome.MovedAnyway => Messages.Maintenance_Outcome_MovedAnyway,
        MaintenanceBlockerOutcome.EjectThenMigrate => Messages.Maintenance_Outcome_EjectThenMigrate,
        MaintenanceBlockerOutcome.Tried => Messages.Maintenance_Outcome_Tried,
        MaintenanceBlockerOutcome.Asked => Messages.Maintenance_Outcome_Asked,
        MaintenanceBlockerOutcome.Retried => Messages.Maintenance_Outcome_Retried,
        MaintenanceBlockerOutcome.StaysPartial => Messages.Maintenance_Outcome_StaysPartial,
        _ => Messages.Maintenance_Outcome_Blocks
    };

    /// <summary>
    ///     Choice applied to the lists of the request. "Remove the CD" and "Leave: blocks" remove the other choices of the VM; the others
    ///     go through <see cref="MaintenanceStuckRules.Apply" /> (the CD is then no longer removed).
    /// </summary>
    public static void Apply(string choice, int vmId, ICollection<int> eject, ICollection<int> moveAnyway, ICollection<int> shutdown, ICollection<int> runningStay)
    {
        ArgumentNullException.ThrowIfNull(eject);
        ArgumentNullException.ThrowIfNull(moveAnyway);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(runningStay);
        moveAnyway.Remove(vmId);
        shutdown.Remove(vmId);
        runningStay.Remove(vmId);
        eject.Remove(vmId);
        if (choice == Eject)
            eject.Add(vmId);
        else if (choice != Block)
            MaintenanceStuckRules.Apply(choice, vmId, moveAnyway, shutdown, runningStay);
    }

    /// <summary>Estimated minutes to copy local disks (at least 1), at the configured throughput; 0 without a disk or throughput.</summary>
    public static int MigrationMinutes(long bytes, int megabytesPerSecond) =>
        bytes <= 0 || megabytesPerSecond <= 0 ? 0 : (int)Math.Max(1, Math.Ceiling(bytes / (megabytesPerSecond * 1_000_000.0) / 60));

    /// <summary>"Migrated with its local disks (42 GB, ~7 min)".</summary>
    public static string LocalDiskLine(long bytes, int megabytesPerSecond) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisk_Duration, DisplayFormat.Bytes(bytes), MigrationMinutes(bytes, megabytesPerSecond));
}
