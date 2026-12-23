using System.Text.Json.Serialization;

namespace Entities.Models;

// Clients area, client management: checks of a client read in the background (VPN, services, certificate, firewall rules,
// Semaphore configuration, version, backups, disks, network), "Check all", contacts and maintenance window.

/// <summary>Verdict of a check: unknown (not read yet, source missing), good, to watch, failed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientCheckLevel>))]
public enum ClientCheckLevel
{
    Unknown,
    Ok,
    Warning,
    Critical
}

/// <summary>Line of "Check all".</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientCheckKind>))]
public enum ClientCheckKind
{
    Vpn,
    Services,
    Certificate,
    Backups,
    Disks,
    Configuration,
    Firewall,
    Version
}

/// <summary>What "Check" starts: everything (VPN and firewall templates, then everything read again), the VPN only, the firewall rules only.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientCheckScope>))]
public enum ClientCheckScope
{
    All,
    Vpn,
    Firewall
}

/// <summary>State of a VPN tunnel read on the firewall.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientVpnState>))]
public enum ClientVpnState
{
    /// <summary>Never checked, or template not found.</summary>
    Unknown,

    /// <summary>Tunnel established and remote IP responding.</summary>
    Up,

    /// <summary>Tunnel established but the remote IP does not respond (or only partly).</summary>
    PingFailed,

    /// <summary>Tunnel missing or not established.</summary>
    TunnelDown,

    /// <summary>The check task failed without a readable result.</summary>
    Failed
}

/// <summary>One line of "Check all": check and verdict (the interface composes the text from the detail).</summary>
public sealed record ClientCheckLineDto(ClientCheckKind Kind, ClientCheckLevel Level);

/// <summary>The client's VPN tunnel and the remote IP's response, read from the log of the Semaphore template run on the firewall.</summary>
public sealed record ClientVpnDto
{
    public ClientCheckLevel Level { get; init; }
    public ClientVpnState State { get; init; }

    /// <summary>Name of the IKE connection ("acme-ipsec").</summary>
    public string? Tunnel { get; init; }

    /// <summary>IKE state read ("ESTABLISHED", "CONNECTING").</summary>
    public string? TunnelState { get; init; }

    /// <summary>How long the tunnel has been established (seconds), if read.</summary>
    public long? EstablishedSeconds { get; init; }

    /// <summary>Remote peer (public address of the client's firewall).</summary>
    public string? Peer { get; init; }

    /// <summary>Remote networks of the tunnel ("10.40.0.0/24").</summary>
    public IReadOnlyList<string> RemoteNetworks { get; init; } = [];

    public string? PingTarget { get; init; }
    public int PingSent { get; init; }
    public int PingReceived { get; init; }
    public double? PingAverageMs { get; init; }

    /// <summary>End of the last check read.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>Semaphore task of this check.</summary>
    public int? TaskId { get; init; }

    /// <summary>A more recent check is in progress (task no. <see cref="RunningTaskId" />).</summary>
    public int? RunningTaskId { get; init; }

    /// <summary>Source of the reading ("Semaphore"; a firewall read directly later on).</summary>
    public string Source { get; init; } = "";

    /// <summary>Why the state is unknown or failed (missing template, unreadable log…).</summary>
    public string? Message { get; init; }
}

/// <summary>A service of the client's application as seen by Uptime Kuma.</summary>
public sealed record ClientServiceDto
{
    public int MonitorId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Family of the service ("Web", "API", "Base"), from the "Service families" setting; null: other.</summary>
    public string? Family { get; init; }

    public UptimeStatus Status { get; init; } = UptimeStatus.Unknown;
    public int? PingMs { get; init; }

    /// <summary>Last failed heartbeat among those the status page publishes, null if none.</summary>
    public DateTimeOffset? LastDownAt { get; init; }

    /// <summary>Start of the current outage, from the published heartbeats (null: not down).</summary>
    public DateTimeOffset? DownSince { get; init; }

    public double? Uptime24h { get; init; }

    /// <summary>Availability over 30 days (Uptime Kuma badge), if readable.</summary>
    public double? Uptime30d { get; init; }

    public string? Message { get; init; }
}

