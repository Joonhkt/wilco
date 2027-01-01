namespace Entities.Models;

/// <summary>Kind of interface created or modified from the Network tab of a node.</summary>
public enum NodeIfaceKind
{
    Bridge,
    Bond,
    Vlan
}

/// <summary>
///     Network of a node as seen by the Network tab: interfaces (pending ones included), those that carry the management address and their
///     chain (ports, cards, VLAN interface), pending changes, automatic rollback in progress and outcome of the last one.
/// </summary>
public sealed record NodeNetworkStateDto
{
    public IReadOnlyList<NodeInterfaceDto> Interfaces { get; init; } = [];

    /// <summary>Interfaces that carry an address through which the application or the cluster reaches the node.</summary>
    public IReadOnlyList<string> Management { get; init; } = [];

    /// <summary>Interfaces that management depends on (itself, its ports, the cards of its bonds, the interface of its VLAN).</summary>
    public IReadOnlyList<string> ManagementChain { get; init; } = [];

    /// <summary>Changes written as pending (interfaces.new file), not applied yet.</summary>
    public bool Pending { get; init; }

    /// <summary>Pending differences read from Proxmox ("changes" attribute), to show as is.</summary>
    public string? Changes { get; init; }

    /// <summary>Automatic rollback in progress on this node (null: none).</summary>
    public NodeNetworkGuardDto? Guard { get; init; }

    /// <summary>Other node of the datacenter whose automatic rollback is running (one node at a time), otherwise null.</summary>
    public string? OtherNodeGuarded { get; init; }

    /// <summary>Seconds of the automatic rollback (Settings › Node network).</summary>
    public int RevertSeconds { get; init; }

    /// <summary>Why "Apply" is refused straight away (maintenance key missing, script too old), otherwise null.</summary>
    public string? ApplyBlocked { get; init; }

    /// <summary>Why "Apply" is refused as long as HA would restart nodes if the change cut this one off; read only when changes are pending.</summary>
    public string? HaBlocked { get; init; }

    /// <summary><see cref="HaBlocked" /> ends once the HA resources have left the node: its maintenance is proposed.</summary>
    public bool EvacuateFirst { get; init; }
}

/// <summary>"Apply" of a node's network: pending changes shown (<see cref="NodeNetworkStateDto.Changes" />), refused if they changed since; null: nothing shown.</summary>
public sealed record NodeNetworkApplyShownRequest
{
    public string? Shown { get; init; }
}

/// <summary>Automatic rollback in progress: applied at <see cref="AppliedAt" />, the old configuration comes back by itself at <see cref="RevertAt" />.</summary>
public sealed record NodeNetworkGuardDto
{
    public DateTimeOffset AppliedAt { get; init; }
    public DateTimeOffset RevertAt { get; init; }
    public int Seconds { get; init; }
    public string? User { get; init; }

    /// <summary>The delay elapsed without "Keep": the node restored the old configuration by itself.</summary>
    public bool Expired { get; init; }

    /// <summary>Interfaces affected, for the banner.</summary>
    public string? Summary { get; init; }
}

/// <summary>Create or modify a bridge, a bond or a VLAN (written as pending, nothing is applied).</summary>
public sealed record NodeIfaceEditRequest
{
    public bool Create { get; init; }
    public NodeIfaceKind Kind { get; init; }

    /// <summary>Name (vmbrN, bondN); for a VLAN, computed as "interface.number" if empty.</summary>
    public string? Name { get; init; }

    public string? Comment { get; init; }

    /// <summary>Ports of the bridge or cards of the bond.</summary>
    public IReadOnlyList<string> Ports { get; init; } = [];

    public bool VlanAware { get; init; }
    public string? Cidr { get; init; }
    public string? Gateway { get; init; }
    public int? Mtu { get; init; }

    /// <summary>Bond mode (active-backup, 802.3ad, balance-alb…).</summary>
    public string? BondMode { get; init; }

    public string? HashPolicy { get; init; }

    /// <summary>VLAN: carrier interface and number.</summary>
    public string? RawDevice { get; init; }

    public int? VlanId { get; init; }

    /// <summary>"I can reach this node's console if needed" box: required to touch the management chain.</summary>
    public bool ConsoleAccess { get; init; }
}
