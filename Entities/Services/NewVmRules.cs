using System.Globalization;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of "New VM…": start of the IP given by the VNet network, chosen last number (neither DHCP range, nor gateway, nor
///     taken address), VM number derived from the IP (198.51.100.2 → 51100002), recommended node, proposed storage and ISO, hardware according to the ISO
///     and configuration sent to Proxmox. Shared by the API (which rechecks everything) and the inventory window.
/// </summary>
public static partial class NewVmRules
{
    /// <summary>Smallest Proxmox VMID.</summary>
    public const int MinVmId = 100;

    /// <summary>Largest Proxmox VMID.</summary>
    public const int MaxVmId = 999_999_999;

    /// <summary>Proxmox OS type of a Windows ISO.</summary>
    public const string WindowsOsType = "win11";

    /// <summary>Proxmox OS type of the other ISOs (recent Linux).</summary>
    public const string LinuxOsType = "l26";

    /// <summary>Proxmox OS type for BSD and systems without a type of their own.</summary>
    public const string OtherOsType = "other";

    /// <summary>Proxmox OS type for Solaris and its derivatives.</summary>
    public const string SolarisOsType = "solaris";

    /// <summary>
    ///     Processor type while the hosts are not read: the one the Proxmox interface sets by default (the API leaves kvm64, without
    ///     SSE4.2 or POPCNT, which Windows 11 24H2, Windows Server 2025 and RHEL 9 and derivatives refuse). Otherwise the best common to the hosts
    ///     (<see cref="CpuTypeRules.Choose" />).
    /// </summary>
    public const string CpuType = CpuTypeRules.Default;

    /// <summary>
    ///     CPU type of a new VM: null, the best common to the hosts; otherwise one of those that work on all, or "host" (manual
    ///     choice); refusal for any other.
    /// </summary>
    public static string CpuTypeFor(string? requested, CpuChoiceDto choice, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(choice);
        refusal = null;
        if (string.IsNullOrWhiteSpace(requested))
            return choice.Best;
        var type = requested.Trim();
        if (CpuTypeRules.IsHost(type) || choice.Choices.Contains(type, StringComparer.Ordinal))
            return type;
        refusal = string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_CpuType, type);
        return choice.Best;
    }

    /// <summary>
    ///     No. to reserve in addition to that of the VM to hold its address: the one derived from the address, when the VM (clone with its own
    ///     no.) carries another; null when it is the same, or the address gives none.
    /// </summary>
    public static int? OwnAddressNumber(int vmId, int? fromIp) => fromIp is { } derived && derived != vmId ? derived : null;

    /// <summary>
    ///     VM number: 2nd and 3rd bytes then the 4th on three digits (198.51.100.2 → 51100002, 10.168.8.40 → 1688040). Null for an address that
    ///     is not an IPv4, or a number outside the Proxmox range (10.0.0.5 → 5).
    /// </summary>
    public static int? VmIdFromIp(string? ip)
    {
        if (Octets(ip) is not { } o)
            return null;
        var text = string.Create(CultureInfo.InvariantCulture, $"{o[1]}{o[2]}{o[3]:000}");
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id is >= MinVmId and <= MaxVmId ? (int)id : null;
    }

    /// <summary>Full IP: start given by the VNet ("198.51.100") and chosen last number.</summary>
    public static string Ip(string prefix, int octet) => string.Create(CultureInfo.InvariantCulture, $"{prefix}.{octet}");

    /// <summary>
    ///     Start of the IP (first three numbers) of an IPv4 network: "198.51.100.0/24" → "198.51.100". A network larger than a /24
    ///     (10.0.42.0/16) gives the /24 of its network address ("10.0.42"): only the last number is chosen, let's keep it simple. Null for
    ///     an unreadable or IPv6 network.
    /// </summary>
    public static string? Prefix(string? network) =>
        NetworkAddress.TryParse(network, out _, out var parsed) && parsed.BaseAddress.AddressFamily == AddressFamily.InterNetwork
            ? string.Join('.', parsed.BaseAddress.GetAddressBytes().Take(3).Select(b => b.ToString(CultureInfo.InvariantCulture)))
            : null;

    /// <summary>Prefix length of an IPv4 network ("198.51.100.0/24" → 24), 24 if it is unreadable.</summary>
    public static int PrefixLength(string? network) =>
        NetworkAddress.TryParse(network, out _, out var parsed) && parsed.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? parsed.PrefixLength : 24;

    /// <summary>Fixed address written by cloud-init: chosen IP, network prefix and VNet gateway ("198.51.100.41/24", "198.51.100.1").</summary>
    public static (string Address, string Gateway) StaticAddress(NewVmVnetDto vnet, int octet) =>
        (string.Create(CultureInfo.InvariantCulture, $"{Ip(vnet.Prefix, octet)}/{vnet.PrefixLength}"), Ip(vnet.Prefix, vnet.Gateway));

    /// <summary>Disk size of a template, in whole GB (rounded up): the clone cannot be smaller.</summary>
    public static int TemplateDiskGb(CloudTemplateDto template) => (int)Math.Ceiling(template.DiskBytes / (double)ByteUnits.Gib);

    /// <summary>Size proposed for the disk of a clone for which the user typed nothing: that of the template, within the bounds of the setting.</summary>
    public static int DiskForTemplate(CloudTemplateDto template, int min, int max) => Math.Clamp(TemplateDiskGb(template), min, Math.Max(min, max));

    /// <summary>
    ///     GB to add to the cloned disk ("+N GB" enlargement) so that it is at least <paramref name="wantedGb" />: counted from the
    ///     actual size rounded down (a 3.5 GB template requested at 20 GB gets 17, not 16); 0 up to its displayed size.
    /// </summary>
    public static int TemplateGrowGb(CloudTemplateDto template, int wantedGb) =>
        wantedGb <= TemplateDiskGb(template) ? 0 : wantedGb - (int)(template.DiskBytes >> 30);

    /// <summary>What a template lacks to be used by New VM: cloud-init drive, QEMU agent, serial console (Linux), separated by commas.</summary>
    public static string TemplateMissing(CloudTemplateDto template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return string.Join(", ", new[]
        {
            template.CloudInitDrive ? null : Messages.NewVm_Template_MissingDrive, template.Agent ? null : Messages.NewVm_Template_MissingAgent,
            template.Windows || template.SerialConsole ? null : Messages.NewVm_Template_MissingSerial
        }.OfType<string>());
    }

    /// <summary>Why this template cannot be cloned on this node (incomplete, disk local to another node), or null.</summary>
    public static string? TemplateRefusal(CloudTemplateDto template, string? node) =>
        !template.Ready ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Template_NotReady, TemplateMissing(template))
        : !template.Shared && template.Node != node ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Template_OtherNode, template.Node)
        : null;

    /// <summary>
    ///     Clone to a node other than that of the template: Proxmox only accepts shared storage ("can't clone to non-shared storage",
    ///     a local one is invisible from the other node). Refusal of the local storage with both nodes; null on the same node or for a shared one.
    /// </summary>
    public static string? CloneStorageRefusal(string storage, bool shared, string? sourceNode, string? targetNode) =>
        shared || string.IsNullOrEmpty(sourceNode) || string.IsNullOrEmpty(targetNode) || sourceNode == targetNode
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_CloneLocalStorage, storage, sourceNode, targetNode);

    /// <summary>
    ///     Clone to another node with no shared storage at all to offer: says why one cannot go further; null on the same
    ///     node or if there is one.
    /// </summary>
    public static string? CloneNoSharedStorageRefusal(IEnumerable<bool> sharedFlags, string? sourceNode, string? targetNode)
    {
        ArgumentNullException.ThrowIfNull(sharedFlags);
        return string.IsNullOrEmpty(sourceNode) || string.IsNullOrEmpty(targetNode) || sourceNode == targetNode || sharedFlags.Any(shared => shared)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_CloneNoShared, sourceNode, targetNode);
    }

    /// <summary>Last number of the gateway when it is in the /24 of the VNet, otherwise 1 (usual gateway).</summary>
    public static int GatewayOctet(string prefix, string? gateway) =>
        Octets(gateway) is { } o && string.Join('.', o.Take(3).Select(b => b.ToString(CultureInfo.InvariantCulture))) == prefix ? o[3] : 1;

    /// <summary>
    ///     Why this last number is not suitable, in a few words (outside the VM IP range <paramref name="range" />, DHCP range,
    ///     gateway, IP already taken, number taken), or null if it is suitable. <paramref name="usedIps" />: taken addresses (normalised form);
    ///     <paramref name="takenVmIds" />: VMIDs taken in the cluster, templates included. DHCP range: from <paramref name="dhcpStart" /> to
    ///     <paramref name="dhcpEnd" /> inclusive (empty if the start exceeds the end).
    /// </summary>
    public static string? OctetRefusal(string prefix, int octet, int gateway, VmIpRange range, int dhcpStart, int dhcpEnd, IReadOnlySet<string> usedIps,
        IReadOnlySet<int> takenVmIds)
    {
        if (range.Refusal(octet) is { } outside)
            return outside;
        if (octet >= dhcpStart && octet <= dhcpEnd)
            return Messages.NewVm_Refusal_Dhcp;
        if (octet == gateway)
            return Messages.NewVm_Refusal_Gateway;
        var ip = Ip(prefix, octet);
        if (usedIps.Contains(ip))
            return Messages.NewVm_Refusal_IpTaken;
        if (VmIdFromIp(ip) is not { } vmId)
            return Messages.NewVm_Refusal_VmIdOutOfRange;
        return takenVmIds.Contains(vmId) ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_VmIdTaken, vmId) : null;
    }

    /// <summary>
    ///     Warning (never a refusal) when the no. derived from the IP already has a backup group in a PBS (deleted machine): the
    ///     new backups would mix with the history of the old one; null otherwise.
    /// </summary>
    public static string? BackupGroupWarning(int? vmId, IReadOnlySet<int> backupGroupIds) =>
        vmId is { } id && backupGroupIds.Contains(id) ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Warning_BackupGroup, id) : null;

    /// <summary>Does the refusal come from an address or a number already taken (conflict) rather than from an input that breaks a rule?</summary>
    public static bool IsOccupied(string prefix, int octet, IReadOnlySet<string> usedIps, IReadOnlySet<int> takenVmIds) =>
        usedIps.Contains(Ip(prefix, octet)) || (VmIdFromIp(Ip(prefix, octet)) is { } id && takenVmIds.Contains(id));

    /// <summary>
    ///     First free last number of the VM IP range, going up (see <see cref="OctetRefusal" />); null if the VNet is full.
    /// </summary>
    public static int? FirstFreeOctet(string prefix, int gateway, VmIpRange range, int dhcpStart, int dhcpEnd, IReadOnlySet<string> usedIps,
        IReadOnlySet<int> takenVmIds)
    {
        foreach (var octet in range.Octets())
        {
            if (OctetRefusal(prefix, octet, gateway, range, dhcpStart, dhcpEnd, usedIps, takenVmIds) is null)
                return octet;
        }

        return null;
    }

    /// <summary>
    ///     Proposed VNets: those whose network is known (SDN subnet, otherwise the one the Network report deduces from its VLAN), with the
    ///     start of the IP, the gateway and the first free number; sorted by VLAN number then by name. A VNet without a known network, or
    ///     created in the SDN but not yet applied (its bridge does not exist on the nodes), cannot be chosen: <see cref="UnusableVnets" />.
    /// </summary>
    public static IReadOnlyList<NewVmVnetDto> Vnets(IEnumerable<NetworkVnetNetwork> networks, VmIpRange range, int dhcpStart, int dhcpEnd,
        IReadOnlySet<string> usedIps, IReadOnlySet<int> takenVmIds) =>
    [
        .. networks.Select(n => (n, Prefix: Prefix(n.Network)))
            .Where(x => x.Prefix is not null && !x.n.Vnet.NotApplied)
            .OrderBy(x => x.n.Vnet.Tag is null)
            .ThenBy(x => x.n.Vnet.Tag)
            .ThenBy(x => x.n.Vnet.Name, StringComparer.Ordinal)
            .Select(x =>
            {
                var prefix = x.Prefix!;
                var gateway = GatewayOctet(prefix, x.n.Gateway);
                var octet = FirstFreeOctet(prefix, gateway, range, dhcpStart, dhcpEnd, usedIps, takenVmIds);
                return new NewVmVnetDto
                {
                    Name = x.n.Vnet.Name, Alias = TextRules.NullIfBlank(x.n.Vnet.Alias), Tag = x.n.Vnet.Tag,
                    Prefix = prefix, Gateway = gateway, PrefixLength = PrefixLength(x.n.Network), Guests = x.n.Guests, SuggestedOctet = octet,
                    SuggestedVmId = octet is { } o ? VmIdFromIp(Ip(prefix, o)) : null
                };
            })
    ];

    /// <summary>
    ///     VNets without a known network (neither SDN IPv4 subnet, nor node or VM on their VLAN to deduce it) or not yet applied (SDN
    ///     pending: a VM created on it would have no network): listed greyed out by "New VM…" with their reason, rather than hidden;
    ///     not yet applied takes precedence; same order as <see cref="Vnets" />.
    /// </summary>
    public static IReadOnlyList<NewVmUnusableVnetDto> UnusableVnets(IEnumerable<NetworkVnetNetwork> networks) =>
    [
        .. networks.Where(n => n.Vnet.NotApplied || Prefix(n.Network) is null)
            .OrderBy(n => n.Vnet.Tag is null)
            .ThenBy(n => n.Vnet.Tag)
            .ThenBy(n => n.Vnet.Name, StringComparer.Ordinal)
            .Select(n => new NewVmUnusableVnetDto
            {
                Name = n.Vnet.Name, Alias = TextRules.NullIfBlank(n.Vnet.Alias), Tag = n.Vnet.Tag,
                Reason = n.Vnet.NotApplied ? Messages.NewVm_Vnet_NotApplied : Messages.NewVm_Vnet_NoIpv4Subnet, NotApplied = n.Vnet.NotApplied
            })
    ];

    /// <summary>Bridges of each online node, by name, as the network card of a VM lists them (<see cref="GuestNetworkChoices" />); VNets excluded.</summary>
    public static IReadOnlyList<NewVmBridgeDto> Bridges(NetworkDatacenterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return
        [
            .. facts.Nodes.Where(n => n.Online).SelectMany(n => GuestNetworkChoices.Build([], [], n.Interfaces)
                .Where(c => facts.Vnets.All(v => v.Name != c.Name))
                .Select(c => new NewVmBridgeDto(n.Name, c.Name, c.VlanAware, TextRules.NullIfBlank(c.Comment))))
        ];
    }

    /// <summary>VNet proposed by default: the one with the most VMs among those that still have a free IP (the first of the list on a tie).</summary>
    public static NewVmVnetDto? DefaultVnet(IReadOnlyList<NewVmVnetDto> vnets) =>
        vnets.Where(v => v.SuggestedOctet is not null).OrderByDescending(v => v.Guests).FirstOrDefault();

    /// <summary>
    ///     VNet proposed on opening: your last choice, retained as soon as it is made, if it still has a free IP
    ///     (<c>Mine</c> true), otherwise <see cref="DefaultVnet" /> ("the most used"). The text under the field says where the proposal comes from.
    /// </summary>
    public static (NewVmVnetDto? Vnet, bool Mine) ProposedVnet(IReadOnlyList<NewVmVnetDto> vnets, string? lastChosen) =>
        vnets.FirstOrDefault(v => v.Name == lastChosen && v.SuggestedOctet is not null) is { } mine ? (mine, true) : (DefaultVnet(vnets), false);

    /// <summary>
    ///     Why the node cannot receive the VM (offline, without KVM, in maintenance), or null. Without KVM: the reason takes precedence over a
    ///     maintenance (it outlasts it); a container (<paramref name="container" />) starts without KVM, only maintenance refuses it.
    /// </summary>
    public static string? NodeRefusal(NewVmNodeDto node, bool container = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.Online)
            return Messages.NewVm_Node_Offline;
        if (node.NoKvm && !container)
            return NodeKvmRules.Reason;
        return node.Maintenance is not null ? Messages.NewVm_Node_Maintenance : null;
    }

    /// <summary>
    ///     Recommended node: online, out of maintenance, where the VM fits, under the RAM cap (that of "Migrate", <paramref name="ceilingPercent" />)
    ///     after creation, then the least loaded in RAM (same computation as the RAM ring, <see cref="NewVmSizeRules.MemFraction" />); if none
    ///     fits under the cap, the least loaded anyway; null if none is suitable. <paramref name="addingBytes" />: RAM of the VM.
    /// </summary>
    public static string? RecommendNode(IEnumerable<NewVmNodeDto> nodes, long addingBytes = 0, int ceilingPercent = 100, bool container = false) =>
        nodes.Where(n => NodeRefusal(n, container) is null)
            .OrderByDescending(n => n.MemTotal > 0 && n.MemUsed + addingBytes <= n.MemTotal)
            .ThenByDescending(n => UnderCeiling(n, addingBytes, ceilingPercent))
            .ThenBy(n => NewVmSizeRules.MemFraction(n, addingBytes) ?? double.MaxValue)
            // Total RAM hidden (account limited to its groups): free RAM alone decides.
            .ThenByDescending(n => n.MemTotal > 0 ? 0 : FreeMemory(n))
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .FirstOrDefault()?.Name;

    /// <summary>
    ///     Node said to be "recommended": that of <see cref="RecommendNode" /> only if the VM fits on it (used RAM plus its own under the node
    ///     RAM, unknown RAM: yes); null if none can receive it (never a node "recommended" at 106%).
    /// </summary>
    public static string? AdvisedNode(IReadOnlyList<NewVmNodeDto> nodes, long addingBytes = 0, int ceilingPercent = 100, bool container = false) =>
        RecommendNode(nodes, addingBytes, ceilingPercent, container) is { } name && nodes.First(n => n.Name == name) is var node
                                                                             && (node.MemTotal <= 0 || node.MemUsed + addingBytes <= node.MemTotal)
            ? name
            : null;

    /// <summary>
    ///     Why no node is recommended: "No node recommended: 12 GB of RAM are missing everywhere" (the smallest missing
    ///     share, rounded up to the GB), or null when a node is recommended, no node is usable or the RAM of a node is unknown.
    /// </summary>
    public static string? NoAdvisedNodeReason(IReadOnlyList<NewVmNodeDto> nodes, long addingBytes = 0, bool container = false)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var usable = nodes.Where(n => NodeRefusal(n, container) is null).ToList();
        if (usable.Count == 0 || usable.Any(n => n.MemTotal <= 0) || usable.Any(n => n.MemUsed + addingBytes <= n.MemTotal))
            return null;
        var missing = usable.Min(n => n.MemUsed + addingBytes - n.MemTotal);
        return string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Node_NoneAdvised, ((missing + (1L << 30) - 1) >> 30).ToString(CultureInfo.CurrentCulture));
    }

    /// <summary>Free RAM of a node: the measurement given to those who do not see the nodes (<see cref="NewVmNodeDto.MemFree" />), otherwise total minus used.</summary>
    public static long FreeMemory(NewVmNodeDto node) => node.MemFree > 0 ? node.MemFree : Math.Max(0, node.MemTotal - node.MemUsed);

    /// <summary>The node stays under the RAM cap after creation (unknown RAM: yes).</summary>
    public static bool UnderCeiling(NewVmNodeDto node, long addingBytes, int ceilingPercent) =>
        NewVmSizeRules.MemFraction(node, addingBytes) is not { } fraction || fraction * 100 <= ceilingPercent;

    /// <summary>
    ///     "tight: 93% of RAM after creation" for the recommended node that exceeds the cap, otherwise null. VM RAM larger than that
    ///     of the node: the refusal (<see cref="NewVmSizeRules.NodeMemoryRefusal" />) rather than a meaningless percentage ("640400%").
    /// </summary>
    public static string? TightNote(NewVmNodeDto node, long addingBytes, int ceilingPercent) =>
        UnderCeiling(node, addingBytes, ceilingPercent)
            ? null
            : NewVmSizeRules.NodeMemoryRefusal(node, addingBytes) ?? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Node_Tight, (int)Math.Round((NewVmSizeRules.MemFraction(node, addingBytes) ?? 0) * 100, MidpointRounding.AwayFromZero));

    /// <summary>Free space of a storage.</summary>
    public static long Free(NewVmStorageDto storage) => Math.Max(0, storage.Total - storage.Used);

    /// <summary>Size of a disk in GB (GiB, like Proxmox), in bytes.</summary>
    public static long DiskBytes(int diskGb) => (long)Math.Max(0, diskGb) << 30;

    /// <summary>Storages of the node that accept VM disks.</summary>
    public static IReadOnlyList<NewVmStorageDto> NodeStorages(IEnumerable<NewVmStorageDto> storages, string? node) =>
        [.. storages.Where(s => s.Node == node)];

    /// <summary>
    ///     Storage proposed on the node: one that has room for the disk first, then Ceph, another shared one, a NAS, a local one
    ///     (<see cref="StorageRank" />), then the one with most free space; null if the node has none.
    /// </summary>
    public static string? DefaultStorage(IEnumerable<NewVmStorageDto> storages, string? node, int diskGb) =>
        NodeStorages(storages, node)
            .OrderByDescending(s => Free(s) >= DiskBytes(diskGb))
            .ThenBy(s => StorageRank(s.Type, s.Shared))
            .ThenByDescending(Free)
            .ThenBy(s => s.Storage, StringComparer.Ordinal)
            .FirstOrDefault()?.Storage;

    /// <summary>
    ///     Order of the storages proposed by default (0 first): Ceph, then another shared one, then a NAS (NFS, CIFS: the most free,
    ///     but slow, usually for backups and ISOs), then a local disk.
    /// </summary>
    public static int StorageRank(string? type, bool shared) =>
        type is "rbd" or "cephfs" ? 0
        : type is "nfs" or "cifs" ? 2
        : shared ? 1
        : 3;

    /// <summary>
    ///     Why the storage cannot receive the disk (not enough room, with what is missing: "Not enough room, 20 GB missing
    ///     on ceph-test"), or null.
    /// </summary>
    public static string? StorageRefusal(NewVmStorageDto storage, int diskGb)
    {
        ArgumentNullException.ThrowIfNull(storage);
        var missing = DiskBytes(diskGb) - Free(storage);
        return missing <= 0
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_StorageMissing, ((missing + (1L << 30) - 1) >> 30).ToString(CultureInfo.CurrentCulture), storage.Storage);
    }

    /// <summary>File name of an ISO: "local:iso/debian-12.7.0-amd64-netinst.iso" → "debian-12.7.0-amd64-netinst.iso".</summary>
    public static string IsoName(string volId)
    {
        var slash = volId.LastIndexOf('/');
        var colon = volId.IndexOf(':', StringComparison.Ordinal);
        return slash >= 0 ? volId[(slash + 1)..] : colon >= 0 ? volId[(colon + 1)..] : volId;
    }

    /// <summary>ISO of the virtio drivers for Windows (virtio-win-0.1.262.iso): never proposed for installation.</summary>
    public static bool IsDriversIso(string name) => name.StartsWith("virtio-win", StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows ISO: its name contains "win" (case-insensitive).</summary>
    public static bool IsWindowsIso(string name) => name.Contains("win", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     ISO of client Windows 11 ("Win11_24H2_French_x64.iso", "windows_11_business_editions…", build 22000 and above marked CLIENT):
    ///     never a Server, Windows 10 or doubtful ISO ("win.iso"), which stay in BIOS.
    /// </summary>
    public static bool IsWindows11ClientIso(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Contains("server", StringComparison.OrdinalIgnoreCase) || name.Contains("srv", StringComparison.OrdinalIgnoreCase) || IsDriversIso(name))
            return false;
        return Windows11Name().IsMatch(name)
               || (Windows11Build().IsMatch(name) && name.Contains("client", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     What Windows 11 requires at installation: UEFI (OVMF), q35 machine, EFI disk with Microsoft keys (Secure Boot) and TPM 2.0,
    ///     both small volumes on the disk storage.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Windows11Values(string storage) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["bios"] = "ovmf",
        ["machine"] = "q35",
        ["efidisk0"] = $"{storage}:1,efitype=4m,pre-enrolled-keys=1",
        ["tpmstate0"] = $"{storage}:1,version=v2.0"
    };

    [GeneratedRegex(@"win(?:dows)?[-_ ]?11(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Windows11Name();

    // Windows 11 build (22000 and above) at the head of Microsoft ISOs: "22631.2428.…", "26100.1742.…" (Server 2025 too: CLIENT required).
    [GeneratedRegex(@"^2[2-9]\d{3}\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Windows11Build();

    /// <summary>Installation ISOs proposed on a node: without the virtio drivers or the installation answer files, the most recent first.</summary>
    public static IReadOnlyList<NewVmIsoDto> InstallIsos(IEnumerable<NewVmIsoDto> isos, string? node) =>
    [
        .. isos.Where(i => i.Node == node && !IsDriversIso(i.Name) && IsoNames.Describe(i.Name).Kind != IsoKind.Answers)
            .OrderByDescending(i => i.CTime)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.VolId, StringComparer.Ordinal)
    ];

    /// <summary>Most recent virtio drivers ISO seen from the node, null if there is none.</summary>
    public static string? DriversIso(IEnumerable<NewVmIsoDto> isos, string? node) =>
        isos.Where(i => i.Node == node && IsDriversIso(i.Name)).OrderByDescending(i => i.CTime).ThenBy(i => i.VolId, StringComparer.Ordinal)
            .FirstOrDefault()?.VolId;

    /// <summary>
    ///     Hardware according to the ISO: Linux (l26) on a virtio SCSI disk and a virtio NIC; Windows (win11) too, with the virtio drivers as a
    ///     second CD when the node has them, otherwise a SATA disk and an e1000 NIC, which Windows recognises without a driver; client Windows 11 in
    ///     UEFI with TPM (<see cref="Windows11Values" />).
    /// </summary>
    public static NewVmHardware Hardware(string isoName, string? driversIso, NewVmOsFamily? family = null)
    {
        switch (family ?? FamilyOf(isoName))
        {
            case NewVmOsFamily.Windows:
                var uefi = IsWindows11ClientIso(isoName);
                return driversIso is null
                    ? new NewVmHardware(WindowsOsType, "sata0", "e1000", null, uefi)
                    : new NewVmHardware(WindowsOsType, "scsi0", "virtio", driversIso, uefi);
            // BSD: Proxmox has no "BSD" type, "other"; FreeBSD and OpenBSD read the virtio disk and NIC; no agent.
            case NewVmOsFamily.Bsd:
                return new NewVmHardware(OtherOsType, "scsi0", "virtio", null, Agent: false);
            // Solaris: "solaris" type, SATA disk and e1000 NIC that the kernel recognises without a driver; no agent.
            case NewVmOsFamily.Solaris:
                return new NewVmHardware(SolarisOsType, "sata0", "e1000", null, Agent: false);
            case NewVmOsFamily.Other:
                return new NewVmHardware(OtherOsType, "sata0", "e1000", null, Agent: false);
            default:
                return new NewVmHardware(LinuxOsType, "scsi0", "virtio", null);
        }
    }

    /// <summary>Family deduced from the ISO name when nothing is chosen: Windows if the name says so, otherwise Linux.</summary>
    public static NewVmOsFamily FamilyOf(string isoName) => IsWindowsIso(isoName) ? NewVmOsFamily.Windows : NewVmOsFamily.Linux;

    /// <summary>Refusal of an unknown family (the value from a newer client or from a hand-made call); null if it is valid or absent.</summary>
    public static string? FamilyRefusal(NewVmOsFamily? family) =>
        family is null || Enum.IsDefined(family.Value) ? null : Messages.NewVm_Error_OsFamily;

    /// <summary>
    ///     Sizes proposed as chips ("2,4,8,16" → [2, 4, 8, 16]): whole numbers within bounds, without duplicates, sorted; an unreadable
    ///     piece is ignored.
    /// </summary>
    public static IReadOnlyList<int> Choices(string? text, int min, int max) =>
    [
        .. (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : (int?)null)
            .OfType<int>().Where(v => v >= min && v <= max).Distinct().Order()
    ];

    /// <summary>Allocated vCPUs per physical core of a node (0: unknown cores); <paramref name="adding" />: those of the machine created.</summary>
    public static double CpuRatio(NewVmNodeDto node, int adding = 0)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Cores <= 0 ? 0 : (node.AllocatedCores + Math.Max(0, adding)) / (double)node.Cores;
    }

    /// <summary>"×2.4": a ratio of vCPUs per core, one decimal.</summary>
    public static string RatioText(double ratio) => "×" + ratio.ToString("0.0", CultureInfo.CurrentCulture);

    /// <summary>
    ///     Square of a storage for the disk to place (one storage per disk, room counted with disks cumulated):
    ///     refusal if its free space does not hold all the disks of the VM, with the total requested ("150 GB requested in total" for 100 + 50 GB);
    ///     null if it holds them. <paramref name="disks" />: storage (null: not chosen yet) and size of each disk, in order;
    ///     <paramref name="count" />: number of VMs created at once (series), each has its disks.
    /// </summary>
    public static string? DiskPlacementRefusal(NewVmStorageDto storage, IReadOnlyList<(string? Storage, int SizeGb)> disks, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(disks);
        var total = Capped(disks.Sum(d => (long)Math.Max(0, d.SizeGb)) * Math.Max(1, count));
        return Free(storage) < DiskBytes(total) ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_StorageCumulative, total) : null;
    }

    /// <summary>
    ///     Room requested on each storage by the first disk and the additional disks (GB, per storage): room is checked storage
    ///     by storage, disks cumulated.
    /// </summary>
    public static IReadOnlyDictionary<string, int> DiskGbByStorage(string firstStorage, int firstGb, IEnumerable<NewVmDiskRequest> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        var sums = new Dictionary<string, int>(StringComparer.Ordinal) { [firstStorage] = firstGb };
        foreach (var disk in extra)
            sums[disk.Storage] = Capped((long)sums.GetValueOrDefault(disk.Storage) + disk.SizeGb);
        return sums;
    }

    /// <summary>Total in GB, at most the largest integer (more than any storage): never a negative one.</summary>
    private static int Capped(long gb) => (int)Math.Min(gb, int.MaxValue);

    /// <summary>
    ///     Parameters of POST /nodes/{node}/qemu: empty VM, new disk of <paramref name="diskGb" /> GB on the storage, ISO as CD (ide2),
    ///     drivers as second CD (ide0), NIC on the VNet (without a VLAN: the VNet carries it) or on a bridge with its VLAN, chosen CPU type (x86-64-v2-AES by default), agent,
    ///     boot from the disk then the CD (an empty disk hands over to the installation). Disk with its options
    ///     (<see cref="DiskAddRules.Options" />).
    /// </summary>
    public static Dictionary<string, string?> CreateValues(int vmId, string name, int cores, int memoryGb, string storage, int diskGb, string iso,
        string vnet, NewVmHardware hardware, DiskOptions diskOptions, string cpuType = CpuType, string? pool = null, IReadOnlyList<string>? tags = null,
        int? vlanTag = null)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            ["name"] = name,
            ["ostype"] = hardware.OsType,
            ["cpu"] = cpuType,
            ["cores"] = cores.ToString(CultureInfo.InvariantCulture),
            ["memory"] = (memoryGb * 1024L).ToString(CultureInfo.InvariantCulture),
            ["scsihw"] = DiskAddRules.SingleScsiController,
            [hardware.DiskKey] = DiskAddRules.Value(storage, diskGb, hardware.DiskKey, DiskAddRules.SingleScsiController, diskOptions),
            ["ide2"] = $"{iso},media=cdrom",
            ["net0"] = Card(hardware.NetModel, vnet, vlanTag),
            ["agent"] = hardware.Agent ? "1" : "0",
            ["boot"] = $"order={hardware.DiskKey};ide2"
        };
        if (hardware.DriversIso is { } drivers)
            values["ide0"] = $"{drivers},media=cdrom";
        if (hardware.Uefi)
        {
            foreach (var (key, value) in Windows11Values(storage))
                values[key] = value;
        }

        AddPoolAndTags(values, pool, tags);
        return values;
    }

    /// <summary>Network card of a VM: "virtio,bridge=vmbr0,tag=20" (Proxmox draws the MAC address).</summary>
    public static string Card(string model, string bridge, int? vlanTag) =>
        $"{model},bridge={bridge}" + (vlanTag is { } tag ? string.Create(CultureInfo.InvariantCulture, $",tag={tag}") : "");

    /// <summary>Pool and tags at creation: <c>pool</c> and <c>tags</c> (separated by ";") only if there are any.</summary>
    public static void AddPoolAndTags(IDictionary<string, string?> values, string? pool, IReadOnlyList<string>? tags)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!string.IsNullOrWhiteSpace(pool))
            values["pool"] = pool.Trim();
        if (tags is { Count: > 0 })
            values["tags"] = string.Join(';', tags);
    }

    /// <summary>Privileges that Proxmox requires on "/vms/{n°}" to create an empty VM (POST /nodes/{node}/qemu, <see cref="CreateValues" />).</summary>
    public static readonly IReadOnlyList<string> CreatePrivileges =
    [
        "VM.Allocate", "VM.Config.Disk", "VM.Config.CDROM", "VM.Config.CPU", "VM.Config.Memory", "VM.Config.Network", "VM.Config.Options", "VM.Config.HWType"
    ];

    /// <summary>
    ///     Privileges required on "/vms/{n°}" to clone a template then configure it (cloud-init, NIC, vCPU and RAM, enlarged disk).
    /// </summary>
    public static readonly IReadOnlyList<string> ClonePrivileges =
        ["VM.Allocate", "VM.Config.Cloudinit", "VM.Config.Network", "VM.Config.CPU", "VM.Config.Memory", "VM.Config.Disk"];

    /// <summary>Privilege required on "/vms/{n°}" to start the VM at the end ("Start" ticked).</summary>
    public const string StartPrivilege = "VM.PowerMgmt";

    /// <summary>
    ///     Token permissions to check before launching a New VM (pure core): on the VM to create (<see cref="CreatePrivileges" />, or
    ///     <see cref="ClonePrivileges" /> from a template, and <see cref="StartPrivilege" /> to start it), Datastore.AllocateSpace on
    ///     the disk storage, Datastore.Audit or AllocateSpace on that of each inserted ISO (Proxmox rule to read an ISO), SDN.Use
    ///     on the VNet ("localnetwork" zone for a bridge outside SDN). Proxmox checks them itself and does not always say which one is missing.
    /// </summary>
    /// <param name="vmId">VM number.</param>
    /// <param name="storage">Disk storage.</param>
    /// <param name="vnet">VNet of the NIC, or bridge with its VLAN ("vmbr0/20").</param>
    /// <param name="zone">SDN zone of the VNet; null: bridge outside SDN.</param>
    /// <param name="fromTemplate">Clone of a cloud-init template.</param>
    /// <param name="isos">Volumes of the inserted ISOs ("local:iso/debian.iso", VirtIO drivers); none from a template.</param>
    /// <param name="start">"Start" ticked.</param>
    /// <param name="driversStorage">Storage where the VirtIO drivers are first downloaded (Datastore.AllocateTemplate); null: nothing to download.</param>
    public static IReadOnlyList<RestoreRight> RequiredRights(int vmId, string storage, string vnet, string? zone, bool fromTemplate,
        IEnumerable<string>? isos = null, bool start = false, string? driversStorage = null)
    {
        var vm = "/vms/" + vmId.ToString(CultureInfo.InvariantCulture);
        var rights = (fromTemplate ? ClonePrivileges : CreatePrivileges).Select(p => new RestoreRight(vm, p)).ToList();
        if (start)
            rights.Add(new RestoreRight(vm, StartPrivilege));
        rights.Add(new RestoreRight($"/storage/{storage}", RestoreAccessRules.AllocateSpace));
        // ISO: Proxmox asks for Datastore.AllocateSpace or Datastore.Audit on its storage; Audit, the lesser one, is the recommended one.
        rights.AddRange((isos ?? []).Select(IsoStorage).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(s => new RestoreRight($"/storage/{s}", RestoreAccessRules.Audit, RestoreAccessRules.AllocateSpace)));
        if (driversStorage is not null)
            rights.Add(new RestoreRight($"/storage/{driversStorage}", TokenCommands.IsoPrivilege));
        rights.Add(new RestoreRight($"/sdn/zones/{(string.IsNullOrWhiteSpace(zone) ? RestoreAccessRules.LocalNetworkZone : zone)}/{vnet}", RestoreAccessRules.SdnUse));
        return rights;
    }

    /// <summary>Storage of a volume ("local:iso/debian.iso": "local"); null if it has none.</summary>
    public static string? IsoStorage(string? volId) =>
        volId?.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon ? volId[..colon] : null;

    /// <summary>
    ///     Addresses taken according to a reading of the Network report: VMs and containers (agent, interfaces, configuration) and nodes. Null if the
    ///     reading is not reliable (unreachable datacenter, unreadable VM configuration): a taken IP would pass for free.
    /// </summary>
    public static IReadOnlySet<string>? UsedIps(NetworkDatacenterFacts facts)
    {
        if (!facts.Reachable || facts.Guests.Any(g => g.ConfigUnread))
            return null;
        var nodes = facts.Nodes.SelectMany(n => n.Interfaces.Select(i => i.Cidr?.Split('/')[0]).Append(n.ManagementIp));
        return facts.Guests.SelectMany(g => g.Ips).Concat(nodes)
            .Select(ip => NetworkAddress.Ip(ip)?.ToString())
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The four numbers of an IPv4, null otherwise.</summary>
    private static byte[]? Octets(string? ip) =>
        NetworkAddress.Ip(ip) is { AddressFamily: AddressFamily.InterNetwork } address ? address.GetAddressBytes() : null;
}
