using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Cloud-init templates of a datacenter (ISO and images page): list and checks, "Prepare a template…", "Complete".</summary>
public interface ICloudTemplateService
{
    /// <summary>QEMU templates of the datacenter, each with its checks (cloud-init drive, QEMU agent, serial console).</summary>
    Task<IReadOnlyList<CloudTemplateDto>> ListAsync(string datacenterId, CancellationToken ct);

    /// <summary>Choices of "Prepare a template…": official images, nodes, storages, free number.</summary>
    Task<CloudTemplateOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Launches the job: download the image (unless already there), create the VM from the image, convert it into a template.</summary>
    Task<JobDto> PrepareAsync(string datacenterId, CloudTemplateRequest request, AppUser user, CancellationToken ct);

    /// <summary>Adds what a template is missing: cloud-init drive, QEMU agent, serial console (Linux); audited.</summary>
    Task<OperationResult> FixAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);
}

/// <summary>
///     Cloud-init templates: the official image is downloaded by Proxmox onto an "import" storage of the node
///     (over HTTPS, certificate verified), imported as the disk of a VM created with a cloud-init drive, QEMU agent and serial console, then the VM
///     becomes a template. Writes through the arming veto (<see cref="ProxmoxClient" /> of the writer, <see cref="IGuestOperationsService" />).
/// </summary>
internal sealed partial class CloudTemplateService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IGuestOperationsService guests,
    IJobRunner jobs,
    ISettingsService settings,
    IAuditService audit,
    ITaskTracker tracker,
    MaintenanceRegistry maintenances,
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    ICloudImageFeed feed,
    TimeProvider time,
    ILogger<CloudTemplateService> logger) : ICloudTemplateService, ICloudModelService
{
    public async Task<IReadOnlyList<CloudTemplateDto>> ListAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var templates = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g is { IsTemplate: true, Type: GuestType.Qemu }).ToList();
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var reader = clients.CreateReader(datacenter);
        var read = await BoundedParallel.MapAsync(templates, 8, async t =>
        {
            try
            {
                var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{t.Node}/qemu/{t.VmId}/config", ct: ct));
                return Describe(t, raw, storages);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Template {Template} de {Datacenter} illisible : {Message}", t.Name, datacenter.Name, ex.Message);
                return null;
            }
        }, ct);
        return [.. read.OfType<CloudTemplateDto>().OrderByDescending(t => t.Ready).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<CloudTemplateOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var storagesTask = inventory.GetStoragesAsync(datacenter, ct);
        var nodesTask = NodesAsync(datacenter, ct);
        var next = await VmIds.NextAsync(clients.CreateReader(datacenter), ct);
        var storages = await storagesTask;
        var nodes = await nodesTask;
        var recommended = NewVmRules.RecommendNode(nodes);
        return new CloudTemplateOptionsDto
        {
            Images = [.. CloudImages.All.Select(i => i.ToDto())],
            Nodes = [.. nodes.Select(n => n with { Recommended = n.Name == recommended })],
            Storages = Storages(storages, "images"),
            ImportStorages = Storages(storages, "import"),
            NextVmId = next
        };
    }

    public async Task<JobDto> PrepareAsync(string datacenterId, CloudTemplateRequest request, AppUser user, CancellationToken ct)
    {
        var image = CloudImages.Find(request.Image) ?? throw ApiException.Validation(Messages.CloudTemplate_UnknownImage);
        var name = request.Name.Trim();
        if ((ProxmoxValidator.GuestName(name) ?? ProxmoxValidator.NodeName(request.Node) ?? ProxmoxValidator.StorageId(request.Storage)) is { } error)
            throw ApiException.Validation(error);
        if (request.VmId is < NewVmRules.MinVmId or > NewVmRules.MaxVmId)
            throw ApiException.Validation(Messages.Clone_VmIdRange);

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var node = (await NodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == request.Node)
                   ?? throw ApiException.Validation(Messages.NewVm_Error_NodeNotFound);
        if (NewVmRules.NodeRefusal(node) is { } nodeRefusal)
            throw ApiException.InvalidState(nodeRefusal);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        if (Storages(storages, "images").All(s => s.Node != node.Name || s.Storage != request.Storage))
            throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
        // The image goes onto an "import" storage of the node, shared first (it will be reused from the other nodes).
        var import = Storages(storages, "import").Where(s => s.Node == node.Name).OrderByDescending(s => s.Shared).ThenByDescending(NewVmRules.Free)
                         .FirstOrDefault()
                     ?? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.CloudTemplate_NoImportStorage, node.Name));
        await EnsureFreeAsync(datacenter, request.VmId, ct);

        var fileName = CloudImages.ImportFileName(image, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        var volume = CloudImages.ImportVolume(import.Storage, fileName);
        var present = await HasVolumeAsync(datacenter, node.Name, import.Storage, volume, ct);
        var values = CloudImages.CreateValues(request.VmId, name, request.Storage, volume, image.OsType,
            (int)settings.GetInteger(NouvelleVmSettings.Cores), (int)settings.GetInteger(NouvelleVmSettings.MemoryGb) * 1024, image.User,
            DiskOptions.Default(settings.GetBoolean(NouvelleVmSettings.DiskWriteBack)));

        var steps = new List<JobStep>
        {
            present
                ? new JobStep(F(Messages.CloudTemplate_Step_Reuse, fileName, import.Storage), _ => Task.FromResult<string?>(null))
                : new JobStep(F(Messages.CloudTemplate_Step_Download, image.Label, import.Storage),
                    token => DownloadAsync(datacenter, node.Name, import.Storage, fileName, image, user, token)) { Guard = true },
            new(F(Messages.CloudTemplate_Step_Create, name), async token => (await guests.CreateVmAsync(datacenter.Id, node.Name, values, user, token)).Upid)
            {
                Guard = true
            },
            new(F(Messages.CloudTemplate_Step_Convert, name), async token => (await guests.ConvertToTemplateAsync(datacenter.Id, request.VmId, user, token)).Upid)
            {
                Guard = true
            }
        };
        return await jobs.StartAsync(ToolIds.CloudTemplate, F(Messages.CloudTemplate_Job_Title, name, request.VmId), datacenter, user, steps, 1,
            $"/isos?dc={Uri.EscapeDataString(datacenter.Id)}&view=templates");
    }

    public async Task<OperationResult> FixAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest is not { IsTemplate: true, Type: GuestType.Qemu })
            throw ApiException.InvalidState(F(Messages.CloudTemplate_NotTemplate, context.Guest.Name));
        var raw = await clients.RawConfigAsync(context, ct);
        var template = Describe(context.Guest, raw, await inventory.GetStoragesAsync(context.Datacenter, ct));
        var values = CloudImages.FixValues(template, CloudImages.FreeIde(raw));
        if (values.Count == 0)
            throw ApiException.Validation(F(Messages.CloudTemplate_NothingToFix, context.Guest.Name));
        return await guests.ConfigureAsync(datacenterId, vmId, values, AuditActions.CloudInit,
            string.Join("; ", values.Select(kv => $"{kv.Key}={kv.Value}")), user, ct);
    }

    // Name read from the configuration, always up to date: just after "Prepare a template", the inventory may still give "VM 110", the name that
    // Proxmox lends to a copy in progress.
    private static string TemplateName(GuestSummary template, IReadOnlyDictionary<string, string> raw) =>
        raw.GetValueOrDefault("name") is { Length: > 0 } name ? name : template.Name;

    // Checks of a template from its configuration: boot disk, cloud-init drive, agent, serial console.
    private static CloudTemplateDto Describe(GuestSummary template, IReadOnlyDictionary<string, string> raw, IReadOnlyList<StorageSummary> storages)
    {
        var parsed = GuestConfigParser.Parse(GuestType.Qemu, raw);
        var disk = parsed.Disks.FirstOrDefault(d => d is { IsCdrom: false, IsCloudInit: false, IsEfiOrTpm: false, IsUnused: false });
        var created = GuestConfigParser.CreatedAt(raw);
        var mark = CloudModelRules.ReadMark(raw.GetValueOrDefault("description"));
        return new CloudTemplateDto
        {
            VmId = template.VmId, Name = TemplateName(template, raw), Node = template.Node, Disk = disk?.Key, Storage = disk?.Storage,
            Shared = disk?.Storage is { } s && storages.Any(st => st.Storage == s && st.Shared),
            DiskBytes = disk?.SizeBytes ?? 0, Windows = CloudImages.IsWindows(raw.GetValueOrDefault("ostype")),
            CloudInitDrive = parsed.Disks.Any(d => d.IsCloudInit), Agent = CloudImages.AgentEnabled(raw.GetValueOrDefault("agent")),
            SerialConsole = CloudImages.SerialConsole(raw), CreatedAt = created,
            ReadyTag = ReadyTemplateRules.HasTag(raw.GetValueOrDefault("tags")),
            CloudInitUser = raw.GetValueOrDefault("ciuser") is { Length: > 0 } ciuser ? ciuser : null,
            Model = mark?.Image, ImageDate = mark?.Date,
            Superseded = CloudModelRules.ReadOldMark(raw.GetValueOrDefault("description")) is not null
        };
    }

    // Download of the image by the node (download-url, "import" content): arming veto, audit, task tracked.
    private async Task<string?> DownloadAsync(DatacenterRecord datacenter, string node, string storage, string fileName, CloudImage image, AppUser user,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = fileName, Datacenter = datacenter, Detail = $"{image.Url} → {storage} ({node})" };
        try
        {
            var upid = await clients.CreateWriter(datacenter, user).PostAsync($"nodes/{node}/storage/{Uri.EscapeDataString(storage)}/download-url",
                [new("content", "import"), new("filename", fileName), new("url", image.Url)], ct);
            await audit.LogAsync(user, AuditActions.CloudImageDownload, AuditEntityTypes.Datacenter, datacenter.Id,
                context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal))
                await tracker.TrackAsync(datacenter, upid, F(Messages.Task_CloudImageDownload, image.Label, storage), user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.CloudImageDownload, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    // Is today's image already on the storage (a second template of the day reuses it)?
    private async Task<bool> HasVolumeAsync(DatacenterRecord datacenter, string node, string storage, string volume, CancellationToken ct)
    {
        try
        {
            var content = await clients.CreateReader(datacenter).GetAsync<List<PveStorageContent>>(
                $"nodes/{node}/storage/{Uri.EscapeDataString(storage)}/content", new Dictionary<string, string?> { ["content"] = "import" }, ct);
            return content.Any(c => c.VolId == volume);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Images de {Storage} ({Node}) illisibles : {Message}", storage, node, ex.Message);
            return false;
        }
    }

    // Free number in the cluster (GET /cluster/nextid?vmid=N: 400 if taken).
    private Task EnsureFreeAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct) => VmIds.EnsureFreeAsync(clients.CreateReader(datacenter), vmId, ct);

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

    private static IReadOnlyList<NewVmStorageDto> Storages(IEnumerable<StorageSummary> storages, string content) =>
    [
        .. storages.Where(s => s.Active && s.Accepts(content))
            .OrderBy(s => s.Node, StringComparer.Ordinal).ThenBy(s => s.Storage, StringComparer.Ordinal)
            .Select(s => new NewVmStorageDto { Storage = s.Storage, Node = s.Node, Shared = s.Shared, Total = s.Total, Used = s.Used, Type = s.Type })
    ];
}
