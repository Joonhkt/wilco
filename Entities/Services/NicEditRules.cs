using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Edit the NIC" and "Remove the card" (VM page): valid netN key, new configuration line (the unknown
///     options of the current line are kept), keys to delete on removal. Pure core, tested.
/// </summary>
public static class NicEditRules
{
    /// <summary>NIC models of a VM that an edit accepts (those of adding, and e1000e).</summary>
    public static readonly IReadOnlyList<string> Models = [.. NicAddRules.Models, "e1000e"];

    /// <summary>Lowest and highest MTU of a virtio NIC (Proxmox: 576 to 65520); 1: that of the bridge.</summary>
    public const int MinMtu = 576;

    public const int MaxMtu = 65520;

    /// <summary>Highest accepted rate, in MB/s.</summary>
    public const int MaxRateMbps = 100_000;

    /// <summary>True for "net0" to "net31".</summary>
    public static bool IsKey(string? key) =>
        key is { Length: > 3 } && key.StartsWith("net", StringComparison.Ordinal)
        && int.TryParse(key.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index <= NicAddRules.MaxIndex
        && key == "net" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>MAC address written as six hexadecimal bytes separated by ":", unicast (the multicast bit of the first byte at 0).</summary>
    public static bool IsUnicastMac(string? mac)
    {
        var parts = (mac ?? "").Split(':');
        if (parts.Length != 6 || parts.Any(p => p.Length != 2 || !p.All(Uri.IsHexDigit)))
            return false;
        return (Convert.ToInt32(parts[0], 16) & 1) == 0;
    }

    /// <summary>Six hexadecimal bytes separated by ":" (unicast or not): the value of the model of a NIC.</summary>
    public static bool IsMac(string? value)
    {
        var parts = (value ?? "").Split(':');
        return parts.Length == 6 && parts.All(p => p.Length == 2 && p.All(Uri.IsHexDigit));
    }

    /// <summary>
    ///     Value of "rate" to write. The form shows the rounded rate (12.5 → 13): requesting it as is leaves the current
    ///     (decimal) value in place; another value replaces it, none removes it.
    /// </summary>
    private static string? RateValue(string? currentRate, int? requested)
    {
        if (requested is not { } wanted)
            return null;
        return double.TryParse(currentRate, NumberStyles.Float, CultureInfo.InvariantCulture, out var current) && current > 0
               && Math.Max(1, (int)Math.Round(current, MidpointRounding.AwayFromZero)) == wanted
            ? currentRate
            : wanted.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Key of the first NIC (netN) of <paramref name="config" /> that carries this MAC (case-insensitive), other than <paramref name="exceptKey" />; null if none.</summary>
    public static string? CardWithMac(IReadOnlyDictionary<string, string> config, string mac, string? exceptKey = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        return string.IsNullOrEmpty(mac) ? null
            : config.Where(p => p.Key != exceptKey && IsKey(p.Key) && p.Value.Contains(mac, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).FirstOrDefault();
    }

    /// <summary>The card of this line is the one the window showed, by its MAC address (null: nothing shown).</summary>
    public static bool IsShown(string line, string? shownMac) => string.IsNullOrEmpty(shownMac) || !ChangesMac(line, shownMac);

    /// <summary>The request changes the MAC of the NIC: an entered MAC that is not already that of the current line (case-insensitive).</summary>
    public static bool ChangesMac(string currentLine, string? requestedMac) =>
        !string.IsNullOrEmpty(requestedMac) && !(currentLine ?? "").Contains(requestedMac, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     New line of the NIC: model (and MAC) for a VM, network, VLAN, firewall, rate, MTU; the order of the current options is kept,
    ///     unknown options too. <paramref name="current" />: the current line ("virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20").
    /// </summary>
    public static string Value(GuestType type, string current, UpdateNetworkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pairs = TextRules.CommaList(current)
            .Select(p => p.Split('=', 2)).Select(p => (Key: p[0], Value: p.Length > 1 ? p[1] : "")).ToList();
        var qemu = type == GuestType.Qemu;
        if (qemu)
        {
            // The model carries the MAC: "virtio=BC:24:…"; another model or another MAC replaces this first option.
            // A valid model outside the list (e1000-82545em, pcnet…) is recognised by its value: a MAC.
            var first = pairs.FindIndex(p => Models.Contains(p.Key, StringComparer.Ordinal));
            if (first < 0 && pairs.Count > 0 && IsMac(pairs[0].Value))
                first = 0;
            if (first >= 0)
            {
                var model = string.IsNullOrEmpty(request.Model) ? pairs[first].Key : request.Model;
                var mac = string.IsNullOrEmpty(request.Mac) ? pairs[first].Value : request.Mac.ToUpperInvariant();
                pairs[first] = (model, mac);
            }
        }

        DiskEditRules.Set(pairs, "bridge", request.Bridge);
        DiskEditRules.Set(pairs, "tag", request.VlanTag?.ToString(CultureInfo.InvariantCulture));
        DiskEditRules.Set(pairs, "firewall", request.Firewall ? "1" : null);
        DiskEditRules.Set(pairs, "rate", RateValue(pairs.Find(p => p.Key == "rate").Value, request.RateMbps));
        // MTU: virtio of a VM, or NIC of a container; another model ignores it (Proxmox refuses it).
        var takesMtu = !qemu || pairs.Any(p => p.Key == "virtio");
        DiskEditRules.Set(pairs, "mtu", takesMtu ? request.Mtu?.ToString(CultureInfo.InvariantCulture) : null);
        return string.Join(',', pairs.Select(p => p.Value.Length == 0 ? p.Key : $"{p.Key}={p.Value}"));
    }

    /// <summary>
    ///     NICs without "firewall=1": Proxmox creates no chain for them, the VM rules filter nothing for them. "netN"
    ///     keys sorted by number, with their current line.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> WithoutFirewall(IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return
        [
            .. config.Where(p => IsKey(p.Key) && !Pairs(p.Value).Any(o => o is ("firewall", "1")))
                .OrderBy(p => int.Parse(p.Key.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture))
        ];
    }

    /// <summary>The NIC line with "firewall=1", the order and the other options kept.</summary>
    public static string WithFirewall(string line)
    {
        var pairs = Pairs(line);
        DiskEditRules.Set(pairs, "firewall", "1");
        return string.Join(',', pairs.Select(p => p.Value.Length == 0 ? p.Key : $"{p.Key}={p.Value}"));
    }

    private static List<(string Key, string Value)> Pairs(string? line) =>
        TextRules.CommaList(line)
        .Select(p => p.Split('=', 2)).Select(p => (Key: p[0], Value: p.Length > 1 ? p[1] : "")).ToList();

    /// <summary>
    ///     Keys to delete when removing a NIC: its own, and "ipconfigN" of a VM if it exists (cloud-init setting of this NIC, pointless
    ///     once the NIC is gone).
    /// </summary>
    public static string DeleteList(string key, IEnumerable<string> configKeys)
    {
        ArgumentNullException.ThrowIfNull(configKeys);
        var ip = "ipconfig" + key[3..];
        return configKeys.Contains(ip, StringComparer.Ordinal) ? $"{key},{ip}" : key;
    }
}
