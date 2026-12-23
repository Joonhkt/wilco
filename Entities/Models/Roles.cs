using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Group of a feature in the catalog and in the role editor.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FunctionGroup>))]
public enum FunctionGroup
{
    Infrastructure,
    Labo,
    Clients,
    Administration,
    Pilotage
}

/// <summary>
///     A feature of the application: what a role can allow, on which scopes, and what it implies ("operate the VMs" implies
///     "see the infrastructure"). Catalog: <see cref="Services.FunctionCatalog" />.
/// </summary>
public sealed record FunctionDto
{
    /// <summary>Identifiant stable (<see cref="Constants.Capabilities" />).</summary>
    public required string Id { get; init; }

    public required string Label { get; init; }
    public string Description { get; init; } = "";
    public FunctionGroup Group { get; init; }

    /// <summary>Scopes that make sense for it ("all" always included); on another scope, an assignment does not give it.</summary>
    public IReadOnlyList<ScopeType> Scopes { get; init; } = [];

    /// <summary>Features given along with it, on the same scope.</summary>
    public IReadOnlyList<string> Implies { get; init; } = [];

    /// <summary>Derived authorization role ("Wilco.VmPower").</summary>
    public string Role { get; init; } = "";

    /// <summary>Writes to Proxmox (and therefore requires an armed datacenter in production).</summary>
    public bool Writes { get; init; }
}

/// <summary>A role: built-in (identifier from <see cref="Constants.Profiles" />) or custom.</summary>
public sealed record RoleDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";

    /// <summary>Checked features (without the features they imply).</summary>
    public IReadOnlyList<string> Functions { get; init; } = [];

    /// <summary>Built-in role: never deleted; its original features can be restored.</summary>
    public bool BuiltIn { get; init; }

    /// <summary>Infra admin: all features, can be neither edited nor deleted.</summary>
    public bool Locked { get; init; }

    /// <summary>Built-in role whose features or description are no longer the original ones.</summary>
    public bool Modified { get; init; }

    /// <summary>Assignments that give this role (people and groups).</summary>
    public int AssignmentCount { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }
}

/// <summary>Creation or edit of a role (a built-in role keeps its name).</summary>
public sealed record RoleUpsertRequest
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Functions { get; init; } = [];
}

/// <summary>Proxmox pool of a datacenter (selector of the "pool" scope in the Rights page).</summary>
public sealed record PoolDto
{
    /// <summary>Name of the pool (poolid).</summary>
    public required string Id { get; init; }

    public string? Comment { get; init; }

    /// <summary>Scope identifier: "&lt;datacenterId&gt;/&lt;pool&gt;".</summary>
    public required string ScopeId { get; init; }

    /// <summary>Scope label: "pool acme (Metz)".</summary>
    public required string ScopeLabel { get; init; }

    /// <summary>VMs and containers of the pool (VMID and name), from the inventory.</summary>
    public IReadOnlyList<PoolMemberDto> Members { get; init; } = [];
}

public sealed record PoolMemberDto(int VmId, string Name);

/// <summary>What is needed to choose a scope in a datacenter: its pools and its VMs.</summary>
public sealed record ScopeOptionsDto
{
    public required DatacenterRef Datacenter { get; init; }
    public IReadOnlyList<PoolDto> Pools { get; init; } = [];
    public IReadOnlyList<PoolMemberDto> Guests { get; init; } = [];

    /// <summary>Pools unreadable (datacenter unreachable, token rights): the message, otherwise null.</summary>
    public string? Error { get; init; }
}
