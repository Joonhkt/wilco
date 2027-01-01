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

    public Task<GuestBackupsDto> GetAllBackupsAsync(string datacenterId, int vmId, CancellationToken ct) => ListBackupsAsync(datacenterId, vmId, false, ct);

    public async Task EnsureBackupShownAsync(string datacenterId, int vmId, string? volId, CancellationToken ct)
    {
        var read = services.GetRequiredService<IResourceScope>().Of(Capabilities.Infrastructure);
        if (!ResourceScopeRules.Restricted(read, datacenterId))
            return;
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if ((await ListBackupsAsync(datacenterId, vmId, false, ct)).Backups.FirstOrDefault(b => b.VolId == volId) is not { } backup
            || ResourceScopeRules.ShowsBackup(backup, read, datacenterId) && (await NotAloneAsync(context.Datacenter, [backup], ct)).Count == 0)
            return;
        // Backup of a previous VM with the same number, or that may be of another datacenter: not found for this one, like a VM outside their
        // scope; traced.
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

    /// <summary>Storages of these backups that another datacenter also writes to, or may write to.</summary>
    private async Task<HashSet<string>> NotAloneAsync(Data.DatacenterRecord datacenter, IEnumerable<BackupDto> backups, CancellationToken ct)
    {
        var writers = services.GetRequiredService<IPbsWriterService>();
        var shared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var storage in backups.Select(b => b.Storage).Distinct(StringComparer.Ordinal))
        {
            if (!(await writers.BackupStorageSharingAsync(datacenter, storage, ct, recent: true)).Alone)
                shared.Add(storage);
        }

        return shared;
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

        // Storages read at the same time (the slowest sets the duration); an unreadable storage does not block the others.
        var reads = await Task.WhenAll(storages.Select(async s => (s.Storage, Backups: await ReadBackupContentAsync(context, reader, s, ct))));
        storages = [.. storages.Zip(reads, (s, r) => s with { Full = FullAt(s, r.Backups) })];
        var unreadable = reads.Where(r => r.Backups is null).Select(r => r.Storage).ToList();
        // Backups of a previous VM with the same number: kept in the list, marked, never counted in the badge.
        var created = await createdTask;
        var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
        var resources = services.GetRequiredService<IResourceScope>();
        var read = resources.Of(Capabilities.Infrastructure);
        var backups = reads.SelectMany(r => r.Backups ?? []).Select(b => b with { OfEarlierGuest = GuestCreationRules.Ownership(b.Created, created, margin) == BackupOwnership.Earlier })
            .Where(b => !shownOnly || ResourceScopeRules.ShowsBackup(b, read, datacenterId)).ToList();
        // Storage of several datacenters: the number alone does not say whose backup it is, a limited person sees none of them.
        if (shownOnly && ResourceScopeRules.Restricted(read, datacenterId))
        {
            var hidden = await NotAloneAsync(context.Datacenter, backups, ct);
            backups.RemoveAll(b => hidden.Contains(b.Storage));
        }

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
    }

    /// <summary>Backups of the VM on this storage; null: unreadable, the others are not blocked.</summary>
    private async Task<IReadOnlyList<BackupDto>?> ReadBackupContentAsync(GuestContext context, ProxmoxClient reader, BackupStorageDto storage, CancellationToken ct)
    {
        var vmId = context.Guest.VmId;
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.BackupListingSeconds)));
        // All the backup content of the storage, kept for the pages of the other VMs; filtered by VM in the cache.
        var query = new Dictionary<string, string?> { ["content"] = "backup" };
        try
        {
            // Shared read: the badge, the tab and the launcher of the page, and the other people, make a single one; a shared
            // storage (PBS, NFS) has the same content seen from each node: one read for the VMs of all nodes.
            return await backupLists.StorageAsync(context.Datacenter.Id, storage.Shared ? BackupListCache.AnyNode : context.Guest.Node, storage.Storage, vmId, async token =>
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
            }, ct);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Sauvegardes de {Storage} illisibles : {Message}", storage.Storage, ex.Message);
            return null;
        }
        catch (TimeoutException) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation("Sauvegardes de {Storage} illisibles : lecture partagée plus longue que le délai d'un appel", storage.Storage);
            return null;
        }
    }

    /// <summary>The maximum of this storage if these backups reach it: Proxmox counts all those of the number, protected ones aside.</summary>
    private static int? FullAt(BackupStorageDto storage, IReadOnlyList<BackupDto>? backups) =>
        storage.Limit is { } limit && backups?.Count(b => !b.Protected) >= limit ? limit : null;

    public async Task EnsureBackupRoomAsync(string datacenterId, int vmId, string storage, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        // A storage that is not found is left to the backup, which says it.
        if ((await ReadBackupTargetsAsync(context, reader, ct)).Storages.FirstOrDefault(s => s.Storage == storage) is { } known)
            await EnsureRoomAsync(context, reader, known, AuditActions.Backup, user, ct);
    }

    private async Task EnsureRoomAsync(GuestContext context, ProxmoxClient reader, BackupStorageDto storage, string action, AppUser user, CancellationToken ct)
    {
        if (FullAt(storage, await ReadBackupContentAsync(context, reader, storage, ct)) is null)
            return;
        // What the lists keep may be old: read again before a refusal.
        backupLists.Invalidate(context.Datacenter.Id);
        if (FullAt(storage, await ReadBackupContentAsync(context, reader, storage, ct)) is { } limit)
            throw await RefusedAsync(context, user, action, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Backup_StorageFull,
                storage.Storage, context.Guest.Name, limit)));
    }

    /// <summary>Proxmox prunes by number: refused unless every backup that could go is proven to be of this VM, on a storage of this datacenter alone.</summary>
    private async Task EnsurePrunesOwnAsync(GuestContext context, ProxmoxClient reader, BackupStorageDto storage, AppUser user, CancellationToken ct)
    {
        var sharing = await services.GetRequiredService<IPbsWriterService>().BackupStorageSharingAsync(context.Datacenter, storage.Storage, ct);
        backupLists.Invalidate(context.Datacenter.Id);
        var backups = await ReadBackupContentAsync(context, reader, storage, ct);
        var created = await GuestCreationReader.ReadAsync(reader, context, auditLog, settings, ct);
        var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
        if (sharing.Alone && backups?.All(b => b.Protected || GuestCreationRules.Ownership(b.Created, created, margin) == BackupOwnership.Own) == true)
            return;
        throw await RefusedAsync(context, user, AuditActions.Backup, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture,
            Messages.Error_Backup_PruneUnproven, storage.Storage, context.Guest.Name) + Unread(sharing)));
    }

    public async Task<OperationResult> BackupAsync(string datacenterId, int vmId, BackupRequest request, AppUser user, CancellationToken ct)
    {
        var hasStorage = !string.IsNullOrWhiteSpace(request.Storage);
        if (((hasStorage ? ProxmoxValidator.StorageId(request.Storage) : null) ?? ProxmoxValidator.Description(request.Notes)) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var (storages, scheduled, _) = await ReadBackupTargetsAsync(context, reader, ct);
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
        if (request.Prune)
            await EnsurePrunesOwnAsync(context, reader, storage, user, ct);
        else
            await EnsureRoomAsync(context, reader, storage, AuditActions.Backup, user, ct);
        var mode = request.Mode ?? defaults.Mode ?? BackupMode.Snapshot;
        var compression = request.Compression ?? defaults.Compression ?? BackupCompression.Zstd;

        var form = new Dictionary<string, string?>
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            ["storage"] = storage.Storage,
            ["mode"] = mode.ToString().ToLowerInvariant(),
            ["notes-template"] = TextRules.NullIfBlank(request.Notes),
            ["protected"] = request.Protected ? "1" : null,
            // The retention of the storage removes older backups only if it is asked for ("Back up and prune"): it goes by number, and is armed.
            ["remove"] = request.Prune ? "1" : "0"
        };
        // Proxmox Backup Server compresses and deduplicates by itself: the option only makes sense on a file storage.
        if (storage.Type != "pbs")
            form["compress"] = compression == BackupCompression.None ? "0" : compression.ToString().ToLowerInvariant();

        // Read now: the list may still show running a VM that wilco has just stopped for a relocation.
        var stopsIt = mode == BackupMode.Stop && context.Guest.IsRunning && await StatusNowAsync(datacenterId, vmId, ct) == GuestStatuses.Running;
        var result = await ExecuteAsync(context, user, AuditActions.Backup,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_Backup, context.Guest.Name, storage.Storage),
            $"storage={storage.Storage}{(hasStorage ? "" : " (défaut)")}; mode={mode}; compress={compression}{(request.Prune ? "; remove=1" : "")}",
            client => StartBackupAsync(client, context.Guest.Node, form, ct), ct: ct);
        // Proxmox shuts it down and starts it again by itself: stopped or failed in between, nobody else would say that it is off.
        if (stopsIt && result.Upid is { } upid)
            _ = NoteOffAfterAsync(datacenterId, vmId, upid, startsAtItsEnd: false);
        return result;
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
        // Same refusal when a datacenter that may write there cannot be read: nothing is overwritten on a doubt.
        if (await services.GetRequiredService<IPbsWriterService>().BackupStorageSharingAsync(context.Datacenter, backup.Storage, ct) is { Alone: false } sharing)
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture,
                sharing.Shared ? Messages.Error_Restore_SharedStorage : Messages.Error_Restore_SharingUnknown, backup.Storage, context.Guest.Name) + Unread(sharing)));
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
        await EnsureNoVolumeLostAsync(context, raw, backup.VolId, user, ct);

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
        var origin = $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}";

        var confirmed = await IdentityOfAsync(context, vmId, raw, ct);
        // A restore of this job was accepted: what the VM has become since is its doing, and "not changed" can no longer be said.
        var overwriting = false;
        string? sent = null;

        // Its follow-up was lost: Proxmox may still be writing the VM, nothing says that the restore failed.
        async Task<bool> EndUnknownAsync(CancellationToken token)
        {
            try
            {
                return sent is not null && (await tracker.WaitAsync(sent, token)).Lost;
            }
            catch (ApiException)
            {
                return true;
            }
        }

        // The restore of an earlier try, whose end was lost, is not another machine: the history of the number, without it, says if there is one.
        async Task<GuestIdentityMatch> SameGuestAsync(CancellationToken token)
        {
            try
            {
                return await EnsureSameGuestAsync(confirmed, token, stopped: stop is not null || overwriting);
            }
            catch (GuestReplacedException) when (overwriting)
            {
                if ((await ReplacedInHistoryAsync(context.Datacenter, confirmed, token)).Replaced != false)
                    throw;
                return GuestIdentityMatch.Same;
            }
        }

        // Restore queue: only one at a time per target storage and per node (Proxmox storage lock).
        var ticket = restoreLine.Enter(context.Datacenter.Id, context.Guest.Node, written);
        try
        {
            var rank = restoreLine.Rank(ticket);
            var turn = rank.IsTurn;
            // Always a job: the stop of the VM belongs to it, a restart of wilco in between leaves a trace. The start afterwards is run by
            // wilco under the number of the restore (author, audit), rather than a Proxmox "start=1" seen as "started in Proxmox", without
            // author or number; it only runs if the restore succeeded.
            // Someone ahead: waiting for one's turn is the first step, the VM is only stopped at its turn (not minutes before).
            var steps = new List<JobStep>();
            if (!turn)
                steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.RestoreQueue_WaitStep, ticket.Where),
                    (step, token) => restoreLine.WaitTurnAsync(ticket, step, token)) { Guard = true });
            steps.Add(new JobStep(title, async (step, token) =>
            {
                // At its turn (or rerun): is the VM with the number still the confirmed one? Another one took it: nothing is stopped or overwritten;
                // gone: the restore recreates it.
                var match = await SameGuestAsync(token);
                if (match == GuestIdentityMatch.Same)
                    await EnsureStillRestorableAsync(context, backup.VolId, user, token);
                if (active && match == GuestIdentityMatch.Same)
                {
                    try
                    {
                        // Already off: by an earlier try of this job (stop kept), or shut down by someone, then never started again against their choice.
                        stop = await StopGuestAsync(context, user, Messages.Error_Restore_StopFailed, step, token) ?? stop;
                        if (stop is null)
                            await StopSettledAsync(datacenterId, vmId);
                    }
                    catch (ApiException ex)
                    {
                        // The stop may have worked and only its check failed: the status, read again, says it. Off: the restore goes on.
                        switch (await StatusNowAsync(datacenterId, vmId, token))
                        {
                            case GuestStatuses.Stopped:
                                stop = "relu";
                                break;
                            case null:
                                stop = "non relu";
                                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.GuestStop_StateUnread, context.Guest.Name, ex.Message));
                            default:
                                throw;
                        }
                    }
                }

                try
                {
                    // The stop can take minutes: checked again right before the overwrite, by the history of the number.
                    if (stop is not null)
                        await SameGuestAsync(token);
                    var restore = (await Restore(token)).Upid;
                    overwriting = true;
                    sent = restore;
                    if (restore is not null && confirmed.Tasks is { } known)
                        confirmed = confirmed with { Tasks = [.. known, restore] };
                    return restore;
                }
                // Another machine has the number: it is not started either, and nothing recalls the VM that was off.
                catch (GuestReplacedException)
                {
                    await StopSettledAsync(datacenterId, vmId);
                    throw;
                }
                // Refused before anything was overwritten, by a lock too (an unknown outcome is not a refusal): the VM goes back to running.
                catch (ApiException ex) when (stop is not null && !overwriting && ex is not UnknownOutcomeException && ex.Code != ApiErrorCodes.ProxmoxUnreachable)
                {
                    var (said, started) = await StartAgainAsync(context, ex.Message, user, token);
                    // Running again: a rerun starts from the first check.
                    if (started)
                        stop = null;
                    throw ApiException.InvalidState(said);
                }
            },
            // Restored and left off on purpose. Failed, the VM is off because of wilco: its note stays.
            _ => startAfter ? Task.CompletedTask : StopSettledAsync(datacenterId, vmId))
            {
                Guard = true,
                Explain = async (message, token) =>
                {
                    if (await EndUnknownAsync(token) || !await ErasedByRestoreAsync(context, raw, token))
                        return stop is null ? null : SaidIfOff(await StatusNowAsync(datacenterId, vmId, token), Messages.Error_Restore_UnconfirmedOff, context.Guest.Name, message);
                    // Without its disks, there is nothing to start: only a new restore helps.
                    await StopSettledAsync(datacenterId, vmId);
                    return string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_Erased, context.Guest.Name, DisplayFormat.DateTime(backup.Created), message);
                }
            });
            if (startAfter)
                steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Restore_Step_Start, context.Guest.Name),
                    token => StartStoppedAsync(datacenterId, vmId, user, token)) { FollowsRetry = true });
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
    ///     A failed restore left the VM without its disks: Proxmox erases the old VM before it writes the new one. Unreadable: not said.
    /// </summary>
    private async Task<bool> ErasedByRestoreAsync(GuestContext context, IReadOnlyDictionary<string, string> before, CancellationToken ct)
    {
        try
        {
            return Attached(await clients.RawConfigAsync(context, ct)) < Attached(before);
        }
        catch (ApiException ex)
        {
            return ex.Code == ApiErrorCodes.NotFound;
        }

        int Attached(IReadOnlyDictionary<string, string> raw) =>
            GuestConfigParser.Parse(context.Guest.Type, raw).Disks.Count(d => d is { IsCdrom: false, IsCloudInit: false, IsUnused: false });
    }

    /// <summary>Names of the datacenters in doubt, only for whoever reads them all: a limited person does not learn that they exist.</summary>
    private string Unread(StorageSharing sharing) =>
        sharing.Unread.Count > 0 && services.GetRequiredService<IResourceScope>().Of(Capabilities.Infrastructure).IsEverything
            ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Backup_SharingDatacenters, ObjectList.Block(sharing.Unread))
            : "";

    /// <summary>Container: refused, still running, when one of its volumes is not in the backup (<see cref="ContainerRestoreRules" />).</summary>
    private async Task EnsureNoVolumeLostAsync(GuestContext context, IReadOnlyDictionary<string, string> raw, string volId, AppUser user, CancellationToken ct)
    {
        if (context.Guest.Type != GuestType.Lxc)
            return;
        var lost = ContainerRestoreRules.Lost(raw, await BackupConfigTextAsync(context.Datacenter, context.Guest.Node, volId, ct));
        if (lost.Count > 0)
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_VolumesLost, context.Guest.Name, ObjectList.Block(lost))));
    }

    /// <summary>
    ///     vzdump of one VM on its node. Proxmox answers "OK" without a task when the VM is no longer on that node: nothing was saved, never a success.
    /// </summary>
    private static async Task<string?> StartBackupAsync(ProxmoxClient client, string node, Dictionary<string, string?> form, CancellationToken ct)
    {
        var upid = await client.PostAsync($"nodes/{node}/vzdump", form, ct);
        return Upid.TryParse(upid, out _) ? upid : throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Backup_NotStarted, node));
    }

    /// <summary>
    ///     At its turn, sometimes hours after the request: node, protection and backup read again before the stop; what Proxmox would refuse once
    ///     the VM is stopped is refused here, the VM still running.
    /// </summary>
    private async Task EnsureStillRestorableAsync(GuestContext asked, string volId, AppUser user, CancellationToken ct)
    {
        var now = await inventory.FindFreshGuestAsync(asked.Datacenter.Id, asked.Guest.VmId, ct);
        if (now.Guest.Node != asked.Guest.Node)
            throw await RefusedAsync(now, user, AuditActions.Restore, ApiException.InvalidState(
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_NodeChanged, now.Guest.Name, asked.Guest.Node, now.Guest.Node)));
        var raw = await clients.RawConfigAsync(now, ct);
        if (GuestConfigParser.Parse(now.Guest.Type, raw).Protected)
            throw await RefusedAsync(now, user, AuditActions.Restore,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_Protected, now.Guest.Name)));
        await EnsureNoVolumeLostAsync(now, raw, volId, user, ct);
        backupLists.Invalidate(now.Datacenter.Id);
        if ((await ListBackupsAsync(now.Datacenter.Id, now.Guest.VmId, false, ct)).Backups.All(b => b.VolId != volId))
            throw await RefusedAsync(now, user, AuditActions.Restore,
                ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_BackupNotFound, volId, now.Guest.Name)));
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
    ///     Starts a VM that wilco stopped; its note goes away once Proxmox has started it. Answer lost: the start may be under way, the VM seen
    ///     running (null returned) is started; otherwise the error goes out.
    /// </summary>
    private async Task<string?> StartStoppedAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        string? upid;
        try
        {
            upid = (await PowerAsync(datacenterId, vmId, PowerAction.Start, user, ct)).Upid;
        }
        catch (ApiException ex) when (ex is UnknownOutcomeException or ProxmoxApiException { Tls: false, ProxmoxStatus: null or >= 596 })
        {
            if (!await SeenRunningAsync(datacenterId, vmId, ct))
                throw;
            upid = null;
        }

        if (upid is null || (await tracker.WaitAsync(upid, ct)).State is TaskState.Ok or TaskState.Warning)
            await StopSettledAsync(datacenterId, vmId);
        return upid;
    }

    /// <summary>Restore refused once the VM was stopped: started again; returns what to say (reason, VM started again or not).</summary>
    private async Task<(string Said, bool Started)> StartAgainAsync(GuestContext context, string reason, AppUser user, CancellationToken ct)
    {
        var name = context.Guest.Name;
        try
        {
            var upid = await StartStoppedAsync(context.Datacenter.Id, context.Guest.VmId, user, ct);
            if (upid is null || (await tracker.WaitAsync(upid, ct)).State is TaskState.Ok or TaskState.Warning)
                return (string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_RefusedStarted, name, reason), true);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Restauration de {Guest} refusée, redémarrage impossible : {Message}", name, ex.Message);
        }

        // Refused, failed or its end lost: only the status, read again, says whether it runs.
        var status = await StatusNowAsync(context.Datacenter.Id, context.Guest.VmId, ct);
        if (status == GuestStatuses.Running)
        {
            await StopSettledAsync(context.Datacenter.Id, context.Guest.VmId);
            return (string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_RefusedStarted, name, reason), true);
        }

        return (SaidIfOff(status, Messages.Error_Restore_RefusedOff, name, reason) ?? reason, false);
    }

    /// <summary>VM seen running (status read again), at most for the "Clean shutdown of a VM" delay; false: off, or unreadable until the end.</summary>
    private async Task<bool> SeenRunningAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds));
        while (await StatusNowAsync(datacenterId, vmId, ct) != GuestStatuses.Running)
        {
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds))), time, ct);
        }

        return true;
    }

    /// <summary>
    ///     Status of a VM read now on its own node (the list of the cluster comes a few seconds late); null: it cannot be read. One that no longer
    ///     exists is not a VM left off: <see cref="GuestStatuses.Unknown" />.
    /// </summary>
    private async Task<string?> StatusNowAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
            return (await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct)).Status;
        }
        catch (ApiException ex)
        {
            logger.LogWarning("VM {VmId} arrêtée pendant une opération : état illisible ({Message})", vmId, ex.Message);
            return ex.Code == ApiErrorCodes.NotFound ? GuestStatuses.Unknown : null;
        }
    }

    /// <summary>Is the VM off now (<see cref="StatusNowAsync" />)? Unreadable: refused, nothing is started blindly nor said running.</summary>
    private async Task<bool> OffNowAsync(string datacenterId, int vmId, string name, CancellationToken ct) =>
        await StatusNowAsync(datacenterId, vmId, ct) is { } status
            ? status == GuestStatuses.Stopped
            : throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.GuestStop_StateUnread, name, "").TrimStart());

    /// <summary>
    ///     What to say of a VM that wilco stopped, from its status read just now: <paramref name="off" /> ({0}: the VM, {1}: the reason) if it is off,
    ///     that it cannot be read (null status), or nothing (null): it runs, or no longer exists.
    /// </summary>
    private static string? SaidIfOff(string? status, string off, string name, string? reason) => status switch
    {
        GuestStatuses.Stopped => string.Format(CultureInfo.CurrentCulture, off, name, reason),
        null => string.Format(CultureInfo.CurrentCulture, Messages.GuestStop_StateUnread, name, reason),
        _ => null
    };

    /// <summary>VM started again or left off on purpose: its note goes away; a database error does not undo what is done.</summary>
    private async Task StopSettledAsync(string datacenterId, int vmId)
    {
        if (stops is null)
            return;
        try
        {
            await stops.CloseAsync(datacenterId, vmId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "VM {VmId} arrêtée pendant une opération : note non effacée", vmId);
        }
    }

    /// <summary>
    ///     Stops a VM before overwriting it (restore) or moving its volumes (container): clean shutdown (delay of the stop setting),
    ///     then forced stop if it is still running (clean shutdown refused, paused VM, system that does not power off). Each stop is audited and
    ///     followed like that of a button. A forced stop is said on the step. Returns "propre" or "forcé", null if it was
    ///     already off (no stop accepted: it is not wilco that stopped it); <paramref name="failedMessage" /> ({0}: the VM) if it is still running.
    /// </summary>
    private async Task<string?> StopGuestAsync(GuestContext context, AppUser user, string failedMessage, JobStepContext step, CancellationToken ct)
    {
        var (datacenterId, vmId) = (context.Datacenter.Id, context.Guest.VmId);
        // Noted before the stop: if wilco restarts in the middle, it still knows this VM is off because of it.
        if (stops is not null)
            await stops.AddAsync(new Data.GuestStopRecord(datacenterId, vmId, context.Guest.Name, context.Guest.Node, ArmingService.CurrentJobId, time.GetUtcNow()), ct);
        var refused = false;
        try
        {
            var shutdown = await PowerAsync(datacenterId, vmId, PowerAction.Shutdown, user, ct);
            // Task finished ≠ VM stopped: under HA, "hastop" only forwards the request; the re-read status tells it.
            if (shutdown.Upid is { } upid && TaskExitRules.ShutdownMayFollow(await tracker.WaitAsync(upid, ct)) && await SeenStoppedAsync(context, ct))
                return "propre";
        }
        catch (UnknownOutcomeException)
        {
            // Answer lost: the clean shutdown may be under way, it keeps its whole delay before the stop is forced.
            if (await SeenStoppedAsync(context, ct))
                return "propre";
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
        {
            // Clean shutdown impossible in the current state (already off, or paused VM…: forced stop).
            refused = true;
        }

        var status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        // Paused: it is still running (Proxmox lists it as "running", QMP state "paused"); forced stop as if running.
        if (status.Status is not ("running" or "paused"))
            return refused ? null : "propre";
        await step.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_Forced, context.Guest.Name));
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
