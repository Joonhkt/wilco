namespace Entities.Models;

/// <summary>Metadata server (MDS) read with GET /nodes/{node}/ceph/mds: name, node and state ("up:active", "up:standby", "stopped").</summary>
public sealed record CephMdsDto
{
    public required string Name { get; init; }

    /// <summary>Node that hosts it (Proxmox "host" field), otherwise null.</summary>
    public string? Host { get; init; }

    /// <summary>State as written by Ceph ("up:active", "up:standby", "up:standby-replay", "stopped"…).</summary>
    public string? State { get; init; }
}

/// <summary>Cluster node as seen by "New pool" and "New CephFS": state of Ceph on it and OSDs it holds.</summary>
public sealed record CephCreateNodeDto
{
    public required string Name { get; init; }

    public CephNodeState State { get; init; } = CephNodeState.Unknown;

    /// <summary>At least one OSD on this node (one copy of each piece of data per node that holds OSDs).</summary>
    public bool HasOsds { get; init; }
}

/// <summary>
///     What the "New pool" and "New CephFS" windows (Ceph page) read before creating: node that will execute, nodes and
///     OSDs, pools, storages, CRUSH rules, metadata servers and CephFS already there. Nothing is modified.
/// </summary>
public sealed record CephCreatePlanDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>Healthy node with Ceph chosen by the application to execute the creation (the one that answered the Ceph reading).</summary>
    public string? Node { get; init; }

    public IReadOnlyList<CephCreateNodeDto> Nodes { get; init; } = [];

    public IReadOnlyList<string> Pools { get; init; } = [];

    /// <summary>Identifiers of the datacenter's storages (an added storage takes the name of the pool or CephFS).</summary>
    public IReadOnlyList<string> Storages { get; init; } = [];

    public IReadOnlyList<string> CrushRules { get; init; } = [];

    public IReadOnlyList<CephMdsDto> Mds { get; init; } = [];

    public IReadOnlyList<string> FileSystems { get; init; } = [];
}

/// <summary>"New pool": name, usage, copies and storage; advanced settings (null: Proxmox default).</summary>
public sealed record CephPoolCreateRequest
{
    public string Name { get; init; } = "";

    /// <summary>Usage of the pool: rbd, cephfs or rgw.</summary>
    public string Application { get; init; } = "rbd";

    public int Size { get; init; } = 3;

    public int MinSize { get; init; } = 2;

    /// <summary>PG autoscaler: on, warn or off.</summary>
    public string Autoscale { get; init; } = "on";

    /// <summary>Initial PGs (power of 2), otherwise the Proxmox value (128).</summary>
    public int? PgNum { get; init; }

    /// <summary>CRUSH rule, otherwise the default one (replicated_rule).</summary>
    public string? CrushRule { get; init; }

    /// <summary>Target size in GiB (helps the autoscaler), optional.</summary>
    public long? TargetGib { get; init; }

    /// <summary>Add to the Proxmox storages (RBD only).</summary>
    public bool AddStorage { get; init; } = true;
}

/// <summary>"New CephFS": name, nodes where to create a metadata server, PGs of the data pool, storage.</summary>
public sealed record CephFsCreateRequest
{
    public string Name { get; init; } = "cephfs";

    /// <summary>Nodes where to create a metadata server before the CephFS (empty: those in place are enough).</summary>
    public IReadOnlyList<string> MdsNodes { get; init; } = [];

    public int PgNum { get; init; } = 128;

    public bool AddStorage { get; init; } = true;
}
