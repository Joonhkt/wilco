using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>PBS storage of a datacenter (GET /storage, type pbs): what says it is common to two datacenters.</summary>
public sealed record RelocationPbsStorage(string Id, string Server, string? Datastore, string? Namespace, bool Enabled = true, int? Port = null,
    string? Fingerprint = null, string? EncryptionKey = null);

/// <summary>What the destination offers to network cards: its VNets, the VLANs already seen there and the bridges of its nodes.</summary>
public sealed record RelocationTarget(IReadOnlyList<NetworkVnet> Vnets, IReadOnlySet<int> KnownVlans, IReadOnlySet<string> Bridges);

/// <summary>Address of a card at the source: the address, its prefix and whether it can be set on its own (cloud-init, card of a container).</summary>
public sealed record RelocationNicAddress(string? Ip, int? Prefix, bool Auto);

/// <summary>
///     Move, pure core: path to the other datacenter (direct link or common PBS), fate of each network
///     card (VLAN present or to be replaced), new address offered and checked, values sent to Proxmox (target-endpoint, bridges,
///     ipconfig), duration of a pass through the PBS and reminder about the original.
/// </summary>
public static class RelocationRules
{
    /// <summary>Privilege of the receiving token to receive a VM from another cluster (mtunnel of remote_migrate), on "/".</summary>
    public const string IncomingPrivilege = "Sys.Incoming";

    /// <summary>Privilege of the receiving token to create the VM there, on "/vms".</summary>
    public const string AllocatePrivilege = "VM.Allocate";

    /// <summary>Proxmox VE API port, omitted from the target-endpoint.</summary>
    public const int DefaultPort = 8006;

    // ------------------------------------------------------------------ chemin

