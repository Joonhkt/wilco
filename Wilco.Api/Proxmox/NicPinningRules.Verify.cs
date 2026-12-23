using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Interface that holds a card before its pinning (bridge or bond that lists it), and its address (null: without an address).</summary>
internal sealed record NicPinHolder(string Iface, string? Address);

/// <summary>Pre-reboot check of a pinning: what was verified (job log) and the first problem (null: all is in order).</summary>
internal sealed record NicPinVerdict(IReadOnlyList<string> Checked, string? Problem)
{
    public bool Ok => Problem is null;
}

internal static partial class NicPinningRules
{
    private static readonly string[] _AddressKeys = ["address", "address6", "gateway", "gateway6", "netmask"];

    /// <summary>
    ///     Judges the output of "nic-pin-verify card:name" (pre-reboot check): a .link created for the MAC address of the original card
    ///     with the target name, no .link giving that name to another card, name not already active; /etc/network/interfaces only differs from the
    ///     backup by the card → name renaming (addresses and gateways intact, no line mentioning the card any more); SDN: same rule.
    /// </summary>
    public static NicPinVerdict Verify(IEnumerable<string> lines, string from, string to)
    {
        var list = lines.Select(l => l.TrimEnd('\r')).ToList();
        string? Value(string key) => list.FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];
        List<string> Values(string key) => [.. list.Where(l => l.StartsWith(key + "=", StringComparison.Ordinal)).Select(l => l[(key.Length + 1)..])];

        var done = new List<string>();
        NicPinVerdict Ko(string problem) => new(done, problem);
        if (Value("backup") is null || Value("mac") is not { Length: > 0 } mac)
            return Ko(Messages.NicPinVerify_NoBackup);

        var links = Values("link").Select(l => l.Split(' ', 3)).Where(p => p.Length == 3).ToList();
        if (links.FirstOrDefault(p => !string.Equals(p[1], mac, StringComparison.OrdinalIgnoreCase)) is { } other)
            return Ko(F(Messages.NicPinVerify_LinkOtherMac, to, other[1]));
        if (links.FirstOrDefault(p => p[0] is "new" or "fixed") is not { } created)
            return Ko(F(Messages.NicPinVerify_NoLink, mac, to));
        // Stale .link already there (same file) corrected, only its MACAddress= line changed.
        if (created[0] == "fixed" && Values("linkold").Concat(Values("linknew")).FirstOrDefault(l => !l.StartsWith("MACAddress=", StringComparison.Ordinal)) is { } line)
            return Ko(F(Messages.NicPinVerify_LinkOtherLine, line.Trim()));
        if (created[0] == "fixed" && Values("linknew").Count != 1)
            return Ko(F(Messages.NicPinVerify_NoLink, mac, to));
        done.Add(F(created[0] == "fixed" ? Messages.NicPinVerify_LinkFixed : Messages.NicPinVerify_Link, mac, created[2]));

        if (Value("taken") == "1")
            return Ko(F(Messages.NicPinVerify_NameTaken, to));
        done.Add(F(Messages.NicPinVerify_NameFree, to));

        var (old, @new) = (Values("old"), Values("new"));
        if (old.Concat(@new).FirstOrDefault(IsAddressLine) is { } address)
            return Ko(F(Messages.NicPinVerify_AddressChanged, address.Trim()));
        if (Unrenamed(old, @new, from, to) is { } changed)
            return Ko(F(Messages.NicPinVerify_OtherLine, changed.Trim()));
        if (!int.TryParse(Value("left"), NumberStyles.None, CultureInfo.InvariantCulture, out var left) || left > 0)
            return Ko(F(Messages.NicPinVerify_Left, from));
        done.Add(F(Messages.NicPinVerify_Renamed, old.Count));
        done.Add(Messages.NicPinVerify_Address);

        if (Unrenamed(Values("sdnold"), Values("sdnnew"), from, to) is { } sdn)
            return Ko(F(Messages.NicPinVerify_SdnOther, sdn.Trim()));
        done.Add(F(Messages.NicPinVerify_Sdn, Values("sdnold").Count));
        // /etc/network/interfaces.d (including "sdn", hardcoded card.N VLANs): same rule, no file gone, nothing left on the card.
        if (Value("ifdgone") is { } gone)
            return Ko(F(Messages.NicPinVerify_IfdOther, gone));
        if (Unrenamed(Values("ifdold"), Values("ifdnew"), from, to) is { } ifd)
            return Ko(F(Messages.NicPinVerify_IfdOther, ifd.Trim()));
        if (Value("ifdleft") is { } ifdLeft && (!int.TryParse(ifdLeft, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n > 0))
            return Ko(F(Messages.NicPinVerify_Left, from));
        done.Add(F(Messages.NicPinVerify_Ifd, Values("ifdold").Count));
        return new NicPinVerdict(done, null);
    }

