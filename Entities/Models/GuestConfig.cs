namespace Entities.Models;

/// <summary>
///     Change of the configured resources of a VM / CT ("Configured resources" card of the page): only the fields provided change. Disks can
///     only grow.
/// </summary>
public sealed record GuestConfigUpdateRequest
{
    /// <summary>Sockets (VM QEMU uniquement).</summary>
    public int? Sockets { get; init; }

    public int? Cores { get; init; }

    /// <summary>CPU type (QEMU VM only): one of those of the datacenter, or "host"; applied at the next cold start.</summary>
    public string? CpuType { get; init; }

    /// <summary>RAM en Mio.</summary>
    public long? MemoryMb { get; init; }

    /// <summary>Dynamic RAM (QEMU VM only): minimum memory in MiB; 0 turns it off.</summary>
    public long? BalloonMb { get; init; }

    /// <summary>Cores that the VM or container may use at most ("cpulimit"); 0: no limit. Applied live.</summary>
    public double? CpuLimit { get; init; }

    /// <summary>Weight of the CPU when the node is short of it ("cpuunits", 100 by default). Applied live.</summary>
    public int? CpuUnits { get; init; }

    /// <summary>Weight of the dynamic RAM (QEMU VM only, "shares", 1000 by default); 0: the host never takes RAM back by itself.</summary>
    public int? MemoryShares { get; init; }

    /// <summary>New name ("Rename" on the page): name of a VM, hostname of a container; null: unchanged.</summary>
    public string? Name { get; init; }

    public IReadOnlyList<NetworkUpdate> Networks { get; init; } = [];
    public IReadOnlyList<DiskResize> DiskResizes { get; init; } = [];

    /// <summary>Configuration the window was showing (<see cref="GuestDetailDto.ConfigVersion" />): refused if it changed since; null: not compared.</summary>
    public string? ShownConfig { get; init; }
}

/// <summary>Network card: bridge and VLAN (the rest of its configuration, including model and MAC address, is kept).</summary>
public sealed record NetworkUpdate
{
    public required string Key { get; init; }
    public required string Bridge { get; init; }

    /// <summary>Container only (MCP set_guest_network): IPv4 address in CIDR or "dhcp"; null: unchanged.</summary>
    public string? Ip { get; init; }

    /// <summary>Container only: IPv4 gateway; null: unchanged, empty: removed.</summary>
    public string? Gateway { get; init; }

    /// <summary>VLAN, or null for none.</summary>
    public int? VlanTag { get; init; }
}

/// <summary>Growth of a disk, in GiB added.</summary>
public sealed record DiskResize
{
    public required string Disk { get; init; }
    public int AddGb { get; init; }

    /// <summary>Size shown when the growth was chosen: refused if the disk no longer has it (already grown), or if it is missing.</summary>
    public long? FromBytes { get; init; }
}

/// <summary>HA state of a cluster (cluster/ha/status/current): quorum, CRM master, local agent (LRM) of each node.</summary>
public sealed record HaSummaryDto
{
    /// <summary>Is HA in place (at least one resource)?</summary>
    public bool Enabled { get; init; }

    public bool? Quorate { get; init; }
    public string? MasterNode { get; init; }

    /// <summary>LRM state per node: active, idle, maintenance, wait_for_agent_lock… (as Proxmox reports it).</summary>
    public IReadOnlyDictionary<string, string> Lrm { get; init; } = new Dictionary<string, string>();

    public int Started { get; init; }
    public int Stopped { get; init; }
    public int Error { get; init; }
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>HA shutdown policy (cluster/options: conditional, migrate…), null if the options are unreadable.</summary>
    public string? ShutdownPolicy { get; init; }
}