    /// <summary>
    ///     Why the direct link does not work (null: it works): the destination token must be able to receive a VM (Sys.Incoming on /) and
    ///     create it (VM.Allocate on /vms).
    /// </summary>
    public static string? DirectRefusal(string destination, IReadOnlySet<string> root, IReadOnlySet<string> vms)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(vms);
        if (!root.Contains(IncomingPrivilege))
            return F(Messages.Relocation_Detail_Token, destination, IncomingPrivilege, "/");
        return vms.Contains(AllocatePrivilege) || root.Contains(AllocatePrivilege) ? null : F(Messages.Relocation_Detail_Token, destination, AllocatePrivilege, "/vms");
    }

    /// <summary>
    ///     Common PBS: an active PBS storage on each side on the same server (name, port and, if both are known, certificate), the same datastore,
    ///     the same namespace and the encryption key of the source (a backup made at the source can then be read at the destination). The first pair
    ///     found, null otherwise.
    /// </summary>
    public static (string Source, string Target)? CommonPbs(IEnumerable<RelocationPbsStorage> source, IEnumerable<RelocationPbsStorage> destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var targets = destination.Where(d => d.Enabled).ToList();
        foreach (var s in source.Where(s => s.Enabled).OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (targets.OrderBy(t => t.Id, StringComparer.Ordinal).FirstOrDefault(t => SameServer(s.Server, t.Server)
                    && (s.Port ?? PbsPort) == (t.Port ?? PbsPort) && SameKey(s.Fingerprint, t.Fingerprint, missing: true)
                    && SameKey(s.EncryptionKey, t.EncryptionKey, missing: string.IsNullOrWhiteSpace(s.EncryptionKey))
                    && string.Equals(s.Datastore ?? "", t.Datastore ?? "", StringComparison.Ordinal)
                    && string.Equals(PbsContentRules.Namespace(s.Namespace), PbsContentRules.Namespace(t.Namespace), StringComparison.Ordinal)) is { } target)
                return (s.Id, target.Id);
        }

        return null;
    }

    /// <summary>
    ///     Path to a destination: the direct link if permitted, otherwise the common PBS; none: the short reason (right to create VMs,
    ///     unreachable, "ni jeton réglé, ni PBS commun") and its detail.
    /// </summary>
    public static (RelocationMode? Mode, string? Reason, string? Detail) Choose(bool canCreate, string? unreachable, string? directRefusal, bool commonPbs)
    {
        if (!canCreate)
            return (null, Messages.Relocation_Reason_NoRight, null);
        if (unreachable is not null)
            return (null, Messages.Relocation_Reason_Unreachable, unreachable);
        if (directRefusal is null)
            return (RelocationMode.Direct, null, null);
        return commonPbs ? (RelocationMode.Pbs, null, directRefusal) : (null, Messages.Relocation_Reason_None, $"{directRefusal} {Messages.Relocation_Detail_NoPbs}");
    }

    /// <summary>Volume of a backup seen by the PBS storage of the destination ("pbs:backup/vm/120/…" → "pbs-commun:backup/vm/120/…").</summary>
    public static string? TargetVolume(string? volId, string sourceStorage, string targetStorage)
    {
        var prefix = sourceStorage + ":";
        return volId is not null && volId.StartsWith(prefix, StringComparison.Ordinal) ? targetStorage + ":" + volId[prefix.Length..] : null;
    }

    // ------------------------------------------------------------------ network

    /// <summary>VLAN of a card: its tag, otherwise that of the SDN VNet it is plugged into; null: no VLAN.</summary>
    public static int? VlanOf(GuestNetwork nic, IEnumerable<NetworkVnet> vnets)
    {
        ArgumentNullException.ThrowIfNull(nic);
        return nic.VlanTag ?? (nic.Bridge is { } bridge ? vnets.FirstOrDefault(v => v.Name == bridge)?.Tag : null);
    }

    /// <summary>
    ///     Fate of a card at the destination: same VLAN carried by a VNet ("vnet20" → "vnet20-lyon"), or same bridge with its tag if this VLAN is
    ///     already seen there (cards, node interfaces); a card without VLAN keeps a VNet or a bridge of the same name. Otherwise the VLAN is missing.
    /// </summary>
    public static RelocationNicDto MapNic(GuestNetwork nic, RelocationNicAddress address, IEnumerable<NetworkVnet> sourceVnets, RelocationTarget target)
    {
        ArgumentNullException.ThrowIfNull(nic);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(target);
        var vlan = VlanOf(nic, sourceVnets);
        string? mapped = null;
        if (vlan is { } tag)
        {
            mapped = target.Vnets.Where(v => v.Tag == tag).OrderBy(v => v.Name != nic.Bridge).ThenBy(v => v.Name, StringComparer.Ordinal).FirstOrDefault()?.Name;
            if (mapped is null && nic.VlanTag is not null && nic.Bridge is { } bridge && target.Bridges.Contains(bridge) && target.KnownVlans.Contains(tag))
                mapped = bridge;
        }
        else if (nic.Bridge is { } bridge && (target.Vnets.Any(v => v.Name == bridge && v.Tag is null) || target.Bridges.Contains(bridge)))
            mapped = bridge;

        return new RelocationNicDto { Key = nic.Key, Bridge = nic.Bridge, Vlan = vlan, Ip = address.Ip, Present = mapped is not null, TargetNetwork = mapped };
    }

    /// <summary>
    ///     Address of a card at the source: cloud-init (ipconfigN "ip=10.30.0.21/24") of a VM that has a cloud-init drive, address of the card
    ///     of a container ("ip=…"), otherwise <paramref name="fallback" /> (first IPv4 read by the agent, VM with a single card) to change by hand.
    /// </summary>
    public static RelocationNicAddress NicAddress(GuestType type, IReadOnlyDictionary<string, string> config, string nicKey, bool cloudInitDrive, string? fallback)
    {
        ArgumentNullException.ThrowIfNull(config);
        var index = nicKey.StartsWith("net", StringComparison.Ordinal) ? nicKey[3..] : "";
        if (type == GuestType.Lxc)
        {
            var ip = Option(config.GetValueOrDefault(nicKey), "ip");
            return Cidr(ip) is { } lxc ? new RelocationNicAddress(lxc.Ip, lxc.Prefix, true) : new RelocationNicAddress(null, null, true);
        }

        if (Cidr(Option(config.GetValueOrDefault("ipconfig" + index), "ip")) is { } cloud)
            return new RelocationNicAddress(cloud.Ip, cloud.Prefix, cloudInitDrive);
        return new RelocationNicAddress(NetworkAddress.Ip(fallback) is { AddressFamily: AddressFamily.InterNetwork } ip4 ? ip4.ToString() : null, null, cloudInitDrive);
    }

    /// <summary>
    ///     New address offered in the replacement network: the same host part (10.30.0.61 in 10.40.0.0/24 → 10.40.0.61); null if
    ///     it falls on the network, broadcast or gateway address, if its last number is outside the range of VM
    ///     IPs (<paramref name="range" />, adjustable), or if either is unreadable.
    /// </summary>
    public static string? ProposeIp(string? oldIp, string? network, string? gateway, VmIpRange range)
    {
        if (NetworkAddress.Ip(oldIp) is not { AddressFamily: AddressFamily.InterNetwork } old
            || !NetworkAddress.TryParse(network, out _, out var net) || net.BaseAddress.AddressFamily != AddressFamily.InterNetwork || net.PrefixLength > 30)
            return null;
        var mask = net.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - net.PrefixLength);
        var value = (ToUInt(net.BaseAddress) & mask) | (ToUInt(old) & ~mask);
        var proposed = FromUInt(value);
        return Reserved(proposed, net, gateway) || !InVmRange(proposed, range) ? null : proposed.ToString();
    }

    /// <summary>
    ///     Address offered at the destination: <paramref name="wanted" /> (the same host part) if it is free, otherwise the first free address of the
    ///     network (neither network, broadcast nor gateway, last number in <paramref name="range" />, absent from
    ///     <paramref name="taken" />); null if the network is unreadable or full.
    /// </summary>
    public static string? FreeIp(string? wanted, string? network, string? gateway, VmIpRange range, IReadOnlySet<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        if (!NetworkAddress.TryParse(network, out _, out var net) || net.BaseAddress.AddressFamily != AddressFamily.InterNetwork || net.PrefixLength > 30)
            return null;
        if (NetworkAddress.Ip(wanted) is { AddressFamily: AddressFamily.InterNetwork } first && net.Contains(first) && !Reserved(first, net, gateway)
            && InVmRange(first, range) && !taken.Contains(first.ToString()))
            return first.ToString();
        var mask = net.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - net.PrefixLength);
        var start = ToUInt(net.BaseAddress) & mask;
        var broadcast = start | ~mask;
        for (var value = start + 1; value < broadcast; value++)
        {
            var candidate = FromUInt(value);
            if (!Reserved(candidate, net, gateway) && InVmRange(candidate, range) && !taken.Contains(candidate.ToString()))
                return candidate.ToString();
        }

        return null;
    }

    /// <summary>
    ///     Why this address does not work at the destination, or null: IPv4 expected, in the chosen network, neither network, broadcast nor gateway,
    ///     last number in <paramref name="range" /> (adjustable), free (<paramref name="owners" />: address → who holds it at
    ///     the destination) and not chosen for another VM of the same move.
    /// </summary>
    public static string? IpRefusal(string? ip, string? network, string? gateway, VmIpRange range, string destination, IReadOnlyDictionary<string, string> owners,
        string? chosenFor)
    {
        ArgumentNullException.ThrowIfNull(owners);
        if (string.IsNullOrWhiteSpace(ip))
            return Messages.Relocation_Ip_Required;
        if (NetworkAddress.Ip(ip) is not { AddressFamily: AddressFamily.InterNetwork } address)
            return Messages.Relocation_Ip_Invalid;
        if (!NetworkAddress.TryParse(network, out _, out var net))
            return Messages.Relocation_Ip_NoNetwork;
        if (!net.Contains(address))
            return F(Messages.Relocation_Ip_OutOfNetwork, net.ToString());
        if (Reserved(address, net, gateway))
            return Messages.Relocation_Ip_Reserved;
        if (!InVmRange(address, range))
            return F(Messages.Relocation_Ip_Range, range.From, range.To);
        if (owners.TryGetValue(address.ToString(), out var owner))
            return F(Messages.Relocation_Ip_Taken, destination, owner);
        return chosenFor is null ? null : F(Messages.Relocation_Ip_Twice, chosenFor);
    }

    /// <summary>
    ///     The kept address is outside the subnet of the destination network (172.22.30.42 outside 10.0.130.0/24): true only if both are
    ///     readable IPv4; an unknown address (DHCP) or an unreadable network cannot be compared.
    /// </summary>
    public static bool OutOfSubnet(string? ip, string? network) =>
        NetworkAddress.Ip(ip) is { AddressFamily: AddressFamily.InterNetwork } address && NetworkAddress.TryParse(network, out _, out var net)
                                                                                       && net.BaseAddress.AddressFamily == AddressFamily.InterNetwork
                                                                                       && !net.Contains(address);

    /// <summary>Prefix of a network in CIDR ("10.40.0.0/24" → 24), null if unreadable.</summary>
    public static int? PrefixOf(string? network) => NetworkAddress.TryParse(network, out _, out var net) ? net.PrefixLength : null;

    /// <summary>
    ///     Card of a VM on another network ("virtio=BC:24:…,bridge=vnet30,firewall=1,tag=30"): the bridge changed, the tag set or removed, the
    ///     rest kept (model, MAC, firewall, rate); for a container, the address and gateway too ("ip=10.40.0.21/24,gw=10.40.0.1").
    /// </summary>
    public static string NetValue(string value, string bridge, int? tag, string? ipCidr = null, string? gateway = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
        var result = new List<string>();
        var hasBridge = false;
        foreach (var part in parts)
        {
            var key = part.Split('=')[0];
            switch (key)
            {
                case "bridge":
                    result.Add("bridge=" + bridge);
                    hasBridge = true;
                    break;
                case "tag":
                    break;
                case "ip" when ipCidr is not null:
                    result.Add("ip=" + ipCidr);
                    break;
                case "gw" when ipCidr is not null:
                    break;
                default:
                    result.Add(part);
                    break;
            }
        }

        if (!hasBridge)
            result.Add("bridge=" + bridge);
        if (tag is { } t)
            result.Add("tag=" + t.ToString(CultureInfo.InvariantCulture));
        if (ipCidr is not null && !parts.Any(p => p.StartsWith("ip=", StringComparison.Ordinal)))
            result.Add("ip=" + ipCidr);
        if (ipCidr is not null && NetworkAddress.Ip(gateway) is { } gw)
            result.Add("gw=" + gw);
        return string.Join(',', result);
    }

    /// <summary>cloud-init ipconfigN value: "ip=10.40.0.21/24,gw=10.40.0.1" (without a known gateway: the address alone).</summary>
    public static string IpConfig(string ip, int prefix, string? gateway) =>
        $"ip={ip}/{prefix.ToString(CultureInfo.InvariantCulture)}" + (NetworkAddress.Ip(gateway) is { } gw ? $",gw={gw}" : "");

    /// <summary>
    ///     Bridges sent to remote_migrate (target-bridge): "source:target" for each bridge that changes, the bridge kept otherwise; a single identical
    ///     pair for all: "1" (each bridge to itself).
    /// </summary>
    public static string BridgeMap(IEnumerable<(string Source, string Target)> pairs)
    {
        var distinct = pairs.Where(p => p.Source.Length > 0 && p.Target.Length > 0).DistinctBy(p => p.Source, StringComparer.Ordinal).ToList();
        if (distinct.Count == 0 || distinct.All(p => p.Source == p.Target))
            return "1";
        return string.Join(',', distinct.Select(p => $"{p.Source}:{p.Target}"));
    }

    /// <summary>
    ///     target-endpoint of remote_migrate: "apitoken=PVEAPIToken=id=secret,host=…[,fingerprint=…][,port=…]". Contains the secret: never
    ///     written to a log.
    /// </summary>
    public static string Endpoint(string host, int port, string tokenId, string secret, string? fingerprint)
    {
        var text = $"apitoken=PVEAPIToken={tokenId}={secret},host={host}";
        if (!string.IsNullOrWhiteSpace(fingerprint))
            text += ",fingerprint=" + fingerprint.Trim();
        if (port != DefaultPort)
            text += ",port=" + port.ToString(CultureInfo.InvariantCulture);
        return text;
    }

    /// <summary>Fingerprint of the certificate presented by the API of a node: that of pveproxy if set, otherwise that of Proxmox (pve-ssl).</summary>
    public static string? Fingerprint(IEnumerable<(string? File, string? Fingerprint)> certificates)
    {
        var list = certificates.Where(c => !string.IsNullOrWhiteSpace(c.Fingerprint)).ToList();
        return (list.FirstOrDefault(c => c.File == "pveproxy-ssl.pem").Fingerprint ?? list.FirstOrDefault(c => c.File == "pve-ssl.pem").Fingerprint)?.Trim();
    }

    // ------------------------------------------------------------------ sequence

    /// <summary>
    ///     Durations of a pass through the PBS (minutes, at least 1 each): disk backup at the set rate, restore a little slower
    ///     (disk writes at the destination), startup.
    /// </summary>
    public static RelocationEstimateDto Estimate(long diskBytes, int megabytesPerSecond)
    {
        var rate = Math.Max(1, megabytesPerSecond) * 1_000_000d;
        var backup = (int)Math.Ceiling(Math.Max(0, diskBytes) / rate / 60);
        var restore = (int)Math.Ceiling(Math.Max(0, diskBytes) * 1.5 / rate / 60);
        return new RelocationEstimateDto(Math.Max(1, backup), Math.Max(1, restore), 1);
    }

    /// <summary>VMs handled at the same time: those requested, at least 1, at most the set ceiling and the number of VMs.</summary>
    public static int Parallelism(int requested, int max, int count) => Math.Clamp(requested, 1, Math.Max(1, Math.Min(max, count)));

    /// <summary>Is the reminder of the kept VM due: VM still kept (<see cref="IsKept" />), date reached.</summary>
    public static bool ReminderDue(DateTimeOffset now, RelocationState state, DateTimeOffset? reminderAt) =>
        IsKept(state, reminderAt) && reminderAt is { } at && at <= now;

    /// <summary>
    ///     VM still kept stopped (original, or copy after a return): it has a reminder and can be deleted. A move that failed only keeps
    ///     its original if its whole copy had arrived: it then has a reminder.
    /// </summary>
    public static bool IsKept(RelocationState state, DateTimeOffset? reminderAt) =>
        state is RelocationState.Done or RelocationState.Returned || (state == RelocationState.Failed && reminderAt is not null);

    /// <summary>
    ///     Is the VM kept from a move (closed at <paramref name="closedAt" />) one of the VMs whose life under their number has just ended
    ///     before <paramref name="before" /> on <paramref name="datacenterId" />? Closed after: the kept VM is the new one of that number, not this one.
    /// </summary>
    public static bool KeptEnded(string keptDatacenterId, int keptVmId, DateTimeOffset closedAt, string datacenterId, IReadOnlyCollection<int> ended,
        DateTimeOffset before)
    {
        ArgumentNullException.ThrowIfNull(ended);
        return string.Equals(keptDatacenterId, datacenterId, StringComparison.Ordinal) && ended.Contains(keptVmId) && closedAt < before;
    }

    /// <summary>
    ///     Move of which this VM is the copy kept stopped (the original, or the copy after a return): its "migrate" lock is intended,
    ///     it is not a leftover lock; null otherwise. The most recent if it was several times.
    /// </summary>
    public static RelocationDto? KeptCopy(IEnumerable<RelocationDto> kept, string datacenterId, int vmId) =>
        kept.LastOrDefault(r => IsKept(r.State, r.ReminderAt) && r.KeptVmId == vmId && string.Equals(r.KeptDatacenterId, datacenterId, StringComparison.Ordinal));

    /// <summary>
    ///     Destination node of a VM: the online node with the most free RAM (when equal, the first by name), never a node without KVM
    ///     (<paramref name="noKvm" />, empty for a container).
    /// </summary>
    public static string? LeastLoaded(IEnumerable<(string Name, bool Online, long MemUsed, long MemTotal)> nodes, IReadOnlySet<string>? noKvm = null) =>
        nodes.Where(n => n.Online && noKvm?.Contains(n.Name) != true).OrderByDescending(n => n.MemTotal - n.MemUsed).ThenBy(n => n.Name, StringComparer.Ordinal).FirstOrDefault().Name;

    // ------------------------------------------------------------------ number at the destination

    /// <summary>First free number at the destination going up from 100 (outside <paramref name="taken" />); null if all are taken.</summary>
    public static int? FirstFreeVmId(IReadOnlySet<int> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        for (var id = NewVmRules.MinVmId; id <= NewVmRules.MaxVmId; id++)
        {
            if (!taken.Contains(id))
                return id;
        }

        return null;
    }

    /// <summary>
    ///     Number offered at the destination: taken from the IP, like New VM (10.0.120.10 → 120010), when the chosen network is a destination VNet
    ///     whose network contains the address and this number is free; otherwise the same as at the source if it is free; otherwise the first free one.
    /// </summary>
    public static (int? VmId, RelocationVmIdOrigin Origin) ProposeVmId(int sourceVmId, string? ip, RelocationNetworkDto? network, IReadOnlySet<int> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        if (network?.Network is { } cidr && NetworkAddress.Contains(cidr, ip) && NewVmRules.VmIdFromIp(ip) is { } fromIp && !taken.Contains(fromIp))
            return (fromIp, RelocationVmIdOrigin.Rule);
        return !taken.Contains(sourceVmId) ? (sourceVmId, RelocationVmIdOrigin.Same) : (FirstFreeVmId(taken), RelocationVmIdOrigin.FirstFree);
    }

    /// <summary>
    ///     Why this number does not work at the destination, or null: within the Proxmox range, free (<paramref name="owners" />: number → name of the VM
    ///     that holds it at the destination) and not chosen for another VM of the same move (<paramref name="chosenFor" />).
    /// </summary>
    public static string? VmIdRefusal(int? vmId, string destination, IReadOnlyDictionary<int, string> owners, string? chosenFor)
    {
        ArgumentNullException.ThrowIfNull(owners);
        if (vmId is not { } id)
            return F(Messages.Relocation_VmId_None, destination);
        if (id is < NewVmRules.MinVmId or > NewVmRules.MaxVmId)
            return F(Messages.Relocation_VmId_Range, NewVmRules.MinVmId, NewVmRules.MaxVmId);
        if (owners.TryGetValue(id, out var owner))
            return F(Messages.Relocation_VmId_Taken, id, destination, owner);
        return chosenFor is null ? null : F(Messages.Relocation_VmId_Twice, id, chosenFor);
    }

    // ------------------------------------------------------------------ outils

    /// <summary>Last number in the range of VM IPs (adjustable).</summary>
    private static bool InVmRange(IPAddress address, VmIpRange range) =>
        address.AddressFamily == AddressFamily.InterNetwork && range.Contains(address.GetAddressBytes()[3]);

    private static bool Reserved(IPAddress address, IPNetwork net, string? gateway)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var value = ToUInt(address);
        var mask = net.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - net.PrefixLength);
        var network = ToUInt(net.BaseAddress) & mask;
        var broadcast = network | ~mask;
        return (net.PrefixLength <= 30 && (value == network || value == broadcast)) || (NetworkAddress.Ip(gateway) is { } gw && gw.Equals(address));
    }

    private static (string Ip, int Prefix)? Cidr(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text is "dhcp" or "manual" || !text.Contains('/', StringComparison.Ordinal))
            return null;
        var parts = text.Split('/');
        return NetworkAddress.Ip(parts[0]) is { AddressFamily: AddressFamily.InterNetwork } ip
               && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) && prefix <= 32
            ? (ip.ToString(), prefix)
            : null;
    }

    private static string? Option(string? value, string key) =>
        value?.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];

    /// <summary>Port of a PBS whose storage gives none.</summary>
    private const int PbsPort = 8007;

    /// <summary>Same fingerprint; one of the two missing: <paramref name="missing" />.</summary>
    private static bool SameKey(string? a, string? b, bool missing) =>
        string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) ? missing : string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SameServer(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static uint ToUInt(IPAddress address) => BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());

    private static IPAddress FromUInt(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return new IPAddress(bytes);
    }
}
