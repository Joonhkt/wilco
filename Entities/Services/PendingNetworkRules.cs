using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Network change prepared on a node and not applied (interfaces.new): Proxmox applies it when the node starts, without the timer that puts
///     the old network back. A restart or a shutdown would therefore bring the node back on a network nobody has tried.
/// </summary>
public static class PendingNetworkRules
{
    /// <summary>
    ///     Why the node must not be restarted or shut down, null otherwise. <paramref name="pending" /> null: not read. That refuses too: the
    ///     order to stop goes through the same node, so one that does not even say its network would not be stopped cleanly either, and a
    ///     node that comes back without a network can only be repaired in front of it.
    /// </summary>
    public static string? Refusal(string node, bool? pending, string? error = null) => pending switch
    {
        true => F(Messages.NodePendingNetwork_Refused, node),
        false => null,
        null => F(Messages.NodePendingNetwork_Unreadable, node, error ?? "?")
    };
}
