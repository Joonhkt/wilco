namespace Entities.Models;

/// <summary>Reduce the RAM of a VM from Health: the measurement of the last 30 days of a running VM and the suggested value.</summary>
public sealed record RamReductionRowDto
{
    public int VmId { get; init; }
    public required string Name { get; init; }
    public GuestType Type { get; init; }

    /// <summary>Assigned (configured) RAM, in bytes.</summary>
    public long AllocatedBytes { get; init; }

    /// <summary>Peak of used RAM over the period, in bytes; null without a measurement.</summary>
    public long? PeakBytes { get; init; }

    public long? AverageBytes { get; init; }

    /// <summary>Days covered by the measurements (rrddata "month").</summary>
    public int DaysOfData { get; init; }

    /// <summary>Suggested RAM in bytes (peak + margin, rounded to the GB); null: no suggestion (<see cref="Reason" />).</summary>
    public long? ProposedBytes { get; init; }

    /// <summary>Without a suggestion: "no-history" (not enough measurements) or "nothing" (nothing to reduce); null with a suggestion.</summary>
    public string? Reason { get; init; }

    /// <summary>Applied live (container); false: at the next reboot of the VM.</summary>
    public bool Hot { get; init; }

    /// <summary>RAM used per day (bytes, maximum of the day), oldest to most recent.</summary>
    public IReadOnlyList<long> Daily { get; init; } = [];
}

/// <summary>"Reduce RAM" window of a node: its running VMs, the assigned RAM and the configured margin.</summary>
public sealed record RamReductionDto
{
    public required string Node { get; init; }
    public long AssignedBytes { get; init; }
    public long PhysicalBytes { get; init; }
    public int MarginPercent { get; init; }
    public int MinDays { get; init; }
    public IReadOnlyList<RamReductionRowDto> Rows { get; init; } = [];
}

/// <summary>New RAM of a VM (MB) for <see cref="BulkMemoryRequest" />.</summary>
public sealed record GuestMemoryTarget
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }

    /// <summary>Name shown on the screen: checked again right before the change, required with "Restart now".</summary>
    public string? Name { get; init; }

    public long MemoryMb { get; init; }
}

/// <summary>
///     Reduce the RAM of several VMs. <see cref="RestartNow" />: the VMs (not the containers) are rebooted after the change
///     so that it counts right away; otherwise it waits for their next reboot.
/// </summary>
public sealed record BulkMemoryRequest
{
    public IReadOnlyList<GuestMemoryTarget> Items { get; init; } = [];
    public bool RestartNow { get; init; }
}
