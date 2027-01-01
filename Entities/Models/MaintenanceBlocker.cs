namespace Entities.Models;

/// <summary>What holds a VM on the node to empty: the reason, stated next to its name in the wizard.</summary>
public enum MaintenanceBlocker
{
    /// <summary>It leaves (or is not running).</summary>
    None,

    /// <summary>Host device or resource (PCI, USB, serial port, physical disk…).</summary>
    LocalDevice,

    /// <summary>ISO mounted from a non-shared storage: Proxmox refuses the migration as long as it is there.</summary>
    LocalCd,

    /// <summary>Snapshot on a local disk: no live copy.</summary>
    Snapshots,

    /// <summary>Lock set by Proxmox (backup in progress…).</summary>
    Locked,

    /// <summary>No other node has the RAM under the reserve.</summary>
    NoRoom,

    /// <summary>No target allowed (HA group, affinity, nodes refused by Proxmox, RAM unreadable…).</summary>
    Placement
}

/// <summary>What will happen to a VM that is held, according to the person's choices.</summary>
public enum MaintenanceBlockerOutcome
{
    /// <summary>Nothing is chosen: the maintenance is refused as long as it is running.</summary>
    Blocks,

    /// <summary>Shut down cleanly during the maintenance, started again on return.</summary>
    ShutDown,

    /// <summary>Left running on the node (partial maintenance).</summary>
    StaysRunning,

    /// <summary>Moved anyway, reserve ignored.</summary>
    MovedAnyway,

    /// <summary>CD removed, then migrated.</summary>
    EjectThenMigrate,

    /// <summary>Its blocking snapshots deleted, then migrated.</summary>
    DeleteSnapshotsThenMigrate,

    /// <summary>Nothing chosen: migration tried, reserve ignored, the question asked if the reserve refuses it (<see cref="MaintenanceGuestDto.Tried" />).</summary>
    Tried,

    /// <summary>Nothing chosen, node shut down or rebooted: the question is asked before the launch (<see cref="MaintenanceGuestDto.ChoiceAsked" />).</summary>
    Asked,

    /// <summary>
    ///     Outside HA, without room in the plan, "shut them down": tried when the time comes on the RAM read again, shut down only if
    ///     there is no room.
    /// </summary>
    Retried,

    /// <summary>
    ///     Nothing chosen, node that stays on ("Evacuate" alone): the VM stays on the node, the evacuation is partial, the maintenance starts
    ///     anyway (and not "Blocks the maintenance").
    /// </summary>
    StaysPartial
}
