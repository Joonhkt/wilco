using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Cloud-init templates (ISO and images › Templates): one template per tracked image, under the same no. on each datacenter; the Lab and
///     New VM take them from here.
/// </summary>
public interface ICloudModelService
{
    /// <summary>Tracked images and no. of their template (Settings › Cloud-init templates: offered images, no. given by default).</summary>
    IReadOnlyList<CloudModelEntry> Catalog();

    /// <summary>Slots of a datacenter: each tracked image, its template and its state.</summary>
    Task<CloudModelColumnDto> GetColumnAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Latest image of each tracked image on the nodes of all datacenters (Settings, "Latest image" column); an unreachable
    ///     datacenter is skipped.
    /// </summary>
    Task<IReadOnlyList<CloudImageLatestDto>> LatestAsync(CancellationToken ct);

    /// <summary>Creates the missing template, or refreshes the outdated one (job, through the arming veto).</summary>
    Task<JobDto> StartAsync(string datacenterId, string imageId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Automatic refresh: outdated templates of the test datacenters, and expired old templates of these datacenters; one job per
    ///     datacenter that has something to do. Returns the number of jobs launched.
    /// </summary>
    Task<int> RunScheduleAsync(CancellationToken ct);
}

internal sealed partial class CloudTemplateService
{
    /// <summary>Account of the automatic refresh (test datacenters only: armed by default, no exemption).</summary>
    internal static readonly AppUser SchedulerUser = new("system:modeles", "rafraîchissement des modèles", [], null, null);

    /// <summary>Code of the refresh of a template (14 · 79); a creation keeps that of the tool (14 · 71).</summary>
    private static readonly OperationCode _RefreshCode = new(OperationObjects.Template, 79);

    /// <summary>
    ///     What is under the no. of a template: VM from the inventory, its configuration (null: absent or unreadable), and the linked clones that
    ///     rely on it (counted for an outdated template).
    /// </summary>
    private sealed record ModelSlot(CloudModelEntry Entry, GuestSummary? Guest, IReadOnlyDictionary<string, string>? Raw, CloudModelState State, DateOnly? ImageDate,
        int LinkedClones = 0);

    public IReadOnlyList<CloudModelEntry> Catalog() => CloudModelRules.ParseCatalog(settings.GetText(ModelesSettings.Images));

