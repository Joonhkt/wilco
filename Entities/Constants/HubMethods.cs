namespace Entities.Constants;

/// <summary>
///     Names of the methods pushed by the API's SignalR hub to the front ends.
///     Shared so that the sender and the subscriber never diverge.
/// </summary>
public static class HubMethods
{
    /// <summary>State of a tracked Proxmox task (started, finished, failed).</summary>
    public const string TaskUpdated = nameof(TaskUpdated);

    /// <summary>A datacenter's inventory has changed (end of a task, operation): to be reloaded.</summary>
    public const string InventoryChanged = nameof(InventoryChanged);

    /// <summary>The list of datacenters has changed (creation, edit, deletion).</summary>
    public const string DatacentersChanged = nameof(DatacentersChanged);

    /// <summary>The arming of a datacenter has changed for the current user.</summary>
    public const string ArmingChanged = nameof(ArmingChanged);

    /// <summary>Progress of a tool job (steps started, finished, failed).</summary>
    public const string JobUpdated = nameof(JobUpdated);

    /// <summary>Health: checks started, progress, end (state only: the page reads the result again).</summary>
    public const string HealthUpdated = nameof(HealthUpdated);

    /// <summary>
    ///     The connection state of an infrastructure (datacenter or PBS) has changed: reachable, degraded, unreachable. No content: each
    ///     front end reads again the badges it has the right to see.
    /// </summary>
    public const string InfraStatusChanged = nameof(InfraStatusChanged);

    /// <summary>A public setting has changed (Settings page): each front end forgets the ones it holds and reads them again when next needed.</summary>
    public const string SettingsChanged = nameof(SettingsChanged);

    /// <summary>
    ///     A bell entry may have appeared or changed (task or job finished, infrastructure connection, rights): no content, each
    ///     front end reads its bell again at once.
    /// </summary>
    public const string NotificationsChanged = nameof(NotificationsChanged);

    /// <summary>Rights have changed (role, group, account): each front end reads its own again and redraws its page if they differ.</summary>
    public const string RightsChanged = nameof(RightsChanged);

    /// <summary>
    ///     Path of the hub on the API, the only real-time connection of a tab: live data goes through it too, and it reads Proxmox only for
    ///     what is subscribed to (<see cref="LiveSubscribe" />, <see cref="LiveUnsubscribe" />).
    /// </summary>
    public const string HubPath = "/hubs/proxmox";

    /// <summary>Live reading of a datacenter, reduced to what the page is watching and has the right to see.</summary>
    public const string LiveSample = nameof(LiveSample);

    /// <summary>Live hub method: subscribe to datacenters, nodes or VMs (response: accepted, refused, history).</summary>
    public const string LiveSubscribe = "Subscribe";

    /// <summary>Live hub method: unsubscribe (page closed, item no longer displayed).</summary>
    public const string LiveUnsubscribe = "Unsubscribe";
}
