using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Fields of "Add a storage" specific to each type: null = valid, otherwise the message.</summary>
public static partial class ProxmoxValidator
{
    /// <summary>Absolute path without ".." or control characters (folder of a directory, SMB or CephFS subfolder).</summary>
    public static bool IsAbsolutePath(string? value) =>
        value is { Length: > 0 and <= 255 } && StoragePathRegex().IsMatch(value) && !value.Split('/').Contains("..", StringComparer.Ordinal);

    /// <summary>Folder of a "Directory" storage: absolute path without "..", never the root "/" of a node.</summary>
    public static string? StoragePath(string? value) =>
        !IsAbsolutePath(value?.Trim()) ? Messages.StorageAdd_Path
        : value!.Trim().Trim('/').Length == 0 ? Messages.StorageAdd_PathRoot
        : null;

    /// <summary>NFS share: path starting with /, without ".." (same rule as the folder of a directory).</summary>
    public static string? NfsExport(string? value) =>
        value?.Trim() is { Length: > 0 } export && ExportRegex().IsMatch(export) && !export.Split('/').Contains("..", StringComparer.Ordinal)
            ? null
            : Messages.StorageAdd_Export;

    /// <summary>Checked contents of a storage: at least one, each known to the type (named otherwise), none duplicated.</summary>
    public static string? StorageContents(IReadOnlyCollection<string>? content, IReadOnlyCollection<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        if (content is not { Count: > 0 })
            return Messages.StorageAdd_Content;
        if (content.FirstOrDefault(c => !allowed.Contains(c, StringComparer.Ordinal)) is { } unknown)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.StorageAdd_UnknownContent, unknown);
        return content.GroupBy(c => c, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.StorageAdd_DuplicateContent, twice.Key)
            : null;
    }

    /// <summary>Target of "Move to" for ISOs: to be chosen first, then a valid storage name.</summary>
    public static string? IsoMoveTarget(string? storage) =>
        string.IsNullOrWhiteSpace(storage) ? Messages.Iso_Move_TargetMissing : StorageId(storage.Trim());

    /// <summary>
    ///     Folder that wilco can create on a node ("dir-create", same rule as the script): under /mnt, /media, /srv, /data, /backup or
    ///     /var/lib/vz, at least one level below the root, without "." or ".."; never /, /etc, /root, /usr…
    /// </summary>
    public static bool IsCreatableDir(string? value) =>
        value is not null && CreatableDirRegex().IsMatch(value) && !value.Split('/').Any(s => s is "." or "..");

    /// <summary>SMB share: a name, without slash ("isos", "backup$").</summary>
    public static string? CifsShare(string? value) =>
        value is not null && CifsShareRegex().IsMatch(value.Trim()) ? null : Messages.StorageAdd_Share;

    /// <summary>SMB username: empty (guest) or a name.</summary>
    public static string? CifsUser(string? value) =>
        string.IsNullOrWhiteSpace(value) || CifsUserRegex().IsMatch(value.Trim()) ? null : Messages.StorageAdd_CifsUser;

    /// <summary>SMB domain: empty or a domain name (NetBIOS or DNS).</summary>
    public static string? CifsDomain(string? value) =>
        string.IsNullOrWhiteSpace(value) || CifsDomainRegex().IsMatch(value.Trim()) ? null : Messages.StorageAdd_Domain;

    /// <summary>LVM name (volume group, thin pool): the one the node lists.</summary>
    public static bool IsLvmName(string? value) => value is not null && LvmNameRegex().IsMatch(value);

    /// <summary>ZFS pool or dataset ("tank", "tank/vm").</summary>
    public static bool IsZfsName(string? value) => value is not null && ZfsNameRegex().IsMatch(value);

    /// <summary>ZFS block size: empty, or from 4k to 1M.</summary>
    public static string? ZfsBlockSize(string? value) =>
        string.IsNullOrWhiteSpace(value) || BlockSizeRegex().IsMatch(value.Trim()) ? null : Messages.StorageAdd_BlockSize;

    /// <summary>Monitors of an external Ceph: addresses (name, IPv4, optional port) separated by spaces, commas or semicolons.</summary>
    public static string? CephMonitors(string? value) =>
        value is not null && value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 and <= 16 } parts
                          && parts.All(p => PortalRegex().IsMatch(p))
            ? null
            : Messages.StorageAdd_Monitors;

    /// <summary>iSCSI portal: host name or IPv4, optional port.</summary>
    public static string? IscsiPortal(string? value) =>
        value is not null && PortalRegex().IsMatch(value.Trim()) ? null : Messages.StorageAdd_Portal;

    /// <summary>iSCSI target: an IQN (or EUI) as announced by the portal.</summary>
    public static string? IscsiTarget(string? value) =>
        value is not null && IqnRegex().IsMatch(value.Trim()) ? null : Messages.StorageAdd_Target;

    [GeneratedRegex(@"^/[A-Za-z0-9._/@+ -]{0,254}\z", RegexOptions.CultureInvariant)]
    private static partial Regex StoragePathRegex();

    [GeneratedRegex(@"^/[A-Za-z0-9._/-]{0,250}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExportRegex();

    /// <summary>Same pattern as "dir-create" in the node script (a test keeps it).</summary>
    public const string CreatableDirPattern = @"^/(mnt|media|srv|data|backup|var/lib/vz)(/[A-Za-z0-9_][A-Za-z0-9._-]{0,63}){1,8}$";

    [GeneratedRegex(CreatableDirPattern, RegexOptions.CultureInvariant)]
    private static partial Regex CreatableDirRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._$ -]{1,80}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CifsShareRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._@-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CifsUserRegex();

    [GeneratedRegex(@"^[A-Za-z0-9.-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CifsDomainRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_+][A-Za-z0-9_.+-]{0,126}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LvmNameRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.:-]{0,63}(/[A-Za-z0-9_.:-]{1,64}){0,4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ZfsNameRegex();

    [GeneratedRegex(@"^(4|8|16|32|64|128|256|512)[kK]\z|^1[mM]\z", RegexOptions.CultureInvariant)]
    private static partial Regex BlockSizeRegex();

    [GeneratedRegex(@"^([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*(:[0-9]{1,5})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PortalRegex();

    [GeneratedRegex(@"^(iqn\.[0-9]{4}-[0-9]{2}\.[A-Za-z0-9.-]+(:[A-Za-z0-9._:-]{1,200})?|eui\.[0-9A-Fa-f]{16})\z", RegexOptions.CultureInvariant)]
    private static partial Regex IqnRegex();
}
