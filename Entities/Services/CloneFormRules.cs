using System.Globalization;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Clone" dialog (pure core): what grays out the button, written next to it; storage and IP
///     suggested by default with the rules of "New VM".
/// </summary>
public static class CloneFormRules
{
    /// <summary>
    ///     First thing that blocks, in the order of the dialog (name, number, node, IP of the clone), with its real reason (name refused: why;
    ///     number empty, too small or already taken; unsuitable IP); null if nothing blocks.
    /// </summary>
    public static string? Blocker(string name, string? nameRefusal, int? vmId, bool hasNode, IReadOnlyCollection<int>? usedVmIds = null,
        string? ipRefusal = null) =>
        string.IsNullOrWhiteSpace(name) ? Messages.NewVm_Block_Name
        : nameRefusal is not null ? nameRefusal
        : vmId is null ? (ipRefusal is not null ? string.Format(CultureInfo.CurrentCulture, Messages.Clone_Block_Ip, ipRefusal) : Messages.Clone_Block_VmIdEmpty)
        : vmId is < NewVmRules.MinVmId or > NewVmRules.MaxVmId ? string.Format(CultureInfo.CurrentCulture, Messages.Clone_Block_VmId, NewVmRules.MinVmId, NewVmRules.MaxVmId)
        : usedVmIds?.Contains(vmId.Value) == true ? string.Format(CultureInfo.CurrentCulture, Messages.Clone_Block_VmIdTaken, vmId)
        : !hasNode ? Messages.NewVm_Block_Node
        : ipRefusal is not null ? string.Format(CultureInfo.CurrentCulture, Messages.Clone_Block_Ip, ipRefusal)
        : null;

    /// <summary>Next free number (from <paramref name="from" />, never under the minimum) when the number typed is already taken (one click).</summary>
    public static int NextFreeVmId(int from, IReadOnlyCollection<int> usedVmIds)
    {
        var id = Math.Max(from, NewVmRules.MinVmId);
        while (usedVmIds.Contains(id))
            id++;
        return id;
    }

    /// <summary>
    ///     Storage suggested by default for the clone: one with room for its disks first, then in the order of "New VM" (Ceph, another
    ///     shared one, a NAS, a local one: <see cref="NewVmRules.StorageRank" />), then the one with the most free space; null if the node has none.
    /// </summary>
    public static string? DefaultStorage(IEnumerable<StorageSummary> storages, long bytes) =>
        storages.OrderByDescending(s => DiskMovePlanner.Free(s) >= bytes)
            .ThenBy(s => NewVmRules.StorageRank(s.Type, s.Shared))
            .ThenByDescending(DiskMovePlanner.Free)
            .ThenBy(s => s.Storage, StringComparer.Ordinal)
            .FirstOrDefault()?.Storage;

    /// <summary>
    ///     Storage to choose: "Same as the source" is offered only to those who have all the storages of the datacenter (object
    ///     groups); a linked clone stays on that of the template.
    /// </summary>
    public static bool StorageMissing(bool linked, string? storage, bool sourceStorageAllowed) => !linked && storage is null && !sourceStorageAllowed;

    /// <summary>
    ///     Linked clone ticked by default for a template, only for those who have all the storages (otherwise hidden, and the API would refuse it).
    /// </summary>
    public static bool LinkedByDefault(bool isTemplate, bool sourceStorageAllowed) => isTemplate && sourceStorageAllowed;

    /// <summary>
    ///     Static address that cloud-init gives the VM (ipconfig0 "ip=198.51.100.40/24,gw=198.51.100.1" → "198.51.100.40/24"); null without a
    ///     cloud-init drive, with DHCP or without an address.
    /// </summary>
    public static string? CloudInitStaticIp(bool hasCloudInitDrive, string? ipConfig0) =>
        hasCloudInitDrive && CloudInitRules.ParseIpConfig(ipConfig0) is (CloudInitAddressMode.Static, { Length: > 0 } address, _) ? address : null;

