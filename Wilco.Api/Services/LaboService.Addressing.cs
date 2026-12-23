using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Services;

/// <summary>
///     Lab: fixed IPs of the VMs of an environment (settings "Lab: fixed VM IPs" and "Lab: VLAN by profile"), chosen among the
///     free ones by the IP rule of New VM (<see cref="INewVmService.ChooseLaboAddressesAsync" />).
/// </summary>
internal sealed partial class LaboService
{
    /// <summary>
    ///     Fixed IPs of the creations in progress, as long as their VMs have not written their configuration (the inventory does not see them yet): two
    ///     creations close together never choose the same address. Released at the end of the job.
    /// </summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _ReservedIps = new(StringComparer.Ordinal);

    /// <summary>Choice of the IPs: one creation at a time (network readings and pings), so that an address is not chosen twice.</summary>
    private readonly SemaphoreSlim _IpGate = new(1, 1);

    /// <summary>
    ///     Fixed IPs of an environment (setting "Lab: fixed VM IPs"): one per VM, free on the VNet of the VLAN, reserved until the end of the job.
    ///     Null (DHCP) if the setting is off or if the VMs have no VLAN. No known network for the VLAN, or no free IP left: 409.
    /// </summary>
    private async Task<LaboAddressing?> ChooseAddressesAsync(LaboEnvironmentRow env, int? vlan, int count, string? node, DatacenterRecord datacenter, AppUser user,
        CancellationToken ct)
    {
        if (!appSettings.GetBoolean(LaboCatalog.FixedIp) || vlan is not { } tag)
            return null;
        await _IpGate.WaitAsync(ct);
        try
        {
            // Creations in progress, plus the lab VMs already configured: the Network report, re-read at its own pace, does not always see them yet.
            var reserved = _ReservedIps.Values.SelectMany(a => a).Concat(await LaboStaticIpsAsync(datacenter, ct)).ToHashSet(StringComparer.Ordinal);
            var addressing = await newVms.ChooseLaboAddressesAsync(datacenter.Id, tag, count, reserved, node, user, ct);
            _ReservedIps[env.Id] = AddressesOf(addressing);
            return addressing;
        }
        finally
        {
            _IpGate.Release();
        }
    }

    private static IReadOnlyList<string> AddressesOf(LaboAddressing addressing) =>
        [.. addressing.Octets.Select(o => NewVmRules.Ip(addressing.Vnet.Prefix, o))];


    /// <summary>
    ///     Fixed addresses (ipconfig0) of the VMs of the lab environments on this datacenter, read from their configuration. A missing or
    ///     unreadable VM is skipped: it no longer holds an address, or the Network report sees it.
    /// </summary>
    private async Task<IReadOnlyList<string>> LaboStaticIpsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        List<int> vmIds;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            vmIds = await (from v in db.LaboVms.AsNoTracking()
                           join e in db.LaboEnvironments.AsNoTracking() on v.EnvironmentId equals e.Id
                           where e.DatacenterId == datacenter.Id
                           select v.VmId).ToListAsync(ct);
        }

        var found = new ConcurrentBag<string>();
        var reader = clients.CreateReader(datacenter);
        await Parallel.ForEachAsync(vmIds, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (vmId, token) =>
        {
            try
            {
                var context = await inventory.FindGuestAsync(datacenter.Id, vmId, token);
                var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: token));
                if (CloudInitRules.ParseIpConfig(raw.GetValueOrDefault("ipconfig0")) is { Mode: CloudInitAddressMode.Static, Address: { } address }
                    && NetworkAddress.Ip(address.Split('/')[0])?.ToString() is { } ip)
                    found.Add(ip);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Labo : adresse fixe de la VM {VmId} non lue : {Message}", vmId, ex.Message);
            }
        });
        return [.. found];
    }
}
