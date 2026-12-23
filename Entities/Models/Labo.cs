namespace Entities.Models;

/// <summary>Lab settings (a single set, by the infra admin).</summary>
public sealed record LaboSettingsDto
{
    public string? DatacenterId { get; init; }

    /// <summary>Proxmox pool of the lab VMs (created if missing).</summary>
    public string Pool { get; init; } = "labo";

    /// <summary>Storage of the full clones (linked clone: that of the template).</summary>
    public string? Storage { get; init; }

    /// <summary>Bridge of the clones' network cards (empty: that of the template).</summary>
    public string? Bridge { get; init; }

    public int? VlanTag { get; init; }
    public bool LinkedClone { get; init; } = true;

    /// <summary>Local time of the automatic evening shutdown.</summary>
    public int ShutdownHour { get; init; } = 20;

    /// <summary>Local time of the return to the clean state for the environments that requested it.</summary>
    public int NightlyResetHour { get; init; } = 2;

    /// <summary>Days before expiry when the reminder is shown.</summary>
    public int ReminderDays { get; init; } = 3;

    /// <summary>Days between expiry (VMs shut down) and deletion.</summary>
    public int GraceDays { get; init; } = 7;

    /// <summary>Administrator account created by cloudbase-init in the clones.</summary>
    public string AdminUser { get; init; } = "Administrateur";

    /// <summary>Safeguard: cluster RAM usage (online nodes) beyond which a creation is refused, in %.</summary>
    public int ClusterRamMaxPercent { get; init; } = 85;

    /// <summary>Safeguard: node RAM usage beyond which no lab VM is placed on it, in %.</summary>
    public int NodeRamMaxPercent { get; init; } = 90;

    /// <summary>Safeguard: total RAM reserved by all the lab environments, in GB (0: no cap).</summary>
    public int LaboRamMaxGb { get; init; }

    /// <summary>Lifetime of an environment at creation, in days (capped by the profile's quota).</summary>
    public int LifetimeDays { get; init; } = 30;

    /// <summary>Duration of an extension, in days, counted from the current expiry.</summary>
    public int ExtensionDays { get; init; } = 30;

    /// <summary>Self-service extensions per environment; beyond that, a request to the administrators.</summary>
    public int MaxExtensions { get; init; } = 2;

    /// <summary>Include the RAM in the clean state and the lab snapshots (VM on): the return picks up with Windows already started.</summary>
    public bool SnapshotWithRam { get; init; } = true;

    /// <summary>Expiry reminders also in the configured Teams channel (in addition to the email to the owner).</summary>
    public bool ReminderTeams { get; init; }

    /// <summary>One VLAN per environment (isolation of AD / Entra ID combos), taken from the range below.</summary>
    public bool VlanPerEnvironment { get; init; }

    /// <summary>First VLAN of the environments range (2 to 4094).</summary>
    public int? VlanRangeStart { get; init; }

    /// <summary>Last VLAN of the environments range (2 to 4094).</summary>
    public int? VlanRangeEnd { get; init; }

    /// <summary>
    ///     RDP in the browser: the owner opens their VMs in Guacamole (connection created by the application, password already
    ///     filled in). Requires the Guacamole connector (Integrations page) and a connection group.
    /// </summary>
    public bool GuacamoleEnabled { get; init; }

    /// <summary>Guacamole connection group of the lab (identifier), which receives the VM connections; chosen among those read from Guacamole.</summary>
    public string? GuacamoleGroup { get; init; }
}

/// <summary>Proxmox template selected for the lab.</summary>
public sealed record LaboTemplateDto
{
    public long Id { get; init; }
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string? Node { get; init; }
    public string? OsType { get; init; }
    public long MemoryMb { get; init; }
    public int Cores { get; init; }
    public bool CloudbaseInit { get; init; }

    /// <summary>cloud-init account of the template (ciuser), null if it has none: the SSH account of its VMs (otherwise the one from Settings).</summary>
    public string? CloudInitUser { get; init; }

    /// <summary>False if the template no longer exists on the lab datacenter.</summary>
    public bool Present { get; init; } = true;

