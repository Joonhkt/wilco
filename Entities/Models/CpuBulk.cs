using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>"Change the CPU" of several VMs: when to apply it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CpuBulkMode>))]
public enum CpuBulkMode
{
    /// <summary>Live if possible (active vCPUs by hot-plug, limit and weight), otherwise written and applied at the next restart.</summary>
    HotIfPossible,

    /// <summary>Running VMs restart right away (through HA for a VM under HA).</summary>
    RestartNow
}

/// <summary>What will happen to a VM (preview badge).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CpuBulkOutcome>))]
public enum CpuBulkOutcome
{
    Hot,
    AtRestart,
    AtStart,
    Restarted,
    ViaHa,
    Unchanged,
    Refused
}

/// <summary>CPU of a VM: type, sockets × cores, active vCPUs ("vcpus", null: all), limit (0: none) and weight (null: Proxmox's).</summary>
public sealed record CpuShape(string Type, int Sockets, int Cores, int? Vcpus = null, double Limit = 0, int? Units = null)
{
    /// <summary>vCPUs at startup: sockets × cores.</summary>
    public int Total => Sockets * Cores;
}

/// <summary>A VM offered by the tool (VM choice in the window).</summary>
public sealed record CpuBulkGuestDto(int VmId, string Name, string Node, string? Pool, IReadOnlyList<string> Tags, string? OsType, string Status, bool Ha,
    bool IsTemplate);

/// <summary>What the window needs: the QEMU VMs of the datacenter and the CPU types accepted by all its nodes.</summary>
public sealed record CpuBulkContextDto(IReadOnlyList<CpuBulkGuestDto> Guests, CpuChoiceDto Choice);

/// <summary>Request: chosen VMs, settings (null: do not change), way to apply.</summary>
public sealed record CpuBulkRequest
{
    public IReadOnlyList<int> VmIds { get; init; } = [];
    public string? CpuType { get; init; }
    public int? Sockets { get; init; }
    public int? Cores { get; init; }

    /// <summary>CPU limit in cores (0: no limit).</summary>
    public double? CpuLimit { get; init; }

    /// <summary>Poids CPU (100 : normal).</summary>
    public int? CpuUnits { get; init; }

    public CpuBulkMode Mode { get; init; } = CpuBulkMode.HotIfPossible;

    /// <summary>"Restart" from the result: only restarts the running VMs, without changing anything else.</summary>
    public bool RebootOnly { get; init; }

    /// <summary>At least one setting chosen.</summary>
    [JsonIgnore]
    public bool AnyChange => !string.IsNullOrEmpty(CpuType) || Sockets is not null || Cores is not null || CpuLimit is not null || CpuUnits is not null;
}

/// <summary>One line of the preview: the VM, its CPU before and after, what will happen and why.</summary>
public sealed record CpuBulkItemDto(int VmId, string Name, string Node, string Status, bool Ha, CpuShape Current, CpuShape After, CpuBulkOutcome Outcome,
    string Reason);

/// <summary>Preview VM by VM (nothing is written).</summary>
public sealed record CpuBulkPreviewDto(IReadOnlyList<CpuBulkItemDto> Items);
