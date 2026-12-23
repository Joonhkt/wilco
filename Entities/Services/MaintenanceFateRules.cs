using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Fate of a VM of the node during its maintenance: the groups of "Where the VMs go".</summary>
public enum MaintenanceFate
{
    /// <summary>Migrated by wilco to its target (stopped VM included, moved without RAM).</summary>
    Migrated,

    /// <summary>Left by the plan, moved by HA maintenance.</summary>
    HaMoved,

    /// <summary>No room in the plan: tried when the time comes, on the reread RAM.</summary>
    Retried,

    /// <summary>Shut down during the maintenance, powered back on at return.</summary>
    ShutDown,

    /// <summary>Stays on the node (choice, stopped VM left there, or blocking VM).</summary>
    Stays
}

/// <summary>
///     List of VMs grouped by fate: one line per VM in its group, the
///     groups collapsed except those that need a look. Pure core, tested.
/// </summary>
public static class MaintenanceFateRules
{
    /// <summary>Order of the groups on screen.</summary>
    public static IReadOnlyList<MaintenanceFate> Order { get; } =
        [MaintenanceFate.Migrated, MaintenanceFate.HaMoved, MaintenanceFate.Retried, MaintenanceFate.ShutDown, MaintenanceFate.Stays];

    /// <summary>
    ///     Fate of a VM from the preview: HA first (never shut down), then the person's choice, migration, the try when the time comes,
    ///     and for a VM that does not leave the global choice "VMs that cannot migrate" (<paramref name="shutsNonMigratable" />: "shut them down").
    /// </summary>
    public static MaintenanceFate Of(MaintenanceGuestDto guest, bool shutsNonMigratable)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (guest.HaMoved)
            return MaintenanceFate.HaMoved;
        if (!GuestStatuses.IsRunning(guest.Status))
            return guest.Migratable ? MaintenanceFate.Migrated : MaintenanceFate.Stays;
        if (guest.ShutdownChosen)
            return MaintenanceFate.ShutDown;
        if (guest.StayChosen)
            return MaintenanceFate.Stays;
        if (guest.Migratable)
            return MaintenanceFate.Migrated;
        if (guest.RetriedAtTurn || guest.Tried)
            return MaintenanceFate.Retried;
        return shutsNonMigratable ? MaintenanceFate.ShutDown : MaintenanceFate.Stays;
    }

    /// <summary>The non-empty groups, in order, each with its VMs (preview order kept).</summary>
    public static IReadOnlyList<(MaintenanceFate Fate, IReadOnlyList<MaintenanceGuestDto> Guests)> Groups(IReadOnlyList<MaintenanceGuestDto> guests,
        bool shutsNonMigratable)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var byFate = guests.ToLookup(g => Of(g, shutsNonMigratable));
        return [.. Order.Where(byFate.Contains).Select(f => (f, (IReadOnlyList<MaintenanceGuestDto>)[.. byFate[f]]))];
    }

    /// <summary>
    ///     Group open by default: "Migrated" collapsed; "Moved by HA" collapsed, but OPEN as soon as one of its VMs risks exceeding the
    ///     cap on its target (no room in the plan, it will be tried and the question may come up); "Tried" and "Shut down"
    ///     open (a choice is made there); "Remaining" open if a running VM remains there.
    /// </summary>
    public static bool OpenByDefault(MaintenanceFate fate, IReadOnlyList<MaintenanceGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return fate switch
        {
            MaintenanceFate.Migrated => false,
            MaintenanceFate.HaMoved => guests.Any(g => g.NoRoom && GuestStatuses.IsRunning(g.Status)),
            MaintenanceFate.Stays => guests.Any(g => GuestStatuses.IsRunning(g.Status)),
            _ => true
        };
    }

    /// <summary>HA VMs that risk exceeding the cap on their target: the line "N HA VMs do not fit under X%" of "To decide".</summary>
    public static IReadOnlyList<MaintenanceGuestDto> HaAtRisk(IReadOnlyList<MaintenanceGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g is { HaMoved: true, NoRoom: true } && GuestStatuses.IsRunning(g.Status))];
    }

    /// <summary>
    ///     Is a blocked VM still waiting for a choice before "Run"? Yes if nothing is chosen and the maintenance would not start
    ///     ("Leave: blocks" by default) or the question is asked; a choice made, even "Leave", no longer waits.
    /// </summary>
    public static bool Pending(MaintenanceBlockerOutcome outcome, bool blockChosen) =>
        outcome == MaintenanceBlockerOutcome.Asked || (outcome == MaintenanceBlockerOutcome.Blocks && !blockChosen);

    /// <summary>
    ///     Does a "To decide" line stay open (never collapsed into "Nothing to decide")? Those of <see cref="Pending" />, and a VM
    ///     that will stay by default, evacuation incomplete: the question is shown, "Test, then launch" does not wait for it.
    /// </summary>
    public static bool Unanswered(MaintenanceBlockerOutcome outcome, bool blockChosen) =>
        Pending(outcome, blockChosen) || outcome == MaintenanceBlockerOutcome.StaysPartial;
}
