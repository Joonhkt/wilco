using System.ComponentModel.DataAnnotations;
using Entities.Resources;

namespace Entities.Models;

/// <summary>Target CPU of a node (hardware ordered), entered in the Load report: wilco data, never written to Proxmox.</summary>
public sealed record LoadCpuTargetDto
{
    public string Node { get; init; } = "";
    public string Model { get; init; } = "";
    public int Cores { get; init; }
    public int Threads { get; init; }
}

/// <summary>Entry of a node's target CPU.</summary>
public sealed record LoadCpuTargetRequest
{
    [Required]
    [MaxLength(64)]
    [Display(ResourceType = typeof(Messages), Name = nameof(Messages.Field_LoadCpuTarget_Model))]
    public string Model { get; init; } = "";

    [Range(1, 2048)]
    [Display(ResourceType = typeof(Messages), Name = nameof(Messages.Field_LoadCpuTarget_Cores))]
    public int Cores { get; init; }

    [Range(1, 4096)]
    [Display(ResourceType = typeof(Messages), Name = nameof(Messages.Field_LoadCpuTarget_Threads))]
    public int Threads { get; init; }
}

/// <summary>CPU projection with the target threads: load and margin recomputed, N-1 included.</summary>
public sealed record LoadCpuProjectionDto
{
    /// <summary>Current threads of the cluster.</summary>
    public double Threads { get; init; }

    /// <summary>Threads after the change (node without a target: its current threads).</summary>
    public double TargetThreads { get; init; }

    /// <summary>Threads used at the p95 by all the hosts together.</summary>
    public double? UsedP95 { get; init; }

    /// <summary>Current load and projected load (threads used at the p95 / threads, in %).</summary>
    public double? Percent { get; init; }

    public double? TargetPercent { get; init; }

    /// <summary>Threads still free below the CPU threshold with the target CPUs (negative: short).</summary>
    public double? Margin { get; init; }

    /// <summary>Node removed for N-1 and projected load on the others.</summary>
    public string? N1Node { get; init; }

    public double? N1Percent { get; init; }
    public bool? N1Fits { get; init; }
}
