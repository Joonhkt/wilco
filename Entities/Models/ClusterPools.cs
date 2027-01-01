namespace Entities.Models;

// ------------------------------------------------------------------ Resource pools (Pools tab of the datacenter)

/// <summary>Pools of the datacenter (GET /pools, members included) and storages offered.</summary>
public sealed record ResourcePoolsDto
{
    public IReadOnlyList<ResourcePoolDto> Pools { get; init; } = [];

    /// <summary>Storages of the datacenter, offered as storages of a pool.</summary>
    public IReadOnlyList<string> Storages { get; init; } = [];
}

/// <summary>A pool: member VMs and storages, comment.</summary>
public sealed record ResourcePoolDto
{
    public required string Id { get; init; }
    public string? Comment { get; init; }
    public IReadOnlyList<ResourcePoolMemberDto> Vms { get; init; } = [];
    public IReadOnlyList<string> Storages { get; init; } = [];
}

/// <summary>VM or LXC member of a pool.</summary>
public sealed record ResourcePoolMemberDto(int VmId, string Name, string? Node);

/// <summary>Creation or change of a pool: the identifier does not change after creation.</summary>
public sealed record PoolRequest
{
    public string Id { get; init; } = "";
    public string? Comment { get; init; }

    /// <summary>VMs wanted in the pool: a VM from another pool is moved to it (in Proxmox a VM is in one pool only).</summary>
    public IReadOnlyList<int> VmIds { get; init; } = [];

    public IReadOnlyList<string> Storages { get; init; } = [];

    /// <summary>VMs that the pool held when the window was opened: those that came in or left since stay as they are. Null: the wanted list applies as is.</summary>
    public IReadOnlyList<int>? SeenVmIds { get; init; }

    /// <summary>Storages that the pool held when the window was opened (same rule as <see cref="SeenVmIds" />).</summary>
    public IReadOnlyList<string>? SeenStorages { get; init; }
}
