namespace Entities.Models;

/// <summary>
///     Processor of a cluster host: model and flags from <c>GET /nodes/{node}/status</c> (cpuinfo), CPU types the node accepts
///     (<c>GET /nodes/{node}/capabilities/qemu/cpu</c>). Null: unreadable (node powered off, flags missing, reading refused).
/// </summary>
public sealed record CpuHostFacts(string Node, string? Model, string? Flags, IReadOnlyList<string>? Types);

/// <summary>
///     CPU type of a new VM of the datacenter (<c>CpuTypeRules.Choose</c>): the best one common to all hosts (the VM can migrate anywhere),
///     and those the window offers under "Advanced".
/// </summary>
public sealed record CpuChoiceDto
{
    /// <summary>Type choisi d'office.</summary>
    public string Best { get; init; } = "x86-64-v2-AES";

    /// <summary>Cluster hosts taken into account.</summary>
    public int Hosts { get; init; }

    /// <summary>Unreadable host (powered off, flags missing): the Proxmox default type is kept; null: all read.</summary>
    public string? Unread { get; init; }

    /// <summary>Types that work on all hosts, best first (without "host", offered separately with its warning).</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>Processor model of each host read (node name), to know whether a live migration changes CPU ("host" type).</summary>
    public IReadOnlyDictionary<string, string?> NodeModels { get; init; } = new Dictionary<string, string?>();
}

/// <summary>
///     CPU type of a VM (page): its own, the best one common to the hosts if it is better (null: nothing better, or unknown), and the types
///     allowed by the datacenter (list of the "Change" window).
/// </summary>
public sealed record GuestCpuTypeDto(string Current, string? Better, int Hosts, CpuChoiceDto? Choice = null);

/// <summary>"Change" the CPU type of a VM (page): applied at the next cold start.</summary>
public sealed record GuestCpuTypeRequest(string CpuType);
