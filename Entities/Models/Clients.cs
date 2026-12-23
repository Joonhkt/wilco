using System.Text.Json.Serialization;
using Entities.Constants;
using Entities.Localization;

namespace Entities.Models;

// Clients area: client registry (one entry per client, attached to its Proxmox pool), dashboard, client page, history.

/// <summary>Registry entry: a client, its Proxmox pool and its links to the connectors.</summary>
public sealed record ClientDto
{
    /// <summary>Client code (lowercase): stable identifier, the one of the "A client" scope of the rights.</summary>
    public required string Code { get; init; }

    /// <summary>Raison sociale.</summary>
    public required string Name { get; init; }

    public required string DatacenterId { get; init; }

    /// <summary>Datacenter name (null if it has been deleted since).</summary>
    public string? DatacenterName { get; init; }

    /// <summary>Proxmox pool of the client (most often equal to the code).</summary>
    public required string Pool { get; init; }

    public int? SemaphoreProjectId { get; init; }
    public int? SemaphoreEnvironmentId { get; init; }

    /// <summary>Name of the Semaphore environment when it was attached (display).</summary>
    public string? SemaphoreEnvironmentName { get; init; }

    /// <summary>Guacamole group (name or identifier); empty: group named after the company name, or connections "&lt;code&gt;-…".</summary>
    public string? GuacamoleGroup { get; init; }

    /// <summary>Uptime Kuma filter (group name or probe prefix); empty: group named after the company name, or probes "&lt;code&gt; …".</summary>
    public string? UptimeFilter { get; init; }

    /// <summary>Client number of the client (addressing plan: the VLANs of its zones) when wilco deployed its network; null otherwise.</summary>
    public int? Cc { get; init; }

    /// <summary>Terrakube workspace that keeps the client's OpenTofu state; null otherwise.</summary>
    public string? Workspace { get; init; }

    public string? AppVersion { get; init; }

    /// <summary>
    ///     Application version read by the checks on the environment (registry, when the entry does not give one); never saved in the entry.
    /// </summary>
    public string? InstalledVersion { get; init; }

    public string? Contact { get; init; }

    /// <summary>Maintenance window ("mar,jeu 20:00-23:00"), shown before any operation; empty: the one of the Semaphore environment.</summary>
    public string? MaintenanceWindow { get; init; }

    public string? Notes { get; init; }
    public bool Active { get; init; } = true;
    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>Environment destroyed (Destroy the environment succeeded): entry kept for the history, inactive, without operations.</summary>
    public DateTimeOffset? DestroyedAt { get; init; }

    public string? DestroyedBy { get; init; }

    public bool IsDestroyed => DestroyedAt is not null;

    /// <summary>Version of the entry (changes at each save): sent back by the form so as not to overwrite a change made in the meantime.</summary>
    public uint Version { get; init; }

    /// <summary>
    ///     Where its deployment by the wizard stands (computed at read time, from the deployment tasks launched): in progress, failed (to retry
    ///     or abandon), or nothing to recover.
    /// </summary>
    public ClientDeployState DeployState { get; init; }

    /// <summary>
    ///     Response to a save only: Semaphore environment of the client updated (company name, version) or created from the registry; null when
    ///     there was nothing to write in Semaphore.
    /// </summary>
    public ClientSemaphoreSyncDto? SemaphoreSync { get; init; }
}

/// <summary>Creation (the code is then required) or change of an entry (the code never changes).</summary>
public sealed record ClientUpsertRequest
{
    /// <summary>
    ///     Change: <see cref="ClientDto.Version" /> of the entry read by the form; if it has changed since, the change is refused (409) instead
    ///     of overwriting someone else's. Missing: saved without this check.
    /// </summary>
    public uint? Version { get; init; }

    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string DatacenterId { get; init; } = "";
    public string Pool { get; init; } = "";
    public int? SemaphoreProjectId { get; init; }
    public int? SemaphoreEnvironmentId { get; init; }
    public string? GuacamoleGroup { get; init; }
    public string? UptimeFilter { get; init; }
    public string? AppVersion { get; init; }
    public string? Contact { get; init; }
    public string? MaintenanceWindow { get; init; }
    public string? Notes { get; init; }
    public bool Active { get; init; } = true;
}

