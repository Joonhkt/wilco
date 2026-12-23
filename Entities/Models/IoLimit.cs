namespace Entities.Models;

/// <summary>I/O cap of a disk: throughput in MB/s and operations per second, for reads and writes; null: no cap.</summary>
public sealed record IoLimitsDto
{
    public long? MbpsRead { get; init; }
    public long? MbpsWrite { get; init; }
    public long? IopsRead { get; init; }
    public long? IopsWrite { get; init; }

    public bool HasAny => MbpsRead is not null || MbpsWrite is not null || IopsRead is not null || IopsWrite is not null;
}

/// <summary>A disk of the VM with its current cap and the proposed one (null: no proposal).</summary>
public sealed record GuestIoDiskDto
{
    public required string Key { get; init; }
    public string? Storage { get; init; }
    public string? Size { get; init; }
    public IoLimitsDto Current { get; init; } = new();
    public IoLimitsDto? Proposed { get; init; }
}

/// <summary>I/O caps of a VM, read for the window: disks, and average throughput over the last hour (rrddata).</summary>
public sealed record GuestIoLimitsDto
{
    public int VmId { get; init; }
    public required string Name { get; init; }

    /// <summary>Container: Proxmox does not cap its I/O, no disk is offered.</summary>
    public bool IsContainer { get; init; }

    public long AverageReadBps { get; init; }
    public long AverageWriteBps { get; init; }
    public int ProposedPercent { get; init; }
    public IReadOnlyList<GuestIoDiskDto> Disks { get; init; } = [];
}

/// <summary>Desired cap for a disk; any empty field removes that cap.</summary>
public sealed record GuestDiskIoLimit
{
    public string Disk { get; init; } = "";
    public IoLimitsDto Limits { get; init; } = new();
}

/// <summary>I/O caps of several disks of the same VM, written in one go (live).</summary>
public sealed record GuestIoLimitsRequest
{
    public IReadOnlyList<GuestDiskIoLimit> Disks { get; init; } = [];
}

/// <summary>VM that reads and writes the most on a node, over the last hour.</summary>
public sealed record IoLoadItemDto
{
    public int VmId { get; init; }
    public required string Name { get; init; }
    public bool IsContainer { get; init; }
    public long ReadBps { get; init; }
    public long WriteBps { get; init; }

    /// <summary>Share of the VM's I/O in that of all the running VMs of the node, in %.</summary>
    public int SharePercent { get; init; }
}

public sealed record NodeIoLoadDto
{
    public required string Node { get; init; }
    public IReadOnlyList<IoLoadItemDto> Items { get; init; } = [];
}
