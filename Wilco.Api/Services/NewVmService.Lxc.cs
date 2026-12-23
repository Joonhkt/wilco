using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "New LXC": templates present and downloadable, then creation as a job (template downloaded if missing, container created
///     on the VNet with its fixed IP, mount points, start). Same VNets, nodes, numbers and reservation as New VM.
/// </summary>
internal sealed partial class NewVmService
{
    /// <summary>
    ///     Choices specific to the LXC, added to those of New VM: container and template storages, present templates and repository ones.
    /// </summary>
    private async Task<NewVmOptionsDto> WithContainerOptionsAsync(DatacenterRecord datacenter, NewVmOptionsDto options, IReadOnlyList<StorageSummary> storages,
        CancellationToken ct)
    {
        var templateStorages = Storages(storages, "vztmpl");
        var templatesTask = ContainerTemplatesAsync(datacenter, storages, options.Nodes, ct);
        var appliancesTask = AppliancesAsync(datacenter, options.Nodes, ct);
        return options with
        {
            ContainerStorages = Storages(storages, "rootdir"), TemplateStorages = templateStorages, ContainerTemplates = await templatesTask,
            Appliances = await appliancesTask
        };
    }

    private static IReadOnlyList<NewVmStorageDto> Storages(IEnumerable<StorageSummary> storages, string content) =>
    [
        .. storages.Where(s => s.Active && s.Accepts(content))
            .OrderBy(s => s.Node, StringComparer.Ordinal)
            .ThenBy(s => s.Storage, StringComparer.Ordinal)
            .Select(s => new NewVmStorageDto { Storage = s.Storage, Node = s.Node, Shared = s.Shared, Total = s.Total, Used = s.Used, Type = s.Type })
    ];

    /// <summary>Container templates seen from each online node (a shared storage read once); an unreadable storage is skipped.</summary>
    private async Task<IReadOnlyList<NewLxcTemplateDto>> ContainerTemplatesAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages,
        IReadOnlyList<NewVmNodeDto> nodes, CancellationToken ct)
    {
        var online = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var templates = await IsoStorageContent.ReadAsync(clients.CreateReader(datacenter),
            storages.Where(s => s.Active && online.Contains(s.Node) && s.Accepts("vztmpl")).OrderBy(s => s.Node, StringComparer.Ordinal), "vztmpl",
            "Nouveau LXC : modèles", logger,
            (group, volumes) => group.SelectMany(s => volumes.Select(v => new NewLxcTemplateDto(s.Node, v.VolId, NewVmRules.IsoName(v.VolId), v.Size ?? 0))), ct);
        return [.. templates.OrderBy(t => t.Node, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     "system" templates of the Proxmox repository (aplinfo of the first online node); unreadable: none (only the present ones are used).
    /// </summary>
    private async Task<IReadOnlyList<NewLxcApplianceDto>> AppliancesAsync(DatacenterRecord datacenter, IReadOnlyList<NewVmNodeDto> nodes, CancellationToken ct)
    {
        if (nodes.FirstOrDefault(n => n.Online) is not { } node)
            return [];
        try
        {
            var list = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node.Name)}/aplinfo", ct: ct);
            return list.ValueKind != JsonValueKind.Array
                ? []
                :
                [
                    .. list.EnumerateArray()
                        .Where(a => NodeParsers.Text(a, "type") is null or "lxc" && NodeParsers.Text(a, "section") is null or "system")
                        .Select(a => (Template: NodeParsers.Text(a, "template"), Headline: NodeParsers.Text(a, "headline"), Arch: NodeParsers.Text(a, "architecture")))
                        .Where(a => a.Template is not null && NewLxcRules.ForThisArchitecture(a.Template, a.Arch))
                        .Select(a => new NewLxcApplianceDto(a.Template!, a.Headline ?? a.Template!))
                        .OrderBy(a => a.Headline, StringComparer.CurrentCulture)
                ];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Nouveau LXC : modèles du dépôt illisibles ({Datacenter}) : {Message}", datacenter.Name, ex.Message);
            return [];
        }
    }

    public async Task<JobDto> CreateContainerAsync(string datacenterId, NewLxcRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((ProxmoxValidator.GuestName(request.Name) ?? ProxmoxValidator.NodeName(request.Node) ?? ProxmoxValidator.StorageId(request.Storage)) is { } invalid)
            throw ApiException.Validation(invalid);
        if ((ProxmoxValidator.PoolId(request.Pool) ?? ProxmoxValidator.GuestTags(request.Tags)) is { } poolTagsError)
            throw ApiException.Validation(poolTagsError);
        var defaults = Defaults();
        if (request.Cores < defaults.CoresMin || request.Cores > defaults.CoresMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Cores, defaults.CoresMin, defaults.CoresMax));
        if (request.MemoryMb < NewLxcRules.MemoryStepMb || request.MemoryMb > defaults.MemoryGbMax * 1024 || request.MemoryMb % NewLxcRules.MemoryStepMb != 0)
            throw ApiException.Validation(F(Messages.NewLxc_Refusal_Memory, defaults.MemoryGbMax));
        if (request.DiskGb < NewLxcRules.MinRootGb || request.DiskGb > defaults.DiskGbMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Disk, NewLxcRules.MinRootGb, defaults.DiskGbMax));
        if (request.Mounts.Count > defaults.ExtraDisksMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_ExtraDisks, defaults.ExtraDisksMax));
        if ((NewLxcRules.MountsRefusal(request.Mounts) ?? NewLxcRules.AccessRefusal(request.Password, request.SshKeys)) is { } refusal)
            throw ApiException.Validation(refusal);
        var onBridge = !string.IsNullOrEmpty(request.Bridge);
        if (onBridge && ProxmoxValidator.NewLxcBridge(request.Bridge, request.VlanTag, request.Ip, request.Gateway) is { } bridgeError)
            throw ApiException.Validation(bridgeError);

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsurePoolExistsAsync(datacenter, request.Pool, ct);
        var node = (await NodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == request.Node)
                   ?? throw ApiException.Validation(Messages.NewVm_Error_NodeNotFound);
        if (NewVmRules.NodeRefusal(node, container: true) is { } nodeRefusal)
            throw ApiException.InvalidState(nodeRefusal);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var rootdir = Storages(storages, "rootdir").Where(s => s.Node == node.Name).ToList();
        foreach (var (storageId, gb) in NewVmRules.DiskGbByStorage(request.Storage, request.DiskGb, request.Mounts.Select(m => new NewVmDiskRequest(m.Storage, m.SizeGb))))
        {
            var target = rootdir.FirstOrDefault(s => s.Storage == storageId) ?? throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
            if (NewVmRules.StorageRefusal(target, gb) is { } storageRefusal)
                throw ApiException.InvalidState(storageRefusal);
        }

        // Template: present on the node, or from the repository, downloaded first to a template storage of the node.
        string template;
        (string Storage, string File)? download = null;
        if (request.Template is { Length: > 0 } volId)
        {
            var present = await ContainerTemplatesAsync(datacenter, storages, [node], ct);
            template = present.FirstOrDefault(t => t.VolId == volId)?.VolId ?? throw ApiException.Validation(Messages.NewLxc_Error_TemplateNotFound);
        }
        else
        {
            var file = request.Appliance ?? "";
            if ((await AppliancesAsync(datacenter, [node], ct)).All(a => a.Template != file))
                throw ApiException.Validation(Messages.NewLxc_Error_TemplateNotFound);
            var target = Storages(storages, "vztmpl").FirstOrDefault(s => s.Node == node.Name && s.Storage == request.DownloadStorage)
                         ?? throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
            download = (target.Storage, file);
            template = $"{target.Storage}:vztmpl/{file}";
        }

        var name = request.Name.Trim();
        // Node bridge (create_container): bridge checked on the node, free number of the cluster; otherwise VNet, number derived from the reserved IP.
        NewVmVnetDto? vnet = null;
        int vmId;
        if (onBridge)
        {
            await EnsureBridgeAsync(datacenter, node.Name, request.Bridge!, ct);
            vmId = await ReserveNextVmIdAsync(datacenter, ct);
        }
        else
            (vnet, vmId) = await ReserveIpAsync(datacenter, request.Vnet, request.Octet, node.Name, defaults, user, ct);

        var started = false;
        try
        {
            var values = NewLxcRules.CreateValues(vmId, name, template, request, vnet);
            var steps = new List<JobStep>();
            if (download is { } d)
                steps.Add(new JobStep(F(Messages.NewLxc_Step_Download, d.File, d.Storage), token => DownloadTemplateAsync(datacenter, node.Name, d.Storage, d.File, user, token))
                    { Guard = true });
            steps.Add(new JobStep(F(Messages.NewLxc_Step_Create, name, node.Name), async token =>
            {
                try
                {
                    return (await guests.CreateContainerAsync(datacenter.Id, node.Name, values, user, token)).Upid;
                }
                finally
                {
                    Release(datacenter.Id, vmId);
                }
            }) { Guard = true });
            if (request.Start)
                steps.Add(new JobStep(F(Messages.NewVm_Step_Start, name), async token => (await guests.PowerAsync(datacenter.Id, vmId, PowerAction.Start, user, token)).Upid));
            var job = await jobs.StartAsync(ToolIds.NewLxc, F(Messages.NewLxc_Job_Title, name, vmId), datacenter, user, steps, 1,
                $"/datacenters/{Uri.EscapeDataString(datacenter.Id)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}");
            started = true;
            // Template not downloaded or job interrupted before creation: the number is released at the end of the job.
            HoldUntilFinished(job, datacenter.Id, [vmId]);
            return job;
        }
        finally
        {
            if (!started)
                _Reserved.TryRemove((datacenter.Id, vmId), out _);
        }
    }

    /// <summary>Node bridge (bridge or OVSBridge, read on /nodes/{node}/network); missing: 400.</summary>
    private async Task EnsureBridgeAsync(DatacenterRecord datacenter, string node, string bridge, CancellationToken ct)
    {
        var interfaces = NodeParsers.Network(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/network", ct: ct));
        if (!interfaces.Any(i => i.Name == bridge && i.Type is "bridge" or "OVSBridge"))
            throw ApiException.Validation(F(Messages.NewLxc_Error_BridgeNotFound, bridge, node));
    }

    /// <summary>
    ///     First free number of the cluster (/cluster/nextid) that this service has not already reserved, checked again then reserved, one creation
    ///     at a time.
    /// </summary>
    private async Task<int> ReserveNextVmIdAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            var vmId = await VmIds.NextAsync(clients.CreateReader(datacenter), ct);
            while (_Reserved.ContainsKey((datacenter.Id, vmId)))
                vmId++;
            await EnsureFreeInClusterAsync(datacenter, vmId, ct);
            _Reserved[(datacenter.Id, vmId)] = 0;
            return vmId;
        }
        finally
        {
            _Gate.Release();
        }
    }

    /// <summary>Download of a repository template by the node (POST aplinfo): arming veto, audit (3467), task awaited by the job.</summary>
    private async Task<string?> DownloadTemplateAsync(DatacenterRecord datacenter, string node, string storage, string file, AppUser user, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = file, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Lxc_Template), file, storage, node) };
        try
        {
            var upid = await clients.CreateWriter(datacenter, user).PostAsync($"nodes/{Uri.EscapeDataString(node)}/aplinfo",
                [new("storage", storage), new("template", file)], ct);
            await audit.LogAsync(user, AuditActions.TemplateDownload, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            // Followed: the job waits for its end, the banner shows it.
            if (upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal))
                await tracker.TrackAsync(datacenter, upid, F(Messages.NewLxc_Step_Download, file, storage), user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.TemplateDownload, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }
}
