using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;
using System.Collections.Concurrent;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Redfish reading of a host: power, model, Reset action; if needed, firmware inventory and SimpleUpdate action.</summary>
internal sealed record RedfishReading(HostPowerState Power, string? Model, string? Serial, RedfishAction? Reset, IReadOnlyList<FirmwareItem> Items,
    RedfishAction? SimpleUpdate);

/// <summary>
///     Firmware update prepared from the current state: card reached, selected lines (to update, image in the catalog), SimpleUpdate
///     action and Reset of the card. Empty lines: nothing to update.
/// </summary>
internal sealed record FirmwarePlan(RedfishTarget Target, ManagementCardKind Kind, RedfishReading Reading, IReadOnlyList<FirmwareCatalogEntry> Catalog,
    IReadOnlyList<FirmwareRowDto> Rows)
{
    /// <summary>Short labels of the lines ("BIOS, PERC H755 Front"), for the job description.</summary>
    public string Labels => string.Join(", ", Rows.Select(r => NodeFirmwareSteps.Label(r, Kind)));
}

/// <summary>
///     Management card of a node and steps of its firmware update, shared by the Hardware window (standalone job, node already empty)
///     and Maintenance ("Empty then update"): registered card (password decrypted only to reach it), Redfish reading,
///     one firmware at a time (SimpleUpdate, task followed), restart through the card which applies those waiting for it. Every action
///     goes through <see cref="IRedfishClient.PostAsync" /> (arming veto) and is audited, success and failure.
/// </summary>
internal sealed class NodeFirmwareSteps(
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    IInventoryService inventory,
    IRedfishClient redfish,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NodeFirmwareSteps> logger)
{
    // --- Carte ---

    public async Task<NodeManagementCardRow?> CardAsync(string datacenterId, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodeManagementCards.AsNoTracking().FirstOrDefaultAsync(c => c.DatacenterId == datacenterId && c.Node == node, ct);
    }

    /// <summary>Registered management cards of a datacenter (one per node).</summary>
    public async Task<IReadOnlyList<NodeManagementCardRow>> CardsAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodeManagementCards.AsNoTracking().Where(c => c.DatacenterId == datacenterId).OrderBy(c => c.Node).ToListAsync(ct);
    }

    /// <summary>IPMI to reach; <paramref name="remember" /> false for a temporary card ("Test"): nothing is kept or noted.</summary>
    public RedfishTarget Target(DatacenterRecord datacenter, NodeManagementCardRow row, bool remember = true, bool noteChange = false) =>
        new(datacenter, row.Node, NodeHardwareRules.RootOf(row.Address) ?? throw ApiException.InvalidState(Messages.Validation_Hardware_Address), row.Username,
            MotDePasse(datacenter, row), row.CertificateFingerprint, remember, noteChange);

    public IpmiTarget IpmiTarget(DatacenterRecord datacenter, NodeManagementCardRow row) =>
        NodeHardwareRules.IpmiEndpointOf(row.Address) is { } endpoint
            ? new IpmiTarget(datacenter, row.Node, endpoint.Host, endpoint.Port, row.Username, MotDePasse(datacenter, row))
            : throw ApiException.InvalidState(Messages.Validation_Hardware_IpmiAddress);

    /// <summary>
    ///     Password as seen by the order: empty column (registered card): reference to the vault, read by the connector;
    ///     filled column: temporary card of a test (entered value, encrypted in memory) or rollback to a version without a vault.
    /// </summary>
    internal MotDePasseCarte MotDePasse(DatacenterRecord datacenter, NodeManagementCardRow row) =>
        string.IsNullOrEmpty(row.Password)
            ? MotDePasseCarte.AuCoffre(CleSecret.DeLaCarte(datacenter.Id, row.Node))
            : MotDePasseCarte.Saisi(encryption.Decrypt(row.Password));

    public IReadOnlyList<FirmwareCatalogEntry> Catalog() => NodeHardwareRules.ParseCatalog(settings.GetText(MaterielSettings.FirmwareCatalog));

    // --- Lecture Redfish ---

    public async Task<RedfishReading> ReadAsync(RedfishTarget target, bool withInventory, CancellationToken ct)
    {
        var root = await redfish.GetAsync(target, NodeHardwareRules.ServiceRoot, ct);
        var systems = await redfish.GetAsync(target, RedfishJson.Link(root, "Systems") ?? $"{NodeHardwareRules.ServiceRoot}/Systems", ct);
        var members = RedfishJson.Members(systems);
        var systemPath = members.Count > 0 ? members[0] : throw new RedfishException(F(Messages.Hardware_NoSystem, target.Node));
        var system = await redfish.GetAsync(target, systemPath, ct);
        var model = string.Join(' ', new[] { RedfishJson.Text(system, "Manufacturer"), RedfishJson.Text(system, "Model") }.Where(t => !string.IsNullOrWhiteSpace(t)));
        var reset = RedfishJson.Action(system, "#ComputerSystem.Reset", "ResetType");
        var power = NodeHardwareRules.PowerOf(RedfishJson.Text(system, "PowerState"));
        if (!withInventory || RedfishJson.Link(root, "UpdateService") is not { } updatePath)
            return new RedfishReading(power, model.Length > 0 ? model : null, RedfishJson.Text(system, "SerialNumber"), reset, [], null);

        var update = await redfish.GetAsync(target, updatePath, ct);
        var simpleUpdate = RedfishJson.Action(update, "#UpdateService.SimpleUpdate", "TransferProtocol");
        var items = new List<FirmwareItem>();
        if (RedfishJson.Link(update, "FirmwareInventory") is { } inventoryPath)
        {
            var firmwares = RedfishJson.Members(await redfish.GetAsync(target, inventoryPath, ct));
            var read = new FirmwareItem?[firmwares.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, firmwares.Count),
                new ParallelOptions { MaxDegreeOfParallelism = (int)Math.Max(1, settings.GetInteger(MaterielSettings.ParallelReads)), CancellationToken = ct },
                async (i, token) => read[i] = RedfishJson.Firmware(await redfish.GetAsync(target, firmwares[i], token)));
            items.AddRange(read.OfType<FirmwareItem>());
        }

        return new RedfishReading(power, model.Length > 0 ? model : null, RedfishJson.Text(system, "SerialNumber"), reset, items, simpleUpdate);
    }

    // --- Update ---

    /// <summary>
    ///     Update prepared from the current state: registered card and Redfish (an IPMI card does not read firmwares: refusal), lines to
    ///     update (all, or those requested). Card unreachable: "connector unavailable" refusal.
    /// </summary>
    public async Task<FirmwarePlan> PlanAsync(DatacenterRecord datacenter, string node, FirmwareUpdateRequest request, CancellationToken ct)
    {
        var row = await CardAsync(datacenter.Id, node, ct) ?? throw ApiException.InvalidState(F(Messages.Hardware_NoCard, node));
        if (!NodeHardwareRules.ReadsFirmwares(row.Kind))
            throw ApiException.InvalidState(F(Messages.Hardware_Ipmi_NoFirmware, node));
        var target = Target(datacenter, row);
        try
        {
            var reading = await ReadAsync(target, withInventory: true, ct);
            var catalog = Catalog();
            var rows = NodeHardwareRules.Rows(reading.Items, catalog).Where(r => r.CanUpdate).ToList();
            if (request.Keys is { Count: > 0 } keys)
                rows = [.. rows.Where(r => keys.Contains(r.Key, StringComparer.Ordinal))];
            return new FirmwarePlan(target, row.Kind, reading, catalog, rows);
        }
        catch (RedfishException ex)
        {
            throw ApiException.ConnectorUnavailable(ex.Message);
        }
    }

    /// <summary>Precondition of the standalone job: no VM is running on the node (node not yet joined: empty).</summary>
    public JobStep EmptyStep(DatacenterRecord datacenter, string node) =>
        new(F(Messages.Hardware_Step_Empty, node), async (step, ct) =>
        {
            inventory.Invalidate(datacenter.Id);
            var running = NodeHardwareRules.GuestsThatMayRun(await inventory.GetGuestsAsync(datacenter, ct), node);
            if (running.Count > 0)
                throw ApiException.InvalidState(F(Messages.Hardware_GuestsRunning, node, ObjectList.Block(running.Select(g => g.Name).Take(5))));
            await step.ReportAsync(F(Messages.Hardware_Step_EmptyDone, node));
            return null;
        }) { Guard = true };

    /// <summary>
    ///     One step per line: SimpleUpdate of the catalog image, task followed; those waiting for a restart go into <paramref name="pending" />.
    /// </summary>
    public IReadOnlyList<JobStep> UpdateSteps(FirmwarePlan plan, AppUser user, ConcurrentQueue<string> pending)
    {
        var simpleUpdate = plan.Reading.SimpleUpdate ?? throw ApiException.InvalidState(F(Messages.Hardware_NoUpdateService, plan.Target.Node));
        return
        [
            .. plan.Rows.Select(firmware =>
            {
                var items = NodeHardwareRules.ItemsOf(firmware.Key, plan.Reading.Items, plan.Catalog);
                var entry = NodeHardwareRules.Find(plan.Catalog, items[0].Name)!;
                return new JobStep(F(Messages.Hardware_Step_Update, Label(firmware, plan.Kind), firmware.Installed, firmware.Latest),
                    (step, token) => UpdateOneAsync(plan.Target, simpleUpdate, firmware, items, entry, user, pending, step, token))
                {
                    MaxDuration = TimeSpan.FromMinutes(settings.GetInteger(MaterielSettings.UpdateMinutes) + 5)
                };
            })
        ];
    }

    /// <summary>The card firmware applies by itself; the others (BIOS, controllers, disks, network) often wait for the restart.</summary>
    public static bool MayNeedRestart(FirmwarePlan plan) => plan.Rows.Any(r => r.Category != FirmwareCategory.ManagementCard);

    /// <summary>Restart of the host through its card if updates are waiting for it, then their tasks followed until they are applied.</summary>
    /// <remarks>
    ///     <c>refusal</c>, for the standalone job (node not in maintenance): read again just before the restart, tens of minutes after the initial
    ///     check; a returned reason (VM arrived on the node, quorum that would be lost) prevents the restart. Maintenance has its own
    ///     guards before the step.
    /// </remarks>
    public JobStep RestartStep(FirmwarePlan plan, AppUser user, ConcurrentQueue<string> pending, Func<CancellationToken, Task<string?>>? refusal = null) =>
        new(F(Messages.Hardware_Step_Restart, plan.Target.Node), (step, token) => RestartAsync(plan.Target, plan.Reading.Reset, user, pending, step, refusal, token))
        {
            MaxDuration = TimeSpan.FromMinutes(settings.GetInteger(MaterielSettings.RestartMinutes) + 5)
        };

    private async Task<string?> UpdateOneAsync(RedfishTarget target, RedfishAction simpleUpdate, FirmwareRowDto firmware, IReadOnlyList<FirmwareItem> items,
        FirmwareCatalogEntry entry, AppUser user, ConcurrentQueue<string> pending, JobStepContext step, CancellationToken ct)
    {
        var what = $"{firmware.Name} {firmware.Installed} → {entry.Version} ({entry.ImageUri})";
        var context = new AuditContext { EntityName = target.Node, Datacenter = target.Datacenter };
        try
        {
            var body = new Dictionary<string, object> { ["ImageURI"] = entry.ImageUri!, ["Targets"] = items.Select(i => i.Id).ToArray() };
            var reply = await redfish.PostAsync(target, simpleUpdate.Target, body, user, ct);
            var monitor = reply.Location?.ToString() ?? (reply.Body is { } posted ? RedfishJson.Text(posted, "@odata.id") : null);
            var outcome = monitor is null ? RedfishTaskOutcome.Completed : await FollowAsync(target, monitor, step, MaterielSettings.UpdateMinutes, ct);
            if (outcome == RedfishTaskOutcome.ResetRequired)
            {
                pending.Enqueue(monitor!);
                await step.ReportAsync(Messages.Hardware_Pending);
            }
            else
                await step.ReportAsync(F(Messages.Hardware_Updated, entry.Version));

            await audit.LogAsync(user, AuditActions.NodeFirmwareUpdate, AuditEntityTypes.Node, target.Node,
                context with { Detail = AuditDetail.Of(nameof(Messages.AuditText_Colon), what, AuditDetail.Of(outcome == RedfishTaskOutcome.ResetRequired ? nameof(Messages.AuditText_Firmware_Reboot) : nameof(Messages.AuditText_Firmware_Installed))) });
            return null;
        }
        catch (Exception ex) when (ex is ApiException or RedfishException)
        {
            await audit.LogAsync(user, AuditActions.NodeFirmwareUpdate, AuditEntityTypes.Node, target.Node, context with { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Colon), what, ex.Message) });
            throw ex as ApiException ?? ApiException.ConnectorUnavailable(ex.Message);
        }
    }

    private async Task<string?> RestartAsync(RedfishTarget target, RedfishAction? reset, AppUser user, ConcurrentQueue<string> pending, JobStepContext step,
        Func<CancellationToken, Task<string?>>? refusal, CancellationToken ct)
    {
        if (pending.IsEmpty)
        {
            await step.ReportAsync(Messages.Hardware_NoRestart);
            return null;
        }

        var context = new AuditContext { EntityName = target.Node, Datacenter = target.Datacenter };
        var type = NodeHardwareRules.RestartType(reset?.Allowed ?? []);
        try
        {
            if (reset is null)
                throw ApiException.InvalidState(F(Messages.Hardware_NoPowerOn, target.Node));
            if (refusal is not null && await refusal(ct) is { } refused)
                throw ApiException.InvalidState(F(Messages.Hardware_RestartRefused, target.Node, refused));
            await redfish.PostAsync(target, reset.Target, new Dictionary<string, string> { ["ResetType"] = type }, user, ct);
            await audit.LogAsync(user, AuditActions.NodeReboot, AuditEntityTypes.Node, target.Node,
                context with { Detail = AuditDetail.Of(nameof(Messages.AuditText_Firmware_Reset), type, pending.Count) });
            foreach (var monitor in pending)
            {
                if (await FollowAsync(target, monitor, step, MaterielSettings.RestartMinutes, ct) != RedfishTaskOutcome.Completed)
                    throw ApiException.InvalidState(F(Messages.Hardware_RestartTimeout, settings.GetInteger(MaterielSettings.RestartMinutes)));
            }

            inventory.Invalidate(target.Datacenter.Id);
            await step.ReportAsync(F(Messages.Hardware_Restarted, target.Node, pending.Count));
            return null;
        }
        catch (Exception ex) when (ex is ApiException or RedfishException)
        {
            await audit.LogAsync(user, AuditActions.NodeReboot, AuditEntityTypes.Node, target.Node, context with { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Firmware_ResetFailed), type, ex.Message) });
            throw ex as ApiException ?? ApiException.ConnectorUnavailable(ex.Message);
        }
    }

    /// <summary>
    ///     Follows a Redfish task at the set interval until it ends, waits for a restart (returned as is except during the
    ///     restart, where it is awaited) or reaches the maximum duration; task failure: refusal with the card message.
    /// </summary>
    private async Task<RedfishTaskOutcome> FollowAsync(RedfishTarget target, string monitor, JobStepContext step, SettingDefinition limit, CancellationToken ct)
    {
        var restarting = limit == MaterielSettings.RestartMinutes;
        var minutes = settings.GetInteger(limit);
        var deadline = time.GetUtcNow().AddMinutes(minutes);
        while (true)
        {
            RedfishTask? task = null;
            try
            {
                task = RedfishJson.Task(await redfish.GetAsync(target, monitor, ct));
            }
            catch (RedfishException ex) when (restarting)
            {
                // Host in the middle of a restart: the card may answer badly for a while.
                logger.LogDebug("Tâche {Monitor} de {Node} illisible pendant le redémarrage : {Message}", monitor, target.Node, ex.Message);
            }

            if (task is not null)
            {
                switch (task.Outcome)
                {
                    case RedfishTaskOutcome.Completed:
                        return RedfishTaskOutcome.Completed;
                    case RedfishTaskOutcome.Failed:
                        throw ApiException.InvalidState(F(Messages.Hardware_TaskFailed, task.Summary));
                    case RedfishTaskOutcome.ResetRequired when !restarting:
                        return RedfishTaskOutcome.ResetRequired;
                }

                await step.ReportAsync(F(Messages.Hardware_Progress, task.Percent ?? 0, task.Summary));
            }

            if (time.GetUtcNow() >= deadline)
            {
                if (restarting)
                    return RedfishTaskOutcome.Running;
                throw ApiException.InvalidState(F(Messages.Hardware_TaskTimeout, minutes));
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaterielSettings.TaskPollSeconds))), time, ct);
        }
    }

    /// <summary>Label of a line (job step): the family ("BIOS", the "iDRAC" card), otherwise the name read.</summary>
    public static string Label(FirmwareRowDto row, ManagementCardKind kind) => row.Category switch
    {
        FirmwareCategory.Bios => "BIOS",
        FirmwareCategory.ManagementCard => NodeHardwareRules.KindName(kind),
        _ => row.Name
    };
}