    /// <summary>
    ///     cloud-init template (ISOs and images › Templates): selected by default, refreshed under the same number, cannot be removed
    ///     from the lab.
    /// </summary>
    public bool Model { get; init; }
}

public sealed record LaboTemplateRequest
{
    public int VmId { get; init; }
}

/// <summary>A VM of an environment model: a template and its role ("application server", "client workstation"…).</summary>
public sealed record LaboModelVm
{
    public int TemplateVmId { get; init; }
    public string Role { get; init; } = "";
}

/// <summary>Environment model: one or more VMs created together (combo).</summary>
public sealed record LaboModelDto
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<LaboModelVm> Vms { get; init; } = [];

    /// <summary>Profiles that can create it (empty: all those that have the lab).</summary>
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>RAM of the environment (sum of the templates).</summary>
    public long MemoryMb { get; init; }
}

public sealed record LaboModelRequest
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<LaboModelVm> Vms { get; init; } = [];
    public IReadOnlyList<string> Profiles { get; init; } = [];
}

/// <summary>Quota of a role (built-in or custom, identifier in <see cref="Profile" />).</summary>
public sealed record LaboQuotaDto
{
    public string Profile { get; init; } = "";

    /// <summary>Displayed name of the role (read-only, filled in by the API).</summary>
    public string? RoleName { get; init; }

    public int MaxEnvironments { get; init; } = 2;
    public long MaxMemoryMb { get; init; } = 16 * 1024;
    public int MaxDays { get; init; } = 30;

    /// <summary>
    ///     Lab role without a configured quota: values of the "Default quota of a role without a set quota" settings (filled in by the API).
    ///     Sent back as is when saving, it is not saved: the role always follows the default.
    /// </summary>
    public bool IsDefault { get; init; }
}

public enum LaboState
{
    Creating,
    Ready,
    Failed,

    /// <summary>Expiry date passed: VMs shut down, deletion after the grace period.</summary>
    Expired,

    Deleting
}

public sealed record LaboVmDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public string Status { get; init; } = "unknown";
    public string? Node { get; init; }

    /// <summary>Address of the running VM (QEMU agent), without APIPA, loopback or link-local IPv6; null if unknown.</summary>
    public string? Ip { get; init; }

    /// <summary>Person who deployed the VM (owner of the environment).</summary>
    public string DeployedBy { get; init; } = "";

    public double CpuUsage { get; init; }
    public long MemUsed { get; init; }
    public long MemTotal { get; init; }

    /// <summary>Highest CPU and RAM over the peak period (fractions 0..1), null if they are not read (yet).</summary>
    public double? CpuPeak { get; init; }

    public double? MemPeak { get; init; }
    public bool HasCredentials { get; init; }

    /// <summary>SSH account of a Linux VM (keys of the person and of the team); null for Windows (RDP).</summary>
    public string? SshUser { get; init; }
}

public sealed record LaboEnvironmentDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string OwnerId { get; init; } = "";
    public string OwnerName { get; init; } = "";

    /// <summary>Warning about the action just done (succeeded, but not entirely: VM note not written, datacenter not armed); null otherwise.</summary>
    public string? Warning { get; init; }

    /// <summary>Datacenter (site) where the VMs of the environment run: a VM is designated by (datacenter, number).</summary>
    public string DatacenterId { get; init; } = "";

    public string ModelName { get; init; } = "";
    public LaboState State { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public bool AutoShutdown { get; init; } = true;
    public bool NightlyReset { get; init; }

    /// <summary>"Not tonight" set: tonight's shutdown is skipped, it resumes tomorrow.</summary>
    public bool ShutdownSkipped { get; init; }

    /// <summary>"Not tonight" is offered: before the shutdown time, automatic shutdown ticked, no nightly clean state.</summary>
    public bool CanSkipShutdown { get; init; }

    /// <summary>Date of the current clean state (creation, or last "keep the current state").</summary>
    public DateTimeOffset? CleanAt { get; init; }

    public long MemoryMb { get; init; }
    public IReadOnlyList<LaboVmDto> Vms { get; init; } = [];
    public IReadOnlyList<SnapshotDto> PersonalSnapshots { get; init; } = [];
    public string? LastError { get; init; }

    /// <summary>Current job (creation, return to the clean state…), tracked in the banner.</summary>
    public string? JobId { get; init; }

    /// <summary>Number of the job just started (toast), null otherwise.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Automatic deletion: expiry + grace period.</summary>
    public DateTimeOffset DeleteAt { get; init; }

    /// <summary>Extensions already made (self-service and granted by the administrators).</summary>
    public int Extensions { get; init; }

    /// <summary>Self-service extensions still possible.</summary>
    public int ExtensionsLeft { get; init; }

    /// <summary>VLAN specific to the environment (network isolation), otherwise null.</summary>
    public int? VlanTag { get; init; }

    /// <summary>Pending extension request to the administrators, or last decision.</summary>
    public LaboExtensionRequestDto? LastRequest { get; init; }

    /// <summary>Application version chosen at creation, for its channel badge; null if none.</summary>
    public string? AppVersion { get; init; }

    /// <summary>Optional note (why, ticket), shown under the name; null if none.</summary>
    public string? Note { get; init; }

    /// <summary>Warning from the last operation that does not prevent using the environment (clean state taken without the RAM…).</summary>
    public string? Notice { get; init; }
}

