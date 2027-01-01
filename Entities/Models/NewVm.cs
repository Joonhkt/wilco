namespace Entities.Models;

/// <summary>
///     SDN VNet offered by "New VM…": its network gives the start of the IP (<see cref="Prefix" />, "198.51.100"), the person only
///     chooses the last number. Suggestion: the first free number (null: none).
/// </summary>
public sealed record NewVmVnetDto
{
    public string Name { get; init; } = "";
    public string? Alias { get; init; }
    public int? Tag { get; init; }

    /// <summary>First three numbers of the IP ("198.51.100").</summary>
    public string Prefix { get; init; } = "";

    /// <summary>Last number of the gateway (1 if it is not known).</summary>
    public int Gateway { get; init; } = 1;

    /// <summary>Prefix length of the network (24 for "198.51.100.0/24"): static address written by cloud-init.</summary>
    public int PrefixLength { get; init; } = 24;

    /// <summary>VMs connected to this VNet (the fullest one is offered by default).</summary>
    public int Guests { get; init; }

    public int? SuggestedOctet { get; init; }
    public int? SuggestedVmId { get; init; }

    /// <summary>
    ///     Free last numbers: neither a VM nor a node of any datacenter, nor a device seen by UniFi, excluding DHCP and gateway, within the
    ///     VM IP range (Settings); never listed, the IP is typed ("Clone" uses them to check it). The ping from the node is done during
    ///     the check and just before the creation.
    /// </summary>
    public IReadOnlyList<int> FreeOctets { get; init; } = [];
}

/// <summary>
///     SDN VNet that "New VM…" lists greyed out, not selectable, with its short reason: no known network, or SDN not applied yet
///     (<see cref="NotApplied" />, its bridge does not exist on the nodes yet).
/// </summary>
public sealed record NewVmUnusableVnetDto
{
    public string Name { get; init; } = "";
    public string? Alias { get; init; }
    public int? Tag { get; init; }
    public string Reason { get; init; } = "";

    /// <summary>Created in the SDN but not applied yet: the link leads to "Apply" rather than to adding a subnet.</summary>
    public bool NotApplied { get; init; }
}

/// <summary>
///     Bridge of an online node (vmbr0…) that "New VM…" offers after the VNets, and alone without SDN: no network known, hence DHCP or a
///     typed address, next free VM number.
/// </summary>
public sealed record NewVmBridgeDto(string Node, string Name, bool VlanAware = false, string? Comment = null);

/// <summary>Node on which to create the VM: state, maintenance (reason, null outside maintenance) and RAM.</summary>
public sealed record NewVmNodeDto
{
    public string Name { get; init; } = "";
    public bool Online { get; init; }
    public string? Maintenance { get; init; }

    /// <summary>Online but without KVM (<c>NodeKvmRules</c>): no VM starts on it; a container does.</summary>
    public bool NoKvm { get; init; }

    public long MemUsed { get; init; }
    public long MemTotal { get; init; }

    /// <summary>Real cores of the node.</summary>
    public int Cores { get; init; }

    /// <summary>vCPUs already assigned to the VMs and LXCs of the node (templates excluded): vCPU per core ratio shown at creation.</summary>
    public int AllocatedCores { get; init; }

    /// <summary>Recommended: online, not in maintenance, the most free RAM (<c>NewVmRules.RecommendNode</c>).</summary>
    public bool Recommended { get; init; }

    /// <summary>
    ///     Free RAM (bytes): the only measurement given to someone who creates through their object groups without seeing the nodes
    ///     (<see cref="NewVmOptionsDto.NodesRestricted" />); the other measurements are then zero.
    /// </summary>
    public long MemFree { get; init; }
}

/// <summary>Storage of a node that accepts VM disks.</summary>
public sealed record NewVmStorageDto
{
    public string Storage { get; init; } = "";
    public string Node { get; init; } = "";
    public bool Shared { get; init; }
    public long Total { get; init; }
    public long Used { get; init; }

