using System.Diagnostics;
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

/// <summary>"Prepare a ready-to-use template" wizard: choices, checks and plan, launch of the job.</summary>
public interface IReadyTemplateService
{
    Task<ReadyTemplateOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Checks (②) and steps (③) of a request, without writing anything.</summary>
    Task<ReadyTemplateReviewDto> ReviewAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct);

    /// <summary>Launches the job (checks read again: a blocker refuses), one step per action, each through the arming veto.</summary>
    Task<JobDto> StartAsync(string datacenterId, ReadyTemplateRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Allow snippets": adds "snippets" to the storage offered for this node (arming veto, audited), sets the snippet storage if it was empty.</summary>
    Task<ReadyTemplateOptionsDto> AllowSnippetsAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>"Undo": deletes the copy made by the wizard (marked, name typed again), stopped first; audited job.</summary>
    Task<JobDto> UndoAsync(string datacenterId, ReadyTemplateUndoRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Deletes the Windows answer ISOs left on a storage (job cut by an API restart) beyond the longest
    ///     installation: through the arming veto (refusal in production without arming: audited once, to be deleted by hand), audited.
    /// </summary>
    Task<int> PurgeAnswerIsosAsync(CancellationToken ct);
}

/// <summary>
///     Ready-to-use templates: from an official cloud image (checksum from the official site verified by the node), a Linux or Windows VM
///     (copy first, network unplugged during cleanup) or a Windows Server ISO (unattended installation, cloudbase-init,
///     sysprep). Writes through <see cref="IGuestOperationsService" /> (veto, audit, tracked task) and the veto writer.
/// </summary>
internal sealed partial class ReadyTemplateService(
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    IProxmoxClientFactory clients,
    IGuestOperationsService guests,
    IGuestCommandService commands,
    ICloudTemplateService templates,
    ICloudImageFeed feed,
    IReadyImageIndex index,
    IJobRunner jobs,
    ISettingsService settings,
    IAuditService audit,
    ITaskTracker tracker,
    INotificationService notifications,
    NodeSshService ssh,
    TimeProvider time,
    ILogger<ReadyTemplateService> logger) : IReadyTemplateService
{
    private static readonly TimeSpan _Poll = TimeSpan.FromSeconds(10);

    // Leftover answer ISOs that the veto refuses to delete (production without arming): refusal audited once, then no longer retried.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _PurgeRefused = new(StringComparer.Ordinal);

    // Transient purge failures, per ISO: retried on each pass, reported as Warning on the first one only.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _PurgeFailed = new(StringComparer.Ordinal);

    /// <summary>What the request targets, read again on the datacenter: the basis of the checks and steps.</summary>
    private sealed record Target(
        DatacenterRecord Datacenter,
        ReadyTemplateReviewDto Review,
        IReadOnlyList<ReadyStepKind> Plan,
        ReadyImageVersion? Image = null,
        string? ImportStorage = null,
        string? ImportFile = null,
        GuestContext? Source = null,
        IReadOnlyDictionary<string, string>? SourceConfig = null,
        DriversDownload? Drivers = null,
        string? DriversVolume = null,
        string? IsoStorage = null,
        string? Locale = null);

    public async Task<ReadyTemplateOptionsDto> GetOptionsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var baseTask = templates.GetOptionsAsync(datacenterId, ct);
        var versions = await index.VersionsAsync(ct);
        var published = await BoundedParallel.MapAsync(versions, 8, v => feed.PublishedAsync(new CloudImage(v.Id, v.Label, v.ImageUrl, v.Source.Agent, v.Source.User), ct), ct);
        var guestsList = await inventory.GetGuestsAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var options = await baseTask;
        var snippet = SnippetStorage();
        IReadOnlyList<string> snippetNodes = snippet is null ? [] : [.. options.Nodes.Select(n => n.Name).Where(n => AgentSnippetRules.Accepts(snippet, n, storages))];
        return new ReadyTemplateOptionsDto
        {
            Images = [.. versions.Select((v, i) => v.ToDto(published[i]))],
            Vms =
            [
                .. guestsList.Where(g => g is { Type: GuestType.Qemu, IsTemplate: false }).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new ReadyVmDto { VmId = g.VmId, Name = g.Name, Node = g.Node, Running = g.IsRunning, Windows = CloudImages.IsWindows(g.OsType) })
            ],
            WindowsIsos = await WindowsIsosAsync(datacenter, storages, ct),
            Nodes = AgentSnippetRules.PreferSnippets(options.Nodes, snippetNodes), Storages = options.Storages, NextVmId = options.NextVmId,
            SnippetStorage = snippet ?? "",
            SnippetNodes = snippetNodes,
            SnippetFixes = options.Nodes.Where(n => !snippetNodes.Contains(n.Name))
                .Select(n => (n.Name, Storage: AgentSnippetRules.AllowCandidate(snippet, n.Name, storages)))
                .Where(f => f.Storage is not null).ToDictionary(f => f.Name, f => f.Storage!, StringComparer.Ordinal)
        };
    }

    public async Task<ReadyTemplateOptionsDto> AllowSnippetsAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        // Storage configuration (whole cluster): on top of the wizard permission, that of adding a storage.
        if (!UserRoles.AddClusterStorage.Split(',').Any(user.Roles.Contains))
            throw ApiException.Forbidden(Messages.Ready_Snippets_Forbidden);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var snippet = SnippetStorage();
        // Storage recomputed here (never the browser's): the set one, or without a setting the first that accepts snippets on this node.
        var storage = AgentSnippetRules.AllowCandidate(snippet, node, await inventory.GetStoragesAsync(datacenter, ct))
                      ?? throw ApiException.Validation(F(Messages.Ready_Snippets_NoCandidate, node));
        var path = $"storage/{Uri.EscapeDataString(storage)}";
        var stored = await clients.CreateReader(datacenter).GetAsync<JsonElement>(path, ct: ct);
        if (!AgentSnippetRules.SnippetTypes.Contains(NodeParsers.Text(stored, "type") ?? "", StringComparer.Ordinal))
            throw ApiException.Validation(F(Messages.Ready_Snippets_NoCandidate, node));
        var before = NodeParsers.Text(stored, "content") ?? "";
        if (AgentSnippetRules.WithSnippets(before) is { } after)
        {
            await WriteAsync(datacenter, user, AuditActions.StorageAdd, storage, F(Messages.Ready_Snippets_Allowed, storage, before, after), Messages.Ready_Step_Snippet,
                writer => writer.PutAsync(path, [new("content", after)], ct));
            inventory.Invalidate(datacenter.Id);
        }

        if (snippet is null)
            await settings.SetAsync(ModelesSettings.SnippetsStorage.Key, storage, user, ct);
        return await GetOptionsAsync(datacenterId, ct);
    }

    public async Task<ReadyTemplateReviewDto> ReviewAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct)
    {
        var review = (await ResolveAsync(datacenterId, request, ct)).Review;
        // The same refusal as "Run", from the checks on: a name with an invisible or control character only passed to fail at the next step.
        if (ProxmoxValidator.GuestName(review.Name) is { } error)
            throw ApiException.Validation(error);
        return review;
    }

    public async Task<JobDto> StartAsync(string datacenterId, ReadyTemplateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await ResolveAsync(datacenterId, request, ct);
        if (target.Review.Blocked)
            throw ApiException.InvalidState(F(Messages.Ready_Error_Blocked,
                target.Review.Checks.First(c => c.Verdict is ReadyCheckVerdict.Impossible or ReadyCheckVerdict.Manual).Label));
        if ((ProxmoxValidator.GuestName(target.Review.Name) ?? ProxmoxValidator.NodeName(request.Node) ?? ProxmoxValidator.StorageId(request.Storage)) is { } error)
            throw ApiException.Validation(error);
        if (request.Source == ReadyTemplateSource.Vm && !request.Copy && !string.Equals(request.ConfirmName?.Trim(), target.Source!.Guest.Name, StringComparison.Ordinal))
            throw ApiException.Validation(Messages.Ready_Error_ConfirmName);
        if (!string.IsNullOrWhiteSpace(request.SshKey) && ProxmoxValidator.SshPublicKey(request.SshKey) is { } keyError)
            throw ApiException.Validation(keyError);
        if (request.Source == ReadyTemplateSource.WindowsIso)
        {
            if (!ReadyTemplateRules.StrongPassword(request.AdminPassword))
                throw ApiException.Validation(Messages.Ready_Error_Password);
            if (!ReadyTemplateRules.ValidProductKey(request.ProductKey))
                throw ApiException.Validation(Messages.Ready_Error_ProductKey);
        }

        var newId = target.Review.VmId;
        if (request.Source != ReadyTemplateSource.Vm || request.Copy)
        {
            // The disk storage must be one of those of the node (the wizard's list): never that of another node left selected.
            var node = request.Source == ReadyTemplateSource.Vm ? target.Source!.Guest.Node : request.Node;
            if (!(await inventory.GetStoragesAsync(target.Datacenter, ct)).Any(s => s.Node == node && s.Storage == request.Storage && s.Active && s.Accepts("images")))
                throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
            await VmIds.EnsureFreeAsync(clients.CreateReader(target.Datacenter), newId, ct);
        }
        // The VM itself, or the copy or new VM once created: confirmed once, checked again before each step (its number may be reused in between).
        var machine = new Machine();
        if (request.Source == ReadyTemplateSource.Vm && !request.Copy)
        {
            machine.Identity = await guests.CaptureIdentityAsync(datacenterId, newId, ct);
            if (!string.Equals(machine.Identity.Name, target.Source!.Guest.Name, StringComparison.Ordinal))
                throw ApiException.Validation(Messages.Ready_Error_ConfirmName);
        }

        var steps = target.Plan.Select(kind => Step(kind, target, request, user, machine)).ToList();
        return await jobs.StartAsync(ToolIds.ReadyTemplate, F(Messages.Ready_Job_Title, target.Review.Name, newId), target.Datacenter, user, steps, 1,
            $"/isos?dc={Uri.EscapeDataString(target.Datacenter.Id)}&view=templates");
    }

    public async Task<JobDto> UndoAsync(string datacenterId, ReadyTemplateUndoRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, request.VmId, ct);
        var raw = PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        if (ReadyTemplateRules.UndoRefusal(context.Guest.Name, raw.GetValueOrDefault("description"), context.Guest.IsTemplate, request.ConfirmName) is { } refusal)
            throw ApiException.Validation(refusal);
        // At its turn: still this copy, and still marked (turned into a template or used otherwise in the meantime: nothing is stopped nor deleted).
        var machine = new Machine { Identity = await guests.CaptureIdentityAsync(datacenterId, request.VmId, ct) };
        async Task StillTheCopyAsync(CancellationToken token)
        {
            await EnsureMachineAsync(machine, context.Datacenter, request.VmId, token);
            var now = await inventory.FindFreshGuestAsync(datacenterId, request.VmId, token);
            var config = PveJson.TextMap(await clients.CreateReader(now.Datacenter).GetAsync<JsonElement>($"{now.Path}/config", ct: token));
            if (ReadyTemplateRules.UndoRefusal(now.Guest.Name, config.GetValueOrDefault("description"), now.Guest.IsTemplate, request.ConfirmName) is { } changed)
                throw ApiException.InvalidState(changed);
        }

        var steps = new List<JobStep>();
        if ((await guests.LiveStateAsync(datacenterId, request.VmId, ct)).Running)
            steps.Add(new JobStep(F(Messages.Ready_Step_Stop, context.Guest.Name), async token =>
            {
                await StillTheCopyAsync(token);
                return (await guests.PowerAsync(datacenterId, request.VmId, PowerAction.Stop, user, token)).Upid;
            }) { Guard = true });
        steps.Add(new JobStep(F(Messages.Ready_Step_Destroy, context.Guest.Name, request.VmId), async token =>
        {
            await StillTheCopyAsync(token);
            return (await guests.DestroyAsync(datacenterId, request.VmId, user, token)).Upid;
        }) { Guard = true });
        return await jobs.StartAsync(ToolIds.ReadyTemplate, F(Messages.Ready_Job_Undo, context.Guest.Name, request.VmId), context.Datacenter, user, steps, 1,
            $"/isos?dc={Uri.EscapeDataString(context.Datacenter.Id)}&view=templates", _UndoCode);
    }

    /// <summary>Code of "Undo": deletion of a VM (11 · 73).</summary>
    private static readonly OperationCode _UndoCode = new(OperationObjects.Vm, 73);

    private async Task<Target> ResolveAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        return request.Source switch
        {
            ReadyTemplateSource.CloudImage => await ResolveImageAsync(datacenter, storages, request, ct),
            ReadyTemplateSource.Vm => await ResolveVmAsync(datacenter, request, ct),
            _ => await ResolveWindowsIsoAsync(datacenter, storages, request, ct)
        };
    }

    private async Task<Target> ResolveImageAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages, ReadyTemplateRequest request,
        CancellationToken ct)
    {
        var image = (await index.VersionsAsync(ct)).FirstOrDefault(v => v.Id == request.Image)
                    ?? throw ApiException.Validation(F(Messages.Ready_Error_UnknownImage, request.Image ?? ""));
        var import = storages.Where(s => s.Node == request.Node && s.Active && s.Accepts("import")).OrderByDescending(s => s.Shared).FirstOrDefault()
                     ?? throw ApiException.InvalidState(F(Messages.CloudTemplate_NoImportStorage, request.Node));
        // Own name: only this job writes it, with the checksum. The files of the cloud models ("debian-13-20261013.qcow2") are downloaded
        // without one and are never taken for a verified image.
        var file = string.Create(CultureInfo.InvariantCulture, $"{image.Id}-{time.GetLocalNow():yyyyMMdd}-verified.qcow2");
        var present = await HasVolumeAsync(datacenter, request.Node, import.Storage, "import", $"{import.Storage}:import/{file}", ct);
        var snippet = SnippetStorage();
        var agent = ReadyTemplateRules.ImageAgent(image.Source.Agent, snippet is not null && AgentSnippetRules.Accepts(snippet, request.Node, storages), request.NoAgent);
        var checks = ReadyTemplateRules.ImageChecks(image.Label, request.Storage, agent, request.Node, (int)settings.GetInteger(ModelesSettings.ReadyLinuxDiskGb));
        var plan = ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.CloudImage, false, true, present, agent ?? ReadyAgentMode.None, true));
        var name = Name(request, ReadyTemplateRules.TemplateName(image.Source.Family, image.Version));
        var review = Review(name, image.Source.User, request.VmId, false, checks, false, plan, kind => Line(kind, image.Label, import.Storage, name, request,
            image.Source.User, snippet));
        return new Target(datacenter, review, plan, image, import.Storage, file);
    }

    private async Task<Target> ResolveVmAsync(DatacenterRecord datacenter, ReadyTemplateRequest request, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenter.Id, request.SourceVmId ?? 0, ct);
        if (context.Guest is not { Type: GuestType.Qemu, IsTemplate: false })
            throw ApiException.InvalidState(F(Messages.Ready_Error_NotVm, context.Guest.Name));
        var reader = clients.CreateReader(context.Datacenter);
        var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        var parsed = GuestConfigParser.Parse(GuestType.Qemu, raw);
        var disk = parsed.Disks.FirstOrDefault(d => d is { IsCdrom: false, IsCloudInit: false, IsEfiOrTpm: false, IsUnused: false });
        var windows = CloudImages.IsWindows(raw.GetValueOrDefault("ostype"));
        var running = (await guests.LiveStateAsync(datacenter.Id, context.Guest.VmId, ct)).Running;
        var os = running ? await OsInfoAsync(reader, context.Path, ct) : null;
        var copy = request.Copy;
        var facts = new ReadyVmFacts(context.Guest.Name, windows, running, os is not null, os?.Pretty, parsed.Disks.Any(d => d.IsCloudInit), CloudImages.SerialConsole(raw),
            disk?.Key, disk?.SizeBytes ?? 0, disk?.Storage, ReadyTemplateRules.Bridge(raw), copy);
        var checks = ReadyTemplateRules.VmChecks(facts, settings.GetText(ModelesSettings.CloudbaseUrl));
        var agent = os is not null ? ReadyAgentMode.Present : ReadyAgentMode.None;
        var plan = ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.Vm, windows, copy, false, agent, true));
        var user = windows ? CloudImages.WindowsUser : raw.GetValueOrDefault("ciuser") is { Length: > 0 } ciuser ? ciuser : os?.Id ?? "debian";
        var name = Name(request, ReadyTemplateRules.NameFromOs(os?.Id, os?.VersionId, os?.Pretty, context.Guest.Name));
        var vmId = copy ? request.VmId : context.Guest.VmId;
        var subject = copy ? Messages.Ready_TheCopy : context.Guest.Name;
        var review = Review(name, user, vmId, windows, checks, windows, plan,
            kind => Line(kind, context.Guest.Name, disk?.Storage ?? "", name, request with { VmId = vmId }, user, null, subject));
        return new Target(datacenter, review, plan, Source: context, SourceConfig: raw);
    }

    private async Task<Target> ResolveWindowsIsoAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages, ReadyTemplateRequest request,
        CancellationToken ct)
    {
        if (request.WindowsIso is not { Length: > 0 } iso || NewVmRules.IsoStorage(iso) is null)
            throw ApiException.Validation(Messages.Ready_Error_NoWindowsIso);
        var isoStorages = storages.Where(s => s.Node == request.Node && s.Active && s.Accepts("iso")).ToList();
        var volumes = await NodeIsosAsync(datacenter, request.Node, isoStorages, ct);
        if (!volumes.Contains(iso, StringComparer.Ordinal))
            throw ApiException.Validation(Messages.Ready_Error_NoWindowsIso);
        var driversVolume = volumes.FirstOrDefault(v => NewVmRules.IsDriversIso(v[(v.LastIndexOf('/') + 1)..]));
        var drivers = driversVolume is null
            ? IsoRules.DriversDownload(settings.GetText(IsoSettings.DriversUrl), [.. isoStorages.Select(s => (s.Storage, s.Shared))], volumes,
                  settings.GetText(IsoSettings.Storage))
              ?? throw ApiException.InvalidState(F(Messages.Ready_Error_NoDrivers, request.Node))
            : null;
        var isoStorage = drivers?.Storage ?? NewVmRules.IsoStorage(driversVolume!) ?? isoStorages.First().Storage;
        var diskGb = (int)settings.GetInteger(ModelesSettings.ReadyWindowsDiskGb);
        var checks = ReadyTemplateRules.WindowsIsoChecks(iso, drivers is null, request.Storage, diskGb, request.ProductKey, request.WindowsEdition);
        var plan = ReadyTemplateRules.Plan(new ReadyPlanInput(ReadyTemplateSource.WindowsIso, true, true, false, ReadyAgentMode.Present, drivers is null));
        var name = Name(request, ReadyTemplateRules.WindowsNameFromIso(iso));
        var locale = ReadyTemplateRules.LocaleFromIso(iso);
        var user = WindowsUnattend.AdministratorName(locale);
        var review = Review(name, user, request.VmId, true, checks, false, plan,
            kind => Line(kind, iso[(iso.LastIndexOf('/') + 1)..], isoStorage, name, request, user, null));
        return new Target(datacenter, review, plan, Drivers: drivers, DriversVolume: driversVolume ?? $"{drivers!.Storage}:iso/{drivers.FileName}",
            IsoStorage: isoStorage, Locale: locale);
    }

    private static ReadyTemplateReviewDto Review(string name, string user, int vmId, bool windows, IReadOnlyList<ReadyCheckDto> checks, bool windowsVm,
        IReadOnlyList<ReadyStepKind> plan, Func<ReadyStepKind, ReadyStepDto> line) => new()
    {
        Name = name, User = user, VmId = vmId, Windows = windows, Checks = checks, Blocked = ReadyTemplateRules.Blocked(checks, windowsVm),
        Steps = [.. plan.Select(line)]
    };

    private ReadyStepDto Line(ReadyStepKind kind, string what, string storage, string name, ReadyTemplateRequest request, string user, string? snippet,
        string? subject = null) => kind switch
    {
        ReadyStepKind.Download => new() { Label = F(Messages.Ready_Step_Download, what, request.Node), Detail = F(Messages.Ready_Detail_Download, storage) },
        ReadyStepKind.Reuse => new() { Label = F(Messages.Ready_Step_Reuse, what, request.Node) },
        ReadyStepKind.Create => new()
        {
            Label = F(Messages.Ready_Step_Create, request.VmId), Detail = F(Messages.Ready_Detail_CreateSize, settings.GetInteger(ModelesSettings.ReadyLinuxDiskGb), request.Storage)
        },
        ReadyStepKind.Clone => new() { Label = F(Messages.Ready_Step_Clone, what, request.VmId), Detail = F(Messages.Ready_Detail_Clone, what) },
        ReadyStepKind.Drives when request.Source != ReadyTemplateSource.CloudImage && subject is not null && user == CloudImages.WindowsUser =>
            new() { Label = Messages.Ready_Step_Drive, Detail = "ide2" },
        ReadyStepKind.Drives => new() { Label = Messages.Ready_Step_Drives, Detail = Messages.Ready_Detail_Drives },
        ReadyStepKind.User => new()
        {
            Label = Messages.Ready_Step_User,
            Detail = CloudInitRules.ParseKey(request.SshKey) is { } key ? F(Messages.Ready_Detail_UserKey, user, key.Type) : F(Messages.Ready_Detail_User, user)
        },
        ReadyStepKind.Snippet => new() { Label = Messages.Ready_Step_Snippet, Detail = F(Messages.Ready_Detail_Snippet, AgentSnippetRules.Volume(snippet ?? "")) },
        ReadyStepKind.Clean => new() { Label = Messages.Ready_Step_Clean, Detail = Messages.Ready_Detail_Clean },
        ReadyStepKind.Stop => new() { Label = F(Messages.Ready_Step_Stop, subject ?? what), Detail = Messages.Ready_Detail_Stop },
        ReadyStepKind.Start => new() { Label = F(Messages.Ready_Step_Start, subject ?? what) },
        ReadyStepKind.Manual => new() { Label = F(Messages.Ready_Step_Manual, subject ?? what), Detail = Messages.Ready_Detail_Manual },
        ReadyStepKind.Virtio => new() { Label = F(Messages.Ready_Step_Virtio, storage) },
        ReadyStepKind.Answer => new() { Label = F(Messages.Ready_Step_Answer, storage), Detail = Messages.Ready_Detail_Answer },
        ReadyStepKind.CreateWindows => new() { Label = F(Messages.Ready_Step_CreateWindows, request.VmId, what) },
        ReadyStepKind.Install => new()
        {
            Label = Messages.Ready_Step_Install, Detail = F(Messages.Ready_Detail_Install, settings.GetInteger(ModelesSettings.ReadyWindowsMinutes))
        },
        ReadyStepKind.Eject => new() { Label = Messages.Ready_Step_Eject },
        ReadyStepKind.Convert => new() { Label = F(Messages.Ready_Step_Convert, name), Detail = Messages.Ready_Detail_Convert },
        ReadyStepKind.AnswerCleanup => new() { Label = F(Messages.Ready_Step_AnswerCleanup, storage) },
        _ => new() { Label = Messages.Ready_Step_Tag, Detail = F(Messages.Ready_Detail_Tag, ReadyTemplateRules.Tag) }
    };

    private static string Name(ReadyTemplateRequest request, string proposed) => request.Name.Trim() is { Length: > 0 } name ? name : proposed;

    private string? SnippetStorage() =>
        settings.GetText(ModelesSettings.SnippetsStorage).Trim() is { Length: > 0 } storage && ProxmoxValidator.StorageId(storage) is null ? storage : null;

    private sealed record OsInfo(string? Id, string? VersionId, string? Pretty);

    // System read by the agent (get-osinfo); null if it does not answer.
    private async Task<OsInfo?> OsInfoAsync(ProxmoxClient reader, string path, CancellationToken ct)
    {
        try
        {
            var data = await reader.GetAsync<JsonElement>($"{path}/agent/get-osinfo", ct: ct);
            var result = data.TryGetProperty("result", out var r) ? r : data;
            return new OsInfo(JsonRead.Str(result, "id"), JsonRead.Str(result, "version-id"), JsonRead.Str(result, "pretty-name") ?? JsonRead.Str(result, "name"));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Agent de {Path} muet : {Message}", path, ex.Message);
            return null;
        }
    }

    private async Task<bool> HasVolumeAsync(DatacenterRecord datacenter, string node, string storage, string content, string volume, CancellationToken ct) =>
        (await ContentAsync(datacenter, node, storage, content, ct)).Contains(volume, StringComparer.Ordinal);

    // Content of the storage; unreadable: the error of Proxmox (ContentAsync gives an empty list instead).
    private async Task<IReadOnlyList<string>> ReadContentAsync(DatacenterRecord datacenter, string node, string storage, string content, CancellationToken ct) =>
        [.. (await clients.CreateReader(datacenter).GetAsync<List<PveStorageContent>>(
            $"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(storage)}/content", new Dictionary<string, string?> { ["content"] = content }, ct)).Select(c => c.VolId)];

    private async Task<IReadOnlyList<string>> ContentAsync(DatacenterRecord datacenter, string node, string storage, string content, CancellationToken ct)
    {
        try
        {
            return await ReadContentAsync(datacenter, node, storage, content, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Contenu de {Storage} ({Node}) illisible : {Message}", storage, node, ex.Message);
            return [];
        }
    }

    private async Task<IReadOnlyList<string>> NodeIsosAsync(DatacenterRecord datacenter, string node, IEnumerable<StorageSummary> isoStorages, CancellationToken ct) =>
        [.. (await BoundedParallel.MapAsync(isoStorages, 8, s => ContentAsync(datacenter, node, s.Storage, "iso", ct), ct)).SelectMany(v => v).Distinct(StringComparer.Ordinal)];

    // Windows ISOs seen from the nodes: installation media first, never wilco's answer ISO nor the VirtIO drivers.
    private async Task<IReadOnlyList<string>> WindowsIsosAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages, CancellationToken ct)
    {
        var reads = await BoundedParallel.MapAsync(storages.Where(s => s.Active && s.Accepts("iso")).GroupBy(s => s.Storage).Select(g => g.First()), 8,
            s => ContentAsync(datacenter, s.Node, s.Storage, "iso", ct), ct);
        return IsoNames.WindowsInstallIsos(reads.SelectMany(v => v));
    }

    // Write of the writer (arming veto) audited under <paramref name="action" />, task tracked.
    private async Task<string?> WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string entity, string detail, string taskLabel,
        Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = entity, Datacenter = datacenter, Detail = detail };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal))
                await tracker.TrackAsync(datacenter, upid, taskLabel, user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }
}
