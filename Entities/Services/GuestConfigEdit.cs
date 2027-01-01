using System.Globalization;

namespace Entities.Services;

/// <summary>Pure cores of the modification of configured resources: rewriting a network card, hot apply.</summary>
public static class GuestConfigEdit
{
    /// <summary>Size of a disk grown by <paramref name="addGb" /> GiB, as Proxmox takes it (largest whole unit); null if its size is unknown.</summary>
    public static string? GrownSize(long? currentBytes, int addGb)
    {
        if (currentBytes is not > 0)
            return null;
        var total = currentBytes.Value + ((long)addGb << 30);
        var (size, unit) = total % (1L << 30) == 0 ? (total >> 30, "G") : total % (1L << 20) == 0 ? (total >> 20, "M") : ((total + 1023) >> 10, "K");
        return size.ToString(CultureInfo.InvariantCulture) + unit;
    }

    /// <summary>
    ///     Proxmox network card ("virtio=BC:24:..,bridge=vmbr0,firewall=1,tag=20", or "name=eth0,bridge=vmbr0,ip=dhcp" for a CT) with another
    ///     bridge and another VLAN: the other options, model and MAC address included, are kept in place.
    /// </summary>
    public static string WithBridgeAndVlan(string value, string bridge, int? vlanTag)
    {
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var bridgeIndex = parts.FindIndex(p => p.StartsWith("bridge=", StringComparison.Ordinal));
        if (bridgeIndex >= 0)
            parts[bridgeIndex] = "bridge=" + bridge;
        else
            parts.Add("bridge=" + bridge);

        var tagIndex = parts.FindIndex(p => p.StartsWith("tag=", StringComparison.Ordinal));
        if (vlanTag is { } tag)
        {
            var text = "tag=" + tag.ToString(CultureInfo.InvariantCulture);
            if (tagIndex >= 0)
                parts[tagIndex] = text;
            else
                parts.Add(text);
        }
        else if (tagIndex >= 0)
            parts.RemoveAt(tagIndex);

        return string.Join(',', parts);
    }

    /// <summary>
    ///     The requested bridge and VLAN are those of the card: a card without a bridge (QEMU "user" network, no bridge) counts as "empty" on
    ///     both sides, so it is not sent back to Proxmox when nothing changes.
    /// </summary>
    public static bool SameBridgeAndVlan(string? currentBridge, int? currentVlan, string? bridge, int? vlan) =>
        (currentBridge ?? "") == (bridge ?? "") && currentVlan == vlan;

    /// <summary>Card of a container with another address (ip=, "dhcp" or CIDR) and/or gateway (gw=, empty: removed); null: option kept.</summary>
    public static string WithIp(string value, string? ip, string? gateway)
    {
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        Replace("ip=", ip);
        Replace("gw=", gateway);
        return string.Join(',', parts);

        void Replace(string prefix, string? wanted)
        {
            if (wanted is null)
                return;
            var index = parts.FindIndex(p => p.StartsWith(prefix, StringComparison.Ordinal));
            if (wanted.Length == 0)
            {
                if (index >= 0)
                    parts.RemoveAt(index);
            }
            else if (index >= 0)
                parts[index] = prefix + wanted;
            else
                parts.Add(prefix + wanted);
        }
    }

    /// <summary>
    ///     RAM to write (MiB): "8192", or the named form of Proxmox VE 8 and 9 kept with its other options ("current=4096,max=65536" becomes
    ///     "current=8192,max=65536"): writing the number alone would erase the hotplug maximum.
    /// </summary>
    public static string WithMemory(string? current, long memoryMb)
    {
        var value = memoryMb.ToString(CultureInfo.InvariantCulture);
        if (current is null || !current.Contains('=', StringComparison.Ordinal))
            return value;
        var parts = current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var index = parts.FindIndex(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("current=", StringComparison.Ordinal));
        if (index >= 0)
            parts[index] = "current=" + value;
        else
            parts.Insert(0, "current=" + value);
        return string.Join(',', parts);
    }

    /// <summary>
    ///     Is a disk added to a VM hot-plugged? Yes if "disk" is in hotplug (Proxmox: "network,disk,usb" by default, "1" is its alias, "0"
    ///     turns everything off); otherwise it waits for the next restart.
    /// </summary>
    public static bool DiskHotplug(string? hotplug) =>
        hotplug is null or "1" || hotplug.Split(',', StringSplitOptions.TrimEntries).Contains("disk");

    /// <summary>
    ///     What applies live. QEMU VM: never sockets or cores (Proxmox puts them pending even with "cpu" in hotplug, which only plugs the
    ///     active vCPUs, "vcpus"); RAM if "memory" is in hotplug AND NUMA is enabled; otherwise at the next restart. Container: everything
    ///     applies live.
    /// </summary>
    public static (bool Cpu, bool Memory) Hotplug(bool container, string? hotplug, bool numa)
    {
        if (container)
            return (true, true);
        var options = (hotplug ?? "network,disk,usb").Split(',', StringSplitOptions.TrimEntries);
        // hotplug=1: all the historical options (network, disk, usb), not cpu or memory.
        return (false, options.Contains("memory") && numa);
    }
}
