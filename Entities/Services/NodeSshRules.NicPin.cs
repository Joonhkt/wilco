namespace Entities.Services;

/// <summary>
///     Pinning the name of a physical card ("Align names"): "nic-pin card:name" runs pve-network-interface-pinning (PVE 9) for this
///     card only, effective at reboot (done by the node maintenance); "nic-pin-check" reads whether the tool is there and the names
///     already pinned. Names with the same pattern as "nic-names" (the script checks it again).
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>"nic-pin", "nic-pin-check", "nic-pin-verify" and "nic-pin-undo"; 43: stale pinning fixed (cloned node); 44: /etc/network/interfaces.d (SDN) and links read.</summary>
    public const int NicPinSince = 44;

    /// <summary>Argument of "nic-pin": "card:name"; null if a name would be refused or if the card keeps its name.</summary>
    public static string? NicPinArgument(string from, string to) =>
        IsNicName(from) && IsNicName(to) && from != to ? $"{from}:{to}" : null;
}
