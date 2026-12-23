namespace Entities.Models;

/// <summary>
///     Nature of a service seen in a VM: decides its action (web: open; SSH, WinRM, SMB: copy the command; RDP: .rdp file; the rest: copy the
///     address).
/// </summary>
public enum GuestServiceKind
{
    Web,
    Ssh,
    Rdp,
    Database,
    Other,
    WinRm,
    Smb
}

/// <summary>Family of a service: section of the Services page (Reports › Services).</summary>
public enum GuestServiceFamily
{
    Web,
    Remote,
    Data,
    Files,
    Other
}

/// <summary>
///     A service of a VM: port, nature, family, plain name ("nginx", "PostgreSQL", "Remote Desktop"), protocol ("HTTPS"), listening program,
///     address to open (web), and what helps to read it (open to the whole network, to check, exposed, new, monitored).
/// </summary>
public sealed record GuestServiceDto
{
    public int Port { get; init; }
    public GuestServiceKind Kind { get; init; }
    public GuestServiceFamily Family { get; init; } = GuestServiceFamily.Other;
    public string Name { get; init; } = "";

    /// <summary>Protocol ("HTTP", "HTTPS", "RDP", "WinRM", "SMB"), null if it adds nothing.</summary>
    public string? Protocol { get; init; }

    /// <summary>Listening program ("postmaster", "docker-proxy"), null if unknown or part of the system.</summary>
    public string? Detail { get; init; }

    /// <summary>Address to open in a new tab (web service), otherwise null.</summary>
    public string? Url { get; init; }

    /// <summary>Listens on all interfaces (0.0.0.0, ::, *): reachable from the whole network.</summary>
    public bool AllInterfaces { get; init; }

    /// <summary>To check: database or cache open to the whole network.</summary>
    public bool Review { get; init; }

    /// <summary>Exposed on the Internet: the VM has a public address on which the service listens.</summary>
    public bool Exposed { get; init; }

    /// <summary>Appeared in the requested period (by default: the "Services: new or gone" delay); the VM was already read before.</summary>
    public bool New { get; init; }

    /// <summary>Seen for the first time (reading that found it), otherwise null (database unreadable).</summary>
    public DateTimeOffset? FirstSeen { get; init; }

    /// <summary>An Uptime Kuma probe targets the VM (name, address): monitored.</summary>
    public bool Monitored { get; init; }

    /// <summary>Seen for the last time (service gone), otherwise null.</summary>
    public DateTimeOffset? LastSeen { get; init; }

    /// <summary>Reading that first saw it missing (service gone), otherwise null (older line: <see cref="LastSeen" /> is used instead).</summary>
    public DateTimeOffset? GoneAt { get; init; }

    /// <summary>Title of the web page read in the VM ("Welcome to nginx!"), otherwise null.</summary>
    public string? Title { get; init; }

    /// <summary>Databases read in the database server (PostgreSQL, MySQL) or the container variable, otherwise empty.</summary>
    public IReadOnlyList<string> Databases { get; init; } = [];

    /// <summary>Docker container that holds the port, otherwise null.</summary>
    public string? Container { get; init; }

    /// <summary>Image of the container ("postgres:16"), otherwise null.</summary>
    public string? Image { get; init; }

    /// <summary>Port of a container that is not published: reachable only by the containers of its project.</summary>
    public bool Internal { get; init; }
}

/// <summary>Services of a VM: the address for web links, the time of the reading, the listening ports, or the reason for a failure.</summary>
public sealed record GuestServicesDto
{
    public int VmId { get; init; }

    /// <summary>Name of the VM (filled in when a datacenter is read, for the Services page).</summary>
    public string Name { get; init; } = "";

    /// <summary>Pool of the VM (filled in when a datacenter is read): the actions of a line of the Vulnerabilities report depend on it.</summary>
    public string? Pool { get; init; }

    public string Address { get; init; } = "";
    public DateTimeOffset ReadAt { get; init; }
    public IReadOnlyList<GuestServiceDto> Services { get; init; } = [];

