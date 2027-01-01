using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Entities.Localization;
using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>VMs of a datacenter that carry the address of the application: the ones no change may cut off by accident.</summary>
internal static class WilcoGuests
{
    /// <summary>VMs found by address (Network report, read once if missing when <paramref name="sure" />); empty: unknown.</summary>
    public static async Task<IReadOnlySet<int>> ReadAsync(INetworkService network, IWilcoAddress wilcoAddress, DatacenterRecord datacenter, bool sure, ILogger logger,
        CancellationToken ct)
    {
        string?[] addresses = [wilcoAddress.For(datacenter.Id), wilcoAddress.Current];
        if (addresses.All(a => a is null))
            return new HashSet<int>();
        var ips = network.LatestGuestIps(datacenter.Id);
        if (ips.Count == 0 && sure)
        {
            try
            {
                ips = [.. (await network.GetSureFactsAsync(datacenter, ct)).Guests.Select(g => new GuestIpsDto(g.VmId, g.Ips))];
            }
            catch (ApiException ex)
            {
                logger.LogDebug("VM de {App} sur {Datacenter} : adresses des VM illisibles ({Message})", AppIdentity.Name, datacenter.Name, ex.Message);
            }
        }

        return ips.Where(g => g.Ips.Any(ip => addresses.Contains(ip, StringComparer.OrdinalIgnoreCase))).Select(g => g.VmId).ToHashSet();
    }
}
