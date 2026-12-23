using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>
///     Hardware encryption of a disk (SED): the security standard it announces, read on the node by "disk-sed-scan" (read-only, TCG level 0
///     discovery, never a command that changes the state of the disk).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiskSedSupport>))]
public enum DiskSedSupport
{
    /// <summary>Not read (tool missing, USB or SAS disk without sedutil-cli, unreadable response): see the reason.</summary>
    Unknown,

    /// <summary>No security command: no hardware encryption that can be controlled.</summary>
    None,

    /// <summary>Only the ATA password (ATA Security): a disk lock, not an Opal SED.</summary>
    AtaSecurity,

    /// <summary>TCG Pyrite: lock without data encryption.</summary>
    Pyrite,

    /// <summary>TCG commands present, standard not read (SATA without sedutil-cli): to confirm.</summary>
    Tcg,

    /// <summary>TCG Opal (1.0, 2.0, Opalite, Ruby): hardware encryption.</summary>
    Opal,

    /// <summary>TCG Enterprise (SAS and NVMe data centre disks): hardware encryption.</summary>
    Enterprise
}

/// <summary>SED locking (LockingEnabled of the TCG discovery): enabled, the disk encrypts with a protected key.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiskSedLocking>))]
public enum DiskSedLocking
{
    Unknown,
    Disabled,
    Enabled
}

/// <summary>Why the hardware encryption of a disk is not read (or only partly).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiskSedReason>))]
public enum DiskSedReason
{
    None,

    /// <summary>Neither nvme, nor smartctl, nor sedutil-cli responded on the node.</summary>
    NoTool,

    /// <summary>The disk announces the security commands, but the TCG discovery returned nothing.</summary>
    DiscoveryUnreadable,

    /// <summary>TCG commands present, standard (Opal, Pyrite…) readable only with sedutil-cli.</summary>
    TypeUnread,

    /// <summary>USB disk: the USB bridge does not let the security commands through.</summary>
    Usb,

    /// <summary>SAS disk: readable only with sedutil-cli.</summary>
    Sas
}

/// <summary>Encryption shown for a disk or an OSD ("Encryption" column).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiskEncryptionKind>))]
public enum DiskEncryptionKind
{
    Unknown,
    None,

    /// <summary>Opal or Enterprise disk, locking not enabled: hardware encryption possible.</summary>
    SedPossible,

    /// <summary>Opal or Enterprise disk, locking enabled.</summary>
    SedEnabled,

    /// <summary>OSD encrypted by Ceph (dm-crypt, "encrypted" option at creation).</summary>
    DmCrypt
}

/// <summary>Hardware encryption of a disk, read by "disk-sed-scan".</summary>
public sealed record DiskSedDto
{
    public required string DevPath { get; init; }
    public DiskSedSupport Support { get; init; }
    public DiskSedLocking Locking { get; init; }

    /// <summary>"Locked" bit of the TCG discovery: the disk is locked (unreadable until it is unlocked); null: not read.</summary>
    public bool? Locked { get; init; }

    /// <summary>Standard read, for the tooltip: "Opal 2.0", "Enterprise", "Pyrite 2.0"…; null if none.</summary>
    public string? Standard { get; init; }

    public DiskSedReason Reason { get; init; }
}

/// <summary>Hardware encryption of a node's disks (Disks tab, "Add disks" window).</summary>
public sealed record NodeDiskSedDto
{
    public required string Node { get; init; }
    public IReadOnlyList<DiskSedDto> Disks { get; init; } = [];

    /// <summary>Unreadable node (no SSH key, old script, unreachable node): the reason; the disks are then empty.</summary>
    public string? Error
    {
        get => ErrorText?.ToString() ?? _Error;
        init => _Error = value;
    }

    private readonly string? _Error;

    /// <summary>The reason written at render time, in the reader's language: the reading is kept for an hour and read again in each language (Health).</summary>
    [JsonIgnore]
    public Entities.Localization.LocalText? ErrorText { get; init; }
}

/// <summary>Encryption of an OSD: Ceph (dm-crypt, read in the Proxmox disk list) and hardware (SED) of its disk.</summary>
public sealed record CephOsdEncryptionDto
{
    public int OsdId { get; init; }
    public required string Host { get; init; }

    /// <summary>Disk of the OSD, null if it was not found in the node's disk list.</summary>
    public string? DevPath { get; init; }

    /// <summary>OSD encrypted by Ceph (osdencrypted from GET /nodes/{node}/disks/list); null if Proxmox did not say.</summary>
    public bool? DmCrypt { get; init; }

    public DiskSedDto? Sed { get; init; }
    public DiskEncryptionKind Kind { get; init; }
}

/// <summary>Encryption of a datacenter's OSDs (Ceph page, Health).</summary>
public sealed record CephEncryptionDto
{
    public IReadOnlyList<CephOsdEncryptionDto> Osds { get; init; } = [];

    /// <summary>Unreadable nodes and their reason ("pve2: no SSH key"): their OSDs stay "unknown".</summary>
    public IReadOnlyList<string> Errors
    {
        get => ErrorTexts.Count > 0 ? [.. ErrorTexts.Select(e => e.ToString())] : _Errors;
        init => _Errors = value;
    }

    private readonly IReadOnlyList<string> _Errors = [];

    /// <summary>The same reasons written at render time (Health keeps them and each reader reads them in their own language).</summary>
    [JsonIgnore]
    public IReadOnlyList<Entities.Localization.LocalText> ErrorTexts { get; init; } = [];
}
