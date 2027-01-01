namespace Entities.Services;

/// <summary>
///     Stop asked to the management card of a node (clean shutdown, or restart after a firmware update): the card answers at once, the host stops
///     minutes later and Proxmox says "online" until then. In between, the node must count as already down for whoever wants to stop another one.
/// </summary>
public static class CardStopRules
{
    /// <summary>
    ///     Is the node still on its way down? No longer once seen offline, once back (it runs for less time than the order is old), or once
    ///     <paramref name="limit" /> has passed: the host ignored the order.
    /// </summary>
    /// <param name="online">Online for the cluster, read after the order.</param>
    /// <param name="uptimeSeconds">Uptime read with it; 0: not read.</param>
    /// <param name="since">Time since the order.</param>
    /// <param name="limit">Longest time given to a host to stop.</param>
    public static bool GoingDown(bool online, long uptimeSeconds, TimeSpan since, TimeSpan limit) =>
        online && since <= limit && !(uptimeSeconds > 0 && uptimeSeconds < since.TotalSeconds);
}
