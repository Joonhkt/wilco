using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Fixed IP of a card in the Cloud-init window: the free IPs of the card's VNet ("Take .N", like New VM and Clone)
///     and the refusal of an address already held by another machine (VM or node of a datacenter, UniFi device).
/// </summary>
internal sealed partial class NewVmService
{
    public async Task<NewVmVnetDto> GetCloudInitNetworkAsync(string datacenterId, int vmId, string bridge, CancellationToken ct)
    {
        var datacenter = (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Datacenter;
        // An account limited to some networks only reads its own (like all network actions), except the bridge of a card of this VM.
        if (ResourceScopeRules.Restricted(resources.Of(Capabilities.VmConfig), datacenter.Id)
            && (await guests.GetCloudInitAsync(datacenterId, vmId, ct)).Nics.All(n => n.Bridge != bridge))
            await resources.EnsureNetworkAsync(Capabilities.VmConfig, datacenter.Id, bridge, null, ct);
        var allTask = inventory.GetGuestsAsync(datacenter, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        var defaults = Defaults();
        var all = await allTask;
        var owners = await OwnersAsync(datacenter, facts, all, ct);
        var taken = Taken(datacenter, all);
        return NewVmRules.Vnets(NetworkReport.VnetNetworks(facts).Where(v => v.Vnet.Name == bridge), IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd,
                owners.Keys.ToHashSet(StringComparer.Ordinal), taken) is [var found, ..]
            ? found with { FreeOctets = NewVmIpRules.FreeOctets(found, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, owners, taken) }
            : throw ApiException.NotFound(Messages.NewVm_Error_VnetNotFound);
    }

    public async Task<string[]> GetVnetNamesAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return [.. NetworkReport.VnetNetworks(await network.GetSureFactsAsync(datacenter, ct)).Select(v => v.Vnet.Name)];
    }

    public async Task EnsureCloudInitIpsFreeAsync(string datacenterId, int vmId, CloudInitUpdateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = await guests.GetCloudInitAsync(datacenterId, vmId, ct);
        var changed = CloudInitIpRules.ChangedAddresses(current.Nics, request.Nics);
        if (changed.Count == 0)
            return;
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var owners = await OwnersAsync(datacenter, await network.GetSureFactsAsync(datacenter, ct), all, ct, vmId);
        foreach (var ip in changed)
        {
            if (owners.TryGetValue(ip, out var owner))
                throw ApiException.Conflict($"{ip} : {owner}");
        }
    }
}
