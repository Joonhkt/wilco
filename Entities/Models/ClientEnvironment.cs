using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>
///     Rank of a zone of a client's network (last digit of its VLAN): 1 holds the firewall, 2 the application, 3 the database. Names and
///     suffixes set in Settings › Clients (<see cref="Services.ClientNetworkPlan" />, "Security", "Front", "Back" by default).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientVlanRole>))]
public enum ClientVlanRole
{
    Security = 1,
    Front = 2,
    Back = 3
}

/// <summary>State of a VLAN of the client, Proxmox compared with the OpenTofu state.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientVlanState>))]
public enum ClientVlanState
{
    /// <summary>In Proxmox and in the OpenTofu state, same range.</summary>
    UpToDate,

    /// <summary>In both, different ranges (changed by hand).</summary>
    Drift,

    /// <summary>In the OpenTofu state, no longer in Proxmox.</summary>
    MissingInProxmox,

    /// <summary>In Proxmox, missing from the state of a client otherwise managed by OpenTofu.</summary>
    OutsideOpenTofu,

    /// <summary>In Proxmox; no OpenTofu state describes this client.</summary>
    ProxmoxOnly,

    /// <summary>Nulle part.</summary>
    Missing
}

/// <summary>What a detected client lacks ("State" column of the detected clients).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientMissingPart>))]
public enum ClientMissingPart
{
    SecurityVlan,
    FrontVlan,
    BackVlan,
    Pool,
    Backups,
    Probes
}

/// <summary>Origin of a machine of the client: created by OpenTofu (in the state), outside OpenTofu, or unknown (client without OpenTofu state).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientMachineOrigin>))]
public enum ClientMachineOrigin
{
    Unknown,
    OpenTofu,
    Outside
}

/// <summary>Kind of difference between the OpenTofu state and Proxmox (shown, never corrected).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientDriftKind>))]
public enum ClientDriftKind
{
    /// <summary>Range of a VLAN: the state says <c>Expected</c>, Proxmox shows <c>Actual</c>.</summary>
    VlanRange,

    /// <summary>VLAN of the state missing from Proxmox.</summary>
    VlanMissing,

    /// <summary>Machine in Proxmox, missing from the OpenTofu state.</summary>
    MachineOutside,

    /// <summary>Machine of the state missing from Proxmox.</summary>
    MachineMissing
}

/// <summary>Outcome of the last run of the Terrakube workspace.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpenTofuRunState>))]
public enum OpenTofuRunState
{
    Succeeded,
    Failed,
    Running
}

/// <summary>A VLAN of the client: VNet and range read in Proxmox, range read in the OpenTofu state.</summary>
public sealed record ClientVlanDto
{
    public int Tag { get; init; }
    public ClientVlanRole Role { get; init; }

    /// <summary>Zone name (set in Settings › Clients).</summary>
    public string Zone { get; init; } = "";

    public string? Vnet { get; init; }
    public string? Cidr { get; init; }
    public string? StateCidr { get; init; }
    public ClientVlanState State { get; init; }
}

/// <summary>A machine of the client (pool, or name "cl" followed by the client number), with its origin.</summary>
public sealed record ClientMachineDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string? Os { get; init; }
    public int CpuCores { get; init; }
    public long MemTotal { get; init; }
    public ClientMachineOrigin Origin { get; init; }
}

/// <summary>A difference between the OpenTofu state and Proxmox: subject (VLAN or machine), expected value and value read.</summary>
public sealed record ClientDriftDto(ClientDriftKind Kind, string Subject, string? Expected = null, string? Actual = null);

/// <summary>
///     Client recognized by the VLANs of its zones (client addressing plan) in a client datacenter, with its pool, its machines, what the
///     OpenTofu state (Terrakube) says about it and what it lacks. Nothing is written to read it.
/// </summary>
public sealed record DetectedClientDto
{
    public int Cc { get; init; }
    public string Name { get; init; } = "";
    public required DatacenterRef Datacenter { get; init; }
    public string? Pool { get; init; }

    /// <summary>Code of the registry entry that already has this pool, or null (client to take over).</summary>
    public string? RegistryCode { get; init; }

    /// <summary>Code proposed for the takeover (the pool name, as for the import), or null.</summary>
    public string? SuggestedCode { get; init; }

    public IReadOnlyList<ClientVlanDto> Vlans { get; init; } = [];
    public IReadOnlyList<ClientMachineDto> Machines { get; init; } = [];
    public IReadOnlyList<ClientMissingPart> Missing { get; init; } = [];
    public IReadOnlyList<ClientDriftDto> Drifts { get; init; } = [];

    /// <summary>Terrakube workspace whose state describes this client, or null (client outside OpenTofu).</summary>
    public string? Workspace { get; init; }

    /// <summary>Date of the state read (last state saved by Terrakube).</summary>
    public DateTimeOffset? StateAt { get; init; }

    public OpenTofuRunState? LastRun { get; init; }

    /// <summary>Why it cannot be taken over (no pool, impossible code, code already taken), or null.</summary>
    public string? TakeOverBlocker { get; init; }

    public bool CanTakeOver => RegistryCode is null && TakeOverBlocker is null;
}

/// <summary>Clients detected in the client datacenters, next free client number, Terrakube state and failed readings.</summary>
public sealed record DetectedClientsDto
{
    public IReadOnlyList<DetectedClientDto> Clients { get; init; } = [];
    public int? NextFreeCc { get; init; }
    public IReadOnlyList<DatacenterRef> Datacenters { get; init; } = [];

    /// <summary>Names of the 3 zones, in order (Settings › Clients).</summary>
    public IReadOnlyList<string> Zones { get; init; } = [];

    public bool TerrakubeConfigured { get; init; }
    public string? TerrakubeError { get; init; }

    /// <summary>Failed Proxmox readings ("Metz : …"): the rest is shown.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>"Network" block of a client's page: the client as detected (null if its pool has no client VLAN).</summary>
public sealed record ClientEnvironmentDto
{
    public DetectedClientDto? Client { get; init; }
    public bool TerrakubeConfigured { get; init; }
    public string? TerrakubeError { get; init; }
}

/// <summary>Take over a detected client: its datacenter and its client number.</summary>
public sealed record ClientTakeOverRequest
{
    public string DatacenterId { get; init; } = "";
    public int Cc { get; init; }
}

/// <summary>Useful resources of an OpenTofu state (read in Terrakube), without any other value: no secret, no raw attribute.</summary>
public sealed record OpenTofuState
{
    public string Workspace { get; init; } = "";
    public DateTimeOffset? At { get; init; }
    public OpenTofuRunState? LastRun { get; init; }
    public IReadOnlyList<OpenTofuVnet> Vnets { get; init; } = [];
    public IReadOnlyList<OpenTofuSubnet> Subnets { get; init; } = [];
    public IReadOnlyList<OpenTofuMachine> Machines { get; init; } = [];
    public IReadOnlyList<string> Pools { get; init; } = [];
}

public sealed record OpenTofuVnet(string Name, int Tag, string? Alias);

public sealed record OpenTofuSubnet(string Vnet, string Cidr);

public sealed record OpenTofuMachine(int VmId, string? Name, string? Pool);
