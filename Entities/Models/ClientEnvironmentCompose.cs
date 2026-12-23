using System.Text.Json.Serialization;

namespace Entities.Models;

// "Compose an environment", Machines, Applications and Monitoring steps: values only, passed to the OpenTofu module (machines), to a
// generic Ansible playbook (application packages) and to the Gatus probes; never generated code.

/// <summary>Role of a client machine: it gives its name (<c>cl38-fw-01</c>) and its VLANs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientMachineRole>))]
public enum ClientMachineRole
{
    Firewall,
    Application,
    Database,
    Web
}

/// <summary>VM (cloned from a template) or LXC container (Linux only).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientMachineKind>))]
public enum ClientMachineKind
{
    Vm,
    Lxc
}

/// <summary>Size S, M or L: cores, RAM and disk set in Settings › Clients.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientMachineSize>))]
public enum ClientMachineSize
{
    S,
    M,
    L
}

/// <summary>System of the machine (ready template): Debian, or Windows Server 2022 and later.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientMachineSystem>))]
public enum ClientMachineSystem
{
    Debian12,
    Debian13,
    WindowsServer2022,
    WindowsServer2025
}

/// <summary>A wanted machine: role, VM or LXC, system, size; the name, VLANs and address are computed.</summary>
public sealed record ClientMachineRequest
{
    public ClientMachineRole Role { get; init; }
    public ClientMachineKind Kind { get; init; }
    public ClientMachineSystem System { get; init; } = ClientMachineSystem.Debian13;
    public ClientMachineSize Size { get; init; } = ClientMachineSize.M;
}

/// <summary>A size and what it gives.</summary>
public sealed record ClientMachineSizeDto(ClientMachineSize Size, int Cores, int MemoryGb, int DiskGb);

/// <summary>A machine of the plan: name, settings, resources of its size, VLANs and main address.</summary>
public sealed record ClientMachinePlanDto
{
    public string Name { get; init; } = "";
    public ClientMachineRole Role { get; init; }
    public ClientMachineKind Kind { get; init; }
    public ClientMachineSystem System { get; init; }
    public ClientMachineSize Size { get; init; }
    public int Cores { get; init; }
    public int MemoryGb { get; init; }
    public int DiskGb { get; init; }
    public IReadOnlyList<int> Vlans { get; init; } = [];

    /// <summary>Address in its first VLAN (without the mask), the one Ansible and the probes reach.</summary>
    public string Address { get; init; } = "";
}

/// <summary>An application package ticked on a machine, with the answers to its questions (text and number; secrets are generated).</summary>
public sealed record ClientAppChoice
{
    public string Machine { get; init; } = "";
    public long PackageId { get; init; }
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
}

/// <summary>An installation of the plan: machine, package, version, command line of the package (secrets masked).</summary>
public sealed record ClientAppPlanDto(string Machine, long PackageId, string Package, string Version, string Command);

/// <summary>Monitoring, already answered: ping of the machines, package ports, website and certificate, who to notify.</summary>
public sealed record ClientMonitoringRequest
{
    public bool Ping { get; init; } = true;
    public bool Ports { get; init; } = true;

    /// <summary>Address of the client's website (https://…); empty: no website probe.</summary>
    public string? SiteUrl { get; init; }

    public bool Certificate { get; init; } = true;
    public bool Teams { get; init; } = true;

    /// <summary>Address that receives the alert email; empty: no email.</summary>
    public string? MailTo { get; init; }

    /// <summary>Resources: threshold in % above which the machine raises an alert; 0: not monitored.</summary>
    public int CpuPercent { get; init; }

    public int RamPercent { get; init; }
    public int DiskPercent { get; init; }
}

/// <summary>Backups: one scheduled backup of the client's pool, every night at the given time, kept for a number of days.</summary>
public sealed record ClientBackupRequest
{
    /// <summary>Time "02:00"; empty: the one from the setting.</summary>
    public string? Time { get; init; }

    /// <summary>Days kept (1 to 365); 0: the one from the setting.</summary>
    public int KeepDays { get; init; }
}

/// <summary>Backup of the plan: storage (set in Settings › Clients), time, days kept, pool covered.</summary>
public sealed record ClientBackupPlanDto(string Storage, string Time, int KeepDays, string Pool);

/// <summary>Settings that "Compose" offers by default at the Monitoring step (Settings › Clients).</summary>
public sealed record ClientMonitoringDefaultsDto(int CpuPercent, int RamPercent, int DiskPercent, string BackupStorage, string BackupTime, int BackupKeepDays);

/// <summary>A Gatus probe of the plan.</summary>
public sealed record ClientProbePlanDto(string Name, ProbeType Type, string Target);

/// <summary>Type of a package question: text, number, or secret (generated by wilco, kept encrypted, never shown).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AppPackageParameterType>))]
public enum AppPackageParameterType
{
    Text,
    Number,
    Secret
}

/// <summary>A question of a package manifest.</summary>
public sealed record AppPackageParameter
{
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public AppPackageParameterType Type { get; init; }
    public string? Default { get; init; }
}

/// <summary>
///     Manifest of an application package (<c>manifest.yaml</c> at the root of the archive): name, version, target systems, install (and
///     update) command line, questions, monitored port. wilco reads it as data: it runs nothing else.
/// </summary>
public sealed record AppPackageManifest
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public IReadOnlyList<ClientMachineSystem> Systems { get; init; } = [];
    public string Install { get; init; } = "";
    public string? Update { get; init; }
    public IReadOnlyList<AppPackageParameter> Parameters { get; init; } = [];

    /// <summary>Main port of the application (TCP probe); null: none.</summary>
    public int? Port { get; init; }
}

/// <summary>A registered package: address, expected checksum, manifest read, withdrawn or not (checksum changed).</summary>
public sealed record AppPackageDto
{
    public long Id { get; init; }
    public string Url { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public required AppPackageManifest Manifest { get; init; }

    /// <summary>The checksum changed since the first verification: no longer offered until a new verification matches.</summary>
    public bool Withdrawn { get; init; }

    public DateTimeOffset CheckedAt { get; init; }
    public string AddedBy { get; init; } = "";
}

/// <summary>Add a package: download address and expected SHA-256 checksum.</summary>
public sealed record AppPackageRequest
{
    public string Url { get; init; } = "";
    public string Sha256 { get; init; } = "";
}
