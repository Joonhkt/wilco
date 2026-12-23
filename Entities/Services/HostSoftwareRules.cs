using System.Globalization;
using System.Text.Json;

namespace Entities.Services;

/// <summary>
///     Vulnerabilities of hosts: a node filed with the VMs under a negative number, and its packages read through the Proxmox API
///     (apt/versions) when the SSH key does not give them.
/// </summary>
public static class HostSoftwareRules
{
    /// <summary>
    ///     Negative and stable number of a node (FNV-1a of its name): never confused with a VM (Proxmox numbers are always positive), nor, in
    ///     practice, with another node of the same datacenter.
    /// </summary>
    public static int NodeKey(string node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var hash = 2166136261u;
        foreach (var c in node)
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return -1 - (int)(hash & 0x3FFFFFFF);
    }

    /// <summary>The number is that of a node (<see cref="NodeKey" />), not of a VM.</summary>
    public static bool IsNode(int vmId) => vmId < 0;

    /// <summary>Debian of a Proxmox VE according to its version (9: Debian 13, 8: Debian 12, 7: Debian 11); null if it is unknown.</summary>
    public static GuestOsRelease? DebianOf(string? pveVersion)
    {
        var major = pveVersion?.Split('.', 2)[0];
        return int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v is >= 7 and <= 9
            ? new GuestOsRelease("debian", (v + 4).ToString(CultureInfo.InvariantCulture), $"Debian GNU/Linux {v + 4}")
            : null;
    }

    /// <summary>
    ///     Answer of GET /nodes/{nœud}/apt/versions: installed Proxmox packages (OldVersion is the version in place, Version the candidate),
    ///     system deduced from pve-manager; null if no package is readable.
    /// </summary>
    public static GuestSoftwareRead? FromAptVersions(JsonElement response)
    {
        var data = response.ValueKind == JsonValueKind.Object && response.TryGetProperty("data", out var inner) ? inner : response;
        if (data.ValueKind != JsonValueKind.Array)
            return null;
        var packages = new List<InstalledPackage>();
        string? manager = null;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || JsonRead.Str(item, "Package") is not { Length: > 0 } name
                || JsonRead.Str(item, "CurrentState") is { } state && state != "Installed"
                || (JsonRead.Str(item, "OldVersion") ?? JsonRead.Str(item, "Version")) is not { Length: > 0 } version)
                continue;
            packages.Add(new InstalledPackage(name, version));
            if (name == "pve-manager")
                manager = version;
        }

        return packages.Count == 0 ? null : GuestSoftwareRead.Empty with { Os = DebianOf(manager), Manager = "dpkg", Packages = packages };
    }
}
