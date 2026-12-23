using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>State of a VM in the panel of a VLAN.</summary>
public enum VlanGuestState
{
    /// <summary>Running, but no known address (silent agent, NIC without IP): unreachable.</summary>
    Unreachable,

    Running,
    Stopped
}

/// <summary>
///     VLAN block of a site (pure core, tested): state of each VM, VLAN "with a problem" (an unreachable VM), search by number, name
///     (client included), network, gateway, IP or VM name, and display order (VLANs with a problem first, then by number).
/// </summary>
public static class NetworkVlanView
{
    public static VlanGuestState State(NetworkGuestDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (!guest.Running)
            return VlanGuestState.Stopped;
        return string.IsNullOrWhiteSpace(guest.Ip) ? VlanGuestState.Unreachable : VlanGuestState.Running;
    }

    /// <summary>VLAN that matches the search: exact number or prefix, name (client), network, gateway, IP or name of one of its VMs.</summary>
    public static bool Matches(NetworkVlanDto vlan, string? query)
    {
        ArgumentNullException.ThrowIfNull(vlan);
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q))
            return true;
        bool Has(string? text) => text is not null && text.Contains(q, StringComparison.OrdinalIgnoreCase);
        var tag = vlan.Tag?.ToString(CultureInfo.InvariantCulture);
        return (tag is not null && tag.StartsWith(q, StringComparison.Ordinal)) || Has(vlan.Name) || Has(vlan.Network) || Has(vlan.Gateway)
               || vlan.Guests.Any(g => Has(g.Ip) || Has(g.Name));
    }

    /// <summary>VLANs of a site filtered by the search, sorted by number (not "problems first").</summary>
    public static IReadOnlyList<NetworkVlanDto> Filter(IEnumerable<NetworkVlanDto> vlans, string? query) =>
        [.. vlans.Where(v => Matches(v, query))
            .OrderBy(v => v.Tag ?? int.MaxValue)
            .ThenBy(v => v.Name, StringComparer.Ordinal)];

    /// <summary>VMs of the panel: unreachable first, then running, then stopped, by name.</summary>
    public static IReadOnlyList<NetworkGuestDto> Guests(NetworkVlanDto vlan) =>
        [.. vlan.Guests.OrderBy(State).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
}
