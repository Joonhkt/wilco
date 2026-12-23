using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Networks that a VM card can join (pure core, tested): the SDN VNets of the datacenter (alias, carried VLAN, subnets), then the
///     Linux or OVS bridges of the VM's node, each by name. A VNet carries its VLAN: the card that joins it has none.
/// </summary>
public static class GuestNetworkChoices
{
    public static IReadOnlyList<NetworkChoiceDto> Build(IEnumerable<NetworkVnet> vnets, IEnumerable<NetworkVnetSubnet> subnets,
        IEnumerable<NodeInterfaceDto> interfaces)
    {
        ArgumentNullException.ThrowIfNull(vnets);
        ArgumentNullException.ThrowIfNull(subnets);
        ArgumentNullException.ThrowIfNull(interfaces);
        var cidrs = subnets.GroupBy(s => s.Vnet, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(s => s.Cidr).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        var sdn = vnets.DistinctBy(v => v.Name, StringComparer.Ordinal)
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .Select(v => new NetworkChoiceDto
            {
                Name = v.Name, Kind = NetworkChoiceKind.Vnet, Alias = TextRules.NullIfBlank(v.Alias), Tag = v.Tag,
                Subnets = cidrs.GetValueOrDefault(v.Name) ?? []
            });
        var bridges = interfaces.Where(i => i.Type is "bridge" or "OVSBridge")
            .DistinctBy(i => i.Name, StringComparer.Ordinal)
            .OrderBy(i => i.Name, StringComparer.Ordinal)
            .Select(i => new NetworkChoiceDto
            {
                Name = i.Name, Kind = NetworkChoiceKind.Bridge, VlanAware = i.VlanAware, Comment = i.Comments,
                Subnets = i.Cidr is { Length: > 0 } cidr ? [cidr] : []
            });
        return [.. sdn, .. bridges];
    }

    /// <summary>Does the chosen network require a VLAN number? Only a bridge has one; a VNet carries its own, an unknown network stays free.</summary>
    public static bool TakesVlan(IEnumerable<NetworkChoiceDto> choices, string? network)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.FirstOrDefault(c => c.Name == network)?.Kind != NetworkChoiceKind.Vnet;
    }
}