    public async Task<CloudModelColumnDto> GetColumnAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var catalog = Catalog();
        var publishedTask = PublishedAsync(catalog, ct);
        var templatesTask = ListAsync(datacenterId, ct);
        var slots = await SlotsAsync(datacenter, catalog, await publishedTask, ct);
        var published = await publishedTask;
        var (laboDatacenter, laboModels) = await LaboUsageAsync(ct);
        // Other templates (debian-13, alma9…): shown here too, with what uses them, so that there is only one place.
        var tracked = catalog.Select(e => e.VmId).ToHashSet();
        var others = (await templatesTask).Where(t => !tracked.Contains(t.VmId) && !CloudModelRules.IsOldModel(t.Name))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new CloudModelOtherDto { Template = t, LaboModels = laboModels.GetValueOrDefault(t.VmId) });
        return new CloudModelColumnDto
        {
            Datacenter = datacenter.ToRef(),
            Images =
            [
                .. catalog.Select(e => new CloudModelImageDto
                {
                    Id = e.Image.Id, Label = e.Image.Label, VmId = e.VmId, Published = published.GetValueOrDefault(e.Image.Id),
                    LaboModels = laboModels.GetValueOrDefault(e.VmId)
                })
            ],
            Cells =
            [
                .. slots.Select(s => new CloudModelCellDto
                {
                    ImageId = s.Entry.Image.Id, VmId = s.Entry.VmId, State = s.State, ImageDate = s.ImageDate, Name = s.Guest?.Name, Node = s.Guest?.Node,
                    LinkedClones = s.LinkedClones
                })
            ],
            Others = [.. others],
            Labo = laboDatacenter == datacenter.Id,
            AutoRefresh = settings.GetBoolean(ModelesSettings.AutoRefresh),
            NextRefresh = NextRefresh(),
            KeepDays = KeepDays
        };
    }

    public async Task<IReadOnlyList<CloudImageLatestDto>> LatestAsync(CancellationToken ct)
    {
        var catalog = Catalog();
        // Publication date useless here: without it, no slot is outdated and linked clones are not searched.
        var none = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        var read = await Task.WhenAll((await datacenters.GetAllAsync(ct)).Select(async datacenter =>
        {
            try
            {
                return (IReadOnlyList<CloudModelCellDto>?)
                [
                    .. (await SlotsAsync(datacenter, catalog, none, ct)).Select(s => new CloudModelCellDto
                    {
                        ImageId = s.Entry.Image.Id, VmId = s.Entry.VmId, State = s.State, ImageDate = s.ImageDate
                    })
                ];
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException && !ct.IsCancellationRequested)
            {
                logger.LogInformation("Dernière image : modèles de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
                return null;
            }
        }));
        return CloudModelRules.Latest(catalog, [.. read.OfType<IReadOnlyList<CloudModelCellDto>>()]);
    }

    /// <summary>The job is still running (in memory): used for the no. reservations and for claiming the cleanup.</summary>
    private bool JobRuns(string jobId) => jobs.Get(jobId) is { IsFinished: false };

    /// <summary>Cleanup of old templates: only one job at a time per datacenter, from the scheduler or from a "Refresh".</summary>
    private readonly CleanupClaims _Cleanups = new();

    /// <summary>Only one job at a time per template and datacenter: double click or scheduler at the same time are refused.</summary>
    private readonly ModelJobGate _ModelJobs = new();

    /// <summary>
    ///     No. given to keep an old template, to jobs that have not reached cloning yet: a second refresh planned in the meantime does not
    ///     take the same one ("VM already exists"). Forgotten as soon as the inventory shows the VM or the job is finished.
    /// </summary>
    private readonly KeepIdReservations _KeepIds = new();

    /// <summary>Last refusal of the automatic refresh per slot (datacenter, no.): reported once, not at every pass.</summary>
    private readonly ConcurrentDictionary<(string Datacenter, int VmId), string> _Refusals = new();

    public async Task<JobDto> StartAsync(string datacenterId, string imageId, AppUser user, CancellationToken ct)
    {
        var entry = Catalog().FirstOrDefault(e => e.Image.Id == imageId) ?? throw ApiException.Validation(F(Messages.CloudModel_UnknownImage, imageId));
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var published = await feed.PublishedAsync(entry.Image, ct);
        var slot = (await SlotsAsync(datacenter, [entry], new Dictionary<string, DateOnly?> { [entry.Image.Id] = published }, ct))[0];
        return slot.State switch
        {
            CloudModelState.Absent => await _ModelJobs.RunAsync(jobs, datacenter, entry.VmId, () => CreateModelAsync(datacenter, entry, published, user, ct)),
            CloudModelState.Stale => await _ModelJobs.RunAsync(jobs, datacenter, entry.VmId, () => RefreshModelAsync(datacenter, slot, published, user, ct)),
            CloudModelState.Taken => throw ApiException.Conflict(F(Messages.CloudModel_Taken, entry.VmId, slot.Guest?.Name ?? "?", datacenter.Name)),
            CloudModelState.Linked => throw ApiException.Conflict(F(Messages.CloudModel_LinkedClones, slot.Guest?.Name ?? entry.Image.Label, slot.LinkedClones)),
            _ => throw ApiException.InvalidState(F(Messages.CloudModel_UpToDate, entry.Image.Label, datacenter.Name))
        };
    }

    public async Task<int> RunScheduleAsync(CancellationToken ct)
    {
        var catalog = Catalog();
        var started = 0;
        foreach (var datacenter in await datacenters.GetAutomaticAsync(ct))
        {
            try
            {
                var guests = await inventory.GetGuestsAsync(datacenter, ct);
                // Image date read only for those that have a template here (nothing to compare otherwise).
                var present = catalog.Where(e => guests.Any(g => g.VmId == e.VmId && g.IsTemplate)).ToList();
                var published = await PublishedAsync(present, ct);
                var stale = (await SlotsAsync(datacenter, present, published, ct)).Where(s => s.State == CloudModelState.Stale).ToList();
                if (datacenter.Protection != DatacenterProtection.Test)
                {
                    // Production: nothing without arming; the Templates page shows the outdated slot, to refresh with one click.
                    if (stale.Count > 0)
                        logger.LogInformation("Modèles en retard sur {Datacenter} (production, non rafraîchis seuls) : {Images}", datacenter.Name,
                            string.Join(", ", stale.Select(s => s.Entry.Image.Id)));
                    continue;
                }

                // The cleanup of the datacenter's old templates is attached to a single job only (RefreshModelAsync takes it over).
                var refreshed = false;
                foreach (var slot in stale.Where(s => CloudModelRules.AutoRefreshes(s.State, datacenter.Protection)))
                {
                    try
                    {
                        await _ModelJobs.RunAsync(jobs, datacenter, slot.Entry.VmId,
                            () => RefreshModelAsync(datacenter, slot, published.GetValueOrDefault(slot.Entry.Image.Id), SchedulerUser, ct));
                        started++;
                        refreshed = true;
                        _Refusals.TryRemove((datacenter.Id, slot.Entry.VmId), out _);
                    }
                    catch (ApiException ex)
                    {
                        // Already a job for this template (refreshed by hand), or template impossible to plan (no "import" storage, no free
                        // no. left, plus the confirmed template): refused before any download; the scheduler moves on to the next one, the other templates
                        // and the datacenter's cleanup are not skipped. The same refusal is reported only once (not a warning per pass).
                        if (_Refusals.TryGetValue((datacenter.Id, slot.Entry.VmId), out var last) && last == ex.Message)
                            logger.LogDebug("Modèle {Image} de {Datacenter} : {Message} (déjà signalé)", slot.Entry.Image.Id, datacenter.Name, ex.Message);
                        else
                            logger.LogWarning("Modèle {Image} de {Datacenter} non rafraîchi : {Message}", slot.Entry.Image.Id, datacenter.Name, ex.Message);
                        _Refusals[(datacenter.Id, slot.Entry.VmId)] = ex.Message;
                    }
                }

                // Expired old templates without a refresh launched that day: their own cleanup job.
                if (!refreshed && await ExpiredOldModelsAsync(datacenter, ct) is { Count: > 0 } expired && _Cleanups.TryClaim(datacenter.Id, JobRuns))
                {
                    try
                    {
                        var cleanGate = await ConfirmModelsAsync(datacenter, expired.Select(e => e.Guest), ct);
                        var clean = await jobs.StartAsync(ToolIds.CloudModel, F(Messages.CloudModel_Job_Clean, datacenter.Name), datacenter, SchedulerUser,
                            [.. expired.Select(CleanStep(datacenter, SchedulerUser, cleanGate))], 1, Origin, new OperationCode(OperationObjects.Template, 73));
                        _Cleanups.Attach(datacenter.Id, clean.Id);
                        started++;
                    }
                    catch
                    {
                        _Cleanups.Release(datacenter.Id);
                        throw;
                    }
                }
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Rafraîchissement des modèles de {Datacenter} en échec : {Message}", datacenter.Name, ex.Message);
            }
        }

        return started;
    }

    // ------------------------------------------------------------------------------------------------ Creation and refresh

    private const string Origin = "/isos?view=templates";

    private int KeepDays => (int)Math.Max(1, settings.GetInteger(ModelesSettings.KeepDays));

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>Missing template: image downloaded onto a recommended node ("import" storage), VM created under the template's no., converted.</summary>
    private async Task<JobDto> CreateModelAsync(DatacenterRecord datacenter, CloudModelEntry entry, DateOnly? published, AppUser user, CancellationToken ct)
    {
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var imports = Storages(storages, "import");
        var nodes = await NodesAsync(datacenter, ct);
        var recommended = NewVmRules.RecommendNode(nodes);
        var node = nodes.Where(n => NewVmRules.NodeRefusal(n) is null && imports.Any(s => s.Node == n.Name)).OrderByDescending(n => n.Name == recommended)
                       .FirstOrDefault()
                   ?? throw ApiException.InvalidState(F(Messages.CloudModel_NoNode, datacenter.Name));
        var disk = Storages(storages, "images").Where(s => s.Node == node.Name).OrderByDescending(s => s.Shared).ThenByDescending(NewVmRules.Free)
                       .FirstOrDefault()
                   ?? throw ApiException.InvalidState(F(Messages.CloudModel_NoStorage, node.Name));
        await EnsureFreeAsync(datacenter, entry.VmId, ct);

        var name = CloudModelRules.ModelName(entry.Image);
        var (steps, volume) = await ImageStepsAsync(datacenter, node.Name, imports, entry, published, user, ct);
        steps.AddRange(BuildSteps(datacenter, node.Name, disk.Storage, volume, entry, name, published, user));
        return await jobs.StartAsync(ToolIds.CloudModel, F(Messages.CloudModel_Job_Create, name, datacenter.Name), datacenter, user, steps, 1, Origin);
    }

    /// <summary>
    ///     Outdated template: image downloaded onto its node, the old one copied under another no. (kept a few days, marked), the template deleted
    ///     then recreated under the same no. from the new image; the datacenter's expired old templates are deleted at the end, by
    ///     a single job at a time (<see cref="CleanupClaims" />).
    /// </summary>
    private async Task<JobDto> RefreshModelAsync(DatacenterRecord datacenter, ModelSlot slot, DateOnly? published, AppUser user, CancellationToken ct)
    {
        var entry = slot.Entry;
        var current = slot.Guest!;
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var imports = Storages(storages, "import");
        if (imports.All(s => s.Node != current.Node))
            throw ApiException.InvalidState(F(Messages.CloudTemplate_NoImportStorage, current.Node));
        var described = Describe(current, slot.Raw!, storages);
        var disk = described.Storage ?? Storages(storages, "images").FirstOrDefault(s => s.Node == current.Node)?.Storage
                   ?? throw ApiException.InvalidState(F(Messages.CloudModel_NoStorage, current.Node));
        var keepId = await FreeIdAsync(datacenter, entry.VmId, ct);
        try
        {
            var job = await StartRefreshAsync(datacenter, slot, published, user, keepId, disk, imports, ct);
            _KeepIds.Attach(datacenter.Id, keepId, job.Id);
            return job;
        }
        catch
        {
            // Failure before the job was launched: no one is waiting for the reserved no. any more.
            _KeepIds.Release(datacenter.Id, keepId);
            throw;
        }
    }

    private async Task<JobDto> StartRefreshAsync(DatacenterRecord datacenter, ModelSlot slot, DateOnly? published, AppUser user, int keepId, string disk,
        IReadOnlyList<NewVmStorageDto> imports, CancellationToken ct)
    {
        var entry = slot.Entry;
        var current = slot.Guest!;
        // Cleanup of old templates: claimed here if it is not already carried by a running job (only one at a time per datacenter).
        var claimed = _Cleanups.TryClaim(datacenter.Id, JobRuns);
        try
        {
            IReadOnlyList<(GuestSummary Guest, DateOnly Replaced)> expired = claimed ? await ExpiredOldModelsAsync(datacenter, ct) : [];
            var today = Today;
            // Name derived from the image, not from the current name (marked template renamed): the copy stays recognized and cleaned up after the delay.
            var oldName = CloudModelRules.OldModelName(entry.Image, today);

            // Identity gate: the template and the old templates seen now, checked again (markers, template, mark) just before each action.
            var gate = await ConfirmModelsAsync(datacenter, expired.Select(e => e.Guest).Prepend(current), ct);
            // Also checked before the job: a template that would not pass "Keep the old one" is refused right away, without downloading the image.
            await RequireModelAsync(datacenter, gate, current, entry, ct);
            var (steps, volume) = await ImageStepsAsync(datacenter, current.Node, imports, entry, published, user, ct);
            steps.Add(new JobStep(F(Messages.CloudModel_Step_Keep, keepId), async token =>
            {
                await RequireModelAsync(datacenter, gate, current, entry, token);
                return (await guests.CloneTemplateAsync(datacenter.Id, entry.VmId, keepId, oldName, null, true, disk, null, user, token)).Upid;
            }) { Guard = true });
            steps.Add(new JobStep(F(Messages.CloudModel_Step_Mark, oldName), async token => (await guests.ConfigureAsync(datacenter.Id, keepId,
                new Dictionary<string, string?> { ["description"] = CloudModelRules.OldMark(entry.Image.Id, entry.VmId, today) }, AuditActions.UpdateConfig,
                $"ancien modèle {entry.Image.Id} (n° {entry.VmId}) gardé {KeepDays} j", user, token)).Upid) { Guard = true });
            steps.Add(new JobStep(F(Messages.CloudTemplate_Step_Convert, oldName),
                async token => (await guests.ConvertToTemplateAsync(datacenter.Id, keepId, user, token)).Upid) { Guard = true });
            steps.Add(new JobStep(F(Messages.CloudModel_Step_Remove, entry.VmId), async token =>
            {
                // Destruction with disk purge: only the template confirmed at launch, still a template and marked by wilco.
                await RequireModelAsync(datacenter, gate, current, entry, token);
                return (await guests.DestroyAsync(datacenter.Id, entry.VmId, user, token)).Upid;
            }) { Guard = true });
            steps.AddRange(BuildSteps(datacenter, current.Node, disk, volume, entry, current.Name, published, user));
            steps.AddRange(expired.Select(CleanStep(datacenter, user, gate)));
            var job = await jobs.StartAsync(ToolIds.CloudModel, F(Messages.CloudModel_Job_Refresh, current.Name, datacenter.Name), datacenter, user, steps, 1,
                Origin, _RefreshCode);
            if (claimed)
                _Cleanups.Attach(datacenter.Id, job.Id);
            return job;
        }
        catch
        {
            if (claimed)
                _Cleanups.Release(datacenter.Id);
            throw;
        }
    }

    /// <summary>
    ///     Download of the image onto the node's "import" storage (shared first), or reuse if this file is already there; with the volume
    ///     of the imported image.
    /// </summary>
    private async Task<(List<JobStep> Steps, string Volume)> ImageStepsAsync(DatacenterRecord datacenter, string node, IReadOnlyList<NewVmStorageDto> imports, CloudModelEntry entry,
        DateOnly? published, AppUser user, CancellationToken ct)
    {
        var import = imports.Where(s => s.Node == node).OrderByDescending(s => s.Shared).ThenByDescending(NewVmRules.Free).First();
        var fileName = CloudImages.ImportFileName(entry.Image, published ?? Today);
        var volume = CloudImages.ImportVolume(import.Storage, fileName);
        var present = await HasVolumeAsync(datacenter, node, import.Storage, volume, ct);
        return (
        [
            present
                ? new JobStep(F(Messages.CloudTemplate_Step_Reuse, fileName, import.Storage), _ => Task.FromResult<string?>(null))
                : new JobStep(F(Messages.CloudTemplate_Step_Download, entry.Image.Label, import.Storage),
                    token => DownloadAsync(datacenter, node, import.Storage, fileName, entry.Image, user, token)) { Guard = true }
        ], volume);
    }

    /// <summary>VM created from the image under the template's no. (mark: image and its date), then converted into a template.</summary>
    private IEnumerable<JobStep> BuildSteps(DatacenterRecord datacenter, string node, string storage, string volume, CloudModelEntry entry, string name,
        DateOnly? published, AppUser user)
    {
        var imageDate = published ?? Today;
        var values = CloudImages.CreateValues(entry.VmId, name, storage, volume, entry.Image.OsType, (int)settings.GetInteger(NouvelleVmSettings.Cores),
            (int)settings.GetInteger(NouvelleVmSettings.MemoryGb) * 1024, entry.Image.User, DiskOptions.Default(settings.GetBoolean(NouvelleVmSettings.DiskWriteBack)));
        values["description"] = CloudModelRules.Mark(entry.Image.Id, imageDate);
        yield return new JobStep(F(Messages.CloudTemplate_Step_Create, name), async token => (await guests.CreateVmAsync(datacenter.Id, node, values, user, token)).Upid)
        {
            Guard = true
        };
        yield return new JobStep(F(Messages.CloudTemplate_Step_Convert, name), async token => (await guests.ConvertToTemplateAsync(datacenter.Id, entry.VmId, user, token)).Upid)
        {
            Guard = true
        };
    }

    /// <summary>
    ///     Deletion of an expired old template: only the machine confirmed at launch, still a template and marked "old template";
    ///     otherwise left in place and stated in the step (never destroyed).
    /// </summary>
    private Func<(GuestSummary Guest, DateOnly Replaced), JobStep> CleanStep(DatacenterRecord datacenter, AppUser user, IGuestGate gate) =>
        old => new JobStep(F(Messages.CloudModel_Step_Clean, old.Guest.Name, old.Replaced.ToString("dd/MM", CultureInfo.InvariantCulture)),
            async (context, token) =>
            {
                if (!await StillModelAsync(datacenter, gate, old.Guest,
                        raw => CloudModelRules.OwnOldModel(raw.GetValueOrDefault("description"), raw.GetValueOrDefault("name")) is not null, token))
                {
                    await context.ReportAsync(F(Messages.CloudModel_CleanSkipped, old.Guest.Name, old.Guest.VmId));
                    return null;
                }

                return (await guests.DestroyAsync(datacenter.Id, old.Guest.VmId, user, token)).Upid;
            });

    /// <summary>Templates seen at launch confirmed by the identity gate (name and markers of the VM under each no.).</summary>
    private Task<IGuestGate> ConfirmModelsAsync(DatacenterRecord datacenter, IEnumerable<GuestSummary> models, CancellationToken ct) =>
        guests.ConfirmShownAsync([.. models.Select(g => new GuestTarget { DatacenterId = datacenter.Id, VmId = g.VmId, Name = g.Name })], ct);

    /// <summary>The catalogue template, otherwise refusal: nothing is cloned or destroyed under this no.</summary>
    private async Task RequireModelAsync(DatacenterRecord datacenter, IGuestGate gate, GuestSummary model, CloudModelEntry entry, CancellationToken ct)
    {
        if (!await StillModelAsync(datacenter, gate, model, raw => CloudModelRules.Replaceable(raw.GetValueOrDefault("description"), raw.GetValueOrDefault("name"), entry.Image), ct))
            throw ApiException.Conflict(F(Messages.CloudModel_NotTheModel, model.Name, model.VmId));
    }

    /// <summary>
    ///     Still the confirmed machine (gate: markers, name), still a QEMU template, and its description carries the expected mark; a VM
    ///     gone, another machine under the no. or a missing mark: false.
    /// </summary>
    private async Task<bool> StillModelAsync(DatacenterRecord datacenter, IGuestGate gate, GuestSummary model, Func<IReadOnlyDictionary<string, string>, bool> marked,
        CancellationToken ct)
    {
        try
        {
            await gate.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = model.VmId, Name = model.Name }, ct);
            var context = await inventory.FindGuestAsync(datacenter.Id, model.VmId, ct);
            if (context.Guest is not { IsTemplate: true, Type: GuestType.Qemu })
                return false;
            var raw = await clients.RawConfigAsync(context, ct);
            return raw.GetValueOrDefault("template") == "1" && marked(raw);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Modèle {Name} (n° {VmId}) de {Datacenter} non confirmé : {Message}", model.Name, model.VmId, datacenter.Name, ex.Message);
            return false;
        }
    }

    // ------------------------------------------------------------------------------------------------ Lectures

    /// <summary>Slots: the VM under each no., its configuration (description, disk) if it is a template, and its state.</summary>
    private async Task<IReadOnlyList<ModelSlot>> SlotsAsync(DatacenterRecord datacenter, IReadOnlyList<CloudModelEntry> catalog,
        IReadOnlyDictionary<string, DateOnly?> published, CancellationToken ct)
    {
        var guests = (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First());
        var reader = clients.CreateReader(datacenter);
        var slots = await Task.WhenAll(catalog.Select(async entry =>
        {
            if (!guests.TryGetValue(entry.VmId, out var guest))
                return new ModelSlot(entry, null, null, CloudModelState.Absent, null);
            IReadOnlyDictionary<string, string>? raw = null;
            if (guest is { IsTemplate: true, Type: GuestType.Qemu })
            {
                try
                {
                    raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{guest.Node}/qemu/{guest.VmId}/config", ct: ct));
                }
                catch (ApiException ex)
                {
                    logger.LogInformation("Modèle {VmId} de {Datacenter} illisible : {Message}", guest.VmId, datacenter.Name, ex.Message);
                }
            }

            var mark = CloudModelRules.ReadMark(raw?.GetValueOrDefault("description"));
            var created = raw is null ? null : GuestConfigParser.CreatedAt(raw) is { } at ? DateOnly.FromDateTime(at.LocalDateTime) : (DateOnly?)null;
            var found = new CloudModelFound(guest is { IsTemplate: true, Type: GuestType.Qemu } && raw is not null, mark?.Image, mark?.Date, created,
                raw?.GetValueOrDefault("name") ?? guest.Name);
            var (state, date) = CloudModelRules.State(entry, found, published.GetValueOrDefault(entry.Image.Id));
            return new ModelSlot(entry, guest, raw, state, date);
        }));
        return await WithLinkedClonesAsync(datacenter, slots, guests.Values, ct);
    }

    /// <summary>
    ///     Outdated templates of which some VMs are linked clones (the Lab makes them by default): Proxmox would refuse their deletion, so no
    ///     refresh ("linked clones" slot, the old one kept). Configurations are only read if there is an outdated template.
    /// </summary>
    private async Task<IReadOnlyList<ModelSlot>> WithLinkedClonesAsync(DatacenterRecord datacenter, ModelSlot[] slots, IEnumerable<GuestSummary> guests,
        CancellationToken ct)
    {
        if (slots.All(s => s.State != CloudModelState.Stale))
            return slots;
        var reader = clients.CreateReader(datacenter);
        // A few readings at a time ("Operations: parallel readings"): never a burst of one reading per VM of the datacenter.
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
        var configs = await Task.WhenAll(guests.Where(g => g is { IsTemplate: false, Type: GuestType.Qemu }).Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{g.Node}/qemu/{g.VmId}/config", ct: ct));
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Configuration de {VmId} ({Datacenter}) illisible : {Message}", g.VmId, datacenter.Name, ex.Message);
                return null;
            }
            finally
            {
                gate.Release();
            }
        }));
        return
        [
            .. slots.Select(s =>
            {
                if (s.State != CloudModelState.Stale)
                    return s;
                var linked = configs.OfType<IReadOnlyDictionary<string, string>>().Count(c => CloudModelRules.IsLinkedCloneOf(s.Entry.VmId, c));
                return linked == 0 ? s : s with { State = CloudModelState.Linked, LinkedClones = linked };
            })
        ];
    }

    /// <summary>Date of the latest published image of each image (read in parallel, kept in memory by the reader).</summary>
    private async Task<IReadOnlyDictionary<string, DateOnly?>> PublishedAsync(IReadOnlyList<CloudModelEntry> catalog, CancellationToken ct)
    {
        var dates = await BoundedParallel.MapAsync(catalog, 8, async e => (e.Image.Id, Date: await feed.PublishedAsync(e.Image, ct)), ct);
        return dates.ToDictionary(d => d.Id, d => d.Date, StringComparer.Ordinal);
    }

    /// <summary>Old templates of the datacenter replaced at least the configured delay ago.</summary>
    private async Task<IReadOnlyList<(GuestSummary Guest, DateOnly Replaced)>> ExpiredOldModelsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var today = Today;
        var candidates = (await inventory.GetGuestsAsync(datacenter, ct))
            .Where(g => g is { IsTemplate: true, Type: GuestType.Qemu } && g.Name.Contains("-ancien-", StringComparison.Ordinal)).ToList();
        var read = await BoundedParallel.MapAsync(candidates, 8, async g =>
        {
            try
            {
                var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{g.Node}/qemu/{g.VmId}/config", ct: ct));
                return CloudModelRules.OwnOldModel(raw.GetValueOrDefault("description"), raw.GetValueOrDefault("name") ?? g.Name) is { } replaced
                       && CloudModelRules.Expired(replaced, today, KeepDays)
                    ? (g, replaced)
                    : ((GuestSummary, DateOnly)?)null;
            }
            catch (ApiException)
            {
                return null;
            }
        }, ct);
        return [.. read.OfType<(GuestSummary, DateOnly)>()];
    }

    /// <summary>Free no. to keep the old template: the first from the template's no. + 100, neither in the inventory nor taken in the cluster.</summary>
    private async Task<int> FreeIdAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        var used = (await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId).ToHashSet();
        var reserved = Catalog().Select(e => e.VmId).ToHashSet();
        _KeepIds.Prune(datacenter.Id, used, JobRuns);
        for (var candidate = vmId + 100; candidate <= NewVmRules.MaxVmId; candidate++)
        {
            if (used.Contains(candidate) || reserved.Contains(candidate) || !_KeepIds.TryReserve(datacenter.Id, candidate))
                continue;
            try
            {
                await EnsureFreeAsync(datacenter, candidate, ct);
                return candidate;
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.Conflict)
            {
                // Taken in the cluster: not ours, it does not stay reserved until a restart.
                _KeepIds.Release(datacenter.Id, candidate);
                used.Add(candidate);
            }
            catch
            {
                // Failed cluster reading: the no. is not taken for all that, it is released.
                _KeepIds.Release(datacenter.Id, candidate);
                throw;
            }
        }

        throw ApiException.InvalidState(Messages.CloudModel_NoFreeId);
    }

    /// <summary>Lab datacenter and, per template no., the number of environment models that use it.</summary>
    private async Task<(string? Datacenter, IReadOnlyDictionary<int, int> Models)> LaboUsageAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var datacenter = await db.LaboSettings.AsNoTracking().Select(s => s.DatacenterId).FirstOrDefaultAsync(ct);
        var counts = new Dictionary<int, int>();
        foreach (var json in await db.LaboModels.AsNoTracking().Select(m => m.VmsJson).ToListAsync(ct))
        {
            var vms = JsonSerializer.Deserialize<List<LaboModelVm>>(json, _Json) ?? [];
            foreach (var vmId in vms.Select(v => v.TemplateVmId).Distinct())
                counts[vmId] = counts.GetValueOrDefault(vmId) + 1;
        }

        return (datacenter, counts);
    }

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>Next automatic refresh (null: disabled).</summary>
    private DateTimeOffset? NextRefresh()
    {
        if (!settings.GetBoolean(ModelesSettings.AutoRefresh))
            return null;
        var now = time.GetLocalNow();
        var slot = CloudModelRules.NextSlot(now.DateTime, CloudModelRules.Day(settings.GetText(ModelesSettings.Day)), (int)settings.GetInteger(ModelesSettings.Hour));
        return new DateTimeOffset(slot, time.LocalTimeZone.GetUtcOffset(slot));
    }
}

/// <summary>Guard: one creation or refresh job per template (datacenter + no.) at a time; reading the state and launching the job follow each
/// other under a lock.</summary>
internal sealed class ModelJobGate
{
    private static readonly SemaphoreSlim _Lock = new(1, 1);
    private readonly Dictionary<(string Datacenter, int VmId), string> _Running = [];

    public async Task<JobDto> RunAsync(IJobRunner jobs, DatacenterRecord datacenter, int vmId, Func<Task<JobDto>> start)
    {
        await _Lock.WaitAsync();
        try
        {
            if (_Running.TryGetValue((datacenter.Id, vmId), out var id) && jobs.GetRecent().Any(j => j.Id == id && !j.IsFinished))
                throw ApiException.Conflict(F(Messages.CloudModel_JobRunning, vmId, datacenter.Name));
            var job = await start();
            _Running[(datacenter.Id, vmId)] = job.Id;
            return job;
        }
        finally
        {
            _Lock.Release();
        }
    }
}
