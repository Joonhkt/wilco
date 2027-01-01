using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Disks not backed up (Health item "Disk not backed up"): VM, a disk marked <c>backup=0</c>; container,
///     a mount point on a volume without <c>backup=1</c> (Proxmox only backs up the rootfs by default). CD drives and mount
///     points bound to a host folder ignored. Pure core, tested.
/// </summary>
public static partial class BackupExclusionRules
{
    /// <summary>Keys of the disks that vzdump will leave out, in configuration order.</summary>
    public static IReadOnlyList<string> ExcludedDisks(GuestType type, IReadOnlyDictionary<string, string>? config)
    {
        if (config is null)
            return [];
        var excluded = new List<string>();
        foreach (var (key, value) in config.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var options = value.Split(',').Skip(1).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                .GroupBy(p => p[0].Trim(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.Ordinal);
            var volume = value.Split(',')[0];
            if (type == GuestType.Qemu)
            {
                if (VmDiskKeyRegex().IsMatch(key) && options.GetValueOrDefault("media") != "cdrom" && volume != "none" && options.GetValueOrDefault("backup") is "0" or "no" or "off" or "false")
                    excluded.Add(key);
            }
            else if (MountKeyRegex().IsMatch(key) && volume.Contains(':', StringComparison.Ordinal) && !volume.StartsWith('/')
                     && options.GetValueOrDefault("backup") is not ("1" or "yes" or "on" or "true"))
                excluded.Add(key);
        }

        return excluded;
    }

    [GeneratedRegex(@"^(ide|sata|scsi|virtio)\d+$|^efidisk0$|^tpmstate0$", RegexOptions.CultureInvariant)]
    private static partial Regex VmDiskKeyRegex();

    [GeneratedRegex(@"^mp\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex MountKeyRegex();
}
