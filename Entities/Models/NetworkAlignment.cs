namespace Entities.Models;

/// <summary>
///     Proposal to align the network names of a datacenter's nodes (Health, "Align names"): for each bridge whose
///     role (same ports, or same network without a port) has a different name than on most nodes, the proposed change.
/// </summary>
public sealed record NetworkAlignmentDto
{
    public IReadOnlyList<NetworkAlignmentChangeDto> Changes { get; init; } = [];

    /// <summary>Physical cards with a different name (same place in the same bridge or bond): pinning proposed, node by node.</summary>
    public IReadOnlyList<NetworkCardPinDto> Cards { get; init; } = [];

    /// <summary>Nodes read (at least two to compare).</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];
}

/// <summary>A bridge to rename on a node: old → new name, VMs and containers connected to it, or the reason for the exclusion.</summary>
public sealed record NetworkAlignmentChangeDto
{
    public string Node { get; init; } = "";
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public IReadOnlyList<NetworkAlignmentGuestDto> Guests { get; init; } = [];

    /// <summary>Reason for the exclusion (management, corosync, name taken, SDN, ambiguous link); null: applicable.</summary>
    public string? Excluded { get; init; }

    /// <summary>Interface names already present on the node (check of the edited name, on the page side as well as the API side).</summary>
    public IReadOnlyList<string> Taken { get; init; } = [];

    /// <summary>IP addresses of the bridge (Ceph, storage, migration): this network is cut for a moment when applying.</summary>
    public IReadOnlyList<string> Addresses { get; init; } = [];
}

/// <summary>VM or container with cards ("net0"…) connected to the old bridge.</summary>
public sealed record NetworkAlignmentGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public bool Running { get; init; }
    public IReadOnlyList<string> Keys { get; init; } = [];
}

/// <summary>"Apply": the ticked rows, target name possibly edited; everything is read and validated again by the API.</summary>
public sealed record NetworkAlignmentApplyRequest
{
    public IReadOnlyList<NetworkAlignmentPick> Changes { get; init; } = [];
}

/// <summary>A ticked row: node, old name, new name.</summary>
public sealed record NetworkAlignmentPick(string Node, string From, string To);

/// <summary>A physical card to rename on a node: old → new name, the pinning command, or the reason for the exclusion.</summary>
public sealed record NetworkCardPinDto
{
    public string Node { get; init; } = "";
    public string From { get; init; } = "";
    public string To { get; init; } = "";

    /// <summary>Command run on the node (pve-network-interface-pinning generate --interface … --target-name …).</summary>
    public string Command { get; init; } = "";

    /// <summary>Reason for the exclusion (tool missing, IPMI, name taken…); null: pinned by "Pin and restart".</summary>
    public string? Excluded { get; init; }
}

/// <summary>"Pin and restart": the nodes, in order (one at a time); their cards are read and validated again by the API.</summary>
public sealed record NicPinRequest
{
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>Target node → destination storage of the local disks, chosen by the person; the API refuses if one is missing.</summary>
    public IReadOnlyDictionary<string, string> ArrivalStorages { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>Cards of a node to pin ("old:new"), kept to resume the job.</summary>
public sealed record NicPinNode(string Node, IReadOnlyList<string> Pins);
