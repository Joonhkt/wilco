using Entities.Models;

namespace Entities.Services;

/// <summary>Static cloud-init IPs: which addresses the save changes, and which one to offer in one click.</summary>
public static class CloudInitIpRules
{
    /// <summary>
    ///     IP addresses (without the "/24" prefix) that the save sets in Static mode and that the network card did not already have; those kept
    ///     as is are not checked again (the VM itself is there).
    /// </summary>
    public static IReadOnlyList<string> ChangedAddresses(IEnumerable<CloudInitNicDto> current, IEnumerable<CloudInitNicRequest> wanted)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(wanted);
        var before = current.ToDictionary(n => n.Key, n => n.Mode == CloudInitAddressMode.Static ? Ip(n.Address) : null, StringComparer.Ordinal);
        return
        [
            .. wanted.Where(n => n.Mode == CloudInitAddressMode.Static && Ip(n.Address) is { Length: > 0 })
                .Select(n => (n.Key, Ip: Ip(n.Address)!))
                .Where(n => !string.Equals(before.GetValueOrDefault(n.Key), n.Ip, StringComparison.Ordinal))
                .Select(n => n.Ip)
                .Distinct(StringComparer.Ordinal)
        ];
    }

    /// <summary>First free last number of the VNet, other than that of the address already in the field (null: none free).</summary>
    public static int? FreeOctet(NewVmVnetDto vnet, string? currentAddress)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        var current = Ip(currentAddress);
        return vnet.FreeOctets.Where(o => !string.Equals(NewVmRules.Ip(vnet.Prefix, o), current, StringComparison.Ordinal)).Select(o => (int?)o).FirstOrDefault();
    }

    private static string? Ip(string? address) => address?.Split('/')[0].Trim();
}