    /// <summary>
    ///     Why this last number is not suitable for the clone's IP: to be entered, outside the VM IP range (configurable), or not
    ///     among the free ones of the VNet (taken by a VM, a node, a device, DHCP range, gateway, number taken); null if it is free. The API
    ///     says again who holds it.
    /// </summary>
    public static string? IpRefusal(NewVmVnetDto vnet, int? octet, VmIpRange range)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        return octet is not { } o ? Messages.Clone_Ip_Missing
            : range.Refusal(o) is { } outside ? outside
            : vnet.FreeOctets.Contains(o) ? null
            : Messages.Clone_Ip_NotFree;
    }

    /// <summary>"DHCP" for the clone: only when the source has a static cloud-init IP to replace; null: allowed.</summary>
    public static string? DhcpRefusal(string? sourceStaticIp) => string.IsNullOrEmpty(sourceStaticIp) ? Messages.Clone_Ip_NotCloudInit : null;

    /// <summary>
    ///     "Start after cloning" refused when the clone keeps the source's static cloud-init IP (<paramref name="keptIp" />, without a new
    ///     IP): two machines on the same address. Null: allowed.
    /// </summary>
    public static string? StartRefusal(string? keptIp, bool newIp) =>
        keptIp is { Length: > 0 } ip && !newIp ? string.Format(CultureInfo.CurrentCulture, Messages.Clone_Start_SameIp, ip.Split('/')[0]) : null;

    /// <summary>
    ///     Free IP offered in one click ("Take .N", as in "New VM") when the one in the field is not suitable: the first free one of the network,
    ///     in the configured range, other than the one in the field; never set automatically (IP typed by hand). Null if there is none.
    /// </summary>
    public static int? FreeOctet(NewVmVnetDto vnet, int? current, VmIpRange range)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        return vnet.FreeOctets.Where(o => o != current && range.Refusal(o) is null).Select(o => (int?)o).FirstOrDefault();
    }

    /// <summary>
    ///     Network of the clone's IP when the source's network card is not on a known VNet (vmbr0…): the /24 of its static address
    ///     ("192.0.2.213/24" → "192.0.2"), its length and the last number of its gateway; free IPs are searched there with the same
    ///     rules as for a VNet. Null if the address is not a readable IPv4.
    /// </summary>
    public static NewVmVnetDto? SourceNetwork(string bridge, string? staticIp, string? gateway)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        if (!NetworkAddress.TryParse(staticIp, out var address, out _) || address.AddressFamily != AddressFamily.InterNetwork)
            return null;
        var prefix = string.Join('.', address.GetAddressBytes().Take(3).Select(b => b.ToString(CultureInfo.InvariantCulture)));
        return new NewVmVnetDto { Name = bridge, Prefix = prefix, Gateway = NewVmRules.GatewayOctet(prefix, gateway), PrefixLength = NewVmRules.PrefixLength(staticIp) };
    }

    /// <summary>
    ///     The clone's network (VNet or not) with its free IPs (never including the source's) and the first one suggested, from which the number
    ///     comes.
    /// </summary>
    public static NewVmVnetDto WithFree(NewVmVnetDto network, IReadOnlyList<int> freeOctets, string? sourceIp)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(freeOctets);
        var source = SourceOctet(network, sourceIp);
        IReadOnlyList<int> free = [.. freeOctets.Where(o => o != source)];
        int? first = free.Count > 0 ? free[0] : null;
        return network with { FreeOctets = free, SuggestedOctet = first, SuggestedVmId = first is { } o ? VmIdFor(network, o) : null };
    }

    /// <summary>Last number of the source's address if it is in this network ("192.0.2.213/24" → 213), otherwise null.</summary>
    public static int? SourceOctet(NewVmVnetDto network, string? sourceIp)
    {
        ArgumentNullException.ThrowIfNull(network);
        return NetworkAddress.TryParse(sourceIp, out var address, out _) && address.AddressFamily == AddressFamily.InterNetwork
                                                                         && address.ToString().StartsWith(network.Prefix + ".", StringComparison.Ordinal)
            ? address.GetAddressBytes()[3]
            : null;
    }

    /// <summary>
    ///     Number of the clone after an IP was entered: it follows the IP (198.51.100.41 → 51100041) as long as the person has not typed their own,
    ///     and stays empty while the IP is not suitable. Never derived from an IP that is not on screen: the number shown is the one the VM gets
    ///     (never one number suggested from an IP that is not displayed and another one received from the IP typed).
    /// </summary>
    public static int? VmIdAfterIp(NewVmVnetDto vnet, int? octet, string? ipRefusal, int? current, bool typedByHand) =>
        typedByHand ? current : octet is { } o && ipRefusal is null ? VmIdFor(vnet, o) : null;

    /// <summary>
    ///     Free IPs of the network with the number they would give, the suggested one first (at most <paramref name="max" />): the API takes the first
    ///     one whose number is free in the cluster (re-read live), as the in-memory inventory may predate the creation of another VM.
    /// </summary>
    public static IReadOnlyList<(int Octet, int VmId)> VmIdCandidates(NewVmVnetDto vnet, int max = 10)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        IEnumerable<int> octets = vnet.SuggestedOctet is { } first ? [first, .. vnet.FreeOctets.Where(o => o != first)] : vnet.FreeOctets;
        return [.. octets.Select(o => (Octet: o, VmId: VmIdFor(vnet, o))).Where(x => x.VmId is not null).Select(x => (x.Octet, x.VmId!.Value)).Take(Math.Max(0, max))];
    }

    /// <summary>Number derived from the clone's IP, as in "New VM" (198.51.100.41 → 51100041); null outside Proxmox's range.</summary>
    public static int? VmIdFor(NewVmVnetDto vnet, int octet)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        return NewVmRules.VmIdFromIp(NewVmRules.Ip(vnet.Prefix, octet));
    }
}
