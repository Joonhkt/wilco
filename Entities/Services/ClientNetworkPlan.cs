using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;

namespace Entities.Services;

/// <summary>A zone of a client's network: its rank (1 to 3), its display name and the suffix of its VNet.</summary>
public sealed record ClientZone(ClientVlanRole Role, string Name, string Suffix);

/// <summary>
///     Addressing plan of the clients, set in Settings › Clients (pure core, tested): 3 zones (name and suffix), VLAN base and range
///     prefix. For client number CC (0 to 99) and zone Z (1 to 3): VLAN <c>base + 10 × CC + Z</c>, VNet <c>suffixeCC</c> (8 characters at
///     most for Proxmox), range <c>A.(B + Z).CC.0/24</c> and gateway <c>.1</c>, where <c>A.B</c> is the prefix.
/// </summary>
/// <param name="Zones">The 3 zones, in order (1: firewall, 2: application, 3: database).</param>
/// <param name="VlanBase">Base of the VLANs.</param>
/// <param name="Prefix">Prefix of the ranges ("172.16").</param>
public sealed record ClientNetworkPlan(IReadOnlyList<ClientZone> Zones, int VlanBase, string Prefix)
{
    /// <summary>Separator of the zones in the setting.</summary>
    public const char ZoneSeparator = ';';

    /// <summary>Separator between the name and the suffix of a zone.</summary>
    public const char FieldSeparator = ':';

    /// <summary>Available zones (exactly 3 for now).</summary>
    public const int ZoneCount = 3;

    /// <summary>Maximum length of a zone name.</summary>
    public const int NameMax = 30;

    /// <summary>Maximum length of a suffix: with the 2 digits of the CC number, the VNet fits in 8 characters.</summary>
    public const int SuffixMax = 6;

    /// <summary>Default plan: zones "Security", "Front", "Back" (sec, front, back), VLANs 2000 + …, ranges 172.16 + Z.</summary>
    public static ClientNetworkPlan Default { get; } = From(ClientsSettings.NetworkZones.Default, long.Parse(ClientsSettings.NetworkVlanBase.Default,
        CultureInfo.InvariantCulture), ClientsSettings.NetworkPrefix.Default);

    /// <summary>Plan read from the settings; an unreadable value (refused on input) gives the default one.</summary>
    public static ClientNetworkPlan From(string? zones, long vlanBase, string? prefix)
    {
        var parsed = ZonesError(zones) is null ? ParseZones(zones!) : ParseZones(ClientsSettings.NetworkZones.Default);
        var vlan = vlanBase is >= 0 and <= MaxVlanBase ? (int)vlanBase : int.Parse(ClientsSettings.NetworkVlanBase.Default, CultureInfo.InvariantCulture);
        var text = PrefixError(prefix) is null ? prefix!.Trim() : ClientsSettings.NetworkPrefix.Default;
        return new ClientNetworkPlan(parsed, vlan, text);
    }

    /// <summary>Highest VLAN base: the last VLAN (number 99, zone 3) stays under 4094.</summary>
    public const int MaxVlanBase = 4094 - (ClientEnvironmentRules.MaxCc * 10 + ZoneCount);

    /// <summary>Zones of the setting: "name:suffix" separated by ";", exactly 3, suffixes lowercase and distinct; null if all is well.</summary>
    public static string? ZonesError(string? text)
    {
        var entries = (text ?? "").Split(ZoneSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length != ZoneCount)
            return string.Format(CultureInfo.CurrentCulture, Messages.ClientNetwork_Zones_Count, ZoneCount);
        var suffixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var parts = entry.Split(FieldSeparator, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length is 0 or > NameMax || parts[0].Any(char.IsControl) || !IsSuffix(parts[1]) || !suffixes.Add(parts[1]))
                return string.Format(CultureInfo.CurrentCulture, Messages.ClientNetwork_Zones_Entry, entry, SuffixMax);
        }

        return null;
    }

    /// <summary>
    ///     Prefix of the ranges: two bytes "A.B" without a leading zero ("010" is read as octal elsewhere), B + 3 at most 255; null if all is well.
    /// </summary>
    public static string? PrefixError(string? text)
    {
        var parts = (text ?? "").Trim().Split('.');
        return parts.Length == 2 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && (p.Length == 1 || p[0] != '0'))
                                 && int.Parse(parts[0], CultureInfo.InvariantCulture) is > 0 and <= 255
                                 && int.Parse(parts[1], CultureInfo.InvariantCulture) <= 255 - ZoneCount
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.ClientNetwork_Prefix_Invalid, text);
    }

    /// <summary>Zone of a rank.</summary>
    public ClientZone Zone(ClientVlanRole role) => Zones.FirstOrDefault(z => z.Role == role) ?? new ClientZone(role, role.ToString(), role.ToString().ToLowerInvariant());

    /// <summary>First VLAN of the clients (number 0, zone 1).</summary>
    public int FirstTag => VlanBase + 1;

    /// <summary>Last VLAN of the clients (number 99, zone 3).</summary>
    public int LastTag => VlanBase + ClientEnvironmentRules.MaxCc * 10 + ZoneCount;

    /// <summary>VLAN of a zone of the client.</summary>
    public int Tag(int cc, ClientVlanRole role) => VlanBase + cc * 10 + (int)role;

    /// <summary>CC number and zone of a client VLAN (base + 10 × CC + Z, Z = 1, 2 or 3), or null for any other VLAN.</summary>
    public (int Cc, ClientVlanRole Role)? ParseTag(int? tag)
    {
        if (tag is not { } value || value < FirstTag || value > LastTag)
            return null;
        var offset = value - VlanBase;
        return (offset % 10) is >= 1 and <= ZoneCount ? (offset / 10, (ClientVlanRole)(offset % 10)) : null;
    }

    /// <summary>VNet of a zone of the client: suffix and 2-digit number ("front10").</summary>
    public string Vnet(int cc, ClientVlanRole role) => string.Create(CultureInfo.InvariantCulture, $"{Zone(role).Suffix}{cc:00}");

    /// <summary>Range of a zone of the client ("172.18.10.0/24").</summary>
    public string Cidr(int cc, ClientVlanRole role) => Address(cc, role, 0) + "/24";

    /// <summary>Gateway of a zone of the client ("172.18.10.1").</summary>
    public string Gateway(int cc, ClientVlanRole role) => Address(cc, role, 1);

    /// <summary>Address of a host in the client's zone.</summary>
    public string Address(int cc, ClientVlanRole role, int host)
    {
        var parts = Prefix.Split('.');
        var second = int.Parse(parts[1], CultureInfo.InvariantCulture) + (int)role;
        return string.Create(CultureInfo.InvariantCulture, $"{parts[0]}.{second}.{cc}.{host}");
    }

    private static bool IsSuffix(string text) =>
        text.Length is > 0 and <= SuffixMax && char.IsAsciiLetterLower(text[0]) && text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));

    private static List<ClientZone> ParseZones(string text) =>
    [
        .. text.Split(ZoneSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select((entry, i) => entry.Split(FieldSeparator, StringSplitOptions.TrimEntries) is [var name, var suffix]
                ? new ClientZone((ClientVlanRole)(i + 1), name, suffix)
                : new ClientZone((ClientVlanRole)(i + 1), entry, entry))
    ];
}
