using Entities.Models;

namespace Entities.Services;

/// <summary>VNet filter of the inventory: SDN VNets where each VM has a card, from a reading of the Network report. Pure core, tested.</summary>
public static class GuestVnetRules
{
    /// <summary>Number of VMs and containers plugged into each VNet, from <see cref="Of" />.</summary>
    public static IReadOnlyDictionary<string, int> CountPerVnet(IEnumerable<GuestVnetsDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.SelectMany(g => g.Vnets.Distinct(StringComparer.Ordinal)).GroupBy(v => v, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
    }

    /// <summary>
    ///     VNets of each VM: bridges of its cards that are SDN VNets of the datacenter (a classic bridge such as vmbr0 is not one), without
    ///     duplicates, sorted; a VM without a card on a VNet or a MAC is not listed.
    /// </summary>
    public static IReadOnlyList<GuestVnetsDto> Of(NetworkDatacenterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var vnets = facts.Vnets.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. facts.Guests
                .Select(g => new GuestVnetsDto(g.VmId,
                    [.. g.Nics.Select(n => n.Bridge).OfType<string>().Where(vnets.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)])
                {
                    Macs = [.. g.Nics.Where(n => !string.IsNullOrWhiteSpace(n.Mac)).Select(n => new GuestMac(n.Key, n.Mac!))]
                })
                .Where(g => g.Vnets.Count > 0 || g.Macs.Count > 0)
        ];
    }
}
