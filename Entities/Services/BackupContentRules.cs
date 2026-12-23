using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Content of a backup before it is restored: name, vCPU, RAM, system, disks and network cards read from the
///     configuration returned by <c>vzdump/extractconfig</c> (qemu-server.conf or pct.conf). Snapshots ("[name]" sections),
///     CD drives and "#" lines are ignored. Pure core, tested.
/// </summary>
public static partial class BackupContentRules
{
    public static BackupContentDto Parse(string? config)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var disks = new List<BackupContentDisk>();
        var nics = new List<BackupContentNic>();
        foreach (var line in BackupConfigLines.Head(config))
        {
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (DiskKeyRegex().IsMatch(key))
            {
                if (Disk(key, value) is { } disk)
                    disks.Add(disk);
            }
            else if (NicKeyRegex().IsMatch(key))
            {
                if (Nic(key, value) is { } nic)
                    nics.Add(nic);
            }
            else
                values.TryAdd(key, value);
        }

        return new BackupContentDto
        {
            Name = values.GetValueOrDefault("name") ?? values.GetValueOrDefault("hostname"),
            Cores = Int(values.GetValueOrDefault("cores")),
            Sockets = Int(values.GetValueOrDefault("sockets")),
            MemoryMb = long.TryParse(values.GetValueOrDefault("memory"), NumberStyles.None, CultureInfo.InvariantCulture, out var mb) ? mb : null,
            OsType = values.GetValueOrDefault("ostype"),
            Disks = disks,
            Nics = nics
        };
    }

    /// <summary>Total vCPU (sockets × cores, 1 core by default like Proxmox); null without cores or sockets.</summary>
    public static int? Vcpus(BackupContentDto content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Cores is null && content.Sockets is null ? null : (content.Cores ?? 1) * (content.Sockets ?? 1);
    }

    private static BackupContentDisk? Disk(string key, string value)
    {
        var parts = value.Split(',');
        var options = Options(parts.Skip(1));
        if (options.GetValueOrDefault("media") == "cdrom" || parts[0] == "none")
            return null;
        var volume = parts[0].Contains('=', StringComparison.Ordinal) ? options.GetValueOrDefault("volume") ?? "" : parts[0];
        var colon = volume.IndexOf(':', StringComparison.Ordinal);
        // Bind mount point ("/srv/data,mp=/data"): not a storage volume.
        if (colon <= 0)
            return null;
        return new BackupContentDisk(key, volume[..colon], options.GetValueOrDefault("size"), options.GetValueOrDefault("backup") == "0");
    }

    private static BackupContentNic? Nic(string key, string value)
    {
        var parts = value.Split(',');
        var options = Options(parts);
        if (options.GetValueOrDefault("bridge") is not { Length: > 0 } bridge)
            return null;
        // VM: "virtio=BC:24:…,bridge=vmbr0" (model before "="); container: "name=eth0,bridge=vmbr0,hwaddr=…".
        var model = options.GetValueOrDefault("name") ?? parts[0].Split('=')[0];
        return new BackupContentNic(key, model, bridge, Int(options.GetValueOrDefault("tag")));
    }

    private static Dictionary<string, string> Options(IEnumerable<string> parts)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
                options.TryAdd(part[..eq].Trim(), part[(eq + 1)..].Trim());
        }

        return options;
    }

    private static int? Int(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    [GeneratedRegex(@"^(ide|sata|scsi|virtio)\d+$|^efidisk0$|^tpmstate0$|^rootfs$|^mp\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex DiskKeyRegex();

    [GeneratedRegex(@"^net\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex NicKeyRegex();
}