/// <summary>Deactivation or reactivation of a client, without touching the rest of its entry.</summary>
public sealed record ClientActiveRequest
{
    public bool Active { get; init; }
}

/// <summary>Semaphore environment offered in the registry entry: identifier and name, without its variables.</summary>
public sealed record ClientSemaphoreEnvironmentDto(int Id, string Name);

/// <summary>Outcome of a line of the import preview (a pool, or a Semaphore environment).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientImportStatus>))]
public enum ClientImportStatus
{
    /// <summary>New client: it will be created.</summary>
    New,

    /// <summary>Already in the registry (same code, same pool of the same datacenter, or same Semaphore environment).</summary>
    Known,

    /// <summary>Pool without VMs: ignored.</summary>
    Empty,

    /// <summary>Lab pool: excluded.</summary>
    Excluded,

    /// <summary>Unusable code or pool (format, reserved word, duplicate): to create by hand.</summary>
    Invalid,

    /// <summary>Semaphore environment whose pool is not on the datacenter: the entry is created anyway, to be completed.</summary>
    PoolMissing
}

/// <summary>Why an import preview offers nothing.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientImportHint>))]
public enum ClientImportHint
{
    None,

    /// <summary>No client datacenter ("Client datacenters" setting).</summary>
    NoClientDatacenter,

    /// <summary>No pool read on the datacenter (Pool.Audit right of the token?).</summary>
    NoPools,

    /// <summary>There are pools, but none has a VM.</summary>
    NoVms,

    /// <summary>No client environment in the Semaphore project.</summary>
    NoEnvironments
}

/// <summary>One line of the import preview: a pool of the datacenter, or a Semaphore environment.</summary>
public sealed record ClientImportItemDto
{
    public required string Pool { get; init; }

    /// <summary>Proposed code: the pool in lowercase, or the <c>client_code</c> variable of the environment.</summary>
    public string Code { get; init; } = "";

    /// <summary>Proposed company name: the pool comment (or <c>client_name</c>), otherwise the code.</summary>
    public string Name { get; init; } = "";

    public int VmCount { get; init; }
    public ClientImportStatus Status { get; init; }

    /// <summary>Outcome in plain words, shown in the line ("new", "invalid code", "pool missing from the datacenter"…).</summary>
    public string Reason { get; init; } = "";

    /// <summary>Datacenter of the entry to create.</summary>
    public string DatacenterId { get; init; } = "";

    public string? DatacenterName { get; init; }

    /// <summary>Matched Semaphore environment (same name or same <c>client_code</c>), or the one of the line (import from Semaphore).</summary>
    public int? SemaphoreEnvironmentId { get; init; }

    public string? SemaphoreEnvironmentName { get; init; }

    /// <summary>Application version read in the Semaphore environment ("app_version"), if it is there.</summary>
    public string? AppVersion { get; init; }

    /// <summary>The line can be imported: new client, or missing pool (entry created, to be completed).</summary>
    [JsonIgnore]
    public bool Importable => Status is ClientImportStatus.New or ClientImportStatus.PoolMissing;
}

/// <summary>Preview of the import of a datacenter's pools, or of the Semaphore environments.</summary>
public sealed record ClientImportPreviewDto
{
    /// <summary>Datacenter whose pools are read; null for the import from Semaphore (each line has its own datacenter).</summary>
    public DatacenterRef? Datacenter { get; init; }

    public IReadOnlyList<ClientImportItemDto> Items { get; init; } = [];

    /// <summary>Why the preview offers nothing, if applicable.</summary>
    public ClientImportHint Hint { get; init; }