    /// <summary>Proxmox type (rbd, nfs, lvmthin…): Ceph offered by default ahead of a NAS.</summary>
    public string Type { get; init; } = "";
}

/// <summary>
///     Source of a new VM: a ready image (clone of a cloud-init template from the Templates page, ready in a minute),
///     an ISO of the node (mounted by default, plus VirtIO drivers for Windows), or an in-house template ("From a template" link).
/// </summary>
public enum NewVmSystem
{
    Image,
    Iso,
    Template
}

/// <summary>
///     Family of the system installed from an ISO: it sets the Proxmox OS type and the proposed hardware (disk, network card,
///     QEMU agent). Without a choice, the family is inferred from the ISO name (Windows or Linux).
/// </summary>
public enum NewVmOsFamily
{
    Linux,
    Windows,
    Bsd,
    Solaris,
    Other
}

/// <summary>ISO image as seen from a node (storage that accepts ISOs): Proxmox identifier, file name, size, date added.</summary>
public sealed record NewVmIsoDto
{
    public string Node { get; init; } = "";
    public string VolId { get; init; } = "";
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public long CTime { get; init; }
}

/// <summary>Proposed values and bounds (Settings page): vCPU, RAM and disk in GB, DHCP range never offered.</summary>
public sealed record NewVmDefaultsDto
{
    public int Cores { get; init; } = 2;
    public int CoresMin { get; init; } = 1;
    public int CoresMax { get; init; } = 64;
    public int MemoryGb { get; init; } = 4;
    public int MemoryGbMin { get; init; } = 1;
    public int MemoryGbMax { get; init; } = 512;
    public int DiskGb { get; init; } = 50;
    public int DiskGbMin { get; init; } = 1;
    public int DiskGbMax { get; init; } = 4096;

    /// <summary>Step of the + / − arrows for the disk and the RAM (Settings).</summary>
    public int DiskGbStep { get; init; } = 5;

    public int MemoryGbStep { get; init; } = 1;

    /// <summary>vCPU step of a VM (Settings); 1 for an LXC.</summary>
    public int CoresStep { get; init; } = 2;

    /// <summary>One-click RAM values, in GB: VM and LXC (Settings).</summary>
    public IReadOnlyList<int> MemoryChoicesGb { get; init; } = [2, 4, 8, 16, 32, 64, 128];

    public IReadOnlyList<int> LxcMemoryChoicesGb { get; init; } = [1, 2, 4, 8, 16, 32];

    /// <summary>Maximum number of data disks in addition to the first one (Settings).</summary>
    public int ExtraDisksMax { get; init; } = 4;

    /// <summary>Maximum number of VMs created at once (Settings): the "+" of "Number" stops there.</summary>
    public int SeriesMax { get; init; } = 10;

    /// <summary>vCPU / core ratio shown in orange, and the one that fills the ring (red).</summary>
    public int CpuRatioWarning { get; init; } = 3;

    public int CpuRatioFull { get; init; } = 4;

    /// <summary>Health RAM thresholds of a node on this datacenter (its own, otherwise those from Settings): color of the RAM ring.</summary>
    public int RamWarningPercent { get; init; } = 80;

    public int RamCriticalPercent { get; init; } = 95;

    /// <summary>
    ///     RAM cap of a node after creation (100 minus the placement reserve, the same as "Migrate"): the recommended node respects it
    ///     as long as some node can.
    /// </summary>
    public int RamCeilingPercent { get; init; } = 100;

    /// <summary>VM IP range, as last numbers (Settings): outside it, refused.</summary>
    public int IpFrom { get; init; } = 2;

    public int IpTo { get; init; } = 254;

    public int DhcpStart { get; init; } = 151;
    public int DhcpEnd { get; init; } = 199;

    /// <summary>VirtIO drivers can be downloaded when creating a Windows VM (address filled in in Settings).</summary>
    public bool DriversDownload { get; init; }
}

