using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>
///     IPMI of a host: through its Redfish API (DMTF) for an iDRAC (Dell), an iLO (HPE) or any Redfish card; through IPMI alone
///     (IPMI 2.0 over the network) for an old server without Redfish: power only, firmware versions cannot be read there.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ManagementCardKind>))]
public enum ManagementCardKind
{
    Idrac,
    Ilo,
    Redfish,
    Ipmi
}

/// <summary>Power state of the host as seen by its IPMI (Redfish PowerState).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HostPowerState>))]
public enum HostPowerState
{
    Unknown,
    On,
    Off,
    PoweringOn,
    PoweringOff
}

/// <summary>Family of a firmware in the inventory, inferred from its name (one table row per family and version).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FirmwareCategory>))]
public enum FirmwareCategory
{
    Bios,
    ManagementCard,
    Controller,
    Disk,
    Network,
    Other
}

/// <summary>Firmware compared with the catalog from Settings: up to date, to update, or missing from the catalog.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FirmwareStatus>))]
public enum FirmwareStatus
{
    Unknown,
    UpToDate,
    Outdated
}

/// <summary>
///     IPMI saved for a node, as seen by the front end: the password never leaves it, only
///     <see cref="HasPassword" /> tells whether it is present.
/// </summary>
public sealed record ManagementCardDto
{
    public required string DatacenterId { get; init; }
    public required string Node { get; init; }
    public ManagementCardKind Kind { get; init; }

    /// <summary>
    ///     Address of the card: IP or name (https by default), or full URL (http(s)://host[:port][/prefix]); IPMI: IP or name, optional UDP
    ///     port ("10.0.9.14:623").
    /// </summary>
    public required string Address { get; init; }

    public required string Username { get; init; }
    public bool HasPassword { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string UpdatedBy { get; init; } = "";

    /// <summary>SHA-256 fingerprint of the IPMI certificate stored at the first contact; null: not read yet.</summary>
    public string? CertificateFingerprint { get; init; }

    public DateTimeOffset? CertificatePinnedAt { get; init; }
}

/// <summary>IPMI to save (Access or Hardware step of "Add a node", node page).</summary>
public sealed record ManagementCardRequest
{
    public ManagementCardKind Kind { get; init; }
    public string Address { get; init; } = "";
    public string Username { get; init; } = "";

    /// <summary>Password; empty: the one already stored is kept (same address and same account only).</summary>
    public string? Password { get; init; }

    /// <summary>The password is never displayed, not even in a log: only its presence.</summary>
    public override string ToString() =>
        $"{nameof(ManagementCardRequest)} {{ Kind = {Kind}, Address = {Address}, Username = {Username}, Password = {(string.IsNullOrEmpty(Password) ? "(vide)" : "***")} }}";
}

/// <summary>A row of the firmware table: a family and its installed version (several identical disks: one row).</summary>
public sealed record FirmwareRowDto
{
    /// <summary>Key of the row (family and installed version), returned to choose what is updated.</summary>
    public required string Key { get; init; }

    public FirmwareCategory Category { get; init; }

    /// <summary>Name read from the card ("PERC H755 Front"); two different names: "a, b"; more: the first one and "(+N)".</summary>
    public required string Name { get; init; }

    /// <summary>Components of the row (several disks with the same firmware).</summary>
    public int Count { get; init; } = 1;

    public required string Installed { get; init; }

    /// <summary>Latest known version (catalog from Settings); null: missing from the catalog.</summary>
    public string? Latest { get; init; }

    public FirmwareStatus Status { get; init; }

    /// <summary>Update possible: to update, image in the catalog and component that the card can update.</summary>
    public bool CanUpdate { get; init; }
}

/// <summary>An entry of the card's event log: date (null: before the card was initialized), text from the card, severity.</summary>
public sealed record HardwareEventDto
{
    public DateTimeOffset? When { get; init; }

    public string Text { get; init; } = "";

    /// <summary>"Warning", "Critical"; null: information.</summary>
    public string? Severity { get; init; }
}

/// <summary>Hardware of a host read through its IPMI: power, model, firmware versions; or why it could not be read.</summary>
public sealed record NodeHardwareDto
{
    /// <summary>Saved card; null: none (optional).</summary>
    public ManagementCardDto? Card { get; init; }

    /// <summary>Read done (card reached); false: no card, or <see cref="Error" />.</summary>
    public bool Read { get; init; }

    /// <summary>Read impossible (unreachable, account refused, unreadable response): readable message, without a secret.</summary>
    public string? Error { get; init; }

    public HostPowerState Power { get; init; }

    /// <summary>Manufacturer and model ("Dell Inc. PowerEdge R650").</summary>
    public string? Model { get; init; }

    public string? SerialNumber { get; init; }
    public IReadOnlyList<FirmwareRowDto> Firmwares { get; init; } = [];

    /// <summary>Rows to update ("Update both").</summary>
    public int Outdated => Firmwares.Count(f => f.CanUpdate);

    /// <summary>Powering on through the card is possible (host off, Reset action "On" offered, or IPMI).</summary>
    public bool CanPowerOn { get; init; }

    /// <summary>Clean shutdown through the card is possible (host on, Reset action "GracefulShutdown" offered, or IPMI).</summary>
    public bool CanPowerOff { get; init; }

    /// <summary>VMs running on the node: the firmware update empties it first ("Empty then update").</summary>
    public int RunningGuests { get; init; }

    /// <summary>False: the node is listed offline by Proxmox (frozen host?): "Force restart" through the card is possible.</summary>
    public bool ProxmoxOnline { get; init; } = true;

    /// <summary>Firmware update job in progress on this node; null: none.</summary>
    public string? ActiveJobId { get; init; }

    /// <summary>Title of the maintenance running on this node: somebody may be working on it; null: none.</summary>
    public string? Maintenance { get; init; }
}

/// <summary>Firmware to update: the keys of the rows; empty or null: all the rows to update.</summary>
/// <summary>
///     Result of "Test" in the "IPMI" window: did the entered card answer, without saving or changing anything?
///     Never the password.
/// </summary>
public sealed record ManagementCardTestDto
{
    /// <summary>The card answered with this account.</summary>
    public bool Ok { get; init; }

    /// <summary>Reason for the failure (timeout, account refused, unreadable address); null: succeeded.</summary>
    public string? Error { get; init; }

    /// <summary>Power state read (succeeded).</summary>
    public HostPowerState Power { get; init; }

    /// <summary>Server model (Redfish), null over IPMI.</summary>
    public string? Model { get; init; }
}

public sealed record FirmwareUpdateRequest
{
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>
    ///     VMs are running on the node: empty it first through Maintenance (HA maintenance, evacuation), update, reboot, leave
    ///     maintenance and bring back the VMs. False: refused as long as VMs are running.
    /// </summary>
    public bool Drain { get; init; }

    /// <summary>
    ///     "Empty then update": destination storage of the local disks per target node (node → storage), chosen in the window as for
    ///     the maintenance of a node (<see cref="MaintenanceRequest.ArrivalStorages" />); a node without a choice: migration refused, never by default.
    /// </summary>
    public IReadOnlyDictionary<string, string> ArrivalStorages { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}
