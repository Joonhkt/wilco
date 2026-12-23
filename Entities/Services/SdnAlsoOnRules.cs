using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Also on" of "New VNet" (one VLAN across several datacenters): same zone, same name, same VLAN in
///     another datacenter, with its own subnet; a datacenter that cannot take it is greyed out with its reason. Tested.
/// </summary>
public static class SdnAlsoOnRules
{
    /// <summary>Reason that greys out a datacenter (unreadable SDN, no SDN.Allocate, missing zone or bridge, VLAN or name already taken); null: possible.</summary>
    public static string? Refusal(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        if (page.Error is { Length: > 0 } error)
            return error;
        if (page.AllocateMissing)
            return Messages.Sdn_AlsoOn_NoAllocate;
        if (SdnRules.ZoneError(page, request) is { } zone)
            return zone;
        var vnet = SdnRules.VnetErrors(page, request);
        return vnet.Tag ?? vnet.Name;
    }

    /// <summary>Request for another datacenter: the same, with its subnet (without DHCP range, specific to the first one).</summary>
    public static SdnNewVnetRequest For(SdnNewVnetRequest request, string cidr, string? gateway)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request with
        {
            Cidr = (cidr ?? "").Trim(), Gateway = TextRules.NullIfBlank(gateway), DhcpStart = null, DhcpEnd = null
        };
    }

    /// <summary>Subnet suggested in another datacenter, from its neighbors, and its first address as gateway.</summary>
    public static (string Cidr, string? Gateway) Proposed(SdnPageDto page, int? number) =>
        SdnRules.ProposedSubnet(page, number)?.Cidr is { Length: > 0 } cidr ? (cidr, SdnRules.FirstHost(cidr)) : ("", null);

    /// <summary>Rejection of the subnet in this datacenter (overlap, gateway outside the network), prefixed by its name; null: fine.</summary>
    public static string? SubnetRefusal(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        var errors = SdnRules.SubnetErrors(page, request);
        return (errors.Cidr ?? errors.Gateway) is { } refusal ? Words.Labeled(page.Datacenter.Name, refusal) : null;
    }
}
