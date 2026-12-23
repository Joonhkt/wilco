using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>A volume mounted in a VM, seen by the QEMU agent.</summary>
internal sealed record GuestFileSystem(string Mount, string? Type, long TotalBytes, long UsedBytes);

/// <summary>
///     Volumes of a VM read by the QEMU agent: <c>agent/get-fsinfo</c> → <c>{ result: [ { name, mountpoint, type, total-bytes, used-bytes,
///     disk: [...] } ] }</c> (Linux: "/", "/var"; Windows: "C:\"). Discarded: volumes without a size, pseudo filesystems (tmpfs, overlay,
///     squashfs), CD and DVD (CDFS, UDF, iso9660, full by nature), Windows volumes without a letter ("System Reserved") and duplicate mounts;
///     sorted by mount point.
/// </summary>
internal static class GuestFsParser
{
    private static readonly HashSet<string> _Pseudo = new(StringComparer.OrdinalIgnoreCase)
    {
        "tmpfs", "devtmpfs", "overlay", "squashfs", "proc", "sysfs", "cgroup", "cgroup2", "iso9660", "udf", "cdfs", "autofs", "efivarfs"
    };

    public static IReadOnlyList<GuestFileSystem> FromAgent(JsonElement data)
    {
        var list = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("result", out var result) ? result : data;
        if (list.ValueKind != JsonValueKind.Array)
            return [];

        var volumes = new List<GuestFileSystem>();
        foreach (var fs in PveJson.Objects(list))
        {
            var mount = JsonRead.Str(fs, "mountpoint");
            var type = JsonRead.Str(fs, "type");
            if (string.IsNullOrWhiteSpace(mount) || !IsPath(mount) || (type is not null && _Pseudo.Contains(type))
                || JsonRead.Long(fs, "total-bytes") is not { } total || total <= 0)
                continue;
            var used = JsonRead.Long(fs, "used-bytes") ?? 0;
            if (volumes.Any(v => string.Equals(v.Mount, mount, StringComparison.Ordinal)))
                continue;
            volumes.Add(new GuestFileSystem(mount, type, total, Math.Clamp(used, 0, total)));
        }

        return [.. volumes.OrderBy(v => v.Mount, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Real mount point: Linux path ("/var") or Windows path ("C:\", "D:\Données"); not a volume name ("System Reserved").</summary>
    private static bool IsPath(string mount) =>
        mount.StartsWith('/') || (mount.Length >= 2 && char.IsAsciiLetter(mount[0]) && mount[1] == ':');
}