    /// <summary>Semaphore configured: matching with its environments was attempted.</summary>
    public bool SemaphoreConfigured { get; init; }

    /// <summary>Semaphore project read (default project from the Integrations).</summary>
    public int? SemaphoreProjectId { get; init; }

    /// <summary>Semaphore configured but unreadable: Proxmox import only, with this message.</summary>
    public string? SemaphoreError { get; init; }
}

/// <summary>Import: the pools chosen among the new ones of the preview (empty: all the new ones).</summary>
public sealed record ClientImportRequest
{
    public string DatacenterId { get; init; } = "";
    public IReadOnlyList<string> Pools { get; init; } = [];
}

/// <summary>Import from Semaphore: the environments chosen among the importable lines of the preview (empty: all).</summary>
public sealed record ClientSemaphoreImportRequest
{
    public IReadOnlyList<int> EnvironmentIds { get; init; } = [];
}

/// <summary>Line requested but not imported: pool or environment, and why.</summary>
public sealed record ClientImportSkippedDto(string Name, string Reason);

/// <summary>Result of an import.</summary>
public sealed record ClientImportResultDto
{
    public IReadOnlyList<ClientDto> Created { get; init; } = [];

    /// <summary>Lines requested but not created, with their reason (already known, empty, excluded, invalid or gone).</summary>
    public IReadOnlyList<ClientImportSkippedDto> Skipped { get; init; } = [];

    public string? SemaphoreError { get; init; }
}

