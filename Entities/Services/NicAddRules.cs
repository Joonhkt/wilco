using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>"Add a network device" (VM page): free netN key and configuration line of the new NIC. Pure core, tested.</summary>
public static class NicAddRules
{
    /// <summary>Last NIC number accepted by Proxmox (net0 to net31).</summary>
    public const int MaxIndex = 31;

    public const string DefaultModel = "virtio";

    /// <summary>NIC models of a VM offered; the first is the default one.</summary>
    public static readonly IReadOnlyList<string> Models = [DefaultModel, "e1000", "vmxnet3", "rtl8139"];

    /// <summary>First free number among the configuration keys ("net1" if net0 exists); null: net0 to net31 are taken.</summary>
    public static string? NextKey(IEnumerable<string> configKeys)
    {
        ArgumentNullException.ThrowIfNull(configKeys);
        var used = configKeys.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i <= MaxIndex; i++)
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"net{i}");
            if (!used.Contains(key))
                return key;
        }

        return null;
    }

    /// <summary>
    ///     Interface name of a container for the new NIC: "eth" + the number of the key, or the first free "ethN" if this name is already
    ///     taken by another NIC (<paramref name="existingLines" />: current netN lines).
    /// </summary>
    public static string LxcName(string key, IEnumerable<string> existingLines)
    {
        ArgumentNullException.ThrowIfNull(existingLines);
        var taken = existingLines
            .Select(l => l.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(p => p.StartsWith("name=", StringComparison.Ordinal)))
            .Where(p => p is not null)
            .Select(p => p![5..])
            .ToHashSet(StringComparer.Ordinal);
        var wanted = "eth" + key[3..];
        for (var i = 0; taken.Contains(wanted); i++)
            wanted = string.Create(CultureInfo.InvariantCulture, $"eth{i}");
        return wanted;
    }

    /// <summary>
    ///     Line of the new NIC: VM "virtio,bridge=vmbr0,firewall=1,tag=20" (Proxmox draws the MAC address); container
    ///     "name=eth1,bridge=vmbr0,firewall=1,tag=20,ip=dhcp".
    /// </summary>
    public static string Value(GuestType type, string? lxcName, string bridge, int? vlanTag, string? model, bool firewall)
    {
        var parts = new List<string>();
        parts.Add(type == GuestType.Lxc ? "name=" + lxcName : string.IsNullOrEmpty(model) ? DefaultModel : model);
        parts.Add("bridge=" + bridge);
        if (firewall)
            parts.Add("firewall=1");
        if (vlanTag is { } tag)
            parts.Add("tag=" + tag.ToString(CultureInfo.InvariantCulture));
        if (type == GuestType.Lxc)
            parts.Add("ip=dhcp");
        return string.Join(',', parts);
    }
}
