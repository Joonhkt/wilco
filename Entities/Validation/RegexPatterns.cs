using System.Text.RegularExpressions;

namespace Entities.Validation;

/// <summary>Validation regular expressions, generated at compile time.</summary>
internal static partial class RegexPatterns
{
    /// <summary>Datacenter name: 2 to 50 characters, leading letter or digit.</summary>
    [GeneratedRegex(@"^[\p{L}0-9][\p{L}0-9 ._-]{1,49}\z")]
    internal static partial Regex DatacenterName();

    /// <summary>Proxmox API token identifier: utilisateur@realm!nom.</summary>
    [GeneratedRegex(@"^[^\s@!:]+@[A-Za-z0-9._-]+![A-Za-z][A-Za-z0-9._-]*\z")]
    internal static partial Regex TokenId();

    /// <summary>SHA-256 fingerprint: 64 hexadecimal digits, separated or not by ":".</summary>
    [GeneratedRegex("^(?:[0-9A-Fa-f]{2}:){31}[0-9A-Fa-f]{2}\\z|^[0-9A-Fa-f]{64}\\z")]
    internal static partial Regex Sha256Fingerprint();

    /// <summary>Proxmox snapshot name: leading letter, 2 to 40 characters.</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{1,39}\\z")]
    internal static partial Regex SnapshotName();

    /// <summary>Identifiant de stockage Proxmox.</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,63}\\z")]
    internal static partial Regex StorageId();

    /// <summary>Proxmox pool identifier (pve-poolid): letters, digits, ".", "_" and "-", 1 to 40 characters; may start with a digit or "_"; never "." or "..".</summary>
    [GeneratedRegex("^(?!\\.{1,2}\\z)[A-Za-z0-9._-]{1,40}\\z", RegexOptions.CultureInvariant)]
    internal static partial Regex PoolId();

    /// <summary>Proxmox tag: lowercase, digits, "_", then also "- + ."; 64 characters at most.</summary>
    [GeneratedRegex(@"^[a-z0-9_][a-z0-9_+.\-]{0,63}\z")]
    internal static partial Regex GuestTag();

    /// <summary>Proxmox node name (host name).</summary>
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\\z")]
    internal static partial Regex NodeName();

    /// <summary>Proxmox VM name ("dns-name" format): labels of letters, digits and hyphens separated by dots, 63 characters at most.</summary>
    [GeneratedRegex(@"^(?=.{1,63}$)[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)*\z")]
    internal static partial Regex GuestName();

    /// <summary>Disk key of the configuration: scsi0, virtio1, efidisk0, tpmstate0, rootfs, mp0...</summary>
    [GeneratedRegex(@"^(?:(?:scsi|sata|ide|virtio|efidisk|tpmstate|unused|mp)\d{1,2}|rootfs)\z")]
    internal static partial Regex DiskKey();

    /// <summary>Carte reseau : net0 a net31.</summary>
    [GeneratedRegex("^net([0-9]|[12][0-9]|3[01])\\z")]
    internal static partial Regex NetKey();

    /// <summary>Linux or OVS bridge: a letter then letters, digits, ".", "_", "-" (15 characters at most, kernel limit).</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,14}\\z")]
    internal static partial Regex Bridge();
}