/// <summary>Semaphore environment offered in the registry entry.</summary>
public sealed record ClientSemaphoreChoicesDto
{
    public bool Configured { get; init; }
    public int? ProjectId { get; init; }
    /// <summary>Identifier and name only: the variables of the environments (deployment data) do not leave this place.</summary>
    public IReadOnlyList<ClientSemaphoreEnvironmentDto> Environments { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>Client of the registry offered for a "A client" scope (Rights page).</summary>
/// <remarks>
///     <c>Contact</c>, <c>DatacenterId</c> and <c>Pool</c> (palette list only): a contact finds its client, a VM of the pool tells its
///     client.
/// </remarks>
public sealed record ClientChoiceDto(string Code, string Name, string? DatacenterName, bool Active, string? Contact = null, string? DatacenterId = null,
    string? Pool = null, string? Keywords = null);

/// <summary>Nature of a client's alert.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientAlertKind>))]
public enum ClientAlertKind
{
    /// <summary>VM stopped although it should be running.</summary>
    VmStopped,

    /// <summary>Running VM without any backup.</summary>
    BackupMissing,

    /// <summary>Last backup older than the Health threshold.</summary>
    BackupOld,

    /// <summary>Sonde Uptime Kuma en panne.</summary>
    MonitorDown,

    /// <summary>Client pool missing from its datacenter (deleted, renamed): its VMs are unknown.</summary>
    PoolMissing,

    /// <summary>Nearly full volume of a VM (thresholds of the checks: orange from 85 %, red from 95 %), read by the background checks.</summary>
    DiskFull,

    /// <summary>System of a VM at end of support: no more fixes; read from the inventory (endoflife.date), never recomputed.</summary>
    OsEnded
}

/// <summary>Alert of a client: what is wrong, and on what.</summary>
public sealed record ClientAlertDto
{
    public ClientAlertKind Kind { get; init; }

    /// <summary>VM concerned (null for a probe).</summary>
    public int? VmId { get; init; }

    /// <summary>Name of the VM or the probe.</summary>
    public string Subject { get; init; } = "";

    /// <summary>Readable text ("backup older than 7 days (9 d)").</summary>
    public string Message { get; init; } = "";

    /// <summary>Old backup: age of the last backup, in whole days ("Backup 9 d" badge of the home page); null otherwise.</summary>
    public int? AgeDays { get; init; }

    /// <summary>Probe down: family of its service ("Web"), like the banner of the page; null otherwise.</summary>
    public string? Family { get; init; }

    /// <summary>Stopped VM (client page): end of the last stop read in its Proxmox tasks; null if not known.</summary>
    public DateTimeOffset? StoppedAt { get; init; }

    /// <summary>Nearly full volume: usage in % (96); null otherwise.</summary>
    public int? Percent { get; init; }

    /// <summary>Nearly full volume: at the red threshold (otherwise orange).</summary>
    public bool Critical { get; init; }

    /// <summary>Stopped VM: who stopped it (wilco account, otherwise Proxmox account); null if not known.</summary>
    public string? StoppedBy { get; init; }
}

/// <summary>Last backup of a VM, across all backup storages.</summary>
public sealed record ClientBackupDto
{
    public DateTimeOffset At { get; init; }
    public string Storage { get; init; } = "";
    public long? SizeBytes { get; init; }
}

/// <summary>A VM of a client's pool.</summary>
public sealed record ClientVmDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string Node { get; init; } = "";
    public string Status { get; init; } = "unknown";
    public bool IsRunning => Status == GuestStatuses.Running;
    public string? Lock { get; init; }
    public double CpuUsage { get; init; }
    public int CpuCores { get; init; }
    public long MemUsed { get; init; }
    public long MemTotal { get; init; }
    public long UptimeSeconds { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>System read ("Debian 12"), null if not known.</summary>
    public string? OsLabel { get; init; }

    /// <summary>End of support of the system (over or near), as in the inventory; null: supported or unknown.</summary>
    public OsSupportDto? OsSupport { get; init; }

    /// <summary>Role read from the tags: "Application", "MariaDB", "Web", or null.</summary>
    public string? Role { get; init; }

    /// <summary>Environment assigned in wilco (Production, Test, Staging), null: to sort.</summary>
    public ServerEnvironment? Environment { get; init; }

    /// <summary>Role saved in wilco, otherwise the one read from the tags (<see cref="Services.ClientPartnerRules.DefaultRole" />).</summary>
    public ServerRole? ServerRole { get; init; }

    /// <summary>Saved role only (the "Sort" window keeps it as is).</summary>
    public ServerRole? StoredRole { get; init; }

    /// <summary>Addresses seen by the QEMU agent (client page only; empty otherwise).</summary>
    public IReadOnlyList<string> IpAddresses { get; init; } = [];

    public ClientBackupDto? LastBackup { get; init; }

    /// <summary>A recent backup is expected (same rule as Health: running, without the "nobackup" tag).</summary>
    public bool BackupExpected { get; init; }

    /// <summary>Actions offered on the client page (start, restart, stop cleanly) that are possible in the current state.</summary>
    public IReadOnlyList<PowerAction> AllowedActions { get; init; } = [];

    /// <summary>The caller can operate this VM ("Operate the clients" on the client or on the VM).</summary>
    public bool CanOperate { get; init; }

    /// <summary>Maximum CPU over 24 hours (fraction, rrddata "day"), null if it was not read (client page only).</summary>
    public double? CpuPeak24h { get; init; }

    /// <summary>Maximum RAM over 24 hours (fraction of the configured RAM), null if it was not read (client page only).</summary>
    public double? MemPeak24h { get; init; }

    /// <summary>Configured size of the data disks (client page only; 0 if unknown).</summary>
    public long StorageBytes { get; init; }

    /// <summary>"VM access" on this VM (the whole client, or this VM only): its console can be opened from here (Support).</summary>
    public bool CanConsole { get; init; }

    /// <summary>Guacamole link of the VM (client page, "VM access" on the VM and Guacamole configured), null otherwise.</summary>
    public string? GuacamoleUrl { get; init; }
}

/// <summary>"Console" on the card of a client's VM (Support).</summary>
public enum ClientConsoleState
{
    /// <summary>No button: "VM access" is missing on this VM.</summary>
    Hidden,

    /// <summary>Button greyed out: the VM is stopped, nothing to see.</summary>
    Stopped,

    /// <summary>Bouton actif.</summary>
    Ready
}

/// <summary>State of a probe (summary of a client): the worst of them.</summary>
public sealed record ClientUptimeDto
{
    public UptimeStatus Status { get; init; } = UptimeStatus.Unknown;
    public int Up { get; init; }
    public int Total { get; init; }
}

/// <summary>Dashboard line: a visible client and its state.</summary>
public sealed record ClientSummaryDto
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required string DatacenterId { get; init; }
    public string? DatacenterName { get; init; }
    public string Pool { get; init; } = "";
    public string? AppVersion { get; init; }
    public int VmRunning { get; init; }
    public int VmTotal { get; init; }
    public IReadOnlyList<ClientAlertDto> Alerts { get; init; } = [];

    /// <summary>Last successful Semaphore update task for this client, if Semaphore is configured.</summary>
    public DateTimeOffset? LastUpdate { get; init; }

    /// <summary>Name of the template of this update.</summary>
    public string? LastUpdateTemplate { get; init; }

    /// <summary>Uptime Kuma probes of the client (null if Uptime Kuma is not configured or unreadable).</summary>
    public ClientUptimeDto? Uptime { get; init; }

    /// <summary>Datacenter unreadable: VMs and backups unknown (the message says so).</summary>
    public string? Error { get; init; }

    /// <summary>Seen through one or a few VMs only ("A VM" scope): the counts cover only those.</summary>
    public bool Partial { get; init; }

    /// <summary>Checks read in the background (VPN, certificate…, beta); null: not read yet, or partial view.</summary>
    public ClientCheckSummaryDto? Checks { get; init; }
}

/// <summary>Clients dashboard: the clients visible to the caller, and the summary.</summary>
public sealed record AccueilClientsDto
{
    public IReadOnlyList<ClientSummaryDto> Clients { get; init; } = [];
    public int VmRunning { get; init; }
    public int VmTotal { get; init; }
    public int Alerts { get; init; }

