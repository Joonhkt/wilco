namespace Entities.Models;

// ============================================================================ Move
// One or more VMs from one datacenter to another: direct link (remote_migrate, live, token of the destination datacenter) or, without it,
// through a shared PBS (backup then restore, VM stopped). The original stays stopped at the source, never deleted by itself.

/// <summary>Path of a VM to the other datacenter.</summary>
public enum RelocationMode
{
    /// <summary>remote_migrate: live, with the token of the destination datacenter.</summary>
    Direct,

    /// <summary>Backup to the shared PBS then restore at the destination: the VM is stopped during the transfer.</summary>
    Pbs
}

/// <summary>Where the move of a VM stands.</summary>
public enum RelocationState
{
    Pending,
    Running,

    /// <summary>The VM runs at the destination; the original stays stopped at the source.</summary>
    Done,

    /// <summary>Stopped on an error: the VM stayed at the source (or is left there).</summary>
    Failed,

    /// <summary>Return done: the original runs again at the source, the copy stays stopped at the destination.</summary>
    Returned,

    /// <summary>The kept VM (original, or copy after a return) has been deleted.</summary>
    Deleted
}

/// <summary>Requested plan: the ticked VMs (a single datacenter) and, if chosen, the destination and its node.</summary>
public sealed record RelocationPlanRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];

    /// <summary>Destination datacenter; null: the first possible one.</summary>
    public string? DestinationId { get; init; }

    /// <summary>Destination node (a single VM); null: the least loaded.</summary>
    public string? Node { get; init; }
}

/// <summary>Plan of a move: possible destinations, choices at the destination and what happens to each VM.</summary>
public sealed record RelocationPlanDto
{
    public required string SourceId { get; init; }
    public required string SourceName { get; init; }
    public IReadOnlyList<RelocationDestinationDto> Destinations { get; init; } = [];

    /// <summary>Selected destination (the requested one if possible, otherwise the first possible one); null: none.</summary>
    public string? DestinationId { get; init; }

    public RelocationMode? Mode { get; init; }

    /// <summary>Online nodes of the destination, least loaded first.</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    public string? Node { get; init; }

    /// <summary>VM disk storages of the destination (on the selected node), shared ones first.</summary>
    public IReadOnlyList<string> Storages { get; init; } = [];

    public string? Storage { get; init; }

    /// <summary>Networks (VNets) of the destination, offered in place of a missing VLAN.</summary>
    public IReadOnlyList<RelocationNetworkDto> Networks { get; init; } = [];

    public IReadOnlyList<RelocationGuestDto> Guests { get; init; } = [];

    /// <summary>Through the PBS: shared PBS storage at the source and its name at the destination.</summary>
    public string? PbsStorage { get; init; }

    public string? PbsTargetStorage { get; init; }

    /// <summary>Through the PBS: estimated duration of each phase, in minutes (backup, restore, start).</summary>
    public RelocationEstimateDto? Estimate { get; init; }

    /// <summary>VMs processed at the same time, at most (Settings).</summary>
    public int ParallelMax { get; init; } = 1;

    /// <summary>IP range of the VMs, as last number (Settings): the new proposed IP stays within it.</summary>
    public int IpFrom { get; init; } = 2;

    public int IpTo { get; init; } = 254;

    /// <summary>Days before the reminder about the original (Settings).</summary>
    public int ReminderDays { get; init; } = 7;
}

/// <summary>Another datacenter: its path, or the reason not to go there.</summary>
public sealed record RelocationDestinationDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public DatacenterProtection Protection { get; init; }
    public RelocationMode? Mode { get; init; }

    /// <summary>Short reason ("no token set, no shared PBS") when no path is possible.</summary>
    public string? Reason { get; init; }

    /// <summary>Detail of the reason (missing token right, different PBS), as a tooltip.</summary>
    public string? Detail { get; init; }
}

/// <summary>Network of the destination: VNet, VLAN, network and gateway.</summary>
public sealed record RelocationNetworkDto
{
    public required string Name { get; init; }
    public int? Tag { get; init; }
    public string? Network { get; init; }
    public string? Gateway { get; init; }
}

/// <summary>Estimated durations of a transfer through the PBS, in minutes.</summary>
public sealed record RelocationEstimateDto(int Backup, int Restore, int Start)
{
    public int Total => Backup + Restore + Start;
}

