using System.Globalization;
using Entities.Constants;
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

    /// <summary>"Delete its snapshots then migrate".</summary>
    public const string DeleteSnapshots = "snapshots";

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

    /// <summary>A running VM with a choice to make or already made: held by something, or leaving only thanks to the CD removed or the snapshots deleted.</summary>
    public static bool Asks(MaintenanceGuestDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest is { Status: GuestStatuses.Running, HaMoved: false } && (guest.Blocker != MaintenanceBlocker.None || guest.EjectCd || guest.DeleteSnapshots);
    }

    /// <summary>What the choice is about: the reason that holds the VM, or the one its choice lifts.</summary>
    public static MaintenanceBlocker Subject(MaintenanceGuestDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.EjectCd ? MaintenanceBlocker.LocalCd : guest.DeleteSnapshots ? MaintenanceBlocker.Snapshots : guest.Blocker;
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
    ///     Choices really possible for a held running VM: "Remove the CD then migrate" for a local CD, "Delete the snapshots and move" for a snapshot on a
    ///     local disk, "Move anyway" if there is a host where it fits, then always "Shut down". "Leave" only on a node that stays on: leaving it on a node
    ///     that goes down would only block the maintenance, as choosing nothing does.
    /// </summary>
    public static IReadOnlyList<string> Choices(MaintenanceBlocker blocker, bool hasForceTarget, bool nodeGoesDown = false)
    {
        if (blocker == MaintenanceBlocker.None)
            return [];
        string[] move = blocker switch
        {
            MaintenanceBlocker.LocalCd => [Eject],
            MaintenanceBlocker.Snapshots => [DeleteSnapshots],
            MaintenanceBlocker.NoRoom when hasForceTarget => [MaintenanceStuckRules.Move],
            _ => []
        };
        string[] stay = nodeGoesDown ? [] : [MaintenanceStuckRules.Ignore];
        return [.. move, MaintenanceStuckRules.Shutdown, .. stay];
    }

    /// <summary>
    ///     What will happen, according to the choices; "Shut down all VMs that cannot migrate" applies to those without a choice.
    ///     A VM for which the choice is asked remains a question until then.
    /// </summary>
    /// <param name="guest">The held VM.</param>
    /// <param name="shutdownAll">"VMs that cannot migrate: shut them down".</param>
    /// <param name="nodeGoesDown">
    ///     The node shuts down or restarts (by default: yes). Otherwise ("Evacuate" alone) nothing chosen blocks: the VM stays, the evacuation is
    ///     partial (<see cref="MaintenanceBlockerOutcome.StaysPartial" />), as the verdict, the test and "Run" say.
    /// </param>
    public static MaintenanceBlockerOutcome Outcome(MaintenanceGuestDto guest, bool shutdownAll, bool nodeGoesDown = true)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.EjectCd ? MaintenanceBlockerOutcome.EjectThenMigrate
            : guest.DeleteSnapshots ? MaintenanceBlockerOutcome.DeleteSnapshotsThenMigrate
            : guest.MoveAnyway ? MaintenanceBlockerOutcome.MovedAnyway
            : guest.StayChosen ? MaintenanceBlockerOutcome.StaysRunning
            : guest.ShutdownChosen ? MaintenanceBlockerOutcome.ShutDown
            : guest.RetriedAtTurn ? MaintenanceBlockerOutcome.Retried
            : shutdownAll ? MaintenanceBlockerOutcome.ShutDown
            : guest.Tried ? MaintenanceBlockerOutcome.Tried
            : guest.ChoiceAsked ? MaintenanceBlockerOutcome.Asked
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
        MaintenanceBlockerOutcome.DeleteSnapshotsThenMigrate => Messages.Maintenance_Outcome_DeleteSnapshotsThenMigrate,
        MaintenanceBlockerOutcome.Tried => Messages.Maintenance_Outcome_Tried,
        MaintenanceBlockerOutcome.Asked => Messages.Maintenance_Outcome_Asked,
        MaintenanceBlockerOutcome.Retried => Messages.Maintenance_Outcome_Retried,
        MaintenanceBlockerOutcome.StaysPartial => Messages.Maintenance_Outcome_StaysPartial,
        _ => Messages.Maintenance_Outcome_Blocks
    };

    /// <summary>
    ///     Choice applied to the lists of the request. "Remove the CD" and "Delete its snapshots" remove the other choices of the VM; the
    ///     others go through <see cref="MaintenanceStuckRules.Apply" /> (the CD is then no longer removed, nor the snapshots deleted).
    /// </summary>
    public static void Apply(string choice, int vmId, ICollection<int> eject, ICollection<int> moveAnyway, ICollection<int> shutdown, ICollection<int> runningStay,
        ICollection<int> deleteSnapshots)
    {
        ArgumentNullException.ThrowIfNull(eject);
        ArgumentNullException.ThrowIfNull(moveAnyway);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(runningStay);
        ArgumentNullException.ThrowIfNull(deleteSnapshots);
        moveAnyway.Remove(vmId);
        shutdown.Remove(vmId);
        runningStay.Remove(vmId);
        eject.Remove(vmId);
        deleteSnapshots.Remove(vmId);
        if (choice == Eject)
            eject.Add(vmId);
        else if (choice == DeleteSnapshots)
            deleteSnapshots.Add(vmId);
        else
            MaintenanceStuckRules.Apply(choice, vmId, moveAnyway, shutdown, runningStay);
    }

    /// <summary>Estimated minutes to copy local disks (at least 1), at the configured throughput; 0 without a disk or throughput.</summary>
    public static int MigrationMinutes(long bytes, int megabytesPerSecond) =>
        bytes <= 0 || megabytesPerSecond <= 0 ? 0 : (int)Math.Max(1, Math.Ceiling(bytes / (megabytesPerSecond * 1_000_000.0) / 60));

    /// <summary>"Migrated with its local disks (42 GB, ~7 min)".</summary>
    public static string LocalDiskLine(long bytes, int megabytesPerSecond) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisk_Duration, DisplayFormat.Bytes(bytes), MigrationMinutes(bytes, megabytesPerSecond));
}