/// <summary>"New VM…" choices for a datacenter. Neither the IPs nor the numbers in use leave the API: only the suggestions.</summary>
public sealed record NewVmOptionsDto
{
    /// <summary>
    ///     Choices reduced to the person's object groups (without the whole datacenter): nodes by name and free RAM only,
    ///     "Automatic: the most free" by default (empty node when sent), pool required, no container.
    /// </summary>
    public bool NodesRestricted { get; init; }

    /// <summary>
    ///     With <see cref="NodesRestricted" />: the person has one or more member nodes in their groups; they choose among them (<see cref="Nodes" />).
    ///     False: no choice, the window sends no node and the API takes the most free one.
    /// </summary>
    public bool NodesPickable { get; init; }

    /// <summary>Pools of the datacenter ("Pool" list of the window) with the client they carry, if there is one.</summary>
    public IReadOnlyList<PoolChoiceDto> Pools { get; init; } = [];

    /// <summary>Tags already set on the VMs of the datacenter, suggested while typing.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<NewVmVnetDto> Vnets { get; init; } = [];

    /// <summary>Names already taken in the cluster (VMs, containers, templates): next name suggested, taken name flagged.</summary>
    public IReadOnlyList<string> UsedNames { get; init; } = [];

    /// <summary>
    ///     VNets without a known network or not applied yet, listed greyed out after the others (link to the SDN to add a subnet to them
    ///     or apply).
    /// </summary>
    public IReadOnlyList<NewVmUnusableVnetDto> UnusableVnets { get; init; } = [];

    /// <summary>Bridges of each online node (VNets excluded), by name.</summary>
    public IReadOnlyList<NewVmBridgeDto> Bridges { get; init; } = [];

    public IReadOnlyList<NewVmNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<NewVmStorageDto> Storages { get; init; } = [];
    public IReadOnlyList<NewVmIsoDto> Isos { get; init; } = [];

    /// <summary>Ready cloud-init templates of the datacenter (drive, agent, serial console).</summary>
    public IReadOnlyList<CloudTemplateDto> Templates { get; init; } = [];

    public NewVmDefaultsDto Defaults { get; init; } = new();

    /// <summary>New LXC: storages of each node that accept containers (root disk, mount points).</summary>
    public IReadOnlyList<NewVmStorageDto> ContainerStorages { get; init; } = [];

    /// <summary>New LXC: templates already present, as seen from each node.</summary>
    public IReadOnlyList<NewLxcTemplateDto> ContainerTemplates { get; init; } = [];

    /// <summary>New LXC: templates from the Proxmox repository, downloaded on the spot if the node lacks them.</summary>
    public IReadOnlyList<NewLxcApplianceDto> Appliances { get; init; } = [];

    /// <summary>New LXC: storages of each node that accept templates (target of a download).</summary>
    public IReadOnlyList<NewVmStorageDto> TemplateStorages { get; init; } = [];

    /// <summary>CPU type: the best one common to the hosts (greyed out), those that work everywhere ("Advanced").</summary>
    public CpuChoiceDto Cpu { get; init; } = new();

    /// <summary>
    ///     QEMU agent installed in the VMs created from a Linux cloud-init template: configured snippets storage (null: nothing is installed), and
    ///     the nodes where it does not accept snippets (stated in the window, the creation is not blocked).
    /// </summary>
    public string? SnippetStorage { get; init; }

    public IReadOnlyList<string> SnippetStorageMissingOn { get; init; } = [];
}

/// <summary>Container template present on a storage seen by the node ("local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst").</summary>
public sealed record NewLxcTemplateDto(string Node, string VolId, string Name, long Size);

/// <summary>Template from the Proxmox repository (aplinfo): file name and title ("Debian 12 Bookworm (standard)").</summary>
public sealed record NewLxcApplianceDto(string Template, string Headline);

/// <summary>Mount point of a new LXC: storage, size in GB, path in the container ("/data").</summary>
public sealed record NewLxcMountRequest(string Storage, int SizeGb, string Path);