/// <summary>A VM of the plan: its size, its network cards and what becomes of them at the destination.</summary>
public sealed record RelocationGuestDto
{
    public int VmId { get; init; }
    public required string Name { get; init; }
    public GuestType Type { get; init; }
    public bool Running { get; init; }
    public long DiskBytes { get; init; }

    /// <summary>Reason not to move it (template, local resource, lock), null otherwise.</summary>
    public string? Refusal { get; init; }

    /// <summary>Changes that wait for its next start and that the direct link leaves behind (names of the settings); empty: none.</summary>
    public IReadOnlyList<string> PendingLeft { get; init; } = [];

    /// <summary>Its number is already taken at the destination: another one is chosen (first free one, or derived from the IP).</summary>
    public bool VmIdTaken { get; init; }

    /// <summary>Address set automatically at the destination (cloud-init of a VM, card of a container); otherwise to change inside the VM.</summary>
    public bool AutoIp { get; init; }

    public IReadOnlyList<RelocationNicDto> Nics { get; init; } = [];
}

/// <summary>A network card: its network at the source and the one it will have at the destination.</summary>
public sealed record RelocationNicDto
{
    public required string Key { get; init; }
    public string? Bridge { get; init; }

    /// <summary>VLAN of the card (tag, or the VNet's one).</summary>
    public int? Vlan { get; init; }

    /// <summary>Address at the source (without the prefix), if known.</summary>
    public string? Ip { get; init; }

    /// <summary>The VLAN exists at the destination: the card keeps its network and address.</summary>
    public bool Present { get; init; }

    /// <summary>Selected network at the destination (same VLAN), null if it is missing.</summary>
    public string? TargetNetwork { get; init; }

    /// <summary>
    ///     Declared subnet of the selected network ("10.0.130.0/24") when the source address is not in it: same VLAN, but a new IP must be set,
    ///     otherwise the VM arrives unreachable; null: the address is in it, or nothing to compare.
    /// </summary>
    public string? OutOfSubnet { get; init; }
}

/// <summary>Network and address chosen for a card at the destination: missing VLAN, or another network chosen for the VM.</summary>
public sealed record RelocationNicChoice
{
    public int VmId { get; init; }
    public string Key { get; init; } = "";

    /// <summary>VNet of the destination.</summary>
    public string Network { get; init; } = "";

    /// <summary>New address (without prefix); empty: the address was not known (DHCP), nothing to set.</summary>
    public string? Ip { get; init; }

    /// <summary>Check only: address proposed, not typed; if taken or unusable, the API replaces it with the first free one.</summary>
    public bool Propose { get; init; }
}

/// <summary>Number of a VM at the destination: typed, or to propose (IP rule, same number, first free one).</summary>
public sealed record RelocationVmIdChoice
{
    /// <summary>Number of the VM at the source.</summary>
    public int VmId { get; init; }

    /// <summary>Wanted number at the destination; null: the same as at the source (launch) or to propose (check).</summary>
    public int? TargetVmId { get; init; }

    /// <summary>Check only: number to propose rather than typed.</summary>
    public bool Propose { get; init; }

    /// <summary>Address and network kept (card without change): the IP-based numbering rule applies to it.</summary>
    public string? Ip { get; init; }

    public string? Network { get; init; }
}

/// <summary>Addresses and numbers to check on the destination datacenter.</summary>
public sealed record RelocationIpCheckRequest
{
    /// <summary>VMs of the move (checked as for the plan).</summary>
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];

    public string DestinationId { get; init; } = "";
    public IReadOnlyList<RelocationNicChoice> Items { get; init; } = [];

    /// <summary>Number of each VM at the destination.</summary>
    public IReadOnlyList<RelocationVmIdChoice> VmIds { get; init; } = [];
}

/// <summary>Where the number proposed at the destination comes from.</summary>
public enum RelocationVmIdOrigin
{
    /// <summary>The same as at the source (free at the destination).</summary>
    Same,

    /// <summary>Derived from the IP, like New VM (10.0.120.10 → 120010).</summary>
    Rule,

    /// <summary>Its own is taken: the first free number.</summary>
    FirstFree,

    /// <summary>Typed.</summary>
    Typed
}

/// <summary>Verdict on the number of a VM at the destination: free (Refusal null) or why it does not work.</summary>
public sealed record RelocationVmIdVerdictDto
{
    public int VmId { get; init; }

