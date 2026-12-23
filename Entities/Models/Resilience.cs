using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>QDevice of the cluster (GET /cluster/config/qdevice): the vote that breaks ties in a cluster with an even number of nodes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QDeviceState>))]
public enum QDeviceState
{
    /// <summary>Not read (missing right, error): nothing is asserted.</summary>
    Unknown,

    /// <summary>No QDevice configured.</summary>
    Absent,

    Connected,

    /// <summary>Configured but unreachable: its vote is missing as long as it does not respond.</summary>
    Disconnected
}

/// <summary>Quorum of a cluster: its nodes (one vote each, Proxmox default setting) and its QDevice.</summary>
public sealed record QuorumDto
{
    /// <summary>Nodes of the cluster, online or not (expected votes).</summary>
    public int Nodes { get; init; }

    public int OnlineNodes { get; init; }
    public QDeviceState QDevice { get; init; }

    /// <summary>QNetd server of the QDevice ("QNetd host").</summary>
    public string? QDeviceHost { get; init; }

    /// <summary>QDevice could not be read: the reason.</summary>
    public string? QDeviceError { get; init; }

    /// <summary>Does the cluster have quorum now (strict majority of votes)? Null: unknown (QDevice unreadable).</summary>
    public bool? HasQuorum { get; init; }

    /// <summary>Would losing one more node lose the quorum? Null: unknown (QDevice unreadable).</summary>
    public bool? NodeLossBreaksQuorum { get; init; }

    /// <summary>Two nodes without a QDevice: losing one loses the quorum, and the survivor running VMs under HA isolates itself (fence).</summary>
    public bool TwoNodesWithoutQDevice => Nodes == 2 && QDevice == QDeviceState.Absent;
}

/// <summary>Outcome of the loss of a node (N+1), from best to worst.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeLossVerdict>))]
public enum NodeLossVerdict
{
    /// <summary>All its running VMs would restart elsewhere.</summary>
    Absorbed,

    /// <summary>Everything that can restart fits, but VMs that cannot be relocated (local disk, host device) would stay stopped.</summary>
    Partial,

    /// <summary>The RAM of its relocatable VMs (used or configured, depending on the calculation basis) does not fit on the other nodes.</summary>
    NotAbsorbed,

    /// <summary>The cluster would lose the quorum: nothing would be restarted.</summary>
    QuorumLost
}

/// <summary>Running VM that would not restart elsewhere if its node went down.</summary>
public sealed record CapacityGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Configured RAM.</summary>
    public long MemMax { get; init; }

    /// <summary>Used RAM reported by Proxmox (0: unknown).</summary>
    public long MemUsed { get; init; }

    /// <summary>Why it would not restart ("local disk on zfs-fast", "PCI hostpci0").</summary>
    public string Reason { get; init; } = "";

    /// <summary>The same reason in each language ("fr", "en"): Health, written in the background, renders it in the reader's. Null: <see cref="Reason" />.</summary>
    public IReadOnlyDictionary<string, string>? ReasonTexts { get; init; }
}

/// <summary>
///     Relocatable VM of a lost node (N+1 simulation): the node where the VM-by-VM placement would restart it (null: none has room) and its
///     RAM in the calculation basis (used or configured).
/// </summary>
public sealed record CapacityPlacementDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>RAM counted by the placement: used (configured if unknown) or configured, depending on the basis of the N+1 calculation.</summary>
    public long Mem { get; init; }

    /// <summary>Destination node, null if the VM finds no room anywhere.</summary>
    public string? Target { get; init; }

    /// <summary>HA would restart it by itself; otherwise, to be restarted by hand.</summary>
    public bool Ha { get; init; }
}

/// <summary>
///     Overcommit thresholds of a node ("CPU / RAM overcommit" settings of the Health group): orange at the first, red at the second.
///     CPU: vCPUs of the running VMs / cores; RAM: configured RAM of the running VMs / physical RAM.
/// </summary>
public sealed record OvercommitThresholds(double CpuWarning, double CpuCritical, double RamWarning, double RamCritical)
{
    /// <summary>Default values of the settings: 4 × and 8 × for CPU, 1 × and 1.5 × for RAM.</summary>
    public static OvercommitThresholds Default { get; } = new(4, 8, 1, 1.5);
}
