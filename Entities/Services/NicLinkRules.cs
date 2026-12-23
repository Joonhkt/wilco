using System.Net;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of "Plug back in" / "Unplug" of a network card: rewriting of the Proxmox <c>netN</c> line with
///     <c>link_down</c> ("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=1", "name=eth0,bridge=vmbr0,ip=10.0.0.5/24" for a
///     container), fixed addresses declared for the NIC, running machines that already carry them.
/// </summary>
public static class NicLinkRules
{
    private const string LinkDown = "link_down=";

    /// <summary>The NIC is unplugged: <c>link_down</c> is 1 (or its Proxmox synonym true, yes, on).</summary>
    public static bool IsLinkDown(string? line) =>
        Parts(line).FirstOrDefault(p => p.StartsWith(LinkDown, StringComparison.Ordinal)) is { } part
        && part[LinkDown.Length..].ToLowerInvariant() is "1" or "true" or "yes" or "on";

    /// <summary>
    ///     The line with <c>link_down=0</c> (plug back in) or <c>link_down=1</c> (unplug), in place of the old value, otherwise at the
    ///     end; model, MAC address and other options kept as is, in the same order.
    /// </summary>
    public static string WithLink(string line, bool connected)
    {
        var parts = Parts(line).ToList();
        var text = LinkDown + (connected ? "0" : "1");
        var index = parts.FindIndex(p => p.StartsWith(LinkDown, StringComparison.Ordinal));
        if (index >= 0)
            parts[index] = text;
        else
            parts.Add(text);
        return string.Join(',', parts);
    }

    /// <summary>
    ///     Fixed addresses declared for the NIC <paramref name="key" /> (net0): its <c>ip=</c> / <c>ip6=</c> for a container, the <c>ipconfig</c> with
    ///     the same number (cloud-init) for a VM; "dhcp", "manual" and "auto" are not addresses. Without mask ("/24").
    /// </summary>
    public static IReadOnlyList<string> CardIps(IReadOnlyDictionary<string, string> config, string key)
    {
        var number = key.StartsWith("net", StringComparison.Ordinal) ? key[3..] : key;
        return Addresses(config.GetValueOrDefault(key), config.GetValueOrDefault("ipconfig" + number));
    }

    /// <summary>All the fixed addresses declared by a machine (its NICs, its cloud-init), without mask.</summary>
    public static IReadOnlyList<string> AllIps(IReadOnlyDictionary<string, string> config) =>
        Addresses([.. config.Where(c => IsCardKey(c.Key, "net") || IsCardKey(c.Key, "ipconfig")).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Value)]);

    /// <summary>
    ///     Running machines that declare one of the addresses of the NIC: the warning of the window when plugging back in. <paramref name="others" />
    ///     : the other running machines of the datacenter (never the machine itself nor a template), with their declared addresses.
    /// </summary>
    public static IReadOnlyList<NicLinkConflictDto> Conflicts(IReadOnlyCollection<string> ips, IEnumerable<(int VmId, string Name, string? Pool, IReadOnlyList<string> Ips)> others)
    {
        ArgumentNullException.ThrowIfNull(ips);
        ArgumentNullException.ThrowIfNull(others);
        return ips.Count == 0
            ? []
            : [.. others.Where(o => o.Ips.Any(ips.Contains)).OrderBy(o => o.VmId).Select(o => new NicLinkConflictDto(o.VmId, o.Name, o.Pool))];
    }

    private static bool IsCardKey(string key, string prefix) =>
        key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.Ordinal) && key[prefix.Length..].All(char.IsAsciiDigit);

    private static List<string> Addresses(params string?[] lines)
    {
        var found = new List<string>();
        foreach (var line in lines)
        {
            foreach (var part in Parts(line))
            {
                var equals = part.IndexOf('=', StringComparison.Ordinal);
                if (equals <= 0 || part[..equals] is not ("ip" or "ip6"))
                    continue;
                var address = part[(equals + 1)..].Split('/')[0];
                if (IPAddress.TryParse(address, out var ip) && ip.ToString() is { } normal && !found.Contains(normal))
                    found.Add(normal);
            }
        }

        return found;
    }

    private static IEnumerable<string> Parts(string? line) =>
        TextRules.CommaList(line);
}
