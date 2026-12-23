using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Conversion of a privileged container to unprivileged, or the reverse (CT page): Proxmox does not change "unprivileged"
///     after creation, so the conversion goes through a backup, a restore under a new number (<c>unprivileged</c> inverted,
///     user IDs shifted by Proxmox), a verification, then the switch of names. The original stays, stopped, until the
///     person deletes it. These rules decide the refusals before any action and the verification of the new container; pure core, tested.
/// </summary>
public static class ConversionRules
{
    /// <summary>Name suffix the original keeps after the switch ("ct-proxy-ancien").</summary>
    public const string OldSuffix = "-ancien";

    /// <summary>First refusal (message) before any action, or null: the container can be converted.</summary>
    public static string? Refusal(GuestType type, bool isTemplate, bool hasProtection, bool hasHa, bool hasSnapshots, IReadOnlyList<GuestDisk> disks, string name)
    {
        ArgumentNullException.ThrowIfNull(disks);
        if (type != GuestType.Lxc || isTemplate)
            return Messages.Convert_Refused_NotContainer;
        if (hasProtection)
            return string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_Protected, name);
        if (hasHa)
            return string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_Ha, name);
        // The restore starts from a backup: the container snapshots are not in it, they would be lost for the new one.
        if (hasSnapshots)
            return string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_Snapshots, name);
        if (disks.FirstOrDefault(d => d.IsBind) is { } bind)
            return string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_Bind, bind.Key);
        // The restore puts all the volumes on a single storage: mount points elsewhere than the rootfs would change place.
        var rootStorage = disks.FirstOrDefault(d => d.Key == "rootfs")?.Storage;
        if (disks.FirstOrDefault(d => d.MountPath is not null && !d.IsUnused && d.Storage != rootStorage) is { } elsewhere)
            return string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_MountOtherStorage, elsewhere.Key, elsewhere.Storage);
        // vzdump only takes the "backup=1" mount points: the data of another one would not follow the new container.
        if (disks.FirstOrDefault(d => d.MountPath is not null && !d.IsUnused && !d.MountBackup) is { } excluded)
            return string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_MountNotSaved, excluded.Key, excluded.MountPath);
        return null;
    }

    /// <summary><c>unprivileged</c> value wanted for the new container: the inverse of the current one.</summary>
    public static string TargetFlag(bool currentlyUnprivileged) => currentlyUnprivileged ? "0" : "1";

    /// <summary>Name the original takes after the switch: "name-ancien", cut to remain a hostname (63 characters).</summary>
    public static string OldName(string name)
    {
        var baseName = (name ?? "").Trim();
        var room = 63 - OldSuffix.Length;
        if (baseName.Length > room)
            baseName = baseName[..room].TrimEnd('-', '.');
        return baseName + OldSuffix;
    }

    /// <summary>
    ///     Verification of the restored container before the switch (null: compliant): the right mode (<c>unprivileged</c>), the same hostname, as many
    ///     network cards and mount points, the same memory size.
    /// </summary>
    public static string? Mismatch(IReadOnlyDictionary<string, string> original, IReadOnlyDictionary<string, string> restored, string wantedFlag)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(restored);
        var flag = restored.GetValueOrDefault("unprivileged") == "1" ? "1" : "0";
        if (flag != wantedFlag)
            return Messages.Convert_Mismatch_Flag;
        if (!string.Equals(original.GetValueOrDefault("hostname"), restored.GetValueOrDefault("hostname"), StringComparison.Ordinal))
            return Messages.Convert_Mismatch_Name;
        if (!restored.ContainsKey("rootfs"))
            return Messages.Convert_Mismatch_Rootfs;
        if (Count(original, "net") != Count(restored, "net") || Count(original, "mp") != Count(restored, "mp"))
            return Messages.Convert_Mismatch_Devices;
        return original.GetValueOrDefault("memory") == restored.GetValueOrDefault("memory") ? null : Messages.Convert_Mismatch_Memory;
    }

    private static int Count(IReadOnlyDictionary<string, string> config, string prefix) =>
        config.Keys.Count(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.Length > prefix.Length && char.IsDigit(k[prefix.Length]));
}