/// <summary>Services of the client's application (Uptime Kuma).</summary>
public sealed record ClientServicesDto
{
    public ClientConnectorState State { get; init; }
    public ClientCheckLevel Level { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<ClientServiceDto> Services { get; init; } = [];
}

/// <summary>TLS certificate of the client's domain (expiry read by Uptime Kuma) and DNS resolution of that domain.</summary>
public sealed record ClientCertificateDto
{
    public ClientCheckLevel Level { get; init; }

    /// <summary>Domain name ("wilco.example.com"), read from the Semaphore environment or the probe address.</summary>
    public string? Host { get; init; }

    public int? DaysLeft { get; init; }

    /// <summary>False: Uptime Kuma considers the certificate invalid (unknown authority, name mismatch…).</summary>
    public bool? Valid { get; init; }

    /// <summary>Probe that carries the expiry.</summary>
    public string? Monitor { get; init; }

    /// <summary>Addresses of the domain resolved by the application server.</summary>
    public IReadOnlyList<string> DnsAddresses { get; init; } = [];

    /// <summary>The domain points to a public IP or a VM IP of the client; null: cannot be checked (nothing to compare or name not resolved).</summary>
    public bool? DnsMatches { get; init; }

    public string? DnsMessage { get; init; }
    public int WarningDays { get; init; }
    public int CriticalDays { get; init; }
    public string? Message { get; init; }
}

/// <summary>Place of a firewall rule relative to the model.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientFirewallRuleStatus>))]
public enum ClientFirewallRuleStatus
{
    /// <summary>Rule of the model, present as is.</summary>
    Model,

    /// <summary>Rule specific to the client, not in the model.</summary>
    Added,

    /// <summary>Modified rule of the model (same action, source and destination, different protocol or ports).</summary>
    Changed,

    /// <summary>Rule of the model missing at the client.</summary>
    Missing
}

/// <summary>A firewall rule (rules file), and its place relative to the model.</summary>
public sealed record ClientFirewallRuleDto
{
    public string Action { get; init; } = "";
    public string Source { get; init; } = "";
    public string Destination { get; init; } = "";
    public string Protocol { get; init; } = "";
    public string Ports { get; init; } = "";
    public string Line { get; init; } = "";
    public ClientFirewallRuleStatus Status { get; init; }

    /// <summary>Modified rule: the line of the model.</summary>
    public string? Expected { get; init; }
}

/// <summary>Firewall rules of the client, read by Semaphore and compared with the model.</summary>
public sealed record ClientFirewallDto
{
    public ClientCheckLevel Level { get; init; }
    public IReadOnlyList<ClientFirewallRuleDto> Rules { get; init; } = [];
    public DateTimeOffset? CheckedAt { get; init; }
    public int? TaskId { get; init; }
    public int? RunningTaskId { get; init; }
    public string? Message { get; init; }
    public int Added => Rules.Count(r => r.Status == ClientFirewallRuleStatus.Added);
    public int Changed => Rules.Count(r => r.Status == ClientFirewallRuleStatus.Changed);
    public int Missing => Rules.Count(r => r.Status == ClientFirewallRuleStatus.Missing);
}

/// <summary>Difference of a variable of the client's Semaphore environment from the model.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConfigDriftStatus>))]
public enum ConfigDriftStatus
{
    /// <summary>Value different from the model's.</summary>
    Different,

    /// <summary>Variable of the model missing at the client.</summary>
    Missing,

    /// <summary>Variable of the client missing from the model.</summary>
    Extra
}

public sealed record ConfigDriftLineDto(string Name, string? Model, string? Client, ConfigDriftStatus Status);

/// <summary>Variables of the client's Semaphore environment compared with the deployment model (never the secrets).</summary>
public sealed record ClientConfigurationDto
{
    public ClientCheckLevel Level { get; init; }
    public string? ModelEnvironment { get; init; }
    public string? ClientEnvironment { get; init; }
    public IReadOnlyList<ConfigDriftLineDto> Lines { get; init; } = [];
    public int Compared { get; init; }
    public string? Message { get; init; }
}

/// <summary>Installed version of the application and latest version.</summary>
public sealed record ClientVersionDto
{
    public ClientCheckLevel Level { get; init; }
    public string? Installed { get; init; }
    public string? Latest { get; init; }
    public bool UpdateAvailable { get; init; }