/// <summary>
///     Creation of an LXC: from a template already present (<see cref="Template" />) or downloaded first (<see cref="Appliance" />, to
///     <see cref="DownloadStorage" />), root disk and mount points, card on the VNet with the static IP <c>préfixe + Octet</c> (its number is
///     derived from it), root password or SSH keys, unprivileged container with nesting (recent systemd), start optional.
/// </summary>
public sealed record NewLxcRequest
{
    public string Name { get; init; } = "";
    public string? Template { get; init; }
    public string? Appliance { get; init; }
    public string? DownloadStorage { get; init; }
    public string Vnet { get; init; } = "";
    public int Octet { get; init; }

    /// <summary>
    ///     Bridge of the node (vmbr0…) instead of a VNet: <see cref="Vnet" /> and <see cref="Octet" /> ignored,
    ///     free number of the cluster, card on this bridge with <see cref="VlanTag" />, <see cref="Ip" /> (CIDR or dhcp) and <see cref="Gateway" />.
    /// </summary>
    public string? Bridge { get; init; }

    /// <summary>VLAN tag 1 to 4094 of the card on <see cref="Bridge" />; null: none.</summary>
    public int? VlanTag { get; init; }

    /// <summary>Address on <see cref="Bridge" />: IPv4 in CIDR or "dhcp"; null: dhcp.</summary>
    public string? Ip { get; init; }

    /// <summary>IPv4 gateway on <see cref="Bridge" /> (static address only); null: none.</summary>
    public string? Gateway { get; init; }

    public string Node { get; init; } = "";
    public string Storage { get; init; } = "";
    public int DiskGb { get; init; }
    public IReadOnlyList<NewLxcMountRequest> Mounts { get; init; } = [];
    public int Cores { get; init; }

    /// <summary>RAM in MB (in steps of 512 MB).</summary>
    public int MemoryMb { get; init; }

    public string? Password { get; init; }
    public IReadOnlyList<string> SshKeys { get; init; } = [];
    public bool Start { get; init; } = true;

    /// <summary>Proxmox pool of the new VM; empty: none.</summary>
    public string? Pool { get; init; }

    /// <summary>Tags set at creation.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(NewLxcRequest)} {{ Name = {Name}, Node = {Node}, Template = {Template ?? Appliance} }}";
}

/// <summary>Data disk in addition to the first one: storage, size in GB, "Advanced" boxes (null: ticked by default).</summary>
public sealed record NewVmDiskRequest(string Storage, int SizeGb, DiskOptions? Options = null);

/// <summary>Proxmox pool offered in the list, with the name of the client it belongs to (null: no client).</summary>
public sealed record PoolChoiceDto(string Id, string? Client);

/// <summary>Pools and tags of the datacenter for the "Tags and pool" window of the page.</summary>
public sealed record GuestPoolTagsOptionsDto
{
    public IReadOnlyList<PoolChoiceDto> Pools { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>"No pool" allowed: only with rights on the whole datacenter.</summary>
    public bool CanClearPool { get; init; }
}

/// <summary>Check of the last number of the IP while typing: VM number derived from the IP, and short refusal (null: accepted).</summary>
public sealed record NewVmCheckDto(string Vnet, int Octet, int? VmId, string? Refusal, string? Warning = null);

/// <summary>
///     Creation of a VM: empty (new disk on the chosen storage, installation from an ISO) or full clone of a cloud-init template
///     (<see cref="Template" />, first configuration written by cloud-init, disk enlarged), network card on the VNet, IP
///     <c>préfixe du VNet + Octet</c> (its number is derived from it), start optional.
/// </summary>
public sealed record NewVmRequest
{
    public string Name { get; init; } = "";
    public string Vnet { get; init; } = "";
    public int Octet { get; init; }

    /// <summary>
    ///     Bridge of the node (vmbr0…) instead of a VNet: <see cref="Vnet" />, <see cref="Octet" /> and <see cref="Dhcp" /> ignored, next free
    ///     number of the cluster, card on this bridge with <see cref="VlanTag" />.
    /// </summary>
    public string? Bridge { get; init; }

