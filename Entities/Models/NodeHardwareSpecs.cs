namespace Entities.Models;

/// <summary>
///     Hardware of a host, to size an upgrade: processor, memory, disks. Read-only: Proxmox for the processor and
///     the disks, the IPMI (Redfish) for the type and speed of the RAM and to refine the kind of disks. Missing: null
///     (shown as "—").
/// </summary>
public sealed record NodeHardwareSpecs
{
    public NodeCpuSpecs? Cpu { get; init; }
    public NodeRamSpecs? Ram { get; init; }

    /// <summary>Physical disks by name (nvme0n1, sda…), null if Proxmox did not return them.</summary>
    public IReadOnlyList<NodeDiskSpecs>? Disks { get; init; }

    /// <summary>Consumption read through the IPMI (Redfish Power); null without a Redfish card or if the card does not give it.</summary>
    public NodePowerSpecs? Power { get; init; }

    /// <summary>A Redfish IPMI is saved but could not be read (unreachable): the hardware cache does not keep this result.</summary>
    public bool CardUnread { get; init; }
}

/// <summary>Power of a host read by the card: instantaneous watts, average and peak over the card's window, capacity of the power supplies.</summary>
public sealed record NodePowerSpecs
{
    public double? CurrentWatts { get; init; }
    public double? AverageWatts { get; init; }
    public double? PeakWatts { get; init; }

    /// <summary>Sum of the <c>PowerCapacityWatts</c> of the power supplies.</summary>
    public double? CapacityWatts { get; init; }

    /// <summary>Window (minutes) over which the card computes average and peak; null: the card does not say.</summary>
    public int? IntervalMinutes { get; init; }
}

/// <summary>Processor of a host: model, frequencies, sockets, cores, threads.</summary>
public sealed record NodeCpuSpecs
{
    public string? Model { get; init; }
    public int Sockets { get; init; }

    /// <summary>Physical cores of the node, all sockets together.</summary>
    public int Cores { get; init; }

    public int Threads { get; init; }

    /// <summary>Nominal frequency in MHz, read from the model name ("@ 2.10GHz"); null if the model does not carry one.</summary>
    public double? NominalMhz { get; init; }

    /// <summary>Current frequency read by Proxmox (cpuinfo.mhz), in MHz.</summary>
    public double? CurrentMhz { get; init; }
}

/// <summary>Memory of a host: total (Proxmox); type, speed and modules (IPMI only).</summary>
public sealed record NodeRamSpecs
{
    public long TotalBytes { get; init; }

    /// <summary>DDR4, DDR5…; null without a readable IPMI.</summary>
    public string? Type { get; init; }

    /// <summary>Operating speed of the modules, in MT/s.</summary>
    public int? SpeedMtPerSecond { get; init; }

    /// <summary>Modules present (state Enabled).</summary>
    public int? Modules { get; init; }

    /// <summary>Memory slots, one per line, in the order read (IPMI or dmidecode); null: not read.</summary>
    public IReadOnlyList<NodeRamSlot>? Slots { get; init; }

    /// <summary>Number of slots (populated or empty); null if <see cref="Slots" /> is not read.</summary>
    public int? SlotsTotal { get; init; }

    /// <summary>Where the slots come from: "ipmi" (Redfish card) or "ssh" (maintenance key, dmidecode); null: not read.</summary>
    public string? Source { get; init; }
}

/// <summary>A memory slot: name read from the card, present or empty, size, type (DDR4…) and speed (MT/s).</summary>
public sealed record NodeRamSlot
{
    public string Locator { get; init; } = "";
    public bool Populated { get; init; }
    public long? SizeBytes { get; init; }
    public string? Type { get; init; }
    public int? SpeedMtPerSecond { get; init; }
}

/// <summary>Physical disk: name, model, size and kind ("NVMe", "SATA", "SAS", "SATA ou SAS", "HDD").</summary>
public sealed record NodeDiskSpecs
{
    public string Name { get; init; } = "";
    public string? Model { get; init; }
    public long SizeBytes { get; init; }
    public string? Kind { get; init; }
}
