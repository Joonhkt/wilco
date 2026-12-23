using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Product contacted: Proxmox VE (datacenter) or Proxmox Backup Server.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EndpointKind>))]
public enum EndpointKind
{
    Pve,
    Pbs
}

/// <summary>Proxmox guest type: QEMU virtual machine or LXC container.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GuestType>))]
public enum GuestType
{
    Qemu,
    Lxc
}

/// <summary>
///     Protection level of a datacenter. Declarative, never inferred from the name:
///     a datacenter guessed wrong would be a datacenter poorly protected.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DatacenterProtection>))]
public enum DatacenterProtection
{
    /// <summary>Test / lab: armed by default, changes go through after confirmation.</summary>
    Test,

    /// <summary>Production: locked by default, it must be armed (for a limited time) before any change.</summary>
    Production
}

/// <summary>Lifecycle actions of a VM/CT (POST /status/{action} on the Proxmox side).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PowerAction>))]
public enum PowerAction
{
    Start,

    /// <summary>Clean shutdown (ACPI / agent), with a forced stop past the time limit.</summary>
    Shutdown,

    /// <summary>Immediate stop, equivalent to cutting the power.</summary>
    Stop,
    Reboot,

    /// <summary>Reinitialisation materielle (QEMU uniquement).</summary>
    Reset,
    Suspend,
    Resume
}

/// <summary>State of a Proxmox task (UPID).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TaskState>))]
public enum TaskState
{
    Running,
    Ok,

    /// <summary>Finished with warnings (exitstatus "WARNINGS: n").</summary>
    Warning,
    Error
}

/// <summary>vzdump backup mode.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BackupMode>))]
public enum BackupMode
{
    /// <summary>Live, without interruption (default).</summary>
    Snapshot,

    /// <summary>VM suspended during the copy.</summary>
    Suspend,

    /// <summary>VM stopped during the copy (maximum consistency).</summary>
    Stop
}

/// <summary>Compression vzdump.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BackupCompression>))]
public enum BackupCompression
{
    Zstd,
    Gzip,
    Lzo,
    None
}

/// <summary>State requested from HA for a resource (ha-manager set --state).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HaRequestedState>))]
public enum HaRequestedState
{
    Started,
    Stopped,
    Ignored,
    Disabled
}
