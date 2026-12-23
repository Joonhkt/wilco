using Entities.Settings;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Backups of a VM: list, backup, restore (rights, stop before overwriting).</summary>
internal sealed partial class GuestOperationsService
{
    public Task<GuestBackupsDto> GetBackupsAsync(string datacenterId, int vmId, CancellationToken ct) => ListBackupsAsync(datacenterId, vmId, true, ct);

    public async Task EnsureBackupShownAsync(string datacenterId, int vmId, string? volId, CancellationToken ct)
    {
        var read = services.GetRequiredService<IResourceScope>().Of(Capabilities.Infrastructure);
        if (!ResourceScopeRules.Restricted(read, datacenterId))
            return;
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if ((await ListBackupsAsync(datacenterId, vmId, false, ct)).Backups.FirstOrDefault(b => b.VolId == volId) is not { } backup
            || ResourceScopeRules.ShowsBackup(backup, read, datacenterId))
            return;
        // Backup of a previous VM with the same number: not found for this one, like a VM outside their scope; traced.
        var refusal = ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_BackupNotFound, volId, context.Guest.Name));
        await audit.LogAsync(services.GetRequiredService<ICurrentUserAccessor>().Current, AuditActions.AccessDenied, AuditEntityTypes.FromGuest(context.Guest.Type),
            vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = context.Guest.Name, Datacenter = context.Datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_ResourceRefused), FunctionCatalog.Find(Capabilities.VmBackups)?.Label ?? Capabilities.VmBackups,
                    string.Format(CultureInfo.CurrentCulture, Messages.ResourceScope_EarlierGuestBackup, volId))
            });
        throw refusal;
    }

    /// <summary>
    ///     Backups of the VM; <paramref name="shownOnly" />: without those of a previous VM hidden from the limited person. Offered storages
    ///     reduced to their object groups ("Backups" permission).
    /// </summary>
    private async Task<GuestBackupsDto> ListBackupsAsync(string datacenterId, int vmId, bool shownOnly, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        // Birth of the VM read at the same time as the storages, not after them (3 reads queued, 0.5 to 3.5 s).
        var createdTask = GuestCreationReader.ReadAsync(reader, context, auditLog, settings, ct);
        var (storages, scheduled, inactive) = await ReadBackupTargetsAsync(context, reader, ct);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.BackupListingSeconds)));
        // All the backup content of the storage, kept for the pages of the other VMs; filtered by VM in the cache.
        var query = new Dictionary<string, string?> { ["content"] = "backup" };

        // Storages read at the same time (the slowest sets the duration); an unreadable storage does not block the others.
        var reads = await Task.WhenAll(storages.Select(ReadStorageAsync));
        var unreadable = reads.Where(r => r.Backups is null).Select(r => r.Storage).ToList();
        // Backups of a previous VM with the same number: kept in the list, marked, never counted in the badge.
        var created = await createdTask;
        var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
        var resources = services.GetRequiredService<IResourceScope>();
        var read = resources.Of(Capabilities.Infrastructure);
        var backups = reads.SelectMany(r => r.Backups ?? []).Select(b => b with { OfEarlierGuest = GuestCreationRules.Ownership(b.Created, created, margin) == BackupOwnership.Earlier })
            .Where(b => !shownOnly || ResourceScopeRules.ShowsBackup(b, read, datacenterId));

        // Storage of the scheduled task, otherwise datacenter default, otherwise the only PBS storage, otherwise the first one (same rule as BackupAsync).
        var defaults = context.Datacenter.BackupDefaults;
        var targets = ResourceScopeRules.Storages(storages, resources.Of(Capabilities.VmBackups), datacenterId, s => s.Storage);
        var (defaultStorage, source) = BackupStorageChooser.Choose(targets, defaults.Storage, scheduled);
        return new GuestBackupsDto
        {
            Storages = targets, InactiveStorages = inactive, Backups = backups.OrderByDescending(b => b.Created).ToList(), GuestCreated = created, UnreadableStorages = unreadable,
            DefaultStorage = defaultStorage, DefaultSource = source, ConfiguredStorage = defaults.Storage,
            DefaultMode = defaults.Mode ?? BackupMode.Snapshot, DefaultCompression = defaults.Compression ?? BackupCompression.Zstd
        };

        async Task<(string Storage, IReadOnlyList<BackupDto>? Backups)> ReadStorageAsync(BackupStorageDto storage)
        {
            try
            {
                // Shared read: the badge, the tab and the launcher of the page, and the other people, make a single one; a shared
                // storage (PBS, NFS) has the same content seen from each node: one read for the VMs of all nodes.
                return (storage.Storage, await backupLists.StorageAsync(context.Datacenter.Id, storage.Shared ? BackupListCache.AnyNode : context.Guest.Node, storage.Storage, vmId, async token =>
                {
                    var content = await reader.GetAsync<List<PveStorageContent>>(
                        $"nodes/{context.Guest.Node}/storage/{Uri.EscapeDataString(storage.Storage)}/content", query, timeout, token);
                    return (IReadOnlyList<StorageBackup>)content
                        .Select(c => new StorageBackup(c.VmId ?? GuestRemainsRules.VmIdOf(c.VolId), new BackupDto
                        {
                            VolId = c.VolId,
                            Storage = storage.Storage,
                            Created = DateTimeOffset.FromUnixTimeSeconds(c.CTime ?? 0),
                            Size = c.Size ?? 0,
                            Format = c.Format ?? "",
                            Notes = c.Notes,
                            Protected = c.Protected == 1,
                            Verification = VerificationState(c.Verification),
                            Encrypted = PbsEncryptionRules.EncryptedValue(c.Encrypted)
                        }))
                        .ToList();
                }, ct));
            }
            catch (ProxmoxApiException ex)
            {
                logger.LogInformation("Sauvegardes de {Storage} illisibles : {Message}", storage.Storage, ex.Message);
                return (storage.Storage, null);
            }
            catch (TimeoutException) when (!ct.IsCancellationRequested)
            {
                logger.LogInformation("Sauvegardes de {Storage} illisibles : lecture partagée plus longue que le délai d'un appel", storage.Storage);
                return (storage.Storage, null);
            }
        }
    }

    public async Task<OperationResult> BackupAsync(string datacenterId, int vmId, BackupRequest request, AppUser user, CancellationToken ct)
    {
        var hasStorage = !string.IsNullOrWhiteSpace(request.Storage);
        if (((hasStorage ? ProxmoxValidator.StorageId(request.Storage) : null) ?? ProxmoxValidator.Description(request.Notes)) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (storages, scheduled, _) = await ReadBackupTargetsAsync(context, clients.CreateReader(context.Datacenter), ct);
        // Nothing specified: storage of the scheduled task, otherwise datacenter default, if they are on this node, otherwise the only PBS, otherwise the first.
        var defaults = context.Datacenter.BackupDefaults;
        // Destination storage within their object groups: the default taken among theirs, a choice outside them refused (403 traced).
        var resources = services.GetRequiredService<IResourceScope>();
        var mine = ResourceScopeRules.Storages(storages, resources.Of(Capabilities.VmBackups), datacenterId, s => s.Storage);
        var storageId = hasStorage ? request.Storage.Trim() : BackupStorageChooser.Choose(mine, defaults.Storage, scheduled).Storage;
        var storage = storages.FirstOrDefault(s => s.Storage == storageId)
                      ?? throw ApiException.Validation(storageId is null
                          ? string.Format(CultureInfo.CurrentCulture, Messages.Pbs_BackupDefault_NoStorageOnNode, context.Guest.Node)
                          : string.Format(CultureInfo.CurrentCulture, Messages.Error_Backup_StorageUnavailable, storageId, context.Guest.Node));
        await resources.EnsureStorageAsync(Capabilities.VmBackups, datacenterId, storage.Storage, ct);
        var mode = request.Mode ?? defaults.Mode ?? BackupMode.Snapshot;
        var compression = request.Compression ?? defaults.Compression ?? BackupCompression.Zstd;

        var form = new Dictionary<string, string?>
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            ["storage"] = storage.Storage,
            ["mode"] = mode.ToString().ToLowerInvariant(),
            ["notes-template"] = TextRules.NullIfBlank(request.Notes),
            ["protected"] = request.Protected ? "1" : null
        };
        // Proxmox Backup Server compresses and deduplicates by itself: the option only makes sense on a file storage.
        if (storage.Type != "pbs")
            form["compress"] = compression == BackupCompression.None ? "0" : compression.ToString().ToLowerInvariant();

        return await ExecuteAsync(context, user, AuditActions.Backup,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_Backup, context.Guest.Name, storage.Storage),
            $"storage={storage.Storage}{(hasStorage ? "" : " (défaut)")}; mode={mode}; compress={compression}",
            client => client.PostAsync($"nodes/{context.Guest.Node}/vzdump", form, ct), ct: ct);
    }

    public async Task<OperationResult> RestoreAsync(string datacenterId, int vmId, RestoreRequest request, AppUser user, CancellationToken ct)
    {
        var storage = TextRules.NullIfBlank(request.Storage);
        if (storage is not null && ProxmoxValidator.StorageId(storage) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        EnsureConfirmed(context, request.ConfirmName);
        // Proxmox refuses to overwrite a running VM: without the agreement to stop it first, say it beforehand, clearly.
        if ((context.Guest.IsRunning || context.Guest.IsPaused) && !request.StopFirst)
            throw await RefusedAsync(context, user, AuditActions.Restore,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_Running, context.Guest.Name)));
        // Proxmox protection: restoring over it would be refused by Proxmox; said beforehand, audited.
        var raw = await clients.RawConfigAsync(context, ct);
        if (GuestConfigParser.Parse(context.Guest.Type, raw).Protected)
            throw await RefusedAsync(context, user, AuditActions.Restore,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_Protected, context.Guest.Name)));
        // Only a backup of this VM, as the Backups tab lists it.
        backupLists.Invalidate(context.Datacenter.Id);
        await EnsureBackupShownAsync(datacenterId, vmId, request.VolId, ct);
        var backup = (await GetBackupsAsync(datacenterId, vmId, ct)).Backups.FirstOrDefault(b => b.VolId == request.VolId)
                     ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_BackupNotFound, request.VolId,
                         context.Guest.Name));
        if (storage is not null && (await ReadDiskStoragesAsync(context, ct)).All(s => s.Storage != storage))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_StorageUnavailable, storage, context.Guest.Node));
        // Storage that another datacenter also declares (same NAS, same PBS, datastore and namespace): the number of the backup may be that
        // of a VM of the other one, nothing proves it belongs to this one; never overwritten (409 refusal audited, before any stop).
        if (await services.GetRequiredService<IPbsWriterService>().IsBackupStorageSharedAsync(context.Datacenter, backup.Storage, ct))
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_SharedStorage, backup.Storage, context.Guest.Name)));
        // PBS storage with a key, unencrypted backup: Proxmox would refuse; an overwrite never starts on a restore doomed to
        // fail (409 refusal audited, before any stop).
        if (await services.GetRequiredService<PbsKeylessRestore>().StorageConfigAsync(context.Datacenter, backup.Storage, ct) is { } storageConfig
            && storageConfig.GetValueOrDefault("type") == "pbs"
            && PbsRestoreRules.KeyRefuses(storageConfig.GetValueOrDefault("encryption-key"), backup.Encrypted))
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(Messages.PbsRestore_KeyRefused));

        var active = context.Guest.IsRunning || context.Guest.IsPaused;
        var qemu = context.Guest.Type == GuestType.Qemu;
        // Container without a chosen storage: Proxmox would take "local" (refused: "does not support container directories"). It is put back where
        // it is (storage of its current rootfs), otherwise on that of the backup; none usable: refusal before stopping anything.
        var target = storage;
        if (target is null && !qemu)
        {
            target = await ContainerStorageAsync(context, raw.GetValueOrDefault("rootfs"), backup.VolId, ct)
                     ?? throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(
                         string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_NoContainerStorage, context.Guest.Name)));
        }

        // "Original storages" (none chosen) write on those of the backup or of the rootfs: for someone limited to their object groups,
        // each one must be in them (403 refusal traced, before stopping anything); same rule for the API and the MCP tools, which go through here.
        var written = await RestoreStoragesAsync(context.Datacenter, context.Guest.Node, backup.VolId, target, qemu, ct);
        await EnsureRestoreStoragesAsync(context.Datacenter.Id, written, ct);

        // Rights that Proxmox will only require during the task, with the VM already stopped and partly overwritten (SDN.Use of the NICs, storages).
        if (await RestoreRefusalAsync(context, backup.VolId, storage, ct) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.Restore, refusal);

        // Start during the copy and bandwidth limit: refused before any stop of the VM; a VM already started has nothing to start afterwards.
        if (RestoreOptionsRules.Refusal(request.LiveRestore, request.BwlimitMbps, qemu, backup.VolId) is { } optionsError)
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.Validation(optionsError));
        var startAfter = request.StartAfter && !request.LiveRestore;
        var form = new Dictionary<string, string?>
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            [qemu ? "archive" : "ostemplate"] = backup.VolId,
            ["restore"] = qemu ? null : "1",
            ["force"] = "1",
            ["storage"] = target
        };
        RestoreOptionsRules.Apply(form, request.LiveRestore, request.BwlimitMbps);
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Task_Restore, context.Guest.Name, DisplayFormat.DateTime(backup.Created));
        string? stop = null;
        Task<OperationResult> Restore(CancellationToken token) => ExecuteAsync(context, user, AuditActions.Restore, title,
            $"archive={backup.VolId}; storage={storage ?? "origine"}; start={startAfter}{(RestoreOptionsRules.Detail(request.LiveRestore, request.BwlimitMbps) is { } optionsText ? $"; {optionsText}" : "")}{(stop is null ? "" : $"; arrêt={stop}")}",
            client => client.PostAsync($"nodes/{context.Guest.Node}/{(qemu ? "qemu" : "lxc")}", form, token), ct: token);
        async Task<string?> StartAfter(CancellationToken token) => (await PowerAsync(datacenterId, vmId, PowerAction.Start, user, token)).Upid;
        var origin = $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}";

        var confirmed = await IdentityOfAsync(context, vmId, raw, ct);

        // Restore queue: only one at a time per target storage and per node (Proxmox storage lock).
        var ticket = restoreLine.Enter(context.Datacenter.Id, context.Guest.Node, written);
        try
        {
            var rank = restoreLine.Rank(ticket);
            var turn = rank.IsTurn;
            if (turn)
            {
                // Everything is checked and nobody ahead: the running VM is only stopped now.
                if (active)
                    stop = await StopGuestAsync(context, user, Messages.Error_Restore_StopFailed, ct);
                if (!startAfter)
                {
                    var direct = await Restore(ct);
                    restoreLine.ReleaseWhenTaskEnds(ticket, direct.Upid);
                    return direct;
                }
            }

            // Restore then start: a job, the start run by wilco under the number of the restore (author, audit), rather than a
            // Proxmox "start=1" seen as "started in Proxmox", without author or number. The start only runs if the restore succeeded.
            // Someone ahead: waiting for one's turn is the first step, the VM is only stopped at its turn (not minutes before).
            var steps = new List<JobStep>();
            if (!turn)
                steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.RestoreQueue_WaitStep, ticket.Where),
                    (step, token) => restoreLine.WaitTurnAsync(ticket, step, token)) { Guard = true });
            steps.Add(new JobStep(title, async token =>
            {
                // At its turn (or rerun): is the VM with the number still the confirmed one? Another one took it: nothing is stopped or overwritten;
                // gone: the restore recreates it.
                var match = await EnsureSameGuestAsync(confirmed, token);
                if (!turn && active && match == GuestIdentityMatch.Same)
                    stop = await StopGuestAsync(context, user, Messages.Error_Restore_StopFailed, token);
                return (await Restore(token)).Upid;
            }) { Guard = true });
            if (startAfter)
                steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Restore_Step_Start, context.Guest.Name), StartAfter));
            var job = await jobs.StartAsync(ToolIds.GuestRestore, title, context.Datacenter, user, steps, 1, origin);
            restoreLine.ReleaseWhenJobEnds(ticket, job.Id);
            return new OperationResult
            {
                Job = job, OperationNumber = job.OperationNumber,
                Waiting = turn ? null : string.Format(CultureInfo.CurrentCulture, Messages.RestoreQueue_Queued, ticket.Where, rank.Rank, rank.Total)
            };
        }
        catch
        {
            restoreLine.Release(ticket);
            throw;
        }
    }

    /// <summary>
    ///     Storages the restore will write to (its lanes in the queue): the requested one or that of a container's rootfs, otherwise those of the
    ///     backup's disks (configuration re-read); none known: the whole node goes one after the other.
    /// </summary>
    private async Task<IReadOnlyList<string?>> RestoreStoragesAsync(Data.DatacenterRecord datacenter, string node, string volId, string? target, bool qemu,
        CancellationToken ct)
    {
        if (target is not null)
            return [target];
        return qemu && await BackupConfigTextAsync(datacenter, node, volId, ct) is { } text ? [.. RestoreAccessRules.ParseConfig(text).Storages] : [];
    }

    /// <summary>
    ///     Storages written by a restore over the VM: each one must be in the object groups of the limited person ("Backups"
    ///     permission); none known (unreadable configuration): only for whoever covers them all. Whole datacenter: nothing checked.
    /// </summary>
    private async Task EnsureRestoreStoragesAsync(string datacenterId, IReadOnlyList<string?> written, CancellationToken ct)
    {
        var resources = services.GetRequiredService<IResourceScope>();
        if (written.Count == 0)
            await resources.EnsureStorageAsync(Capabilities.VmBackups, datacenterId, null, ct);
        foreach (var storage in written)
            await resources.EnsureStorageAsync(Capabilities.VmBackups, datacenterId, storage, ct);
    }

    /// <summary>
    ///     Storage of a container restored without a choice (null: none usable, to be refused): its current rootfs first (<paramref name="currentRootfs" />,
    ///     null for a new machine), that of the backup only if the first is unreadable or does not accept containers.
    /// </summary>
    private async Task<string?> ContainerStorageAsync(GuestContext context, string? currentRootfs, string volId, CancellationToken ct)
    {
        var usable = (await ReadDiskStoragesAsync(context, ct)).Select(s => s.Storage).ToList();
        var current = currentRootfs is null ? null : RestoreAccessRules.RootFsStorage("rootfs: " + currentRootfs);
        var fromBackup = current is not null && usable.Contains(current) ? null : await BackupRootStorageAsync(context.Datacenter, context.Guest.Node, volId, ct);
        return RestoreAccessRules.ContainerStorage(current, fromBackup, usable);
    }

    /// <summary>Storage of the rootfs read in the backup (vzdump/extractconfig); null if unreadable (token without rights, unreadable PBS volume).</summary>
    private async Task<string?> BackupRootStorageAsync(Data.DatacenterRecord datacenter, string node, string volId, CancellationToken ct)
    {
        try
        {
            var text = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/vzdump/extractconfig",
                new Dictionary<string, string?> { ["volume"] = volId }, ct);
            return RestoreAccessRules.RootFsStorage(text.ValueKind == JsonValueKind.String ? text.GetString() : null);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Restauration de {Volume} : stockage d'origine illisible ({Message})", volId, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Refusal of a restore before stopping anything (null: allowed): backup configuration read by
    ///     vzdump/extractconfig, zones of the SDN VNets, effective rights of the token on each required path (access/permissions), compared
    ///     by <see cref="RestoreAccessRules" />.
    /// </summary>
    private async Task<ApiException?> RestoreRefusalAsync(GuestContext context, string volId, string? storage, CancellationToken ct)
    {
        var reader = clients.CreateReader(context.Datacenter);
        try
        {
            var text = await reader.GetAsync<JsonElement>($"nodes/{context.Guest.Node}/vzdump/extractconfig",
                new Dictionary<string, string?> { ["volume"] = volId }, ct);
            var config = RestoreAccessRules.ParseConfig(text.ValueKind == JsonValueKind.String ? text.GetString() : null);
            IReadOnlyDictionary<string, string?> zones = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (config.Nics.Count > 0)
            {
                try
                {
                    zones = NetworkParsers.Vnets(await reader.GetAsync<JsonElement>("cluster/sdn/vnets", ct: ct))
                        .GroupBy(v => v.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Zone, StringComparer.Ordinal);
                }
                catch (ProxmoxApiException ex)
                {
                    // SDN absent (package not installed, old PVE): the node's bridges are in the "localnetwork" zone.
                    logger.LogInformation("VNets SDN de {Datacenter} illisibles : {Message}", context.Datacenter.Name, ex.Message);
                }
            }

            var required = RestoreAccessRules.Required(config, zones, storage);
            var missing = await TokenPrivileges.MissingAsync(reader, required, ct);
            return missing.Count == 0
                ? null
                : ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_MissingRights, context.Guest.Name,
                    context.Datacenter.Name, RestoreAccessRules.Describe(missing)));
        }
        catch (ProxmoxApiException ex)
        {
            return ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_ConfigUnreadable, context.Guest.Name, ex.Message));
        }
    }

    /// <summary>
    ///     Stops a VM before overwriting it (restore) or moving its volumes (container): clean shutdown (delay of the stop setting),
    ///     then forced stop if it is still running (clean shutdown refused, paused VM, system that does not power off). Each stop is audited and
    ///     followed like that of a button. Returns "propre" or "forcé"; <paramref name="failedMessage" /> ({0}: the VM) if it is still running.
    /// </summary>
    private async Task<string> StopGuestAsync(GuestContext context, AppUser user, string failedMessage, CancellationToken ct)
    {
        var (datacenterId, vmId) = (context.Datacenter.Id, context.Guest.VmId);
        try
        {
            var shutdown = await PowerAsync(datacenterId, vmId, PowerAction.Shutdown, user, ct);
            // Task finished ≠ VM stopped: under HA, "hastop" only forwards the request; the re-read status tells it.
            if (shutdown.Upid is { } upid && (await tracker.WaitAsync(upid, ct)).State is TaskState.Ok or TaskState.Warning && await SeenStoppedAsync(context, ct))
                return "propre";
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
        {
            // Clean shutdown impossible in the current state (paused VM…): forced stop.
        }

        var status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        // Paused: it is still running (Proxmox lists it as "running", QMP state "paused"); forced stop as if running.
        if (status.Status is not ("running" or "paused"))
            return "propre";
        // Forced stop retried as for deletion ("Deletion: forced stop attempts" setting).
        var attempts = GuestDeleteRules.ForcedStopAttempts(settings.GetInteger(OperationsSettings.DeleteStopAttempts));
        for (var attempt = 1; ; attempt++)
        {
            var stop = await PowerAsync(datacenterId, vmId, PowerAction.Stop, user, ct);
            if ((stop.Upid is not { } stopUpid || (await tracker.WaitAsync(stopUpid, ct)).State is TaskState.Ok or TaskState.Warning)
                && await SeenStoppedAsync(context, ct))
                return "forcé";
            if (GuestDeleteRules.NextStop(attempt, attempts, false) != StopDecision.Retry)
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, failedMessage, context.DisplayName));
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(OperationsSettings.DeleteStopRetryPauseSeconds))), time, ct);
        }
    }

    /// <summary>VM seen stopped (status re-read), at most for the "Clean shutdown of a VM" delay; false: it is still running.</summary>
    private async Task<bool> SeenStoppedAsync(GuestContext context, CancellationToken ct)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds));
        while (true)
        {
            var status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
            if (status.Status is not ("running" or "paused"))
                return true;
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds))), time, ct);
        }
    }
}