    /// <summary>
    ///     Reading of "nic-pin-verify" after the node has come back: each link recorded before the pinning (card.N VLANs, SDN
    ///     bridges; "vlan=name expected-bridge state bridge") exists under its new name, is active (UP) and stays in its bridge. Without the backup
    ///     read again: failure (the record is missing, nothing proves the VNets came back).
    /// </summary>
    public static NicPinVerdict LinksBack(IEnumerable<string> lines)
    {
        var list = lines.Select(l => l.TrimEnd('\r')).ToList();
        if (!list.Any(l => l.StartsWith("backup=", StringComparison.Ordinal)))
            return new NicPinVerdict([], Messages.NicPinVerify_NoBackup);
        var links = list.Where(l => l.StartsWith("vlan=", StringComparison.Ordinal)).Select(l => l[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 4).ToList();
        foreach (var link in links)
        {
            if (link[2] != "UP")
                return new NicPinVerdict([], F(Messages.NicPinBack_Link, link[0], link[2]));
            if (link[1] != "-" && link[3] != link[1])
                return new NicPinVerdict([], F(Messages.NicPinBack_LinkBridge, link[0], link[1]));
        }

        return new NicPinVerdict([F(Messages.NicPinBack_Links, links.Count)], null);
    }

    /// <summary>Bridges and bonds that list the card (bridge_ports, slaves), with their address: read again after the reboot.</summary>
    public static IReadOnlyList<NicPinHolder> Holders(JsonElement network, string card) =>
    [
        .. PveJson.Objects(network).Where(i => Text(i, "iface") is not null && (Ports(i, "bridge_ports").Contains(card) || Ports(i, "slaves").Contains(card)))
            .Select(i => new NicPinHolder(Text(i, "iface")!, Text(i, "cidr") ?? Text(i, "address")))
    ];

    /// <summary>
    ///     Reading after the reboot: the card has the target name and is active, the old name is gone, each bridge or bond that listed it
    ///     is active, lists it under its new name and keeps its address (the node's IP). Null: all is in order; otherwise the problem.
    /// </summary>
    public static string? AfterReboot(JsonElement network, string from, string to, IReadOnlyList<NicPinHolder> holders)
    {
        var items = PveJson.Objects(network).Where(i => Text(i, "iface") is not null).ToDictionary(i => Text(i, "iface")!, StringComparer.Ordinal);
        if (items.ContainsKey(from) || !items.TryGetValue(to, out var card) || (holders.Count > 0 && !Active(card)))
            return F(Messages.NicPinBack_Card, to);
        foreach (var holder in holders)
        {
            if (!items.TryGetValue(holder.Iface, out var item) || !Active(item) || !(Ports(item, "bridge_ports").Contains(to) || Ports(item, "slaves").Contains(to)))
                return F(Messages.NicPinBack_Bridge, holder.Iface, to);
            if (holder.Address is { } address && (Text(item, "cidr") ?? Text(item, "address")) != address)
                return F(Messages.NicPinBack_Address, holder.Iface, address);
        }

        return null;
    }

    /// <summary>Replaces the card with its new name, as a whole word ("ens18.100" → "nic0.100", never "ens180").</summary>
    public static string Rename(string line, string from, string to) =>
        Regex.Replace(line, $@"(?<![A-Za-z0-9_-]){Regex.Escape(from)}(?![A-Za-z0-9_-])", to, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>First changed line that is not a simple renaming (removed and added lines one by one, in order); null otherwise.</summary>
    private static string? Unrenamed(IReadOnlyList<string> old, IReadOnlyList<string> @new, string from, string to)
    {
        for (var i = 0; i < Math.Max(old.Count, @new.Count); i++)
        {
            if (i >= old.Count)
                return @new[i];
            if (i >= @new.Count || old[i] == @new[i] || Rename(old[i], from, to) != @new[i])
                return i < @new.Count && string.IsNullOrWhiteSpace(old[i]) ? @new[i] : old[i];
        }

        return null;
    }

    private static bool IsAddressLine(string line) =>
        line.Trim().Split([' ', '\t'], 2)[0] is var key && _AddressKeys.Contains(key, StringComparer.Ordinal);

    private static IReadOnlyList<string> Ports(JsonElement item, string key) =>
        Text(item, key)?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static bool Active(JsonElement item) =>
        item.TryGetProperty("active", out var active)
        && (active.ValueKind == JsonValueKind.True || (active.ValueKind == JsonValueKind.Number && active.TryGetInt32(out var n) && n == 1));
}
