using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface INewVmService
{
    /// <summary>
    ///     Choices of "New VM…": SDN VNets whose network is known (start of the IP, first free last number), nodes, disk
    ///     storages, ISOs of each node, suggested values. The IPs and numbers taken are read over the whole datacenter, whatever the caller's
    ///     scope, and are never returned.
    /// </summary>
    Task<NewVmOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Existing pools (with their client) and tags of the datacenter: "Pool" and "Tags" of the creation window and the page.</summary>
    Task<GuestPoolTagsOptionsDto> GetPoolTagsOptionsAsync(string datacenterId, string function, CancellationToken ct);

    /// <summary>
    ///     Checks the last number of the IP on a VNet: VM number derived from the IP, short refusal that says who holds the address (VM or node of
    ///     any datacenter, UniFi device); if free, it is pinged from <paramref name="node" />.
    /// </summary>
    Task<NewVmCheckDto> CheckAsync(string datacenterId, string? vnet, int octet, string? node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Checks everything again then launches a job: creation of the empty VM (number derived from the IP, new disk, ISO, card on the VNet),
    ///     start if
    ///     requested. One creation at a time: two creations never get the same number.
    /// </summary>
    Task<JobDto> CreateAsync(string datacenterId, NewVmRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     New LXC: everything is checked again, then a job downloads the template if missing, creates the container and starts it if requested.
    /// </summary>
    Task<JobDto> CreateContainerAsync(string datacenterId, NewLxcRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Choices of the "Clone" window: those of the VM page, plus the source VNet (suggested number derived from its first free IP)
    ///     and the fixed cloud-init address of the source, which the clone must not keep.
    /// </summary>
    Task<CloneOptionsDto> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>VNet of a card (cloud-init) with its free IPs; 404 if the bridge is not a known VNet.</summary>
    Task<NewVmVnetDto> GetCloudInitNetworkAsync(string datacenterId, int vmId, string bridge, CancellationToken ct);

    /// <summary>Names of the SDN VNets of the VM's datacenter (the Cloud-init window only offers "Take a free IP" to those).</summary>
    Task<string[]> GetVnetNamesAsync(string datacenterId, CancellationToken ct);

    /// <summary>Cloud-init: refuses (409) a newly set fixed IP that another machine already holds.</summary>
    Task EnsureCloudInitIpsFreeAsync(string datacenterId, int vmId, CloudInitUpdateRequest request, CancellationToken ct);

    /// <summary>
    ///     Clone: without a new IP, the clone task alone; with one (cloud-init VM with a fixed IP), the IP is checked again and reserved like a
    ///     creation, then a job clones and sets the address before any start.
    /// </summary>
    Task<OperationResult> CloneAsync(string datacenterId, int vmId, CloneRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Lab: <paramref name="count" /> free fixed IPs on the VNet of the VLAN, in the "VM IPs" range (outside DHCP and gateway): no VM or node
    ///     of any datacenter, no UniFi device, no address of <paramref name="reserved" /> (creations in progress), no ping answer from
    ///     <paramref name="node" />. No known network for this VLAN: 409; not enough free addresses: 409.
    /// </summary>
    Task<LaboAddressing> ChooseLaboAddressesAsync(string datacenterId, int vlan, int count, IReadOnlySet<string> reserved, string? node, AppUser user,
        CancellationToken ct);

    /// <summary>Kept Helper-Scripts catalog (read again in the background every night, never here).</summary>
    Task<HelperScriptCatalogDto> GetHelperScriptsAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     New LXC through a Helper-Scripts script: everything is checked again (arming first), then a job runs the script on the node through the
    ///     maintenance SSH key, without questions, and verifies the created container.
    /// </summary>
    Task<JobDto> LaunchHelperScriptAsync(string datacenterId, HelperScriptRequest request, AppUser user, CancellationToken ct);
}

/// <summary>"New VM…" of the inventory: empty VM installed from an ISO, VM number derived from its IP (<see cref="NewVmRules" />).</summary>
internal sealed partial class NewVmService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    INetworkService network,
    IGuestOperationsService guests,
    ICloudTemplateService templates,
    IJobRunner jobs,
    ISettingsService settings,
    MaintenanceRegistry maintenances,
    IAuditService audit,
    ITaskTracker tracker,
    IDatacenterRepository datacenters,
    IUnifiReader unifi,
    IPbsService pbs,
    NodeSshService ssh,
    HelperScriptCatalogService helperScripts,
    IAccessContext access,
    ICpuTypeService cpus,
    IClientRegistry registry,
    IResourceScope resources,
    ILogger<NewVmService> logger) : INewVmService, IDisposable
{
    /// <summary>Verification then reservation of the number, one creation at a time.</summary>
    private readonly SemaphoreSlim _Gate = new(1, 1);

    /// <summary>Numbers reserved by launched creations whose VM is not yet posted (released after the creation POST).</summary>
    private readonly ConcurrentDictionary<(string Datacenter, int VmId), byte> _Reserved = new();

    /// <summary>Reservations still held by each launched job, released at its end (step before creation failed, job interrupted).</summary>
    private JobReservations<(string Datacenter, int VmId)>? _Held;

    private JobReservations<(string Datacenter, int VmId)> Held
    {
        get
        {
            if (_Held is { } held)
                return held;
            var created = new JobReservations<(string Datacenter, int VmId)>(ReleaseHeld);
            if (Interlocked.CompareExchange(ref _Held, created, null) is { } other)
                return other;
            jobs.Finished += job => created.Finished(job.Id);
            return created;
        }
    }

    /// <summary>The launched job holds these numbers until its end at the latest; already finished: released right away.</summary>
    private void HoldUntilFinished(JobDto job, string datacenterId, IEnumerable<int> vmIds)
    {
        Held.Track(job.Id, vmIds.Select(id => (datacenterId, id)), finished: false);
        if (jobs.Get(job.Id) is not { IsFinished: false })
            Held.Finished(job.Id);
    }

    /// <summary>
    ///     Fixed addresses set by a clone (number holding the address), released only after a re-read of their datacenter network: the
    ///     cached reading said the IP was free until the next one, and another creation took it again.
    /// </summary>
    private readonly ConcurrentDictionary<(string Datacenter, int VmId), DatacenterRecord> _AfterNetworkRead = new();

    /// <summary>End of the job: the number released, after the network re-read if it holds a set address.</summary>
    private void ReleaseHeld((string Datacenter, int VmId) key)
    {
        if (!_AfterNetworkRead.TryRemove(key, out var datacenter))
        {
            _Reserved.TryRemove(key, out _);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await network.RefreshDatacenterQuietlyAsync(datacenter);
            }
            finally
            {
                _Reserved.TryRemove(key, out _);
            }
        });
    }

    /// <summary>Number released by its step (creation posted or refused).</summary>
    private void Release(string datacenterId, int vmId)
    {
        _Reserved.TryRemove((datacenterId, vmId), out _);
        _Held?.Forget((datacenterId, vmId));
    }

    public void Dispose() => _Gate.Dispose();

    public async Task<NewVmOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var allTask = inventory.GetGuestsAsync(datacenter, ct);
        var storagesTask = inventory.GetStoragesAsync(datacenter, ct);
        var nodesTask = NodesAsync(datacenter, ct);
        var factsTask = network.GetSureFactsAsync(datacenter, ct);
        var storages = await storagesTask;
        var nodes = await nodesTask;
        var isosTask = IsosAsync(datacenter, storages, nodes, ct);
        var templatesTask = TemplatesAsync(datacenterId, ct);
        var cpuTask = cpus.GetAsync(datacenter, ct);
        var facts = await factsTask;
        var defaults = Defaults();
        var ram = settings.RamThresholds(datacenter);
        var ceiling = MigrationReserveRules.Ceiling(settings.PlacementReserve(datacenter));
        var recommended = NewVmRules.RecommendNode(nodes, (long)defaults.MemoryGb << 30, ceiling);
        // Free IPs only: addresses of all datacenters and UniFi discarded; the IP is typed, never a list.
        var all = await allTask;
        var owners = await OwnersAsync(datacenter, facts, all, ct);
        var taken = Taken(datacenter, all);
        // A number whose backups a PBS keeps (deleted machine) is not suggested: the next free IP is taken.
        var suggestTaken = taken.Concat(await pbs.GetBackupGroupIdsAsync(datacenter.Id, ct)).ToHashSet();
        var networks = NetworkReport.VnetNetworks(facts);
        var poolTags = await GetPoolTagsOptionsAsync(datacenterId, Capabilities.VmCreate, ct);
        var options = new NewVmOptionsDto
        {
            Bridges = NewVmRules.Bridges(facts),
            UsedNames = [.. all.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            Vnets =
            [
                .. NewVmRules.Vnets(networks, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd,
                    owners.Keys.ToHashSet(StringComparer.Ordinal), suggestTaken)
            ],
            UnusableVnets = NewVmRules.UnusableVnets(networks),
            Nodes = [.. nodes.Select(n => n with { Recommended = n.Name == recommended })],
            Storages = ImageStorages(storages),
            Isos = await isosTask,
            Templates = await templatesTask,
            Defaults = defaults with { RamWarningPercent = ram.Warning, RamCriticalPercent = ram.Critical, RamCeilingPercent = ceiling },
            Cpu = await cpuTask,
            SnippetStorage = SnippetStorage(),
            SnippetStorageMissingOn = AgentSnippetRules.NodesWithout(SnippetStorage(), nodes.Select(n => n.Name), storages),
            Pools = poolTags.Pools,
            Tags = poolTags.Tags
        };
        options = await WithContainerOptionsAsync(datacenter, options, storages, ct);
        // Object groups: without the whole datacenter, choices reduced to their resources, nodes by name and free RAM.
        var templatePools = all.Where(g => g.IsTemplate).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Pool);
        var visible = access.Scope(Capabilities.Infrastructure).Filter(all).Select(g => g.Name);
        return ResourceScopeRules.Options(options, resources.Of(Capabilities.VmCreate), datacenter.Id, facts.Vnets, templatePools, visible, resources.Of(Capabilities.Infrastructure));
    }

    /// <summary>
    ///     Node taken when the send names none: the freest (<see cref="ResourceScopeRules.AutomaticNode" />) among the nodes allowed to the person
    ///     that carry all the chosen storages, the bridge and the source (the ISO, or the clonable template); none: refusal.
    /// </summary>
    private async Task<string> AutomaticNodeAsync(DatacenterRecord datacenter, NewVmRequest request, IReadOnlyList<NewVmNodeDto> nodes,
        IReadOnlyList<StorageSummary> storages, CancellationToken ct)
    {
        var images = ImageStorages(storages);
        var used = request.ExtraDisks.Select(d => d.Storage).Prepend(request.Storage).Distinct(StringComparer.Ordinal).ToList();
        var template = request.Template is { } id ? (await TemplatesAsync(datacenter.Id, ct)).FirstOrDefault(t => t.VmId == id) : null;
        var isos = request.Template is null ? await IsosAsync(datacenter, storages, nodes, ct) : [];
        var bridges = string.IsNullOrEmpty(request.Bridge) ? null : NewVmRules.Bridges(await network.GetSureFactsAsync(datacenter, ct));
        var scope = resources.Of(Capabilities.VmCreate);
        bool Carries(string node) =>
            used.All(u => images.Any(s => s.Node == node && s.Storage == u))
            && (bridges is null || bridges.Any(b => b.Node == node && b.Name == request.Bridge))
            && (request.Template is null
                ? isos.All(i => i.VolId != request.Iso) || isos.Any(i => i.Node == node && i.VolId == request.Iso)
                : template is null || (TemplateReadinessRules.CloneRefusal(template, node) is null
                                       && images.Where(s => s.Node == node && s.Storage == request.Storage)
                                           .All(s => NewVmRules.CloneStorageRefusal(s.Storage, s.Shared, template.Node, node) is null)));
        return ResourceScopeRules.AutomaticNode(nodes.Where(n => ResourceScopeRules.NodeAllowed(scope, resources.Of(Capabilities.Infrastructure), datacenter.Id, n.Name)), Carries)
               ?? throw ApiException.InvalidState(F(Messages.ResourceScope_NoNode, request.Storage));
    }

    public async Task<NewVmCheckDto> CheckAsync(string datacenterId, string? vnet, int octet, string? node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await resources.EnsureNetworkAsync(Capabilities.VmCreate, datacenter.Id, vnet ?? "", null, ct);
        // The ping starts from this node: one of theirs.
        if (node is not null && ProxmoxValidator.NodeName(node) is null)
            await resources.EnsureNodeAsync(Capabilities.VmCreate, datacenter.Id, node, ct);
        var allTask = inventory.GetGuestsAsync(datacenter, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        var defaults = Defaults();
        var all = await allTask;
        var owners = await OwnersAsync(datacenter, facts, all, ct);
        var taken = Taken(datacenter, all);
        var choice = Vnet(facts, vnet, defaults, owners.Keys.ToHashSet(StringComparer.Ordinal), taken);
        // Address free according to the inventory: pinged from the chosen node (an address outside the inventory may answer).
        var refusal = NewVmIpRules.Refusal(choice, octet, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, owners, taken)
                      ?? (ProxmoxValidator.NodeName(node) is null && await AnswersPingAsync(datacenter, node, NewVmRules.Ip(choice.Prefix, octet), user, ct)
                          ? Messages.NewVm_Ip_AnswersPing
                          : null);
        var vmId = NewVmRules.VmIdFromIp(NewVmRules.Ip(choice.Prefix, octet));
        var warning = refusal is null ? NewVmRules.BackupGroupWarning(vmId, await pbs.GetBackupGroupIdsAsync(datacenter.Id, ct)) : null;
        return new NewVmCheckDto(choice.Name, octet, vmId, refusal, warning);
    }

    /// <summary>Network card of a VM being created: VNet or bridge with its VLAN, fixed address (CIDR) with its gateway; no address: DHCP.</summary>
    private sealed record NewVmCard(string Bridge, int? VlanTag, string? Address, string? Gateway);

    public async Task<JobDto> CreateAsync(string datacenterId, NewVmRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.GuestName(request.Name) is { } nameError)
            throw ApiException.Validation(nameError);
        // "Automatic" node in the choices of an account without a node: taken here as an empty node.
        if (request.Node == ResourceScopeRules.AutoNodeAlias)
            request = request with { Node = "" };
        if (!string.IsNullOrWhiteSpace(request.Node) && ProxmoxValidator.NodeName(request.Node) is { } nodeError)
            throw ApiException.Validation(nodeError);
        if (ProxmoxValidator.StorageId(request.Storage) is { } storageError)
            throw ApiException.Validation(storageError);
        if ((ProxmoxValidator.PoolId(request.Pool) ?? ProxmoxValidator.GuestTags(request.Tags)) is { } poolTagsError)
            throw ApiException.Validation(poolTagsError);
        var defaults = Defaults();
        if (request.Cores < defaults.CoresMin || request.Cores > defaults.CoresMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Cores, defaults.CoresMin, defaults.CoresMax));
        if (request.MemoryGb < defaults.MemoryGbMin || request.MemoryGb > defaults.MemoryGbMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Memory, defaults.MemoryGbMin, defaults.MemoryGbMax));
        if (request.DiskGb < defaults.DiskGbMin || request.DiskGb > defaults.DiskGbMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Disk, defaults.DiskGbMin, defaults.DiskGbMax));
        // VMs in series: from 2 to the ceiling (Settings), names according to the rule, no repeated name or IP; disk space counted for all.
        var onBridge = !string.IsNullOrEmpty(request.Bridge);
        if (request.Series.Count > 0 && NewVmSeriesRules.Refusal(request.Series, defaults.SeriesMax, onBridge) is { } seriesRefusal)
            throw ApiException.Validation(seriesRefusal);
        if (onBridge && ProxmoxValidator.NewLxcBridge(request.Bridge, request.VlanTag, request.Ip, request.Gateway) is { } bridgeError)
            throw ApiException.Validation(bridgeError);
        var fixedAddress = onBridge ? FixedAddress(request.Ip) : null;
        if (fixedAddress is not null && request.Series.Count > 0)
            throw ApiException.Validation(Messages.NewVm_Bridge_SeriesDhcp);
        var count = Math.Max(1, request.Series.Count);

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsurePoolExistsAsync(datacenter, request.Pool, ct);
        // Object groups: arrival pool, storages and VNet checked again on send (whole datacenter: nothing more).
        await resources.EnsurePoolAsync(Capabilities.VmCreate, datacenter.Id, request.Pool, ct);
        foreach (var used in request.ExtraDisks.Select(d => d.Storage).Prepend(request.Storage).Distinct(StringComparer.Ordinal))
            await resources.EnsureStorageAsync(Capabilities.VmCreate, datacenter.Id, used, ct);
        await resources.EnsureNetworkAsync(Capabilities.VmCreate, datacenter.Id, onBridge ? request.Bridge! : request.Vnet, onBridge ? request.VlanTag : null, ct);
        var nodes = await NodesAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        // "Automatic: the freest" (empty node): among the allowed nodes that carry their storages and source (same computation as the window).
        if (string.IsNullOrWhiteSpace(request.Node))
            request = request with { Node = await AutomaticNodeAsync(datacenter, request, nodes, storages, ct) };
        else
            await resources.EnsureNodeAsync(Capabilities.VmCreate, datacenter.Id, request.Node, ct);
        var node = nodes.FirstOrDefault(n => n.Name == request.Node)
                   ?? throw ApiException.Validation(Messages.NewVm_Error_NodeNotFound);
        if (NewVmRules.NodeRefusal(node) is { } nodeRefusal)
            throw ApiException.InvalidState(nodeRefusal);
        if (onBridge)
            await EnsureBridgeAsync(datacenter, node.Name, request.Bridge!, ct);
        var storage = ImageStorages(storages).FirstOrDefault(s => s.Node == node.Name && s.Storage == request.Storage)
                      ?? throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
        if (NewVmRules.StorageRefusal(storage, request.DiskGb * count) is { } storageRefusal)
            throw ApiException.InvalidState(storageRefusal);
        // Extra disks: node storages, sizes within bounds, space checked with disks added up.
        if (request.ExtraDisks.Count > defaults.ExtraDisksMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_ExtraDisks, defaults.ExtraDisksMax));
        foreach (var disk in request.ExtraDisks)
        {
            if (ProxmoxValidator.StorageId(disk.Storage) is { } diskStorageError)
                throw ApiException.Validation(diskStorageError);
            if (disk.SizeGb is < DiskAddRules.MinGb or > DiskAddRules.MaxGb)
                throw ApiException.Validation(F(Messages.Disk_SizeRange, DiskAddRules.MinGb, DiskAddRules.MaxGb));
        }

        foreach (var (storageId, gb) in NewVmRules.DiskGbByStorage(storage.Storage, request.DiskGb, request.ExtraDisks))
        {
            var target = ImageStorages(storages).FirstOrDefault(s => s.Node == node.Name && s.Storage == storageId)
                         ?? throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
            if (NewVmRules.StorageRefusal(target, gb * count) is { } extraRefusal)
                throw ApiException.InvalidState(extraRefusal);
        }
        CloudTemplateDto? template = null;
        NewVmHardware? hardware = null;
        NewVmIsoDto? iso = null;
        DriversDownload? drivers = null;
        if (request.Template is { } templateId)
        {
            template = (await TemplatesAsync(datacenterId, ct)).FirstOrDefault(t => t.VmId == templateId)
                       ?? throw ApiException.Validation(Messages.NewVm_Template_NotFound);
            var templatePool = (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == template.VmId)?.Pool;
            await resources.EnsureTemplateAsync(Capabilities.VmCreate, datacenter.Id, template.VmId, template.Name, templatePool, ct);
            // Account left empty (create_vm of the MCP server): the one the window suggests (Windows: Administrator; ciuser of the template; Settings).
            if (string.IsNullOrWhiteSpace(request.CloudInitUser))
                request = request with { CloudInitUser = CloudImages.TemplateUser(template, settings.GetText(NouvelleVmSettings.CloudInitUser)) };
            // Template to finish by hand: cloned as is; only a disk local to another node refuses it.
            if (TemplateReadinessRules.CloneRefusal(template, node.Name) is { } templateRefusal)
                throw ApiException.InvalidState(templateRefusal);
            // Clone to a node other than the template's: shared storage only (Proxmox refuses a local storage).
            if (NewVmRules.CloneStorageRefusal(storage.Storage, storage.Shared, template.Node, node.Name) is { } cloneStorageRefusal)
                throw ApiException.Validation(cloneStorageRefusal);
            if (request.DiskGb < NewVmRules.TemplateDiskGb(template))
                throw ApiException.Validation(F(Messages.NewVm_Refusal_DiskTooSmall, NewVmRules.TemplateDiskGb(template)));
            if (TemplateReadinessRules.IsReady(template) && ProxmoxValidator.CloudInit(FirstConfiguration(request), template.Windows) is { } cloudInitError)
                throw ApiException.Validation(cloudInitError);
            await EnsureCloneRightAsync(datacenter, template, ct);
        }
        else
        {
            var isos = await IsosAsync(datacenter, storages, [node], ct);
            iso = isos.FirstOrDefault(i => i.VolId == request.Iso) ?? throw ApiException.Validation(Messages.NewVm_Error_IsoNotFound);
            await resources.EnsureIsoAsync(Capabilities.VmCreate, datacenter.Id, iso.VolId, ct);
            if (NewVmRules.FamilyRefusal(request.OsFamily) is { } familyError)
                throw ApiException.Validation(familyError);
            var family = request.OsFamily ?? NewVmRules.FamilyOf(iso.Name);
            // VirtIO drivers: only among the ISOs of their groups (another one is not mounted on the sly); if to be downloaded, the arrival ISO is too.
            var driversIso = NewVmRules.DriversIso(ResourceScopeRules.Isos(isos, resources.Of(Capabilities.VmCreate), datacenter.Id, i => i.VolId), node.Name);
            // Windows without VirtIO drivers on the node: downloaded first if requested, the VM then switches to SCSI and virtio.
            if (driversIso is null && request.DownloadDrivers && family == NewVmOsFamily.Windows)
            {
                drivers = IsoRules.DriversDownload(settings.GetText(IsoSettings.DriversUrl),
                              [.. storages.Where(s => s.Node == node.Name && s.Active && s.Accepts("iso")).Select(s => (s.Storage, s.Shared))],
                              isos.Where(i => i.Node == node.Name).Select(i => i.VolId), settings.GetText(IsoSettings.Storage))
                          ?? throw ApiException.InvalidState(F(Messages.NewVm_Drivers_Unavailable, node.Name));
                await resources.EnsureIsoAsync(Capabilities.VmCreate, datacenter.Id, drivers.Volume, ct);
                driversIso = drivers.Volume;
            }

            hardware = NewVmRules.Hardware(iso.Name, driversIso, family);
        }

        // Only the first configuration of a ready template writes an address: never silently dropped.
        if (fixedAddress is not null && (template is null || !TemplateReadinessRules.IsReady(template)))
            throw ApiException.Validation(Messages.NewVm_Bridge_AddressInSystem);

        // CPU type: the best common to the hosts, or one of those that work everywhere, or "host" chosen by hand.
        var cpuType = NewVmRules.CpuTypeFor(request.CpuType, await cpus.GetAsync(datacenter, ct), out var cpuRefusal);
        if (cpuRefusal is not null)
            throw ApiException.Validation(cpuRefusal);

        // One VM, or each VM of the series: same choice, its name and its IP; each IP checked again and its number reserved, one after the other.
        IReadOnlyList<NewVmSeriesItem> items = request.Series.Count > 0 ? request.Series : [new NewVmSeriesItem(request.Name, request.Octet)];
        var reserved = new List<(NewVmRequest Request, NewVmCard Card, int VmId, int? AddressNumber)>();
        var started = false;
        try
        {
            foreach (var item in items)
            {
                var one = request with { Name = item.Name.Trim(), Octet = item.Octet, Series = [] };
                if (onBridge)
                {
                    var (freeId, addressNumber) = await ReserveOnBridgeAsync(datacenter, one.Ip, node.Name, user, ct);
                    reserved.Add((one, new NewVmCard(one.Bridge!, one.VlanTag, fixedAddress, one.Gateway?.Trim()), freeId, addressNumber));
                    continue;
                }

                var (vnet, vmId) = await ReserveIpAsync(datacenter, one.Vnet, one.Octet, node.Name, defaults, user, ct);
                var (address, gateway) = NewVmRules.StaticAddress(vnet, one.Octet);
                reserved.Add((one, new NewVmCard(vnet.Name, null, one.Dhcp ? null : address, gateway), vmId, null));
            }

            // Inserted ISOs: the installation one and the VirtIO drivers (second CD).
            var isoVolumes = new[] { iso?.VolId, hardware?.DriversIso }.OfType<string>().ToList();
            var built = new List<(string Name, int VmId, List<JobStep> Steps)>();
            foreach (var (one, card, vmId, _) in reserved)
            {
                await EnsureCreateRightsAsync(datacenter, vmId, storage.Storage, card, template is not null, isoVolumes, one.Start, ct, drivers?.Storage);
                built.Add((one.Name, vmId, template is null
                    ? Steps(datacenter, node.Name, one.Name, vmId,
                        NewVmRules.CreateValues(vmId, one.Name, one.Cores, one.MemoryGb, storage.Storage, one.DiskGb, iso!.VolId, card.Bridge, hardware!,
                            one.DiskOptions ?? DiskOptions.Default(settings.GetBoolean(NouvelleVmSettings.DiskWriteBack)), cpuType, one.Pool, one.Tags, card.VlanTag),
                        one.Start, one.ExtraDisks, user)
                    : TemplateSteps(datacenter, template, node.Name, storage.Storage, one.Name, vmId, card, one, cpuType, user,
                        TemplateReadinessRules.IsReady(template) && AgentSnippetRules.Applies(SnippetStorage(), template)
                        && AgentSnippetRules.Accepts(SnippetStorage()!, node.Name, storages) ? SnippetStorage() : null)));
            }

            if (drivers is not null)
                built[0].Steps.Insert(0, DriversStep(datacenter, node.Name, drivers, user));
            // Origin: the page of the future VM ("Open the VM" of the final toast, no. 6); in series, that of the first, the other numbers following.
            var origin = NewVmSeriesRules.Origin(datacenter.Id, [.. built.Select(b => b.VmId)]);
            var job = built.Count == 1
                ? await jobs.StartAsync(ToolIds.NewVm, (template is null ? F(Messages.NewVm_Job_Title, built[0].Name, built[0].VmId) : F(Messages.Clone_Job_Title, template.Name, built[0].Name, built[0].VmId)), datacenter, user, built[0].Steps, 1, origin)
                // One non-blocking subtask per VM, one after the other: a failed VM does not stop the others.
                : await jobs.StartPhasesAsync(ToolIds.NewVm, NewVmSeriesRules.Title(items), datacenter, user,
                    [.. built.Select(b => JobPhase.Of(F(Messages.NewVmSeries_Phase, b.Name), b.Steps, blocking: false))], origin);
            started = true;
            // Launched: each creation releases its number; what remains at the end of the job (drivers not downloaded, job interrupted) is released then.
            foreach (var (_, _, _, addressNumber) in reserved)
                KeepUntilNetworkRead(datacenter, addressNumber);
            HoldUntilFinished(job, datacenter.Id, reserved.SelectMany(r => Numbers(r.VmId, r.AddressNumber)));
            return job;
        }
        finally
        {
            // Job not launched (refusal, datacenter not armed, request cancelled, failure): the numbers are no longer reserved. Once launched, each
            // creation frees its own.
            if (!started)
            {
                foreach (var number in reserved.SelectMany(r => Numbers(r.VmId, r.AddressNumber)))
                    _Reserved.TryRemove((datacenter.Id, number), out _);
            }
        }
    }

    /// <summary>Create the empty VM (qmcreate task awaited), then start it: a failure stops the rest.</summary>
    private List<JobStep> Steps(DatacenterRecord datacenter, string node, string name, int vmId, Dictionary<string, string?> values, bool start,
        IReadOnlyList<NewVmDiskRequest> extraDisks, AppUser user)
    {
        var steps = new List<JobStep>
        {
            new(F(Messages.NewVm_Step_Create, name, node), async token =>
            {
                try
                {
                    return (await guests.CreateVmAsync(datacenter.Id, node, values, user, token)).Upid;
                }
                finally
                {
                    // Creation posted (the VM exists in Proxmox) or refused: the number no longer needs to be reserved.
                    Release(datacenter.Id, vmId);
                }
            }) { Guard = true }
        };
        steps.AddRange(DiskSteps(datacenter, name, vmId, extraDisks, user));
        if (start)
            steps.Add(new JobStep(F(Messages.NewVm_Step_Start, name), async token => (await guests.PowerAsync(datacenter.Id, vmId, PowerAction.Start, user, token)).Upid));
        return steps;
    }

    /// <summary>Extra disks, one per step (disk addition of the VM page: first free slot), before the start.</summary>
    private IEnumerable<JobStep> DiskSteps(DatacenterRecord datacenter, string name, int vmId, IReadOnlyList<NewVmDiskRequest> disks, AppUser user) =>
        disks.Select(disk => new JobStep(F(Messages.NewVm_Step_AddDisk, name, disk.SizeGb, disk.Storage), async token =>
            (await guests.AddDiskAsync(datacenter.Id, vmId, new AddDiskRequest { Storage = disk.Storage, SizeGb = disk.SizeGb, Options = disk.Options }, user,
                token)).Upid) { Guard = true });

    /// <summary>
    ///     From a cloud-init template: full clone to the chosen storage, network card with CPU type, vCPU and RAM, first
    ///     configuration (account, keys, fixed address or DHCP, DNS), disk enlarged if needed, start. A failure stops the rest.
    /// </summary>
    private List<JobStep> TemplateSteps(DatacenterRecord datacenter, CloudTemplateDto template, string node, string storage, string name, int vmId,
        NewVmCard card, NewVmRequest request, string cpuType, AppUser user, string? snippetStorage)
    {
        var network = new Dictionary<string, string?>
        {
            ["net0"] = NewVmRules.Card(NicAddRules.DefaultModel, card.Bridge, card.VlanTag),
            ["cpu"] = cpuType,
            ["cores"] = request.Cores.ToString(CultureInfo.InvariantCulture),
            ["memory"] = (request.MemoryGb * 1024).ToString(CultureInfo.InvariantCulture)
        };
        NewVmRules.AddPoolAndTags(network, null, request.Tags);
        var steps = new List<JobStep>
        {
            new(F(Messages.NewVm_Step_Clone, template.Name, name, node), async token =>
            {
                try
                {
                    return (await guests.CloneTemplateAsync(datacenter.Id, template.VmId, vmId, name, request.Pool, true, storage, node, user, token)).Upid;
                }
                finally
                {
                    Release(datacenter.Id, vmId);
                }
            }) { Guard = true },
            new(F(Messages.NewVm_Step_Configure, name), async token =>
            {
                // Clone of a ready-to-use template: without its label or its mark, the VM is an ordinary VM.
                var values = new Dictionary<string, string?>(network, StringComparer.Ordinal);
                var clone = PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>(
                    $"nodes/{Uri.EscapeDataString(node)}/qemu/{vmId.ToString(CultureInfo.InvariantCulture)}/config", ct: token));
                if (template.ReadyTag)
                    ReadyTemplateRules.StripFromClone(values, clone.GetValueOrDefault("tags"), clone.GetValueOrDefault("description"));
                // The template note stays on the template.
                ReadyTemplateRules.DropTemplateNote(values, clone.GetValueOrDefault("description"));

                return (await guests.ConfigureAsync(datacenter.Id, vmId, values, AuditActions.UpdateConfig,
                    string.Join("; ", values.Where(kv => kv.Key != "description").Select(kv => $"{kv.Key}={kv.Value}")), user, token)).Upid;
            }) { Guard = true }
        };
        // QEMU agent: snippet put on the node, then as vendor, before the first cloud-init image; a failure stops nothing.
        if (snippetStorage is not null)
            steps.Add(AgentSnippetStep(datacenter, node, name, vmId, snippetStorage, user));
        // Ready to use: account, keys, fixed IP or DHCP set, image regenerated; the system name is the VM name. To finish by hand: nothing.
        var ready = TemplateReadinessRules.IsReady(template);
        if (ready)
        {
            steps.Add(new JobStep(F(Messages.NewVm_Step_CloudInit, name), async token =>
                (await guests.SetCloudInitAsync(datacenter.Id, vmId, FirstConfiguration(request) with
                {
                    Nics = [TemplateReadinessRules.FirstNic(card.Address is null, card.Address ?? "", card.Gateway ?? "")]
                }, user, token)).Upid) { Guard = true });
        }
        var add = NewVmRules.TemplateGrowGb(template, request.DiskGb);
        if (add > 0 && template.Disk is { } disk)
        {
            steps.Add(new JobStep(F(Messages.NewVm_Step_Resize, name, request.DiskGb), async token =>
            {
                // Counted from the disk of the clone as it is now: a step played again finds it already grown and adds nothing.
                var clone = PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>(
                    $"nodes/{Uri.EscapeDataString(node)}/qemu/{vmId.ToString(CultureInfo.InvariantCulture)}/config", ct: token));
                var size = GuestConfigParser.Parse(GuestType.Qemu, clone).Disks.FirstOrDefault(d => d.Key == disk)?.SizeBytes;
                var left = size is { } bytes ? NewVmRules.TemplateGrowGb(template with { DiskBytes = bytes }, request.DiskGb) : add;
                if (left <= 0)
                    return null;
                return (await guests.UpdateConfigAsync(datacenter.Id, vmId,
                    new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = disk, AddGb = left, FromBytes = size ?? template.DiskBytes }] }, user, token)).Upid;
            }) { Guard = true });
        }

        steps.AddRange(DiskSteps(datacenter, name, vmId, request.ExtraDisks, user));
        if (request.Start)
            steps.Add(new JobStep(F(Messages.NewVm_Step_Start, name), async token => (await guests.PowerAsync(datacenter.Id, vmId, PowerAction.Start, user, token)).Upid));
        var wait = Value(NouvelleVmSettings.ReadyAddressSeconds);
        if (TemplateReadinessRules.WaitsForAddress(template, request.Start, wait))
            steps.Add(ReadyAddressStep(datacenter, node, name, vmId, card.Address, wait));
        return steps;
    }

    /// <summary>
    ///     Last step of a ready-to-use VM: the IP read by the QEMU agent every 5 s, at most <paramref name="seconds" />; "ready: IP"
    ///     and the link to the console. Agent silent at the end of the time: a warning, the VM is created anyway (nothing is written).
    /// </summary>
    private JobStep ReadyAddressStep(DatacenterRecord datacenter, string node, string name, int vmId, string? expected, int seconds) =>
        new(F(Messages.NewVm_Step_WaitAddress, name), async (context, token) =>
        {
            var reader = clients.CreateReader(datacenter);
            var path = $"nodes/{Uri.EscapeDataString(node)}/qemu/{vmId.ToString(CultureInfo.InvariantCulture)}/agent/network-get-interfaces";
            var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
            while (true)
            {
                try
                {
                    var data = await reader.GetAsync<JsonElement>(path, null, TimeSpan.FromSeconds(10), token);
                    if (TemplateReadinessRules.ReadyAddress(GuestIpParser.FromAgent(data), expected) is { } ip)
                    {
                        await context.ReportAsync(F(Messages.NewVm_Ready_Address, ip));
                        await context.LinkAsync(new JobLinkDto(Messages.NewVm_Ready_Console, AppLinks.Console(datacenter.Id, vmId)));
                        return null;
                    }
                }
                catch (ProxmoxApiException ex)
                {
                    // Agent not started yet (500 "QEMU guest agent is not running"): read again.
                    logger.LogDebug("Nouvelle VM : IP de {Vm} pas encore lisible : {Message}", name, ex.Message);
                }

                if (DateTimeOffset.UtcNow >= deadline)
                {
                    context.Warn(F(Messages.NewVm_Ready_NoAddress, name, seconds));
                    return null;
                }

                await Task.Delay(TimeSpan.FromSeconds(5), context.Interrupted.CanBeCanceled ? context.Interrupted : token);
            }
        });

    /// <summary>
    ///     Does the token have <c>VM.Clone</c> on the template? Without it, Proxmox refuses the clone at the start of the job; say so before.
    ///     Rights
    ///     unreadable: no refusal (Proxmox will decide).
    /// </summary>
    private async Task EnsureCloneRightAsync(DatacenterRecord datacenter, CloudTemplateDto template, CancellationToken ct)
    {
        var path = $"/vms/{template.VmId.ToString(CultureInfo.InvariantCulture)}";
        IReadOnlySet<string> granted;
        try
        {
            granted = await TokenPrivileges.ReadAsync(clients.CreateReader(datacenter), path, ct);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Droits du jeton de {Datacenter} sur {Path} illisibles : {Message}", datacenter.Name, path, ex.Message);
            return;
        }

        if (!granted.Contains(TokenCommands.ClonePrivilege))
            throw ApiException.InvalidState(F(Messages.NewVm_Template_MissingRight, datacenter.Name, template.Name));
    }

    /// <summary>
    ///     Token rights to create the VM (<see cref="NewVmRules.RequiredRights" />), read again before launching: otherwise Proxmox refuses at the
    ///     start
    ///     of the job with a "Permission check failed" that does not always say which one is missing. Rights unreadable: no refusal (Proxmox
    ///     will decide).
    /// </summary>
    private async Task EnsureCreateRightsAsync(DatacenterRecord datacenter, int vmId, string storage, NewVmCard card, bool fromTemplate, IReadOnlyList<string> isos,
        bool start, CancellationToken ct, string? driversStorage = null)
    {
        var reader = clients.CreateReader(datacenter);
        string? zone = null;
        try
        {
            zone = NetworkParsers.Vnets(await reader.GetAsync<JsonElement>("cluster/sdn/vnets", ct: ct)).FirstOrDefault(v => v.Name == card.Bridge)?.Zone;
        }
        catch (ProxmoxApiException ex)
        {
            // SDN absent: the node bridge is in the "localnetwork" zone.
            logger.LogInformation("VNets SDN de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
        }

        // Bridge with a VLAN: the right on this VLAN is enough (path of the restore, RestoreAccessRules.Required).
        var vnet = card.VlanTag is { } tag ? string.Create(CultureInfo.InvariantCulture, $"{card.Bridge}/{tag}") : card.Bridge;
        var required = NewVmRules.RequiredRights(vmId, storage, vnet, zone, fromTemplate, isos, start, driversStorage);
        IReadOnlyList<RestoreRight> missing;
        try
        {
            missing = await TokenPrivileges.MissingAsync(reader, required, ct);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Droits du jeton de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return;
        }

        if (missing.Count > 0)
        {
            // Token role read in the ACL ("Wilco-2" created by the automatic token), "<rôle>" if unreadable: never another role; built-in role
            // only (PVEAuditor): the wilco role created and granted, never a built-in role modified.
            var command = PveTokenRights.MissingRightsCommand(await TokenRightsService.ReadAclOrNullAsync(reader, null, ct), datacenter.TokenId,
                string.Join(',', missing.Select(m => m.Privilege).Distinct(StringComparer.Ordinal)));
            throw ApiException.InvalidState(F(Messages.NewVm_MissingRights, datacenter.Name, RestoreAccessRules.Describe(missing), command));
        }
    }

    /// <summary>Requested first configuration, in the format of the Cloud-init window (image regenerated, no restart).</summary>
    private static CloudInitUpdateRequest FirstConfiguration(NewVmRequest request) => new()
    {
        User = request.CloudInitUser.Trim(), Keys = request.CloudInitKeys, Dns = request.CloudInitDns, SearchDomain = request.CloudInitSearchDomain,
        Upgrade = request.CloudInitUpgrade, Regenerate = true, Reboot = false
    };

    /// <summary>
    ///     Templates of the datacenter: ready ones (drive, agent, serial console) first, Linux then templates of the Templates page; the incomplete
    ///     ones shown
    ///     greyed out with what they lack (<see cref="NewVmRules.TemplateRefusal" />, refused at creation); old templates excluded.
    /// </summary>
    private async Task<IReadOnlyList<CloudTemplateDto>> TemplatesAsync(string datacenterId, CancellationToken ct) =>
        [.. (await templates.ListAsync(datacenterId, ct)).Where(t => !t.Superseded).OrderByDescending(t => t.Ready).ThenBy(t => t.Windows).ThenBy(t => t.Model is null)
        .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>VNet of the datacenter and the start of its IP; refused if it is unknown, not yet applied or without a known network.</summary>
    private static NewVmVnetDto Vnet(NetworkDatacenterFacts facts, string? name, NewVmDefaultsDto defaults, IReadOnlySet<string> used, IReadOnlySet<int> taken)
    {
        var known = NetworkReport.VnetNetworks(facts).FirstOrDefault(v => v.Vnet.Name == name) ?? throw ApiException.NotFound(Messages.NewVm_Error_VnetNotFound);
        // SDN not yet applied: its bridge does not exist on the nodes, the VM would have no network.
        if (known.Vnet.NotApplied)
            throw ApiException.Validation(Messages.NewVm_Vnet_NotApplied);
        return NewVmRules.Vnets([known], IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, used, taken) is [var vnet, ..]
            ? vnet
            : throw ApiException.Validation(Messages.NewVm_Error_NoNetwork);
    }

    /// <summary>
    ///     Number free in the cluster at the time of creation (GET /cluster/nextid?vmid=N: 400 "VM N already exists" if it is taken).
    /// </summary>
    private Task EnsureFreeInClusterAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct) =>
        VmIds.EnsureFreeAsync(clients.CreateReader(datacenter), vmId, ct,
            ex => logger.LogInformation("Nouvelle VM : numéro {VmId} pris dans {Datacenter} ({Message})", vmId, datacenter.Name, ex.Message));

    /// <summary>Nodes of the datacenter, with their maintenance (from the application or HA).</summary>
    private async Task<IReadOnlyList<NewVmNodeDto>> NodesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        // Maintenance only; without KVM apart: a container is allowed there, a VM refused with that reason (NewVmRules.NodeRefusal).
        var unavailable = await maintenances.UnavailableTargetsAsync(datacenter, "", ct, needsKvm: false);
        var noKvm = await maintenances.NoKvmNodesAsync(datacenter, ct);
        var allocated = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate).GroupBy(g => g.Node, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.CpuCores), StringComparer.Ordinal);
        return
        [
            .. (await inventory.GetNodesAsync(datacenter, ct)).OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new NewVmNodeDto
            {
                Name = n.Name, Online = n.Online, Maintenance = unavailable.GetValueOrDefault(n.Name), NoKvm = n.Online && noKvm.Contains(n.Name), MemUsed = n.MemUsed, MemTotal = n.MemTotal,
                Cores = n.CpuCores, AllocatedCores = allocated.GetValueOrDefault(n.Name)
            })
        ];
    }

    /// <summary>
    ///     ISOs seen from each online node (active storages that accept ISOs): a shared storage is read once, from the
    ///     first node that sees it; an unreadable storage is skipped (noted in the log).
    /// </summary>
    private async Task<IReadOnlyList<NewVmIsoDto>> IsosAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages,
        IReadOnlyList<NewVmNodeDto> nodes, CancellationToken ct)
    {
        var online = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var isos = await IsoStorageContent.ReadAsync(clients.CreateReader(datacenter),
            storages.Where(s => s.Active && online.Contains(s.Node) && s.Accepts("iso")).OrderBy(s => s.Node, StringComparer.Ordinal), "iso", "Nouvelle VM : ISO", logger,
            (group, volumes) =>
            {
                var images = volumes.Where(IsoStorageContent.IsMountable).ToList();
                return group.SelectMany(s => images.Select(v => new NewVmIsoDto
                {
                    Node = s.Node, VolId = v.VolId, Name = NewVmRules.IsoName(v.VolId), Size = v.Size ?? 0, CTime = v.CTime ?? 0
                }));
            }, ct);
        return [.. isos.OrderBy(i => i.Node, StringComparer.Ordinal).ThenByDescending(i => i.CTime)];
    }

    /// <summary>Suggested values (Settings page) and accepted bounds (those of the settings).</summary>
    private NewVmDefaultsDto Defaults()
    {
        var ips = VmIpRange.Of(settings.GetInteger(NouvelleVmSettings.VmIpFrom), settings.GetInteger(NouvelleVmSettings.VmIpTo));
        return new NewVmDefaultsDto
        {
            Cores = Value(NouvelleVmSettings.Cores), CoresMin = Min(NouvelleVmSettings.Cores), CoresMax = Max(NouvelleVmSettings.Cores),
            MemoryGb = Value(NouvelleVmSettings.MemoryGb), MemoryGbMin = Min(NouvelleVmSettings.MemoryGb), MemoryGbMax = Max(NouvelleVmSettings.MemoryGb),
            DiskGb = Value(NouvelleVmSettings.DiskGb), DiskGbMin = Min(NouvelleVmSettings.DiskGb), DiskGbMax = Max(NouvelleVmSettings.DiskGb),
            DiskGbStep = Value(NouvelleVmSettings.DiskGbStep), MemoryGbStep = Value(NouvelleVmSettings.MemoryGbStep),
            CoresStep = Value(NouvelleVmSettings.CoresStep), ExtraDisksMax = Value(NouvelleVmSettings.ExtraDisksMax), SeriesMax = Value(NouvelleVmSettings.SeriesMax),
            MemoryChoicesGb = NewVmRules.Choices(settings.GetText(NouvelleVmSettings.MemoryChoices), Min(NouvelleVmSettings.MemoryGb), Max(NouvelleVmSettings.MemoryGb)),
            LxcMemoryChoicesGb = NewVmRules.Choices(settings.GetText(NouvelleVmSettings.LxcMemoryChoices), 1, Max(NouvelleVmSettings.MemoryGb)),
            CpuRatioWarning = Value(NouvelleVmSettings.CpuRatioWarning), CpuRatioFull = Math.Max(Value(NouvelleVmSettings.CpuRatioWarning), Value(NouvelleVmSettings.CpuRatioFull)),
            IpFrom = ips.From, IpTo = ips.To, DhcpStart = Value(NouvelleVmSettings.DhcpStart), DhcpEnd = Value(NouvelleVmSettings.DhcpEnd),
            DriversDownload = IsoRules.FileNameFromUrl(settings.GetText(IsoSettings.DriversUrl)).EndsWith(".iso", StringComparison.OrdinalIgnoreCase)
        };
    }

    /// <summary>VM IP range of the suggested values (Settings).</summary>
    private static VmIpRange IpRange(NewVmDefaultsDto defaults) => new(defaults.IpFrom, defaults.IpTo);

    private int Value(SettingDefinition definition) => (int)settings.GetInteger(definition);

    private static int Min(SettingDefinition definition) => (int)(definition.Min ?? 1);

    private static int Max(SettingDefinition definition) => (int)(definition.Max ?? int.MaxValue);

    /// <summary>Numbers taken in the cluster (templates included) and reserved by a running creation.</summary>
    private HashSet<int> Taken(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> all) =>
        [.. all.Select(g => g.VmId).Concat(_Reserved.Keys.Where(k => k.Datacenter == datacenter.Id).Select(k => k.VmId))];

    /// <summary>Active storages of each node that accept VM disks.</summary>
    private static IReadOnlyList<NewVmStorageDto> ImageStorages(IEnumerable<StorageSummary> storages) =>
    [
        .. storages.Where(s => s.Active && s.Accepts("images"))
            .OrderBy(s => s.Node, StringComparer.Ordinal)
            .ThenBy(s => s.Storage, StringComparer.Ordinal)
            .Select(s => new NewVmStorageDto { Storage = s.Storage, Node = s.Node, Shared = s.Shared, Total = s.Total, Used = s.Used, Type = s.Type })
    ];
}
