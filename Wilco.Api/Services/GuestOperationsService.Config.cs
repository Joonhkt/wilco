using Entities.Settings;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Configuration of a VM: autostart, resources, agent, disks, CD drive.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> SetOnbootAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return await ExecuteAsync(context, user, AuditActions.SetOnboot, "", $"onboot={(enabled ? 1 : 0)}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["onboot"] = enabled ? "1" : "0" }, ct), ct: ct);
    }

    public async Task<OperationResult> SetProtectionAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return await ExecuteAsync(context, user, AuditActions.GuestProtection,
            string.Format(CultureInfo.CurrentCulture, enabled ? Messages.Task_ProtectionOn : Messages.Task_ProtectionOff, context.Guest.Name),
            $"protection={(enabled ? 1 : 0)}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["protection"] = enabled ? "1" : "0" }, ct), ct: ct);
    }

    public async Task<OperationResult> UpdateConfigAsync(string datacenterId, int vmId, GuestConfigUpdateRequest request, AppUser user,
        CancellationToken ct)
    {
        if (ProxmoxValidator.GuestConfig(request) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (request.CpuType is { } wanted && context.Guest.Type == GuestType.Qemu)
        {
            var type = NewVmRules.CpuTypeFor(wanted, await cpus.GetAsync(context.Datacenter, ct), out var refusal);
            if (refusal is not null)
                throw ApiException.Validation(refusal);
            request = request with { CpuType = type };
        }

        var raw = await clients.RawConfigAsync(context, ct);
        await EnsureShownConfigAsync(context, raw, request.ShownConfig, user, AuditActions.UpdateConfig);
        var plan = PlanConfigChanges(context.Guest.Type, raw, request);
        // Growth counted from an unsaid size: the same request sent again would grow the disk a second time.
        if (plan.Resizes.FirstOrDefault(r => r.FromBytes is not null && request.DiskResizes.Any(a => a.Disk == r.Disk && a.FromBytes is null)) is { } unsaid)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_DiskFromMissing, unsaid.Disk, unsaid.FromBytes));
        if (plan.Form.Count == 0 && plan.Resizes.Count == 0)
            throw ApiException.Validation(Messages.Validation_NothingToChange);

        OperationResult? result = null;
        if (plan.Form.Count > 0)
        {
            result = await WriteFromReadingAsync(context, user, AuditActions.UpdateConfig, "", string.Join("; ", plan.Changes), raw, plan.Form, ct);
        }

        foreach (var resize in plan.Resizes)
        {
            var size = "+" + resize.AddGb.ToString(CultureInfo.InvariantCulture) + "G";
            // Final size when the current one is known: sent twice, it grows the disk once.
            var asked = GuestConfigEdit.GrownSize(resize.FromBytes, resize.AddGb) ?? size;
            result = await ExecuteAsync(context, user, AuditActions.ResizeDisk,
                string.Format(CultureInfo.CurrentCulture, Messages.Task_ResizeDisk, context.Guest.Name, resize.Disk, size), $"{resize.Disk} {size}",
                client => client.PutAsync($"{context.Path}/resize", new Dictionary<string, string?> { ["disk"] = resize.Disk, ["size"] = asked }, ct), ct: ct);
        }

        return result!;
    }

    public async Task<IReadOnlyList<IsoFileDto>> GetIsoChoicesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            return [];
        var rawTask = clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct);
        var visible = await isos.ForNodeAsync(context.Datacenter, context.Guest.Node, ct);
        var raw = PveJson.TextMap(await rawTask);
        return IsoRules.Choices(visible, raw.GetValueOrDefault("ostype")?.StartsWith("win", StringComparison.Ordinal) == true);
    }

    public async Task<OperationResult> SetAgentAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.Agent_ContainerHasNone);
        var raw = await clients.RawConfigAsync(context, ct);
        var value = GuestAgentRules.Toggle(raw.GetValueOrDefault("agent"), enabled);
        var name = context.Guest.Name;
        return await ExecuteAsync(context, user, AuditActions.SetAgent,
            string.Format(CultureInfo.CurrentCulture, enabled ? Messages.Task_AgentEnable : Messages.Task_AgentDisable, name), $"agent={value}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["agent"] = value }, ct), ct: ct);
    }

    public async Task<OperationResult> AddDiskAsync(string datacenterId, int vmId, AddDiskRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.StorageId(request.Storage) is { } error)
            throw ApiException.Validation(error);
        if (request.SizeGb is < DiskAddRules.MinGb or > DiskAddRules.MaxGb)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Disk_SizeRange, DiskAddRules.MinGb, DiskAddRules.MaxGb));
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.Disk_ContainerNotSupported);
        var raw = await clients.RawConfigAsync(context, ct);
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        var storage = (await ReadDiskStoragesAsync(context, ct)).FirstOrDefault(s => s.Storage == request.Storage)
                      ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_StorageUnavailable, request.Storage,
                          context.Guest.Node));
        var bytes = (long)request.SizeGb << 30;
        if (!DiskMovePlanner.Fits(storage, bytes))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Disk_NoRoom, storage.Storage, DisplayFormat.Bytes(DiskMovePlanner.Free(storage))));
        var key = DiskAddRules.NextKey(config.Disks, raw.Keys) ?? throw ApiException.Conflict(Messages.Disk_NoFreeSlot);
        var value = DiskAddRules.Value(storage.Storage, request.SizeGb, key, raw.GetValueOrDefault("scsihw"),
            request.Options ?? DiskOptions.Default(settings.GetBoolean(NouvelleVmSettings.DiskWriteBack)));
        return await WriteFromReadingAsync(context, user, AuditActions.AddDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_AddDisk, context.Guest.Name, key, request.SizeGb, storage.Storage),
            $"{key} = {value}", raw, new Dictionary<string, string?> { [key] = value }, ct);
    }

    /// <summary>
    ///     Removes a disk from the VM, in one action: "delete" detaches it (its volume becomes unusedN), a second "delete" on that
    ///     unusedN deletes it. Never a CD, cloud-init, EFI or TPM drive (they have their own actions); the disk name is typed again.
    /// </summary>
    public async Task<OperationResult> RemoveDiskAsync(string datacenterId, int vmId, RemoveDiskRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.DiskKey(request.Disk) is { } error)
            throw ApiException.Validation(error);
        if (!ConfirmNameRules.Matches(request.ConfirmName, request.Disk))
            throw ApiException.Validation(Messages.Disk_RemoveConfirm);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var path = $"{context.Path}/config";
        var read = PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>(path, ct: ct));
        var config = GuestConfigParser.Parse(context.Guest.Type, read);
        var disk = config.Disks.FirstOrDefault(d => d.Key == request.Disk)
                   ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotFound, request.Disk));
        if (!DiskEditRules.IsShown(disk, request.ShownVolume))
            throw await RefusedAsync(context, user, AuditActions.RemoveDisk, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Disk_ShownChanged, disk.Key)));
        await EnsureShownConfigAsync(context, read, request.ShownConfig, user, AuditActions.RemoveDisk);
        if (DiskMoveRules.RemoveRefusal(disk, context.Guest.IsTemplate) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.RemoveDisk, ApiException.InvalidState(refusal));
        if (disk.IsUnused)
            return await RemoveUnusedAsync(context, path, config.Disks, disk, user, ct);
        // The volume is designated by its full identifier (storage:volume), never by its name alone: each storage has its own
        // vm-<id>-disk-0. An unusedN already carries this volume before the removal: we could no longer tell which one to destroy, refusal.
        var volumeId = disk.VolumeId;
        if (DiskMoveRules.UnusedHolding(config.Disks, volumeId) is { Count: > 0 } already)
            throw await RefusedAsync(context, user, AuditActions.RemoveDisk, ApiException.InvalidState(Ambiguous(already)));
        return await ExecuteAsync(context, user, AuditActions.RemoveDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_RemoveDisk, context.Guest.Name, disk.Key, disk.Storage),
            $"{disk.Key} = {volumeId}",
            async client =>
            {
                await client.PutAsync(path, new Dictionary<string, string?> { ["delete"] = disk.Key }, ct);
                // Configuration re-read before any destruction: only the unusedN that carries exactly this volume (storage included) is deleted,
                // with the re-read digest (Proxmox refuses if the configuration changed in the meantime). None: removal pending on a running
                // VM (the disk is still there) or volume not found; several: nothing is destroyed.
                var (after, digest) = await ReadConfigAsync(client);
                var holding = DiskMoveRules.UnusedHolding(after.Disks, volumeId);
                if (holding.Count > 1)
                    throw ApiException.InvalidState(Ambiguous(holding));
                if (holding.Count == 0)
                    throw ApiException.InvalidState(after.Disks.Any(d => d.Key == disk.Key && !d.IsUnused)
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Disk_RemovePending, disk.Key)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Disk_RemoveNoVolume, disk.Key, volumeId));
                var result = await DestroyAsync(holding[0], digest);
                // The volume must have left the configuration: otherwise it stays "unused" while the action would say "done" (running VM); one retry, then the error.
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    (after, digest) = await ReadConfigAsync(client);
                    var left = DiskMoveRules.UnusedHolding(after.Disks, volumeId);
                    if (left.Count == 0)
                        return result;
                    if (left.Count > 1)
                        throw ApiException.InvalidState(Ambiguous(left));
                    if (attempt == 0)
                        result = await DestroyAsync(left[0], digest);
                    else
                        throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Disk_RemoveKept, disk.Key, left[0].Key));
                }

                return result;

                Task<string?> DestroyAsync(GuestDisk unused, string? configDigest)
                {
                    var form = new Dictionary<string, string?> { ["delete"] = unused.Key };
                    if (!string.IsNullOrEmpty(configDigest))
                        form["digest"] = configDigest;
                    return client.PutAsync(path, form, ct);
                }
            }, ct: ct);

        async Task<(GuestConfig Config, string? Digest)> ReadConfigAsync(ProxmoxClient client)
        {
            var raw = PveJson.TextMap(await client.GetAsync<JsonElement>(path, ct: ct));
            return (GuestConfigParser.Parse(context.Guest.Type, raw), raw.GetValueOrDefault("digest"));
        }

        string Ambiguous(IReadOnlyList<GuestDisk> holding) =>
            string.Format(CultureInfo.CurrentCulture, Messages.Disk_RemoveAmbiguous, disk.Key, disk.VolumeId, ObjectList.Block(holding.Select(d => d.Key)));
    }

    /// <summary>
    ///     Unused volume (unusedN, old volume kept after a move) deleted with its trash button, VM or container: no
    ///     detaching, a single "delete" on this unusedN with the re-read digest, only if it still carries exactly this volume and no
    ///     other configuration entry carries it; otherwise nothing is destroyed.
    /// </summary>
    private async Task<OperationResult> RemoveUnusedAsync(GuestContext context, string path, IReadOnlyList<GuestDisk> disks, GuestDisk unused, AppUser user,
        CancellationToken ct)
    {
        var volumeId = unused.VolumeId;
        if (DiskMoveRules.UnusedRemovalFor(disks, unused.Key, volumeId) == UnusedRemoval.Shared)
            throw await RefusedAsync(context, user, AuditActions.RemoveDisk, ApiException.InvalidState(Ambiguous(disks)));
        var held = false;
        var done = await ExecuteAsync(context, user, AuditActions.RemoveDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_RemoveUnused, context.Guest.Name, unused.Key, unused.Storage),
            $"{unused.Key} = {volumeId}",
            async client =>
            {
                string? result = null;
                // Configuration re-read with its digest before each destruction (Proxmox refuses if it changed in the meantime); one retry
                // if the volume is still there, then the error: never "done" while it remains.
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    var raw = PveJson.TextMap(await client.GetAsync<JsonElement>(path, ct: ct));
                    var after = GuestConfigParser.Parse(context.Guest.Type, raw);
                    var removal = DiskMoveRules.UnusedRemovalFor(after.Disks, unused.Key, volumeId);
                    if (removal == UnusedRemoval.Shared)
                        throw ApiException.InvalidState(Ambiguous(after.Disks));
                    if (removal == UnusedRemoval.Gone && attempt == 0)
                        throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Disk_UnusedGone, unused.Key, volumeId));
                    if (removal == UnusedRemoval.Gone)
                    {
                        held = await VolumeStillThereAsync(client, context, unused.Storage, volumeId, after.HasSnapshots, ct);
                        return result;
                    }

                    if (attempt == 2)
                        throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Disk_UnusedKept, unused.Key));
                    var form = new Dictionary<string, string?> { ["delete"] = unused.Key };
                    if (raw.GetValueOrDefault("digest") is { Length: > 0 } digest)
                        form["digest"] = digest;
                    result = await client.PutAsync(path, form, ct);
                }

                return result;
            }, ct: ct);
        return held ? done with { Warning = string.Format(CultureInfo.CurrentCulture, Messages.Disk_UnusedHeldBySnapshot, unused.Key, volumeId) } : done;

        string Ambiguous(IEnumerable<GuestDisk> disks) =>
            string.Format(CultureInfo.CurrentCulture, Messages.Disk_RemoveAmbiguous, unused.Key, volumeId,
                ObjectList.Block(disks.Where(d => string.Equals(d.VolumeId, volumeId, StringComparison.Ordinal)).Select(d => d.Key)));
    }

    /// <summary>
    ///     After the removal of an unusedN: is its volume still on the storage? Proxmox (is_volume_in_use) removes the key without destroying a
    ///     volume referenced by a snapshot. Content re-read for this VMID (rootdir of a container, images of a VM, as Proxmox classifies them);
    ///     unreadable: kept if the VM has a snapshot (never "deleted" on a doubt).
    /// </summary>
    private async Task<bool> VolumeStillThereAsync(ProxmoxClient client, GuestContext context, string? storage, string? volumeId, bool hasSnapshots,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(storage) || string.IsNullOrEmpty(volumeId))
            return hasSnapshots;
        try
        {
            var vmId = context.Guest.VmId.ToString(CultureInfo.InvariantCulture);
            var list = await client.GetAsync<JsonElement>($"nodes/{context.Guest.Node}/storage/{Uri.EscapeDataString(storage)}/content",
                new Dictionary<string, string?> { ["content"] = context.Guest.Type == GuestType.Lxc ? "rootdir" : "images", ["vmid"] = vmId }, ct);
            return list.ValueKind == JsonValueKind.Array && list.EnumerateArray().Any(v =>
                v.TryGetProperty("volid", out var id) && string.Equals(id.GetString(), volumeId, StringComparison.Ordinal));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("{Guest} : contenu de {Storage} illisible après le retrait de {Volume} ({Message})", context.Guest.Name, storage, volumeId, ex.Message);
            return hasSnapshots;
        }
    }

    public async Task<OperationResult> SetCdromAsync(string datacenterId, int vmId, GuestCdromRequest request, AppUser user, CancellationToken ct)
    {
        if (request.Iso is not null && ProxmoxValidator.IsoVolume(request.Iso) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.Iso_ContainerHasNoCd);
        var raw = await clients.RawConfigAsync(context, ct);
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        var name = context.Guest.Name;

        if (request.Iso is { } iso)
        {
            var file = (await isos.ForNodeAsync(context.Datacenter, context.Guest.Node, ct)).FirstOrDefault(f => f.VolId == iso)
                       ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Iso_NotVisible, NewVmRules.IsoName(iso),
                           context.Guest.Node));
            if (IsoRules.LoadedIn(config.Disks, iso) is { } already)
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Iso_AlreadyLoaded, file.Name, name, already));
            // "Replace the CD": the ISO takes the place of that of the first loaded drive; otherwise an empty drive, or a new one.
            var (key, added) = request.Replace && IsoRules.ReplaceTarget(config.Disks) is { } replaced
                ? (replaced, false)
                : IsoRules.InsertTarget(config.Disks, raw.Keys) ?? throw ApiException.Conflict(Messages.Iso_NoFreeDrive);
            var form = new Dictionary<string, string?> { [key] = IsoRules.CdValue(iso) };
            var detail = $"{key} = {iso}{(added ? " (nouveau lecteur)" : "")}";
            if (request.Boot)
            {
                // The drive moves to the head of the boot order; without a known order, the VM's disks follow.
                form["boot"] = BootOrderRules.WithFirst(raw.GetValueOrDefault("boot"), key, BootOrderRules.Fallback(config.Disks));
                // Running VM: "boot" goes pending, re-read only on a cold start (a reset or a reboot from the guest does not re-read it).
                detail += $"; boot {form["boot"]}{(context.Guest.IsRunning ? " (en attente : arrêt puis démarrage)" : "")}";
            }

            return await ExecuteAsync(context, user, AuditActions.Cdrom, string.Format(CultureInfo.CurrentCulture, Messages.Task_CdInsert, name, file.Name), detail,
                client => client.PutAsync($"{context.Path}/config", form, ct), ct: ct);
        }

        var loaded = IsoRules.Loaded(config.Disks).Where(d => request.Only is null || $"{d.Storage}:{d.Volume}" == request.Only).ToList();
        if (loaded.Count == 0)
            throw ApiException.Validation(Messages.Iso_NothingToEject);
        var ejectForm = loaded.ToDictionary(d => d.Key, _ => (string?)IsoRules.EjectValue, StringComparer.Ordinal);
        // An ejected drive that was at the head of the boot order goes back to the tail.
        var boot = raw.GetValueOrDefault("boot");
        var restored = loaded.Aggregate(boot ?? "", (current, d) => BootOrderRules.WithoutFirst(current, d.Key));
        // Running VM: a CD inserted hot went into the "pending" order; ejected, it leaves it (otherwise the phantom change remains).
        if (boot is not null && context.Guest.IsRunning)
        {
            var live = PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config",
                new Dictionary<string, string?> { ["current"] = "1" }, ct));
            restored = BootOrderRules.WithoutAdded(restored, live.GetValueOrDefault("boot"), loaded.Select(d => d.Key));
        }

        var bootChanged = boot is not null && !string.Equals(restored, boot, StringComparison.Ordinal);
        if (bootChanged)
            ejectForm["boot"] = restored;
        return await ExecuteAsync(context, user, AuditActions.Cdrom, string.Format(CultureInfo.CurrentCulture, Messages.Task_CdEject, name),
            string.Join("; ", loaded.Select(d => $"{d.Key} : {d.Storage}:{d.Volume} → none")) + (bootChanged ? $"; boot {restored}" : ""),
            client => client.PutAsync($"{context.Path}/config", ejectForm, ct),
            ct: ct);
    }

    /// <summary>Weight of the dynamic RAM, null when it is not set.</summary>
    private static int? Shares(IReadOnlyDictionary<string, string> raw) =>
        int.TryParse(raw.GetValueOrDefault("shares"), NumberStyles.None, CultureInfo.InvariantCulture, out var shares) ? shares : null;

    /// <summary>
    ///     What really changes compared with the config read: PUT config form (sockets, cores, memory, netN rewritten
    ///     keeping model, MAC and options), readable list for the audit, and disks to grow.
    /// </summary>
    internal static (Dictionary<string, string?> Form, IReadOnlyList<string> Changes, IReadOnlyList<DiskResize> Resizes) PlanConfigChanges(
        GuestType type, IReadOnlyDictionary<string, string> raw, GuestConfigUpdateRequest request)
    {
        var config = GuestConfigParser.Parse(type, raw);
        if (type == GuestType.Lxc && request.Sockets is not null)
            throw ApiException.Validation(Messages.Error_Config_SocketsOnContainer);
        if (type == GuestType.Lxc && request.CpuType is not null)
            throw ApiException.Validation(Messages.CpuType_ContainerHasNone);
        if (type == GuestType.Lxc && (request.BalloonMb is not null || request.MemoryShares is not null))
            throw ApiException.Validation(Messages.Balloon_ContainerHasNone);

        var form = new Dictionary<string, string?>(StringComparer.Ordinal);
        var changes = new List<string>();

        void Set(string key, long? wanted, long current)
        {
            if (wanted is not { } value || value == current)
                return;
            form[key] = value.ToString(CultureInfo.InvariantCulture);
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"{key} {current} → {value}"));
        }

        Set("sockets", request.Sockets, config.Sockets);
        Set("cores", request.Cores, config.Cores);
        if (request.CpuType is { } cpu && CpuTypeRules.TypeOf(raw.GetValueOrDefault("cpu")) is var before && before != cpu)
        {
            form["cpu"] = CpuTypeRules.WithType(raw.GetValueOrDefault("cpu"), cpu);
            changes.Add($"cpu {before} → {cpu}");
        }

        var share = CpuBulkRules.Shape(raw);
        if (request.CpuLimit is { } limit && limit != share.Limit)
        {
            // No limit: the key goes. Written at 0, Proxmox refuses it on a running container.
            if (limit == 0)
                form["delete"] = "cpulimit";
            else
                form["cpulimit"] = limit.ToString("0.##", CultureInfo.InvariantCulture);
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"cpulimit {share.Limit:0.##} → {limit:0.##}"));
        }

        Set("cpuunits", request.CpuUnits, share.Units ?? CpuBulkRules.DefaultUnits);
        Set("shares", request.MemoryShares, Shares(raw) ?? BalloonRules.DefaultShares);
        Set("memory", request.MemoryMb, config.MemoryMb);
        long? minimum = long.TryParse(raw.GetValueOrDefault("balloon"), NumberStyles.None, CultureInfo.InvariantCulture, out var read) ? read : null;
        if (request.BalloonMb is { } asked && asked != minimum)
        {
            var memory = request.MemoryMb ?? config.MemoryMb;
            if (asked != 0 && !BalloonRules.IsValidMinimum(asked, memory))
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Balloon_MinimumRange, BalloonRules.MinimumFloorMb, memory));
            form["balloon"] = asked.ToString(CultureInfo.InvariantCulture);
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"balloon {minimum?.ToString(CultureInfo.InvariantCulture) ?? "—"} → {asked}"));
            minimum = asked;
        }

        // Ballooning: Proxmox refuses a RAM below the minimum RAM ("balloon value too large"), said clearly before writing.
        if (type == GuestType.Qemu && form.ContainsKey("memory") && request.MemoryMb is { } wantedMb && minimum is { } balloonMb && balloonMb > wantedMb)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_BelowBalloon, DisplayFormat.Bytes(balloonMb << 20)));
        // Named form ("current=4096,max=65536"): the hotplug maximum stays.
        if (form.ContainsKey("memory") && request.MemoryMb is { } memoryMb)
            form["memory"] = GuestConfigEdit.WithMemory(raw.GetValueOrDefault("memory"), memoryMb);

        // Rename: name of a VM, hostname of a container (its name in Proxmox).
        if (request.Name?.Trim() is { Length: > 0 } name && !string.Equals(name, config.Name, StringComparison.Ordinal))
        {
            form[type == GuestType.Lxc ? "hostname" : "name"] = name;
            changes.Add($"{(type == GuestType.Lxc ? "hostname" : "name")} {config.Name} → {name}");
        }

        foreach (var network in request.Networks)
        {
            var current = config.Networks.FirstOrDefault(n => n.Key == network.Key)
                          ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_UnknownNet, network.Key));
            if ((network.Ip is not null || network.Gateway is not null) && type != GuestType.Lxc)
                throw ApiException.Validation(Messages.Error_Config_IpOnVm);
            var ipChanged = network.Ip is not null || network.Gateway is not null;
            if (GuestConfigEdit.SameBridgeAndVlan(current.Bridge, current.VlanTag, network.Bridge, network.VlanTag) && !ipChanged)
                continue;
            form[network.Key] = GuestConfigEdit.WithIp(GuestConfigEdit.WithBridgeAndVlan(raw[network.Key], network.Bridge, network.VlanTag), network.Ip, network.Gateway);
            changes.Add($"{network.Key} {current.Bridge}/{Vlan(current.VlanTag)} → {network.Bridge}/{Vlan(network.VlanTag)}"
                        + (ipChanged ? $" ip={network.Ip ?? "="} gw={network.Gateway ?? "="}" : ""));
        }

        var resizes = new List<DiskResize>();
        foreach (var resize in request.DiskResizes)
        {
            var disk = config.Disks.FirstOrDefault(d => d.Key == resize.Disk && d is { IsCdrom: false, IsCloudInit: false, IsUnused: false, Storage: not null })
                       ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_UnknownDisk, resize.Disk));
            // Already grown since it was shown (request sent again, somebody else): never a second time.
            if (resize.FromBytes is { } shown && disk.SizeBytes is { } current && current != shown)
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_DiskGrown, resize.Disk, DisplayFormat.Bytes(current),
                    DisplayFormat.Bytes(shown)));
            // The same disk twice: two "+N" growths would add up.
            if (resizes.Any(r => r.Disk == resize.Disk))
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_DiskTwice, resize.Disk));
            resizes.Add(resize with { FromBytes = disk.SizeBytes });
        }

        return (form, changes, resizes);

        static string Vlan(int? tag) => tag?.ToString(CultureInfo.InvariantCulture) ?? "-";
    }
}