    /// <summary>Channel of the installed version (Settings › Clients); null without a channel (unreadable, beyond, channel removed).</summary>
    public AppChannel? Channel { get; init; }

    /// <summary>Latest known version of each channel ("Change channel" on the page).</summary>
    public IReadOnlyList<AppChannelVersion> Channels { get; init; } = [];
}

/// <summary>A volume seen by the QEMU agent in a VM of the client.</summary>
public sealed record ClientDiskDto
{
    /// <summary>Datacenter of the VM (a VM number is unique only within its datacenter: TV mode).</summary>
    public string DatacenterId { get; init; } = "";

    public int VmId { get; init; }
    public string VmName { get; init; } = "";
    public string Mount { get; init; } = "";
    public string? FileSystem { get; init; }
    public long TotalBytes { get; init; }
    public long UsedBytes { get; init; }
    public double Fraction => TotalBytes <= 0 ? 0 : Math.Clamp((double)UsedBytes / TotalBytes, 0, 1);
    public ClientCheckLevel Level { get; init; }
}

/// <summary>Disk space in the client's VMs (QEMU agent).</summary>
public sealed record ClientDisksDto
{
    public ClientCheckLevel Level { get; init; }
    public IReadOnlyList<ClientDiskDto> Disks { get; init; } = [];
    public int WarningPercent { get; init; }
    public int CriticalPercent { get; init; }

    /// <summary>Running VMs whose agent did not respond.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>Last successful backup of a VM of the client.</summary>
public sealed record ClientBackupLineDto
{
    public int VmId { get; init; }
    public string VmName { get; init; } = "";
    public DateTimeOffset? LastBackup { get; init; }
    public string? Storage { get; init; }
    public bool Expected { get; init; }
    public ClientCheckLevel Level { get; init; }

    /// <summary>All kept copies of the VM, most recent first (CSV export of the client).</summary>
    public IReadOnlyList<ClientBackupDto> Copies { get; init; } = [];
}

public sealed record ClientBackupsDto
{
    public ClientCheckLevel Level { get; init; }
    public IReadOnlyList<ClientBackupLineDto> Vms { get; init; } = [];
    public int MaxAgeDays { get; init; }
    public string? Message { get; init; }
}

/// <summary>
///     Last successful restore test of the client: last successful task, for this client, of the configured Semaphore template ("Test
///     restore"). Never tested: unknown level (grey); older than the threshold: orange.
/// </summary>
public sealed record ClientRestoreTestDto
{
    public ClientCheckLevel Level { get; init; }
    public DateTimeOffset? LastSuccess { get; init; }

    /// <summary>Whole days since the last successful test.</summary>
    public int? Days { get; init; }

    public int? TaskId { get; init; }
    public int WarningDays { get; init; }

    /// <summary>Reason when the test could not be read (Semaphore not configured, template not found…).</summary>
    public string? Message { get; init; }
}

/// <summary>An address of the "Client network" block (IP, network or NAT rule), with its comment if any.</summary>
public sealed record ClientNetworkEntryDto(string Value, string? Label = null);

/// <summary>IP of a VM of the client (QEMU agent).</summary>
public sealed record ClientVmAddressDto(int VmId, string VmName, string Address);

/// <summary>"Client network" block: public IPs, NAT, allow list, VPN peers (Semaphore environment) and VM IPs.</summary>
public sealed record ClientNetworkDto
{
    public IReadOnlyList<ClientNetworkEntryDto> PublicIps { get; init; } = [];
    public IReadOnlyList<ClientNetworkEntryDto> Nat { get; init; } = [];
    public IReadOnlyList<ClientNetworkEntryDto> Whitelist { get; init; } = [];
    public IReadOnlyList<ClientNetworkEntryDto> VpnPeers { get; init; } = [];
    public IReadOnlyList<ClientVmAddressDto> VmAddresses { get; init; } = [];
    public string? Message { get; init; }
}

/// <summary>Contacts of the client and maintenance window, shown as a reminder before any operation.</summary>
public sealed record ClientMaintenanceDto
{
    public string? Contact { get; init; }

    /// <summary>Registry notes (special case of the client), read-only.</summary>
    public string? Notes { get; init; }

    /// <summary>Window as entered ("mar,jeu 20:00-23:00").</summary>
    public string? Window { get; init; }

    /// <summary>True: currently in the window; false: outside it; null: window missing or unreadable.</summary>
    public bool? InWindow { get; init; }

