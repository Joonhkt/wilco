using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Windows Defender real-time protection in a VM, read by the QEMU agent; unknown without the agent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DefenderState>))]
public enum DefenderState
{
    Unknown,
    Active,
    Disabled
}

/// <summary>Script output read: real-time protection, antimalware service, tamper protection.</summary>
public sealed record DefenderReading(DefenderState State, bool Service, bool TamperProtected);

/// <summary>"Windows Defender" window of a Windows VM's page.</summary>
public sealed record GuestDefenderDto
{
    public string DatacenterId { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public DefenderState State { get; init; }
    public bool TamperProtected { get; init; }

    /// <summary>Why the state is unknown (VM powered off, agent missing, SSH key); null when it is read.</summary>
    public string? Problem { get; init; }
}

/// <summary>Disable (false) or re-enable (true) real-time protection.</summary>
public sealed record GuestDefenderRequest
{
    public bool Enable { get; init; }
}