    /// <summary>The registry is empty (an admin imports it from a datacenter's pools).</summary>
    public bool RegistryEmpty { get; init; }

    public bool SemaphoreConfigured { get; init; }
    public bool UptimeConfigured { get; init; }

    /// <summary>Source of the probes actually read (Gatus or Uptime Kuma), for the tooltips; none if none is configured.</summary>
    public Entities.Services.ProbeSource ProbeSourceUsed { get; init; }

    /// <summary>Clients whose VPN is down (tunnel missing or remote IP silent), from the checks read in the background.</summary>
    public int VpnDown { get; init; }

    /// <summary>Clients whose certificate expires below the orange threshold (or has already expired).</summary>
    public int CertificatesExpiring { get; init; }

    /// <summary>Orange threshold of the certificate (Settings), to count a client in "Alerts" as in the tile.</summary>
    public int CertificateWarningDays { get; init; }

    /// <summary>Readings that failed (connector unreachable, datacenter unreadable), to report without blocking the page.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>State of a connector for a block of the client page.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientConnectorState>))]
public enum ClientConnectorState
{
    Ok,

    /// <summary>Integration not configured (or disabled): discreet block, never an error.</summary>
    NotConfigured,

    /// <summary>Service unreachable, refusal, timeout: the message says so.</summary>
    Unavailable
}

/// <summary>Guacamole connections of a client.</summary>
public sealed record ClientGuacamoleDto
{
    public ClientConnectorState State { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<GuacamoleConnectionLinkDto> Connections { get; init; } = [];
}

/// <summary>Uptime Kuma probes of a client.</summary>
public sealed record ClientMonitorsDto
{
    public ClientConnectorState State { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<UptimeMonitorDto> Monitors { get; init; } = [];
}

/// <summary>Client page: header, VMs of the pool, alerts, what the caller can do.</summary>
public sealed record ClientDetailDto
{
    public required ClientDto Client { get; init; }
    public required DatacenterRef Datacenter { get; init; }
    public IReadOnlyList<ClientVmDto> Vms { get; init; } = [];

