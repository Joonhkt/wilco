using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>Options of a container: swap, DNS, domain, IPv6 of net0, features, console; only what changes is written; audited.</summary>
    Task<OperationResult> UpdateContainerOptionsAsync(string datacenterId, int vmId, UpdateContainerOptionsRequest request, AppUser user, CancellationToken ct);

    /// <summary>New mount point of a container: a volume from a storage on the first free mpN, never a host folder; audited.</summary>
    Task<OperationResult> AddMountPointAsync(string datacenterId, int vmId, AddMountPointRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Privileged ↔ unprivileged conversion (no. 46): a job that backs up, restores under a new number with <c>unprivileged</c>
    ///     inverted, checks the new container, then swaps the names; the original stays, stopped. Each action is audited, success and failure.
    /// </summary>
    Task<OperationResult> ConvertContainerAsync(string datacenterId, int vmId, ConvertContainerRequest request, AppUser user, CancellationToken ct);
}

/// <summary>Container: options, mount points and conversion of its mode (no. 46).</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> UpdateContainerOptionsAsync(string datacenterId, int vmId, UpdateContainerOptionsRequest request, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Lxc)
            throw ApiException.Validation(Messages.Container_OnlyContainer);
        if (ContainerOptionsRules.Refusal(request) is { } error)
            throw ApiException.Validation(error);
        var raw = await clients.RawConfigAsync(context, ct);
        if (!string.IsNullOrEmpty(request.Ip6Mode) && !raw.ContainsKey("net0"))
            throw ApiException.Validation(Messages.Validation_CtNoNet0);
        if (ContainerOptionsRules.NfsRefusal(raw, request.Features) is { } nfsRefusal)
            throw ApiException.Validation(nfsRefusal);
        var changes = ContainerOptionsRules.Changes(raw, request);
        if (changes.Count == 0)
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        // Proxmox reserves to root every feature except nesting (and all of them on a privileged container): those go through the maintenance SSH key
        // ("ct-features"), never through the token; the rest of the save goes to the token, as before.
        if (!ContainerOptionsRules.NeedsRoot(raw, request.Features) || !changes.TryGetValue("features", out var line))
            return await WriteContainerConfigAsync(context, user, changes, ct);
        var rootOnly = ContainerOptionsRules.RootOnlyFeature(raw, request.Features)!;
        // Written as root by the key: like the other actions of the key on a node, "Node maintenance" is also needed (the token only needs VmConfig).
        if (!RootAllowed(context.Datacenter.Id))
            throw await RefusedAsync(context, user, AuditActions.ContainerOptions, ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture,
                Messages.Container_FeaturesFunctionNeeded, rootOnly, FunctionCatalog.Find(Capabilities.NodesMaintenance)?.Label ?? Capabilities.NodesMaintenance)));
        if (ContainerOptionsRules.UnknownFeatureOption(raw) is { } unknown)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Container_FeatureUnknown, unknown));
        if (!await KeyReadyAsync(context.Datacenter.Id, context.Guest.Node, ct))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Container_FeaturesKeyNeeded, rootOnly, context.Guest.Node));
        var argument = NodeSshRules.CtFeaturesArgument(context.Guest.VmId, line)
                       ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Container_FeatureUnknown, line ?? "features"));
        // Features first: if the key fails, nothing else is sent. The key passes the arming veto and audits the action on the container.
        var ssh = services.GetRequiredService<NodeSshService>();
        var run = await ssh.RunAsync(context.Datacenter, context.Guest.Node, NodeSshCommand.CtFeatures, user, static _ => Task.CompletedTask, ct, argument,
            auditDetails: $"features={line ?? "retirées"}", auditGuest: new NodeSshAuditGuest(context.Guest.VmId, context.Guest.Name, context.Guest.Type));
        inventory.Invalidate(context.Datacenter.Id);
        if (!run.Success)
            throw ApiException.InvalidState(run.Error ?? string.Format(CultureInfo.CurrentCulture, Messages.Container_FeaturesKeyNeeded, rootOnly, context.Guest.Node));
        await notifier.InventoryChangedAsync(context.Datacenter.Id);
        tracker.RefreshInventoryLater(context.Datacenter.Id);
        var others = changes.Where(c => c.Key != "features").ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        return others.Count == 0 ? new OperationResult() : await WriteContainerConfigAsync(context, user, others, ct);
    }

    private Task<OperationResult> WriteContainerConfigAsync(GuestContext context, AppUser user, IReadOnlyDictionary<string, string?> changes, CancellationToken ct) =>
        ExecuteAsync(context, user, AuditActions.ContainerOptions, string.Format(CultureInfo.CurrentCulture, Messages.Task_ContainerOptions, context.Guest.Name),
            ContainerOptionsRules.Detail(changes), client => client.PutAsync($"{context.Path}/config", ContainerOptionsRules.Form(changes), ct), ct: ct);

    /// <summary>The caller holds "Node maintenance" on this datacenter: the right for maintenance SSH key actions (outside a request: everything).</summary>
    internal bool RootAllowed(string datacenterId) =>
        services.GetRequiredService<IAccessContext>().Scope(Capabilities.NodesMaintenance).CoversDatacenter(datacenterId);

    /// <summary>
    ///     The maintenance SSH key can write on this node: key created, node reached (host key retained), script not too old to update
    ///     itself (the command replaces it before running, armed). Read from the database only, no SSH call (page and save).
    /// </summary>
    internal async Task<bool> KeyReadyAsync(string datacenterId, string node, CancellationToken ct)
    {
        if (services.GetService<NodeSshService>() is not { } ssh || !await ssh.IsReadyAsync(ct))
            return false;
        return (await ssh.JoinedAsync(datacenterId, ct)).TryGetValue(node, out var version) && NodeSshRules.ScriptState(version) != NodeSshScriptState.Reinstall;
    }

    public async Task<OperationResult> AddMountPointAsync(string datacenterId, int vmId, AddMountPointRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Lxc)
            throw ApiException.Validation(Messages.Container_OnlyContainer);
        var raw = await clients.RawConfigAsync(context, ct);
        var config = GuestConfigParser.Parse(GuestType.Lxc, raw);
        if (MountPointRules.Refusal(request, config.Disks.Select(d => d.MountPath)) is { } error)
            throw ApiException.Validation(error);
        var key = MountPointRules.NextKey(raw.Keys) ?? throw ApiException.Validation(Messages.Validation_MountFull);
        if ((await ReadDiskStoragesAsync(context, ct)).All(s => s.Storage != request.Storage.Trim()))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_StorageUnavailable, request.Storage.Trim(), context.Guest.Node));
        var value = MountPointRules.Value(request);
        return await ExecuteAsync(context, user, AuditActions.MountPointAdd,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_MountPointAdd, context.Guest.Name, request.Path.Trim()), $"{key} = {value}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [key] = value }, ct), ct: ct);
    }

    public async Task<OperationResult> ConvertContainerAsync(string datacenterId, int vmId, ConvertContainerRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        EnsureConfirmed(context, request.ConfirmName);
        var reader = clients.CreateReader(context.Datacenter);
        var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        if (ConversionRules.Refusal(context.Guest.Type, context.Guest.IsTemplate, config.Protected, context.Guest.HaState is not null, config.HasSnapshots,
                config.Disks, context.Guest.Name) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.ContainerConvert, ApiException.InvalidState(refusal));
        var active = context.Guest.IsRunning || context.Guest.IsPaused;
        if (active && !request.StopFirst)
            throw await RefusedAsync(context, user, AuditActions.ContainerConvert,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Refused_Running, context.Guest.Name)));

        // Backup storage: one of those the node accepts for "backup" and that Proxmox says are active.
        var backupStorage = request.BackupStorage?.Trim() ?? "";
        var (backupStorages, _, _) = await ReadBackupTargetsAsync(context, reader, ct);
        var savedOn = backupStorages.FirstOrDefault(s => s.Storage == backupStorage)
                      ?? throw await RefusedAsync(context, user, AuditActions.ContainerConvert, ApiException.Validation(string.Format(CultureInfo.CurrentCulture,
                          Messages.Error_Backup_StorageUnavailable, backupStorage, context.Guest.Node)));
        await EnsureRoomAsync(context, reader, savedOn, AuditActions.ContainerConvert, user, ct);

        // The new container is placed on the rootfs storage (all its volumes go there): it must accept containers and have room for
        // the copy, the original staying in place until its deletion.
        var rootStorage = config.Disks.First(d => d.Key == "rootfs").Storage ?? "";
        var target = (await ReadDiskStoragesAsync(context, ct)).FirstOrDefault(s => s.Storage == rootStorage);
        var needed = config.Disks.Where(d => d.Key == "rootfs" || d.MountPath is not null).Sum(d => d.SizeBytes ?? 0);
        if (target is null)
            throw await RefusedAsync(context, user, AuditActions.ContainerConvert, ApiException.Validation(string.Format(CultureInfo.CurrentCulture,
                Messages.Error_Disk_StorageUnavailable, rootStorage, context.Guest.Node)));
        if (target.Total - target.Used < needed)
            throw await RefusedAsync(context, user, AuditActions.ContainerConvert, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture,
                Messages.Convert_Refused_NoRoom, rootStorage, DisplayFormat.Bytes(needed), DisplayFormat.Bytes(target.Total - target.Used))));

        var confirmed = await CaptureIdentityAsync(datacenterId, vmId, ct);
        var newId = await VmIds.NextAsync(reader, ct);
        var wantedFlag = ConversionRules.TargetFlag(raw.GetValueOrDefault("unprivileged") == "1");
        var toUnprivileged = wantedFlag == "1";
        // Unique: the backup of an earlier try, under the same new number, is never the one restored.
        var marker = $"wilco-conversion-{newId.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..8]}";
        var name = context.Guest.Name;
        var oldName = ConversionRules.OldName(name);
        var title = string.Format(CultureInfo.CurrentCulture, toUnprivileged ? Messages.Convert_Task_ToUnprivileged : Messages.Convert_Task_ToPrivileged, name);
        string? volId = null;
        var (stopped, saved, copied, swapping) = (false, false, false, false);
        DateTimeOffset? savedAt = null;

        // What is left to the person once the original was stopped: its backup and the new container, when they exist.
        string WithRemains(string message)
        {
            if (saved)
                message += " " + string.Format(CultureInfo.CurrentCulture, Messages.Convert_Remains_Backup, backupStorage, marker);
            return copied ? message + " " + string.Format(CultureInfo.CurrentCulture, Messages.Convert_Remains_Copy, newId) : message;
        }

        // Each step that writes on the original first checks that the number still holds the confirmed container. Stopped by this job: the
        // time it took does not count, the history of the number is the proof.
        async Task EnsureOriginalAsync(CancellationToken token)
        {
            var off = stopped;
            try
            {
                if (await EnsureSameGuestAsync(confirmed, token, off) != GuestIdentityMatch.Gone)
                    return;
            }
            catch (GuestReplacedException ex)
            {
                // Another machine has the number: nothing recalls the container that was off.
                await StopSettledAsync(datacenterId, vmId);
                throw new GuestReplacedException(WithRemains(ex.Message));
            }

            if (off)
                await StopSettledAsync(datacenterId, vmId);
            throw await RefusedAsync(context, user, AuditActions.ContainerConvert, ApiException.NotFound(off
                ? WithRemains(string.Format(CultureInfo.CurrentCulture, Messages.Convert_OriginalGone, vmId, name))
                : string.Format(CultureInfo.CurrentCulture, Messages.Lock_GuestGone, vmId, name)));
        }

        var steps = new List<JobStep>();
        if (active)
        {
            steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Step_Stop, name), async (step, token) =>
            {
                await EnsureOriginalAsync(token);
                stopped = true;
                if (await StopGuestAsync(context, user, Messages.Error_Restore_StopFailed, step, token) is null)
                {
                    // Shut down by someone in the meantime: left off, as they chose.
                    stopped = false;
                    await StopSettledAsync(datacenterId, vmId);
                }

                return null;
            }) { Guard = true });
        }

        steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Step_Backup, name, backupStorage), async token =>
        {
            await EnsureOriginalAsync(token);
            // remove=0: this backup never applies the retention of the storage to the older ones.
            var upid = (await ExecuteAsync(context, user, AuditActions.ContainerConvert, title, $"1/4 sauvegarde de {name} sur {backupStorage} ({marker})",
                client => StartBackupAsync(client, context.Guest.Node, new Dictionary<string, string?>
                {
                    ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture), ["storage"] = backupStorage, ["mode"] = "stop", ["compress"] = "zstd",
                    ["notes-template"] = marker, ["remove"] = "0"
                }, token), ct: token)).Upid;
            savedAt = Upid.TryParse(upid, out var backup) ? backup.StartTime : null;
            return upid;
        }, _ =>
        {
            saved = true;
            return Task.CompletedTask;
        }) { Guard = true });
        steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Step_Restore, newId), async token =>
        {
            // The backup just made, found by its note and its storage; without it, nothing is restored.
            backupLists.Invalidate(context.Datacenter.Id);
            volId = (await GetAllBackupsAsync(datacenterId, vmId, token)).Backups.Where(b => b.VolId.StartsWith(backupStorage + ":", StringComparison.Ordinal)
                    && (b.Notes ?? "").Contains(marker, StringComparison.Ordinal)).OrderByDescending(b => b.Created).FirstOrDefault()?.VolId
                ?? throw ApiException.InvalidState(Messages.Convert_BackupNotFound);
            await VmIds.EnsureFreeAsync(reader, newId, token);
            var form = new Dictionary<string, string?>
            {
                ["vmid"] = newId.ToString(CultureInfo.InvariantCulture), ["ostemplate"] = volId, ["restore"] = "1", ["storage"] = rootStorage,
                ["unprivileged"] = wantedFlag, ["pool"] = string.IsNullOrEmpty(context.Guest.Pool) ? null : context.Guest.Pool
            };
            return (await ExecuteAsync(context, user, AuditActions.ContainerConvert, title,
                $"2/4 restauration de {volId} sous le n° {newId}, unprivileged={wantedFlag}, stockage {rootStorage}",
                client => client.PostAsync($"nodes/{context.Guest.Node}/lxc", form, token), ct: token)).Upid;
        }, _ =>
        {
            copied = true;
            return Task.CompletedTask;
        }) { Guard = true });
        steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Step_Check, newId), async token =>
        {
            var restored = PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{context.Guest.Node}/lxc/{newId.ToString(CultureInfo.InvariantCulture)}/config", ct: token));
            if (ConversionRules.Mismatch(raw, restored, wantedFlag) is { } mismatch)
            {
                // Nothing was touched on the original: the conversion stops there, the new container stays so it can be looked at.
                var failure = ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Convert_CheckFailed, newId, mismatch));
                await audit.LogAsync(user, AuditActions.ContainerConvert, AuditEntityTypes.FromGuest(context.Guest.Type),
                    vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                    {
                        EntityName = name, Datacenter = context.Datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Convert_CheckFailed), newId, mismatch)
                    });
                throw failure;
            }

            return null;
        }) { Guard = true });
        steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Step_Swap, name, oldName), async token =>
        {
            await EnsureOriginalAsync(token);
            // Started since its backup, even stopped again: what was written then is not in the new container.
            if (await StartedSinceAsync(context, savedAt, token))
                throw await RefusedAsync(context, user, AuditActions.ContainerConvert,
                    ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Convert_StartedSince, name, newId)));
            swapping = true;
            var swapped = (await ExecuteAsync(context, user, AuditActions.ContainerConvert, title,
                $"4/4 bascule : l'original n° {vmId} devient « {oldName} », arrêté et sans démarrage au boot ; le nouveau n° {newId} garde « {name} »",
                client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["hostname"] = oldName, ["onboot"] = "0" }, token),
                ct: token)).Upid;
            // The original stays off on purpose.
            await StopSettledAsync(datacenterId, vmId);
            return swapped;
        }));
        if (active)
        {
            // Not converted (failure, interruption): the original, which was running, does not stay off.
            string StillOff(string? reason) => WithRemains(string.Format(CultureInfo.CurrentCulture, Messages.Convert_StillOff, name, reason));
            // Start refused, failed or its end lost: "still off" only if its status, read again, says so.
            async Task<string?> StillOffAsync(string? reason, CancellationToken token) =>
                SaidIfOff(await StatusNowAsync(datacenterId, vmId, token), Messages.Convert_StillOff, name, reason) is { } said ? WithRemains(said) : null;
            steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Convert_Step_StartAgain, name), async (step, token) =>
            {
                if (!stopped)
                    return null;
                // Renamed by the swap: the conversion succeeded, it stays off. Unreadable once the swap was tried: never started blindly.
                if (swapping)
                {
                    string? hostname;
                    try
                    {
                        hostname = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: token)).GetValueOrDefault("hostname");
                    }
                    catch (ApiException ex)
                    {
                        throw ApiException.InvalidState(WithRemains(string.Format(CultureInfo.CurrentCulture, Messages.Convert_SwapUnknown, name, vmId, oldName, ex.Message)));
                    }

                    if (hostname == oldName)
                        return null;
                }

                try
                {
                    await EnsureOriginalAsync(token);
                }
                catch (GuestIdentityUnprovenException ex)
                {
                    // Only the proof is missing and nothing was written on it: back to running, as after a refused restore.
                    logger.LogWarning("Conversion de {Guest} : identité non prouvée, redémarrage quand même : {Message}", name, ex.Message);
                }

                bool off;
                try
                {
                    off = await OffNowAsync(datacenterId, vmId, name, token);
                }
                catch (ApiException ex)
                {
                    throw ApiException.InvalidState(WithRemains(ex.Message));
                }

                if (!off)
                    return null;
                try
                {
                    var upid = await StartStoppedAsync(datacenterId, vmId, user, token);
                    await step.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Convert_StartedAgain, name));
                    return upid;
                }
                catch (ApiException ex)
                {
                    throw ApiException.InvalidState(await StillOffAsync(ex.Message, token) ?? ex.Message);
                }
                // Interrupted job: the wait for a task that still holds the container is not made.
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw ApiException.InvalidState(StillOff(Messages.Container_StillBusy));
                }
            }, _ =>
            {
                // Running again: a rerun starts from the first check.
                stopped = false;
                return Task.CompletedTask;
            }) { Closing = true, Always = true, Explain = StillOffAsync });
        }

        var origin = $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}";
        var job = await jobs.StartAsync(ToolIds.ContainerConvert, title, context.Datacenter, user, steps, 1, origin);
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }

    /// <summary>
    ///     The container runs, or was started since this date according to the tasks of its node (one that failed did not run it); date unknown
    ///     or list cut: yes, nothing proves the contrary.
    /// </summary>
    private async Task<bool> StartedSinceAsync(GuestContext context, DateTimeOffset? since, CancellationToken ct)
    {
        const int Page = 500;
        if (since is not { } at || !(await inventory.FindFreshGuestAsync(context.Datacenter.Id, context.Guest.VmId, ct)).Guest.IsStopped)
            return true;
        var from = at.ToUnixTimeSeconds();
        var tasks = await clients.CreateReader(context.Datacenter).GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(context.Guest.Node)}/tasks",
            new Dictionary<string, string?>
            {
                ["vmid"] = context.Guest.VmId.ToString(CultureInfo.InvariantCulture), ["since"] = from.ToString(CultureInfo.InvariantCulture), ["source"] = "all",
                ["limit"] = Page.ToString(CultureInfo.InvariantCulture)
            }, ct);
        return tasks.Count >= Page || tasks.Any(t => t.Type == "vzstart" && t.StartTime >= from
                                                     && (t.Status is null or "RUNNING" or "OK" || t.Status.StartsWith("WARNINGS", StringComparison.Ordinal)));
    }
}