    /// <summary>VLAN tag 1 to 4094 of the card on <see cref="Bridge" />; null: none.</summary>
    public int? VlanTag { get; init; }

    /// <summary>Address on <see cref="Bridge" />: "dhcp" or null, or IPv4 in CIDR (ready template only, never for a series).</summary>
    public string? Ip { get; init; }

    /// <summary>IPv4 gateway on <see cref="Bridge" /> (fixed address only); null: none.</summary>
    public string? Gateway { get; init; }

    /// <summary>Node; empty: "Automatic: the most free" among those that carry the storage.</summary>
    public string Node { get; init; } = "";
    public string Storage { get; init; } = "";
    public int DiskGb { get; init; }

    /// <summary>"Advanced" boxes of the first disk (null: ticked by default); ignored with a template (the disk is its own).</summary>
    public DiskOptions? DiskOptions { get; init; }

    /// <summary>Proxmox identifier of the installation ISO ("local:iso/debian-12.7.0-amd64-netinst.iso"); empty with a template.</summary>
    public string Iso { get; init; } = "";

    /// <summary>
    ///     Windows ISO on a node without VirtIO drivers: have them downloaded first (address from Settings), then SCSI disk and virtio
    ///     card; otherwise SATA and e1000.
    /// </summary>
    public bool DownloadDrivers { get; init; }

    /// <summary>
    ///     System family of a VM installed from an ISO: Linux, Windows, BSD, Solaris or other; null (MCP tool,
    ///     old client): inferred from the ISO name, as before.
    /// </summary>
    public NewVmOsFamily? OsFamily { get; init; }

    /// <summary>Cloned cloud-init template (null: empty VM installed from the ISO).</summary>
    public int? Template { get; init; }

    /// <summary>First configuration (template only): account, public keys, DNS, domain, package update.</summary>
    public string CloudInitUser { get; init; } = "";

    public IReadOnlyList<string> CloudInitKeys { get; init; } = [];
    public string CloudInitDns { get; init; } = "";
    public string CloudInitSearchDomain { get; init; } = "";
    public bool CloudInitUpgrade { get; init; } = true;

    /// <summary>
    ///     Ready-to-use template: IP through DHCP instead of the static address; the last number chosen still gives the VM number.
    /// </summary>
    public bool Dhcp { get; init; }

    public int Cores { get; init; }

    /// <summary>CPU type ("Advanced"); null: the best one common to the hosts of the datacenter.</summary>
    public string? CpuType { get; init; }

    public int MemoryGb { get; init; }
    public bool Start { get; init; } = true;

    /// <summary>Proxmox pool of the new VMs; empty: none.</summary>
    public string? Pool { get; init; }

    /// <summary>Tags set at creation.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Data disks in addition to the first one (node storage, size in GB), in order (scsi1, scsi2…).</summary>
    public IReadOnlyList<NewVmDiskRequest> ExtraDisks { get; init; } = [];

    /// <summary>
    ///     VMs in series: empty, a single VM (<see cref="Name" />, <see cref="Octet" />); 2 rows or more, one VM per row with the
    ///     same choices, all on the chosen node, in one job (one non-blocking subtask per VM). Cap: Settings.
    /// </summary>
    public IReadOnlyList<NewVmSeriesItem> Series { get; init; } = [];
}

/// <summary>A VM of a series: its name and the last number of its IP on the chosen VNet (hence its number).</summary>
public sealed record NewVmSeriesItem(string Name, int Octet);

/// <summary>
///     Hardware of the VM according to its ISO: OS type, disk bus, network card model and virtio drivers CD (Windows; null:
///     none), UEFI with TPM 2.0 (Windows 11 client, <see cref="Services.NewVmRules.Windows11Values" />), QEMU agent (not set by default for BSD,
///     Solaris and the other systems: no agent is installed on them).
/// </summary>
public sealed record NewVmHardware(string OsType, string DiskKey, string NetModel, string? DriversIso, bool Uefi = false, bool Agent = true);