    /// <summary>Partner of the client (at most one), null without a partner.</summary>
    public ClientPartnerRef? Partner { get; init; }
    public IReadOnlyList<ClientAlertDto> Alerts { get; init; } = [];
    public DateTimeOffset? LastUpdate { get; init; }
    public string? LastUpdateTemplate { get; init; }

    /// <summary>Datacenter unreadable: VMs unknown, the message says so.</summary>
    public string? Error { get; init; }

    /// <summary>
    ///     Datacenter backups read: false if reading them failed (the last backup of each VM is then unknown, neither "none" nor "up to date").
    /// </summary>
    public bool BackupsKnown { get; init; } = true;

    /// <summary>"Maximum age of the last backup" threshold of Health (days): end mark of the gauges of the Backups block.</summary>
    public int BackupMaxAgeDays { get; init; } = 7;

    /// <summary>Seen through one or a few VMs only ("A VM" scope).</summary>
    public bool Partial { get; init; }

    /// <summary>"VM access" on this client.</summary>
    public bool CanAccess { get; init; }

    /// <summary>"Operate the clients" on this client (or on at least one of its VMs).</summary>
    public bool CanOperate { get; init; }

    /// <summary>"Client registry": link to edit the entry.</summary>
    public bool CanEdit { get; init; }

    /// <summary>
    ///     An operation function ("Operate the clients", "Update the clients") covers the whole client: Operations tab (catalog). Never for a partial
    ///     view or a destroyed client.
    /// </summary>
    public bool CanRunOperations { get; init; }

    /// <summary>"Destroy a client" on this client (destruction zone of the Operations tab).</summary>
    public bool CanDestroy { get; init; }

    /// <summary>Last deployment attempt, when the deployment is in progress or failed (<see cref="ClientDto.DeployState" />).</summary>
    public ClientRunDto? DeployRun { get; init; }

    /// <summary>
    ///     Deployment in progress or failed, and "Deploy a client" on the client's datacenter: the page shows the recovery (tracking of the
    ///     deployment in progress; retry or abandon a failed deployment).
    /// </summary>
    public bool CanRecoverDeploy { get; init; }

    /// <summary>
    ///     Level 2 ("Update the clients" on the whole client): "Restart all", "Stop everything" / "Start all", "Update the
    ///     application". Without it, these buttons are not shown.
    /// </summary>
    public bool CanLevel2 { get; init; }

    /// <summary>Operation in progress on the client (null: none): its actions are refused until it ends.</summary>
    public ClientLockDto? Lock { get; init; }

    /// <summary>Launched Semaphore tasks that nothing follows any more (connector cut): grey banner, they no longer lock the client.</summary>
    public IReadOnlyList<ClientRunDto> Unfollowed { get; init; } = [];

    /// <summary>"Vulnerabilities" square of the Summary: VMs of the client at critical risk, attacked, at end of support; null: view not applicable.</summary>
    public ClientFaillesDto? Failles { get; init; }

    /// <summary>Totals allocated to its VMs: vCPU, memory, storage.</summary>
    public ClientTotalsDto Totals { get; init; } = new(0, 0, 0, 0);

    public ClientLinksDto Links { get; init; } = new();

    /// <summary>"Update" operation of the catalog (level 2, whole client), null otherwise.</summary>
    public ClientOperationDto? UpdateOperation { get; init; }

    /// <summary>Restart templates found in Semaphore (otherwise the button is hidden).</summary>
    public bool CanRelaunchApp { get; init; }

    public bool CanRelaunchVpn { get; init; }