    /// <summary>Readable window ("Tuesday and Thursday, 20:00 – 23:00"), null if missing or unreadable.</summary>
    public string? WindowText { get; init; }
}

/// <summary>Checks of a client (page, Checks and Network tabs): read in the background, never when the page opens.</summary>
public sealed record ClientChecksDto
{
    public required string Code { get; init; }

    /// <summary>Not read yet since startup: the reading is requested, the page reads again in a few seconds.</summary>
    public bool Pending { get; init; }

    /// <summary>Time of the reading.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    public IReadOnlyList<ClientCheckLineDto> Lines { get; init; } = [];
    public ClientVpnDto Vpn { get; init; } = new();
    public ClientServicesDto Services { get; init; } = new();
    public ClientCertificateDto Certificate { get; init; } = new();
    public ClientFirewallDto Firewall { get; init; } = new();
    public ClientConfigurationDto Configuration { get; init; } = new();
    public ClientVersionDto Version { get; init; } = new();
    public ClientDisksDto Disks { get; init; } = new();
    public ClientBackupsDto Backups { get; init; } = new();
    public ClientRestoreTestDto RestoreTest { get; init; } = new();
    public ClientNetworkDto Network { get; init; } = new();
    public ClientMaintenanceDto Maintenance { get; init; } = new();

    /// <summary>"Operate the clients" on the whole client: "Check all", "Check the VPN", "Read the rules again".</summary>
    public bool CanCheck { get; init; }

    /// <summary>VPN and firewall templates found in Semaphore (otherwise the button that starts them is greyed out, with the reason).</summary>
    public bool VpnTemplateFound { get; init; }

    public bool FirewallTemplateFound { get; init; }

    /// <summary>Last "Check" started from the application: who and when.</summary>
    public string? CheckedBy { get; init; }

    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>Address of the client's application (variable of its Semaphore environment), null if unknown.</summary>
    public string? AppUrl { get; init; }

    /// <summary>Units of the application (variable of its Semaphore environment), null if unknown.</summary>
    public string? Units { get; init; }

    /// <summary>Named problems of the red banner, and since when they have been seen.</summary>
    public IReadOnlyList<ClientProblemDto> Problems { get; init; } = [];

    /// <summary>Availability of each service over the last days (Checks tab).</summary>
    public IReadOnlyList<ClientServiceAvailabilityDto> Availability { get; init; } = [];

    /// <summary>A check task started from the application is still running: the page reads again in the meantime.</summary>
    public bool Running => Vpn.RunningTaskId is not null || Firewall.RunningTaskId is not null;
}

/// <summary>Summary of a client's checks for the home page of the Clients area.</summary>
public sealed record ClientCheckSummaryDto
{
    /// <summary>The client is in its maintenance window: its alerts are "Planned maintenance"; null if the window is missing or unreadable.</summary>
    public bool? InWindow { get; init; }

    public ClientCheckLevel Vpn { get; init; }
    public ClientVpnState VpnState { get; init; }
    public DateTimeOffset? VpnCheckedAt { get; init; }

    /// <summary>VPN cut: since when (first check that saw it cut), for notifications; null otherwise.</summary>
    public DateTimeOffset? VpnSince { get; init; }

    /// <summary>Semaphore task of the last VPN check (its actual result in the history).</summary>
    public int? VpnTaskId { get; init; }

    public ClientCheckLevel Certificate { get; init; }
    public int? CertificateDays { get; init; }

    /// <summary>Checks to watch or failed (except VPN and certificate, counted separately): disk, firewall, configuration, version.</summary>
    public IReadOnlyList<ClientCheckLineDto> Others { get; init; } = [];

    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Nearly full volumes (orange or red), one alert each: added to the alerts of the home page, the Alerts page and the banner.</summary>
    public IReadOnlyList<ClientAlertDto> FullDisks { get; init; } = [];

    /// <summary>Installed version of the application, read by the checks (Version column of the home page when the registry does not give it).</summary>
    public string? InstalledVersion { get; init; }
}

/// <summary>"Check" from a client's page: everything, the VPN only or the firewall rules only.</summary>
public sealed record ClientCheckRequest
{
    public ClientCheckScope Scope { get; init; } = ClientCheckScope.All;
}
