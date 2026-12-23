using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Free IPs of the new VM: an address is taken if a VM or a node of any datacenter has it, or if
///     a UniFi controller sees it (device or client); the reason says who holds it. The ping from the node, just before creation, is
///     done separately (it cannot be computed). The rules of a last number (bounds, DHCP, gateway, VM number) are those of
///     <see cref="NewVmRules.OctetRefusal" />.
/// </summary>
public static class NewVmIpRules
{
    /// <summary>
    ///     Who holds each address (normalised form): VMs and containers then nodes of each datacenter (in the order received, that of
    ///     the creation first), then the UniFi devices and clients; the first found wins. <paramref name="visible" />: does the person
    ///     see this holder? Otherwise the reason does not name it ("address taken"); null: everything is named.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Owners(IEnumerable<NetworkDatacenterFacts> datacenters, IEnumerable<UnifiReadingDto> unifi,
        Func<IpHolder, bool>? visible = null, (string DatacenterId, int VmId)? except = null)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        ArgumentNullException.ThrowIfNull(unifi);
        var facts = datacenters.ToList();
        // The targeted VM (IP change of an existing VM) does not hold itself: neither its addresses, nor the UniFi entry of its MACs.
        var ownMacs = except is { } target
            ? facts.Where(d => d.Id == target.DatacenterId).SelectMany(d => d.Guests).Where(g => g.VmId == target.VmId)
                .SelectMany(g => g.Nics).Select(n => n.Mac).OfType<string>().Select(m => m.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal)
            : [];
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        string Named(IpHolder holder, string reason) => visible is null || visible(holder) ? reason : Messages.NewVm_Ip_Taken;
        foreach (var dc in facts)
        {
            foreach (var guest in dc.Guests.Where(g => except is null || except.Value.DatacenterId != dc.Id || except.Value.VmId != g.VmId))
                foreach (var ip in guest.Ips)
                    Add(owners, ip, Named(new IpHolder(IpHolderKind.Guest, dc.Id, guest.VmId), F(Messages.NewVm_Ip_TakenByGuest, guest.Name, dc.Name)));
            foreach (var node in dc.Nodes)
                foreach (var ip in node.Interfaces.Select(i => i.Cidr?.Split('/')[0]).Append(node.ManagementIp))
                    Add(owners, ip, Named(new IpHolder(IpHolderKind.Node, dc.Id, null), F(Messages.NewVm_Ip_TakenByNode, node.Name, dc.Name)));
        }

        var device = new IpHolder(IpHolderKind.Unifi, null, null);
        foreach (var reading in unifi)
        {
            foreach (var item in reading.Devices)
                Add(owners, item.Ip, Named(device, F(Messages.NewVm_Ip_SeenByUnifi, item.Name)));
            foreach (var client in reading.Clients.Where(c => !ownMacs.Contains(c.Mac.ToUpperInvariant())))
                Add(owners, client.Ip, Named(device, F(Messages.NewVm_Ip_SeenByUnifi, string.IsNullOrWhiteSpace(client.Name) ? client.Mac : client.Name)));
        }

        return owners;
    }

    /// <summary>
    ///     Why this last number is not suitable, or null: rules of <see cref="NewVmRules.OctetRefusal" />, a taken address saying who
    ///     holds it ("taken by crm-prod on Paris", "seen by UniFi: imprimante-rdc").
    /// </summary>
    public static string? Refusal(NewVmVnetDto vnet, int octet, VmIpRange range, int dhcpStart, int dhcpEnd, IReadOnlyDictionary<string, string> owners,
        IReadOnlySet<int> takenVmIds)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        ArgumentNullException.ThrowIfNull(owners);
        var refusal = NewVmRules.OctetRefusal(vnet.Prefix, octet, vnet.Gateway, range, dhcpStart, dhcpEnd, owners.Keys.ToHashSet(StringComparer.Ordinal), takenVmIds);
        return refusal == Messages.NewVm_Refusal_IpTaken && owners.TryGetValue(NewVmRules.Ip(vnet.Prefix, octet), out var owner) ? owner : refusal;
    }

    /// <summary>Free last numbers of the VNet within the VM IP range, going up (those that "Clone" accepts).</summary>
    public static IReadOnlyList<int> FreeOctets(NewVmVnetDto vnet, VmIpRange range, int dhcpStart, int dhcpEnd, IReadOnlyDictionary<string, string> owners,
        IReadOnlySet<int> takenVmIds)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        ArgumentNullException.ThrowIfNull(owners);
        var used = owners.Keys.ToHashSet(StringComparer.Ordinal);
        return
        [
            .. range.Octets()
                .Where(o => NewVmRules.OctetRefusal(vnet.Prefix, o, vnet.Gateway, range, dhcpStart, dhcpEnd, used, takenVmIds) is null)
        ];
    }

    private static void Add(Dictionary<string, string> owners, string? ip, string owner)
    {
        if (NetworkAddress.Ip(ip)?.ToString() is { } normalized)
            owners.TryAdd(normalized, owner);
    }
}

/// <summary>What holds an address: a VM or a node of a datacenter, or a device seen by UniFi.</summary>
public enum IpHolderKind
{
    Guest,
    Node,
    Unifi
}

/// <summary>Holder of an address, to know whether the person may see it named (their scope).</summary>
public sealed record IpHolder(IpHolderKind Kind, string? DatacenterId, int? VmId);