    /// <summary>Services gone in the requested period (by default: the "Services: new or gone" delay), with <see cref="GuestServiceDto.LastSeen" />.</summary>
    public IReadOnlyList<GuestServiceDto> Gone { get; init; } = [];

    /// <summary>First reading of the VM kept in the database (a service seen at that reading is never "new"), otherwise null.</summary>
    public DateTimeOffset? FirstRead { get; init; }

    /// <summary>Node of the VM (filled in when a datacenter is read).</summary>
    public string Node { get; init; } = "";

    /// <summary>VM (QEMU agent) or container (pct exec): decides the "Agent" column of the Reading view.</summary>
    public GuestType Type { get; init; }

    /// <summary>Proxmox ostype (l26, win11, debian…) for the small system icon, null if unknown.</summary>
    public string? OsType { get; init; }

    /// <summary>Recognized system of the VM ("pfSense 2.7"), for the icon of the Reading view.</summary>
    public string? OsLabel { get; init; }

    /// <summary>System read by the agent ("AlmaLinux 9.8", "Windows Server 2025"), null if unknown.</summary>
    public string? Os { get; init; }

    /// <summary>Full system name, not shortened ("Debian GNU/Linux 13 (trixie)"), null if unknown.</summary>
    public string? OsFull { get; init; }

    /// <summary>Kernel ("6.12.48+deb13-amd64"; Windows: "10.0.20348"; container: the node's one), null if it is not read.</summary>
    public string? Kernel { get; init; }

    /// <summary>Services unreadable: the reason (agent missing, execution blocked, SSH key…), otherwise null.</summary>
    public string? Error { get; init; }

    /// <summary>The reason in each language ("fr", "en"), written once at read time; null: only <see cref="Error" />.</summary>
    public IReadOnlyDictionary<string, string>? ErrorTexts { get; init; }

    /// <summary>The reason in the language of the person looking, otherwise <see cref="Error" />.</summary>
    public string? LocalError() => Error is null ? null : ErrorTexts is { } texts && texts.TryGetValue(global::Entities.Services.HealthTexts.Current, out var text) ? text : Error;

    /// <summary>Docker Compose project of the VM ("guacamole"), otherwise null.</summary>
    public string? DockerProject { get; init; }

    /// <summary>All the Docker Compose projects of the VM, by name ("outils", "web").</summary>
    public IReadOnlyList<string> DockerProjects { get; init; } = [];

    /// <summary>Docker containers running in the VM.</summary>
    public int Containers { get; init; }

    /// <summary>All the listening TCP ports read in the VM, including those hidden from the list (dynamic, system); empty: not read.</summary>
    public IReadOnlyList<int> ListeningPorts { get; init; } = [];
}

/// <summary>Services of all the VMs of a datacenter (last reading done in the background).</summary>
public sealed record DatacenterServicesDto
{
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";
    public IReadOnlyList<GuestServicesDto> Guests { get; init; } = [];

    /// <summary>Reading enabled on this datacenter ("Services: datacenters read" setting).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Visible running VMs (coverage: those read out of this total).</summary>
    public int Running { get; init; }

    /// <summary>Visible stopped VMs and containers (never read): "Stopped" lines of the Reading view, without an extra call to Proxmox.</summary>
    public IReadOnlyList<StoppedGuestDto> Stopped { get; init; } = [];
}

/// <summary>Stopped (not read) VM or container of a datacenter.</summary>
public sealed record StoppedGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string? OsType { get; init; }

    /// <summary>Recognized system of the VM ("pfSense 2.7"), for the icon of the Reading view.</summary>
    public string? OsLabel { get; init; }
}

/// <summary>Services reading in progress (bar of the Services page): VMs read out of the total.</summary>
public sealed record ServicesProgressDto
{
    public bool Running { get; init; }
    public int Done { get; init; }
    public int Total { get; init; }
}

/// <summary>"Run the detection": the reading of all the VMs has started in the background; job number (empty if it could not be written).</summary>
public sealed record ServicesDetectStartDto
{
    public string JobId { get; init; } = "";
}

/// <summary>Enable / disable the QEMU agent of a VM.</summary>
public sealed record GuestAgentRequest
{
    public bool Enabled { get; init; }
}
