namespace Entities.Models;

/// <summary>A line of the Ceph log ("Log" block of the Ceph page): time, level (INF, WRN, ERR), daemon, text.</summary>
public sealed record CephLogLineDto
{
    public DateTimeOffset? At { get; init; }

    /// <summary>INF, WRN, ERR or SEC (DBG lines are excluded).</summary>
    public string Level { get; init; } = "INF";

    /// <summary>Daemon that writes ("mon.pve-demo2").</summary>
    public string? Source { get; init; }

    public string Text { get; init; } = "";
}

/// <summary>Ceph log read on a node (GET /nodes/{node}/ceph/log), most recent first.</summary>
public sealed record CephLogDto
{
    public string Node { get; init; } = "";
    public IReadOnlyList<CephLogLineDto> Lines { get; init; } = [];
}

/// <summary>"Edit the pool" (Ceph page): copies, minimum to write, target ratio, autoscaler; the name does not change.</summary>
public sealed record CephPoolEditRequest
{
    public int Size { get; init; }
    public int MinSize { get; init; }

    /// <summary>Share of the storage the pool should take (0 to 1); null or 0: none.</summary>
    public double? TargetRatio { get; init; }

    /// <summary>on, warn ou off.</summary>
    public string Autoscale { get; init; } = "on";

    /// <summary>Wanted CRUSH rule; null: kept. Another rule moves the pool's data.</summary>
    public string? CrushRule { get; init; }
}

/// <summary>What destroying a pool or a CephFS would take with it, and what prevents it (read-only).</summary>
public sealed record CephDestroyPlanDto
{
    public required string Name { get; init; }

    /// <summary>A CephFS (its data and metadata pools go with it); otherwise a pool.</summary>
    public bool FileSystem { get; init; }

    /// <summary>Net data lost (without the replica copies), for all destroyed pools: <see cref="Services.CephPoolRules.NetUsed" />.</summary>
    public long BytesUsed { get; init; }

    /// <summary>Destroyed pools (the pool itself, or those of the CephFS).</summary>
    public IReadOnlyList<string> Pools { get; init; } = [];

    /// <summary>Proxmox storages that use it.</summary>
    public IReadOnlyList<string> Storages { get; init; } = [];

    /// <summary>VMs and containers that have a disk or an ISO on it (names).</summary>
    public IReadOnlyList<string> Vms { get; init; } = [];

    /// <summary>CephFS: metadata servers stopped before the destruction.</summary>
    public IReadOnlyList<string> Mds { get; init; } = [];

    /// <summary>Reason for the refusal; null: the destruction can start.</summary>
    public string? Refusal { get; init; }
}

/// <summary>Confirmed destruction: the name typed again; pool: also remove its storages (without VM disks).</summary>
public sealed record CephDestroyRequest
{
    public string Confirm { get; init; } = "";
    public bool RemoveStorages { get; init; }
}