/// <summary>Lab dashboard of a person: their environments, their quota, the models they can create.</summary>
public sealed record AccueilLaboDto
{
    public bool Configured { get; init; }
    public DatacenterRef? Datacenter { get; init; }
    public LaboSettingsDto Settings { get; init; } = new();
    public LaboQuotaDto Quota { get; init; } = new();

    /// <summary>
    ///     Cap (days since creation) of my self-service extensions; null: no cap (admin). The screens derive from it the date
    ///     that the API will really set (<see cref="Entities.Services.LaboLifetime.Promised" />).
    /// </summary>
    public int? ExtensionCapDays { get; init; }
    public int UsedEnvironments { get; init; }
    public long UsedMemoryMb { get; init; }
    public IReadOnlyList<LaboEnvironmentDto> Environments { get; init; } = [];

    /// <summary>Models offered: profile allowed, and all their templates visible to the person.</summary>
    public IReadOnlyList<LaboModelDto> Models { get; init; } = [];

    /// <summary>Templates visible to the person ("a VM from a template").</summary>
    public IReadOnlyList<LaboTemplateDto> Templates { get; init; } = [];

    /// <summary>Capacity of the cluster and of the lab, to check a creation before sending it (same calculation as the API).</summary>
    public LaboCapacityDto? Capacity { get; init; }

    /// <summary>Guacamole connector configured and enabled (Integrations page), read without calling Guacamole: condition for RDP in the browser.</summary>
    public bool GuacamoleConfigured { get; init; }

    /// <summary>Sizes S, M, L of a single VM (Settings).</summary>
    public IReadOnlyList<LaboSizeDto> Sizes { get; init; } = [];

    /// <summary>Account created in the Linux VMs (Settings, cloud-init).</summary>
    public string LinuxUser { get; init; } = "";

    /// <summary>My SSH keys, installed in my Linux VMs.</summary>
    public IReadOnlyList<LaboSshKeyDto> MyKeys { get; init; } = [];

    /// <summary>Team keys ticked by default (Settings), installed too: their names.</summary>
    public IReadOnlyList<string> TeamKeys { get; init; } = [];

    /// <summary>Latest application version of each channel (Stable, Beta…), chosen in one click at creation.</summary>
    public IReadOnlyList<AppChannelVersion> Versions { get; init; } = [];
}

public sealed record LaboCreateRequest
{
    /// <summary>Environment model; 0 with <see cref="TemplateVmId" /> for a single VM from a template.</summary>
    public long ModelId { get; init; }

    /// <summary>A VM from this template (visible to the person), instead of a model.</summary>
    public int? TemplateVmId { get; init; }

    public string Name { get; init; } = "";
    public int Days { get; init; } = 30;
    public bool AutoShutdown { get; init; } = true;
    public bool NightlyReset { get; init; }

    /// <summary>Size of a single VM (vCPU and RAM from Settings); that of the template by default, and always for a model.</summary>
    public LaboSize Size { get; init; }