    /// <summary>.rdp file offered ("VM access" on the client).</summary>
    public bool CanRdp { get; init; }
}

/// <summary>Source of a line of a client's history.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientHistorySource>))]
public enum ClientHistorySource
{
    /// <summary>wilco audit log (registry entry, operations from the client page, operations on its VMs).</summary>
    Audit,

    /// <summary>Proxmox task of a VM of the client.</summary>
    Proxmox,

    /// <summary>Semaphore task of the client's environment.</summary>
    Semaphore
}

/// <summary>One line of a client's history.</summary>
public sealed record ClientHistoryEntryDto
{
    public DateTimeOffset At { get; init; }
    public ClientHistorySource Source { get; init; }

    /// <summary>What ("Restart", "Update the application", "qmreboot").</summary>
    public string Title
    {
        get => (Source == ClientHistorySource.Semaphore ? ResourceTexts.NameInViewerLanguage(field) : ResourceTexts.InViewerLanguage(field)) ?? "";
        init;
    } = "";

    /// <summary>On what, and the detail.</summary>
    public string? Detail { get => ResourceTexts.InViewerLanguage(field); init; }

    public string? User { get; init; }

    /// <summary>True: succeeded; false: failed; null: in progress or unknown.</summary>
    public bool? Success { get; init; }

    /// <summary>Succeeded, but with a point to watch (ping partly lost): orange "To watch" badge.</summary>
    public bool Warning { get; init; }

    /// <summary>Readable status ("OK", Proxmox error message, Semaphore status).</summary>
    public string? Status { get => ResourceTexts.InViewerLanguage(field); init; }

    public int? VmId { get; init; }

    /// <summary>Proxmox task (log readable from the page).</summary>
    public string? Upid { get; init; }

    /// <summary>Semaphore task.</summary>
    public int? SemaphoreTaskId { get; init; }

    /// <summary>Full detail on hover (parameters, task number, UPID); the column only shows the essentials.</summary>
    public string? Hint { get => ResourceTexts.InViewerLanguage(field); init; }

    /// <summary>Done by the application or a schedule, not by a person.</summary>
    public bool Automatic { get; init; }
}

/// <summary>History of a client: audit, Proxmox tasks of its VMs, Semaphore tasks of its environment.</summary>
public sealed record ClientHistoryDto
{
    public IReadOnlyList<ClientHistoryEntryDto> Entries { get; init; } = [];
    public ClientConnectorState Semaphore { get; init; }
    public string? SemaphoreMessage { get; init; }

    /// <summary>Proxmox tasks unreadable (datacenter unreachable).</summary>
    public string? ProxmoxError { get; init; }
}

/// <summary>Action on a VM from the client page: start, restart or stop cleanly.</summary>
public sealed record ClientPowerRequest
{
    public PowerAction Action { get; init; }
}

/// <summary>Risk of a VM read in the Vulnerabilities report: worst severity, known attack; <see cref="Read" /> false: VM not read yet.</summary>
public sealed record GuestRiskDto(bool Read, SoftwareRisk Risk, bool Exploited);

/// <summary>A VM of the client concerned by the "Vulnerabilities" square: its system, its risk, its end of support.</summary>
public sealed record ClientFaillesVmDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string? Os { get; init; }
    public SoftwareRisk Risk { get; init; }
    public bool Exploited { get; init; }
    public OsSupportDto? OsSupport { get; init; }
}

/// <summary>
///     "Vulnerabilities" square of a client's Summary: as a number of VMs of the pool, critical, attacked (KEV list), at end of support,
///     and the VMs concerned; <see cref="CanOpenReport" />: the person has Infrastructure, the link to the Vulnerabilities report is offered.
/// </summary>
public sealed record ClientFaillesDto
{
    public int Critical { get; init; }
    public int Exploited { get; init; }
    public int EndOfSupport { get; init; }
    public int Read { get; init; }
    public IReadOnlyList<ClientFaillesVmDto> Vms { get; init; } = [];
    public bool CanOpenReport { get; init; }
}