    /// <summary>Number checked: the typed one, or the proposed one.</summary>
    public int? TargetVmId { get; init; }

    public RelocationVmIdOrigin Origin { get; init; }

    /// <summary>Rule: the VLAN (otherwise null, and <see cref="Network" /> names the VNet) the number comes from.</summary>
    public int? Vlan { get; init; }

    public string? Network { get; init; }

    public string? Refusal { get; init; }
}

/// <summary>Verdicts on the addresses and numbers at the destination.</summary>
public sealed record RelocationCheckDto
{
    public IReadOnlyList<RelocationIpVerdictDto> Ips { get; init; } = [];
    public IReadOnlyList<RelocationVmIdVerdictDto> VmIds { get; init; } = [];
}

/// <summary>Verdict on an address: free (Refusal null) or why it does not work.</summary>
public sealed record RelocationIpVerdictDto
{
    public int VmId { get; init; }
    public string Key { get; init; } = "";
    public string? Refusal { get; init; }

    /// <summary>Address checked: the requested one, or the first free one that replaces a proposed address already taken.</summary>
    public string? Ip { get; init; }
}

/// <summary>Launch the move.</summary>
public sealed record RelocateRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];
    public string DestinationId { get; init; } = "";

    /// <summary>Destination node (a single VM); null: the least loaded, for each one.</summary>
    public string? Node { get; init; }

    public string? Storage { get; init; }

    /// <summary>VMs processed at the same time (1 by default, capped by the Settings).</summary>
    public int Parallelism { get; init; } = 1;

    /// <summary>Network and address of the cards whose VLAN is missing at the destination, or that are put on another network.</summary>
    public IReadOnlyList<RelocationNicChoice> Nics { get; init; } = [];

    /// <summary>Number of each VM at the destination; missing: the same as at the source.</summary>
    public IReadOnlyList<RelocationVmIdChoice> VmIds { get; init; } = [];
}

/// <summary>The move of a VM, as stored: tracking, end, original kept and its reminder.</summary>
public sealed record RelocationDto
{
    public long Id { get; init; }
    public string? JobId { get; init; }
    public required string SourceId { get; init; }
    public required string SourceName { get; init; }
    public int VmId { get; init; }

    /// <summary>Number of the VM at the destination (the same, or another one if its own was taken there).</summary>
    public int TargetVmId { get; init; }

    public required string Name { get; init; }
    public GuestType Type { get; init; }
    public required string DestinationId { get; init; }
    public required string DestinationName { get; init; }
    public string? DestinationNode { get; init; }
    public RelocationMode Mode { get; init; }
    public RelocationState State { get; init; }

    /// <summary>New address at the destination (missing VLAN), null: the VM keeps its own.</summary>
    public string? NewIp { get; init; }

    /// <summary>Network of the new address ("10.40.0.0/24") and its gateway: what must be changed by hand without cloud-init.</summary>
    public string? NewNetwork { get; init; }

    public string? NewGateway { get; init; }

    /// <summary>The new address is not set automatically (no cloud-init): to change inside the VM.</summary>
    public bool ManualIp { get; init; }

    /// <summary>The VM was stopped during the transfer (PBS, or restart for its new address).</summary>
    public bool Interrupted { get; init; }

    public string? Reason { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public DateTimeOffset? ReminderAt { get; init; }

    /// <summary>VM kept stopped: the original at the source (true), or the copy at the destination after a return (false).</summary>
    public bool KeptOnSource { get; init; } = true;

    /// <summary>Space taken by the kept VM (its disks) and its main storage.</summary>
    public long KeptBytes { get; init; }

    public string? KeptStorage { get; init; }

    public string KeptDatacenterId => KeptOnSource ? SourceId : DestinationId;

    /// <summary>Number of the kept VM: the original at the source, the copy at the destination.</summary>
    public int KeptVmId => KeptOnSource ? VmId : TargetVmId;
    public string KeptDatacenterName => KeptOnSource ? SourceName : DestinationName;
}

/// <summary>Answer for a VM stopped on an error: resume, or leave it where it is.</summary>
public sealed record RelocationAnswerRequest
{
    public bool Resume { get; init; }
}

/// <summary>Target moves (delete the originals, keep them longer, go back).</summary>
public sealed record RelocationIdsRequest
{
    public IReadOnlyList<long> Ids { get; init; } = [];
}