    /// <summary>Application version of the environment ("1.3.0", the latest of a channel in one click); empty: none.</summary>
    public string? AppVersion { get; init; }

    /// <summary>My keys unticked for this environment (fingerprints): not installed in its VMs.</summary>
    public IReadOnlyList<string> ExcludedKeys { get; init; } = [];

    /// <summary>Optional note (why, ticket); filled in automatically by "Reproduce in the lab".</summary>
    public string? Note { get; init; }

    /// <summary>"Start over": failed environment of the person, deleted when this creation is started; its name can be reused.</summary>
    public string? ReplacesEnvironmentId { get; init; }
}

/// <summary>Note of an environment; empty: removed.</summary>
public sealed record LaboNoteRequest
{
    public string? Note { get; init; }
}

/// <summary>Size of a single lab VM: that of the template, or S, M, L (Settings).</summary>
public enum LaboSize
{
    Template,
    Small,
    Medium,
    Large
}

/// <summary>Size offered in "New environment": letter, vCPU and RAM.</summary>
public sealed record LaboSizeDto(LaboSize Size, string Label, int Cores, long MemoryMb);

/// <summary>Personal SSH key: installed, along with the team keys ticked by default, in the person's Linux lab VMs.</summary>
public sealed record LaboSshKeyDto
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public DateTimeOffset AddedAt { get; init; }

    /// <summary>OpenSSH line (public key): ticked by default in New VM and Clone.</summary>
    public string Line { get; init; } = "";

    /// <summary>Size of an RSA key ("RSA 4096"); null for another type.</summary>
    public int? Bits { get; init; }
}

/// <summary>Add a personal SSH key: the OpenSSH line (type, key, name).</summary>
public sealed record LaboSshKeyRequest
{
    public string Line { get; init; } = "";
}

public enum LaboPowerAction
{
    Start,
    Shutdown,
    Reboot,
    Stop
}

public sealed record LaboPowerRequest
{
    public LaboPowerAction Action { get; init; }
}

/// <summary>Extension chosen: one of the durations of <c>LaboLifetime.ExtensionChoices</c>; nothing = the configured duration.</summary>
public sealed record LaboExtendRequest
{
    public int? Days { get; init; }
}

public sealed record LaboSnapshotRequest
{
    public string Name { get; init; } = "";
}

public sealed record LaboOptionsRequest
{
    public bool AutoShutdown { get; init; } = true;
    public bool NightlyReset { get; init; }
}

/// <summary>What prevents opening a lab VM in Guacamole (RDP in the browser), in the order it is checked.</summary>
public enum LaboRdpBlock
{
    /// <summary>The VM belongs to someone else: only the owner opens it (not an admin either).</summary>
    NotOwner,

    /// <summary>"View as": read-only.</summary>
    ViewAs,

    /// <summary>Guacamole connector not configured, disabled or incomplete (Integrations page).</summary>
    NotConfigured,

    /// <summary>Option turned off in the lab settings, or connection group not chosen.</summary>
    Disabled,

    /// <summary>VM off (or absent from Proxmox).</summary>
    VmOff,

    /// <summary>VM on without a usable address (Windows starting, no DHCP).</summary>
    NoAddress
}

/// <summary>RDP session of a lab VM opened in Guacamole: the link, and the Guacamole account that has access to it. Never the password.</summary>
public sealed record LaboGuacamoleLinkDto
{
    /// <summary>"{base}/#/client/{encoded id}", to open in a new tab; the person logs in there with their Guacamole account.</summary>
    public required string Url { get; init; }

    /// <summary>Guacamole account of the person, which was granted read access to the connection.</summary>
    public required string Account { get; init; }

    /// <summary>Name of the connection in Guacamole.</summary>
    public string ConnectionName { get; init; } = "";
}

/// <summary>Credentials of a lab VM (its owner only, not the admins).</summary>
public sealed record LaboCredentialsDto
{
    public required string User { get; init; }
    public required string Password { get; init; }

    /// <summary>Never the password in a log.</summary>
    public override string ToString() => $"{nameof(LaboCredentialsDto)} {{ User = {User} }}";
}
