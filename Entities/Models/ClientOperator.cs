using System.Text.Json.Serialization;

namespace Entities.Models;

// Client page, "operator view": large buttons (restarts, restart / stop / start everything), client lock during an operation,
// quick access (Guacamole, RDP file, portal), contacts, named problems, daily availability of the services.

/// <summary>Large button of a client's page.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientActionKind>))]
public enum ClientActionKind
{
    /// <summary>Restart of the application services (Semaphore template), without rebooting the VMs: level 1.</summary>
    RelaunchApp,

    /// <summary>Restart of the VPN tunnel on the firewall (Semaphore template): level 1.</summary>
    RelaunchVpn,

    /// <summary>Clean restart of all VMs, database then application: level 2.</summary>
    RestartAll,

    /// <summary>Clean shutdown of all VMs, application then database: level 2.</summary>
    ShutdownAll,

    /// <summary>Forced stop of all VMs, application then database: level 2.</summary>
    StopAll,

    /// <summary>Start of the stopped VMs, database then application: level 2.</summary>
    StartAll
}

/// <summary>Large button requested.</summary>
public sealed record ClientActionRequest
{
    public ClientActionKind Action { get; init; }

    /// <summary>Client code typed again, required to cut the whole client (<see cref="Services.ClientOperatorRules.Confirmation" />).</summary>
    public string? ConfirmCode { get; init; }
}

/// <summary>What locks a client: a Semaphore task launched for it, a sequence on its VMs, a Proxmox task on one of its VMs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientLockSource>))]
public enum ClientLockSource
{
    Semaphore,
    Sequence,
    Proxmox
}

/// <summary>Operation in progress on a client: everything is blocked until it ends (blue banner of the page, 409 refusal from the API).</summary>
public sealed record ClientLockDto
{
    public ClientLockSource Source { get; init; }

    /// <summary>Nature ("Restart of the application services", "Client restart", "Backup").</summary>
    public string Title { get; init; } = "";

    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Sequence: VMs processed and number of VMs.</summary>
    public int? Done { get; init; }

    public int? Total { get; init; }

    /// <summary>Estimated progress (0 to 1), null if unknown.</summary>
    public double? Fraction { get; init; }

    /// <summary>Estimated remaining time, null if unknown.</summary>
    public TimeSpan? Remaining { get; init; }

    /// <summary>Proxmox task (log can be opened from the banner).</summary>
    public string? Upid { get; init; }

    public string? DatacenterId { get; init; }

    /// <summary>Semaphore task launched for the client (Operations tab).</summary>
    public long? RunId { get; init; }

    /// <summary>Person who launched the operation.</summary>
    public string? User { get; init; }
}

/// <summary>Result of a large button: the Semaphore task launched, or the lock of the sequence started.</summary>
public sealed record ClientActionResultDto
{
    public ClientActionKind Action { get; init; }
    public ClientRunDto? Run { get; init; }
    public ClientLockDto? Lock { get; init; }

    /// <summary>Toast sentence ("Client restart launched: 3 VMs").</summary>
    public string Message { get; init; } = "";
}

/// <summary>Lock read again by the page as long as an operation lasts (null: nothing in progress any more).</summary>
/// <param name="Lock">Operation in progress, null if the client is free.</param>
/// <param name="Unfollowed">Launched Semaphore tasks that nothing follows any more (connector cut): grey banner, no lock.</param>
public sealed record ClientLockStateDto(ClientLockDto? Lock, IReadOnlyList<ClientRunDto>? Unfollowed = null);

/// <summary>.rdp file of a client's VM (address read by the QEMU agent, never a password).</summary>
public sealed record ClientRdpFileDto(string FileName, string Content);

/// <summary>A contact of the client, read from the free text of its registry entry (one line per contact).</summary>
public sealed record ClientContactDto(string Name, string Initials, string? Role, string? Phone, string? Email);

/// <summary>Named problem of the red banner ("API down", "VPN down"), and since when it has been seen.</summary>
public sealed record ClientProblemDto(string Key, string Label, DateTimeOffset? Since);

/// <summary>Availability of a service over the last days: one value per day (null: no reading that day), from the oldest to today.</summary>
public sealed record ClientServiceAvailabilityDto
{
    public int MonitorId { get; init; }
    public string Name { get; init; } = "";
    public string? Family { get; init; }
    public IReadOnlyList<double?> Days { get; init; } = [];

    /// <summary>Availability over the period (Uptime Kuma 30-day badge, otherwise average of the days read).</summary>
    public double? Percent { get; init; }

    /// <summary>Average of each month, from the oldest to the current month; null: no day read that month.</summary>
    public IReadOnlyList<ClientMonthUptimeDto> Months { get; init; } = [];
}

/// <summary>Average availability of a service for a month (first day of the month); null: no day read.</summary>
public sealed record ClientMonthUptimeDto(DateOnly Month, double? Uptime);

/// <summary>Totals allocated to a client's VMs ("The client" card).</summary>
public sealed record ClientTotalsDto(int Vms, int Vcpu, long MemoryBytes, long StorageBytes);

/// <summary>Links of the header and quick access of a client's page (null: not configured, button hidden).</summary>
public sealed record ClientLinksDto
{
    /// <summary>Environments of the client's Semaphore project.</summary>
    public string? Semaphore { get; init; }

    /// <summary>Semaphore is configured (false: a single "not configured" banner at the top of the page, and no message repeated in the tabs).</summary>
    public bool SemaphoreReady { get; init; } = true;

    /// <summary>Uptime Kuma status page.</summary>
    public string? UptimeKuma { get; init; }

    /// <summary>The client in the portal.</summary>
    public string? Portal { get; init; }

    /// <summary>Guacamole configured: each VM carries its link.</summary>
    public bool Guacamole { get; init; }
}

/// <summary>
///     Line of the red banner of a client's page: what is wrong, since when (null: unknown), the "Tell the client" sentence (null: already
///     said above), the VM concerned (stopped VM: "Explain", proposed solution).
/// </summary>
public sealed record ClientBannerLine(string Key, string Label, DateTimeOffset? Since, string? Saying, int? VmId);
