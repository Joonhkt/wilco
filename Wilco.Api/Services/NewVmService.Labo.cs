using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Network and fixed IPs chosen for the VMs of a Lab environment: one last number per VM, in the requested order.</summary>
public sealed record LaboAddressing(NewVmVnetDto Vnet, IReadOnlyList<int> Octets);

internal sealed partial class NewVmService
{
    public async Task<LaboAddressing> ChooseLaboAddressesAsync(string datacenterId, int vlan, int count, IReadOnlySet<string> reserved, string? node,
        AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reserved);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var defaults = Defaults();
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        var owners = await OwnersAsync(datacenter, facts, all, ct);
        var used = owners.Keys.Concat(reserved).ToHashSet(StringComparer.Ordinal);
        // Numbers taken, reservations of a running New VM creation included (its address is not yet in the report).
        var taken = Taken(datacenter, all);

        // The VNet of the VLAN: SDN subnet, otherwise the network that the Network report deduces; not yet applied or without a known network:
        // refusal.
        var known = NetworkReport.VnetNetworks(facts).Where(v => v.Vnet.Tag == vlan).ToList();
        var vnet = NewVmRules.Vnets(known, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, used, new HashSet<int>()) is [var first, ..]
            ? first
            : throw ApiException.InvalidState(F(Messages.Labo_Ip_NoNetwork, vlan));

        // Free first according to the inventory, UniFi and the running reservations; the ping from the node then discards those that answer.
        var chosen = new List<int>(count);
        foreach (var octet in LaboIpRules.FreeOctets(vnet, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, used, count + 20, taken))
        {
            if (chosen.Count == count)
                break;
            if (!await AnswersPingAsync(datacenter, node, NewVmRules.Ip(vnet.Prefix, octet), user, ct))
                chosen.Add(octet);
        }

        return chosen.Count == count ? new LaboAddressing(vnet, chosen) : throw ApiException.Conflict(F(Messages.Labo_Ip_Exhausted, vnet.Name, vlan, count));
    }
}
