using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Free IPs only: an address is taken if a VM or a node of any datacenter has it (reliable reading for
///     that of the creation, last reading for the others), if a UniFi controller sees it, or if it answers ping from the chosen
///     node, at verification and just before creation (maintenance SSH key, reading: "join-facts"). Without a key or with an unreachable node,
///     the ping is skipped: it never blocks wrongly.
/// </summary>
internal sealed partial class NewVmService
{
    /// <summary>
    ///     Who holds each address: this datacenter, then the others, then UniFi (<see cref="NewVmIpRules.Owners" />). The holder is only named
    ///     if it is in the person's "Infrastructure" scope (VM in their scope, node of a datacenter they see in full,
    ///     UniFi device if they see everything); otherwise "address taken".
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> OwnersAsync(DatacenterRecord datacenter, NetworkDatacenterFacts facts,
        IReadOnlyList<GuestSummary> all, CancellationToken ct, int? exceptVmId = null)
    {
        var others = (await datacenters.GetAllAsync(ct))
            .Where(d => !string.Equals(d.Id, datacenter.Id, StringComparison.Ordinal))
            .Select(d => network.LatestFacts(d.Id))
            .OfType<NetworkDatacenterFacts>();
        var scope = access.Scope(Capabilities.Infrastructure);
        var seen = scope.Filter(all).Select(g => g.VmId).ToHashSet();
        bool Visible(IpHolder holder) => scope.IsEverything || holder switch
        {
            { DatacenterId: { } dc } when scope.CoversDatacenter(dc) => true,
            { Kind: IpHolderKind.Guest, VmId: { } vmId } => string.Equals(holder.DatacenterId, datacenter.Id, StringComparison.Ordinal) && seen.Contains(vmId),
            _ => false
        };

        return NewVmIpRules.Owners([facts, .. others], unifi.Latest, Visible, exceptVmId is { } self ? (datacenter.Id, self) : null);
    }

    /// <summary>
    ///     Checks the IP again (addresses of all datacenters and UniFi, number) and has it pinged from the node, outside the reservation (a slow
    ///     node does not block the other creations); then, one creation at a time, checks it again and reserves the number. Address or number
    ///     taken:
    ///     409 with the reason; input outside the rule: 400. <paramref name="outside" />: network taken if the VNet is not known (clone off VNet).
    ///     <paramref name="vmId" />: requested number (clone), reserved and verified as is instead of the one derived from the IP; taken in the
    ///     meantime: 409, never silently replaced.
    /// </summary>
    private async Task<(NewVmVnetDto Vnet, int VmId)> ReserveIpAsync(DatacenterRecord datacenter, string? vnetName, int octet, string node,
        NewVmDefaultsDto defaults, AppUser user, CancellationToken ct, NewVmVnetDto? outside = null, int? vmId = null)
    {
        var first = await CheckIpAsync(datacenter, vnetName, octet, defaults, ct, outside);
        var wanted = NewVmRules.Ip(first.Prefix, octet);
        if (await AnswersPingAsync(datacenter, node, wanted, user, ct))
            throw ApiException.Conflict($"{wanted} : {Messages.NewVm_Ip_AnswersPing}");
        await _Gate.WaitAsync(ct);
        try
        {
            var vnet = await CheckIpAsync(datacenter, vnetName, octet, defaults, ct, outside);
            var reserved = vmId ?? NewVmRules.VmIdFromIp(NewVmRules.Ip(vnet.Prefix, octet))!.Value;
            if (_Reserved.ContainsKey((datacenter.Id, reserved)))
                throw ApiException.Conflict(F(Messages.NewVm_Refusal_VmIdTaken, reserved));
            await EnsureFreeInClusterAsync(datacenter, reserved, ct);
            // Clone with its own number: the address is "taken" by the number derived from it (that is what the other creations read); it is
            // reserved too, otherwise a neighbouring creation received the same address as long as the clone did not have its ipconfig.
            if (NewVmRules.OwnAddressNumber(reserved, NewVmRules.VmIdFromIp(NewVmRules.Ip(vnet.Prefix, octet))) is { } address
                && !_Reserved.TryAdd((datacenter.Id, address), 0))
                throw ApiException.Conflict(F(Messages.Clone_Block_Ip, Messages.Clone_Ip_NotFree));
            _Reserved[(datacenter.Id, reserved)] = 0;
            return (vnet, reserved);
        }
        finally
        {
            _Gate.Release();
        }
    }

    /// <summary>
    ///     On a bridge of the node: next free number of the cluster (neither reserved here, nor kept by the backups of a PBS), one creation at a
    ///     time. Fixed address: refused if somebody holds it or answers ping from the node, then reserved too under the number it gives, like a
    ///     clone with its own number, until the next network reading.
    /// </summary>
    private async Task<(int VmId, int? AddressNumber)> ReserveOnBridgeAsync(DatacenterRecord datacenter, string? ip, string node, AppUser user, CancellationToken ct)
    {
        var address = FixedAddress(ip)?.Split('/')[0];
        if (address is not null)
        {
            await EnsureAddressesFreeAsync(datacenter, [address], ct);
            if (await AnswersPingAsync(datacenter, node, address, user, ct))
                throw ApiException.Conflict($"{address} : {Messages.NewVm_Ip_AnswersPing}");
        }

        var reader = clients.CreateReader(datacenter);
        var kept = await pbs.GetBackupGroupIdsAsync(datacenter.Id, ct);
        await _Gate.WaitAsync(ct);
        try
        {
            var vmId = await VmIds.NextAsync(reader, ct);
            while (_Reserved.ContainsKey((datacenter.Id, vmId)) || kept.Contains(vmId) || !await VmIds.IsFreeAsync(reader, vmId, ct))
                vmId++;
            // 10.0.0.5 gives no VM number: its last one (below 100, never a VM) holds its place.
            var number = address is null ? null : NewVmRules.OwnAddressNumber(vmId, NewVmRules.VmIdFromIp(address)
                                                                                     ?? int.Parse(address.Split('.')[^1], CultureInfo.InvariantCulture));
            if (number is { } held && !_Reserved.TryAdd((datacenter.Id, held), 0))
                throw ApiException.Conflict($"{address} : {Messages.NewVm_Ip_Taken}");
            _Reserved[(datacenter.Id, vmId)] = 0;
            return (vmId, number);
        }
        finally
        {
            _Gate.Release();
        }
    }

    /// <summary>Fixed address (CIDR) asked on a bridge; null: DHCP.</summary>
    private static string? FixedAddress(string? ip) => string.IsNullOrWhiteSpace(ip) || ip.Trim() == "dhcp" ? null : ip.Trim();

    /// <summary>Numbers held by a creation: that of the machine and, with a fixed address on a bridge, the one of this address.</summary>
    private static int[] Numbers(int vmId, int? addressNumber) => addressNumber is { } own ? [vmId, own] : [vmId];

    /// <summary>Address set by a launched job: its number is given back only after the network has been read again.</summary>
    private void KeepUntilNetworkRead(DatacenterRecord datacenter, int? addressNumber)
    {
        if (addressNumber is { } held)
            _AfterNetworkRead[(datacenter.Id, held)] = datacenter;
    }

    /// <summary>Refuses (409) an address that a VM, a node or a known device already holds, saying who.</summary>
    private async Task EnsureAddressesFreeAsync(DatacenterRecord datacenter, IEnumerable<string> ips, CancellationToken ct, int? exceptVmId = null)
    {
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var owners = await OwnersAsync(datacenter, await network.GetSureFactsAsync(datacenter, ct), all, ct, exceptVmId);
        foreach (var ip in ips)
        {
            if (owners.TryGetValue(ip, out var owner))
                throw ApiException.Conflict($"{ip} : {owner}");
        }
    }

    /// <summary>
    ///     VNet of the creation (otherwise <paramref name="outside" />, the off-VNet network of a clone's source), the IP checked again on the
    ///     current
    ///     reading (reserved numbers included); refusal thrown as is.
    /// </summary>
    private async Task<NewVmVnetDto> CheckIpAsync(DatacenterRecord datacenter, string? vnetName, int octet, NewVmDefaultsDto defaults, CancellationToken ct,
        NewVmVnetDto? outside = null)
    {
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        var owners = await OwnersAsync(datacenter, facts, all, ct);
        var used = owners.Keys.ToHashSet(StringComparer.Ordinal);
        var taken = Taken(datacenter, all);
        var vnet = outside is not null && NetworkReport.VnetNetworks(facts).All(v => v.Vnet.Name != vnetName) ? outside : Vnet(facts, vnetName, defaults, used, taken);
        if (NewVmIpRules.Refusal(vnet, octet, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, owners, taken) is { } refusal)
            throw NewVmRules.IsOccupied(vnet.Prefix, octet, used, taken) ? ApiException.Conflict(refusal) : ApiException.Validation(refusal);
        return vnet;
    }

    /// <summary>
    ///     Does the address answer ping from the node ("join-facts" of the maintenance SSH key: a ping, nothing is modified)? Without a key,
    ///     script too old or node unreachable: no (skipped, never a wrong refusal).
    /// </summary>
    private async Task<bool> AnswersPingAsync(DatacenterRecord datacenter, string? node, string ip, AppUser user, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(node) || !await ssh.IsReadyAsync(ct))
            return false;
        try
        {
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.JoinFacts, user, _ => Task.CompletedTask, ct, ip);
            return run.Success && NodeJoinRules.ParseFacts(run.Output) is { Reach: true };
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Nouvelle VM : ping de {Ip} depuis {Node} passé : {Message}", ip, node, ex.Message);
            return false;
        }
    }
}
