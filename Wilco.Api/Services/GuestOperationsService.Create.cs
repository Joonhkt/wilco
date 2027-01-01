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
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services;

/// <summary>VM creation: clone, new VM or container, restore into a new machine, deletion.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> CloneTemplateAsync(string datacenterId, int templateVmId, int newVmId, string name, string? pool, bool full,
        string? storage, string? target, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, templateVmId, ct);
        if (!context.Guest.IsTemplate)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Labo_TemplateNotTemplate, templateVmId));

        // Clone node in maintenance (HA or application): it receives no VM (NodeReceiveRules).
        var destination = string.IsNullOrEmpty(target) ? context.Guest.Node : target;
        if ((await maintenances.UnavailableTargetsAsync(context.Datacenter, "", ct, needsKvm: context.Guest.Type != GuestType.Lxc)).TryGetValue(destination, out var maintenance))
        {
            throw await RefusedAsync(context, user, AuditActions.Clone, ApiException.InvalidState(NodeKvmRules.TargetRefusal(destination, maintenance)));
        }

        var form = new Dictionary<string, string?>
        {
            ["newid"] = newVmId.ToString(CultureInfo.InvariantCulture),
            ["name"] = name,
            ["pool"] = string.IsNullOrEmpty(pool) ? null : pool,
            ["full"] = full ? "1" : "0",
            ["storage"] = full && !string.IsNullOrEmpty(storage) ? storage : null,
            ["target"] = string.IsNullOrEmpty(target) || target == context.Guest.Node ? null : target
        };
        var result = await ExecuteAsync(context, user, AuditActions.Clone, string.Format(CultureInfo.CurrentCulture, Messages.Task_Clone, context.Guest.Name, name, newVmId),
            $"{templateVmId} → {newVmId} « {name} »; pool={(string.IsNullOrEmpty(pool) ? "-" : pool)}; {(full ? "complet" : "lié")}" +
            $"{(full && !string.IsNullOrEmpty(storage) ? $" vers {storage}" : "")}; nœud={target ?? context.Guest.Node}",
            client => client.PostAsync($"{context.Path}/clone", form, ct), ct: ct);
        // Clone accepted: the number was free. If forgotten before, a number taken in the meantime would erase the kept state of the VM that really carries it.
        Reborn(context.Datacenter.Id, newVmId);
        return result;
    }

    public async Task<CloneOptionsDto> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var content = context.Guest.Type == GuestType.Lxc ? "rootdir" : "images";
        var storages = await inventory.GetStoragesAsync(context.Datacenter, ct);
        // A container starts without KVM: only a VM clone excludes a node that does not have it.
        var unavailable = await maintenances.UnavailableTargetsAsync(context.Datacenter, "", ct, needsKvm: context.Guest.Type != GuestType.Lxc);
        var next = await VmIds.NextAsync(clients.CreateReader(context.Datacenter), ct);
        var guests = await inventory.GetGuestsAsync(context.Datacenter, ct);
        return new CloneOptionsDto
        {
            NextVmId = next,
            IsTemplate = context.Guest.IsTemplate,
            SourceNode = context.Guest.Node,
            UsedVmIds = [.. guests.Select(g => g.VmId).Distinct().Order()],
            UsedNames = [.. guests.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            Nodes =
            [
                .. (await inventory.GetNodesAsync(context.Datacenter, ct)).Where(n => n.Online).OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new CloneNodeDto
                {
                    Name = n.Name, Unavailable = unavailable.GetValueOrDefault(n.Name),
                    Storages = [.. storages.Where(s => s.Node == n.Name && s.Active && s.Accepts(content)).OrderByDescending(s => s.Total - s.Used)]
                })
            ]
        };
    }

    /// <summary>
    ///     Malformed clone request (name, storage, number, target node): the reason, otherwise null. Also ahead of the fixed-IP clone, before the ping and
    ///     the address reservation, for the same 400 right away rather than a job failing at its first step.
    /// </summary>
    internal static string? CloneRefusal(CloneRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ProxmoxValidator.GuestName(request.Name.Trim()) ?? (request.Storage is { Length: > 0 } s ? ProxmoxValidator.StorageId(s) : null)
               ?? (request.VmId is < 100 or > 999_999_999 ? Messages.Clone_VmIdRange : null)
               ?? (string.IsNullOrEmpty(request.TargetNode) ? null : ProxmoxValidator.NodeName(request.TargetNode));
    }

    public async Task<OperationResult> CloneAsync(string datacenterId, int vmId, CloneRequest request, AppUser user, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if (CloneRefusal(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (request.Linked && !context.Guest.IsTemplate)
            throw ApiException.Validation(Messages.Clone_LinkedNeedsTemplate);
        var options = await GetCloneOptionsAsync(datacenterId, vmId, ct);
        var destination = string.IsNullOrEmpty(request.TargetNode) ? context.Guest.Node : request.TargetNode;
        var node = options.Nodes.FirstOrDefault(n => n.Name == destination)
                   ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Clone_NodeUnknown, destination));
        if (node.Unavailable is { } maintenance)
            throw ApiException.InvalidState(NodeKvmRules.TargetRefusal(destination, maintenance));
        var storage = string.IsNullOrEmpty(request.Storage) || request.Linked ? null : request.Storage;
        if (storage is not null && node.Storages.All(st => st.Storage != storage))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_StorageUnavailable, storage, destination));
        // Full clone to a node other than that of the source: shared storage only (Proxmox refuses a local storage).
        if (storage is not null && node.Storages.FirstOrDefault(st => st.Storage == storage) is { } chosen
            && NewVmRules.CloneStorageRefusal(chosen.Storage, chosen.Shared, context.Guest.Node, destination) is { } cloneStorageRefusal)
            throw ApiException.Validation(cloneStorageRefusal);
        await VmIds.EnsureFreeAsync(clients.CreateReader(context.Datacenter), request.VmId, ct);
        var pool = string.IsNullOrWhiteSpace(request.Pool) ? string.IsNullOrEmpty(context.Guest.Pool) ? null : context.Guest.Pool : request.Pool.Trim();

        var form = new Dictionary<string, string?>
        {
            ["newid"] = request.VmId.ToString(CultureInfo.InvariantCulture),
            [context.Guest.Type == GuestType.Lxc ? "hostname" : "name"] = name,
            ["full"] = request.Linked ? "0" : "1",
            ["storage"] = storage,
            ["target"] = destination == context.Guest.Node ? null : destination,
            // Chosen pool (account with object groups: one of theirs, NewVmService), otherwise that of its source: a "pool" scope sees it.
            ["pool"] = pool
        };
        OperationResult cloned;
        try
        {
            cloned = await ExecuteAsync(context, user, AuditActions.Clone,
                string.Format(CultureInfo.CurrentCulture, Messages.Task_Clone, context.Guest.Name, name, request.VmId),
                $"{vmId} → {request.VmId} « {name} »; {(request.Linked ? "lié" : "complet")}{(storage is null ? "" : $" vers {storage}")}; nœud={destination}{(pool is null ? "" : $"; pool={pool}")}",
                client => client.PostAsync($"{context.Path}/clone", form, ct), ct: ct);
        }
        catch (ProxmoxApiException ex) when (ProxmoxErrorParser.IsAlreadyExists(ex.Message))
        {
            // Same number set by another submission between the check and the clone: the number-taken refusal, not the Proxmox sentence.
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_VmIdTaken, request.VmId));
        }
        // Clone accepted: the number was free. If forgotten before, a number taken in the meantime would erase the kept state of the VM that really carries it.
        Reborn(context.Datacenter.Id, request.VmId);
        return cloned;
    }

    public async Task<OperationResult> ConfigureAsync(string datacenterId, int vmId, IReadOnlyDictionary<string, string?> values, string auditAction,
        string details, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return await ExecuteAsync(context, user, auditAction, "", details,
            client => client.PutAsync($"{context.Path}/config", values, ct), ct: ct);
    }

    public async Task<OperationResult> CreateVmAsync(string datacenterId, string node, IReadOnlyDictionary<string, string?> values, AppUser user,
        CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var vmId = int.Parse(values["vmid"]!, NumberStyles.None, CultureInfo.InvariantCulture);
        var name = values.GetValueOrDefault("name") ?? "";
        // The VM does not exist yet: audit and follow-up in the name of the one about to be born.
        var context = new GuestContext(datacenter, new GuestSummary
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = vmId, Type = GuestType.Qemu, Name = name, Node = node
        });
        if ((await maintenances.UnavailableTargetsAsync(datacenter, "", ct)).TryGetValue(node, out var maintenance))
        {
            throw await RefusedAsync(context, user, AuditActions.VmCreate, ApiException.InvalidState(NodeKvmRules.TargetRefusal(node, maintenance)));
        }

        // Password and keys of the cloud-init account never logged.
        var details = $"nœud={node}; " + string.Join("; ", values.Where(kv => kv.Key is not ("vmid" or "name" or "cipassword" or "sshkeys")).Select(kv => $"{kv.Key}={kv.Value}"));
        var created = await ExecuteAsync(context, user, AuditActions.VmCreate, $"Créer {name}", details,
            client => client.PostAsync($"nodes/{Uri.EscapeDataString(node)}/qemu", values, ct), ct: ct);
        // Creation accepted: the number was free, what was kept of it belongs to a deleted VM.
        Reborn(datacenter.Id, vmId);
        return created;
    }

    public async Task<OperationResult> CreateContainerAsync(string datacenterId, string node, IReadOnlyDictionary<string, string?> values, AppUser user,
        CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var vmId = int.Parse(values["vmid"]!, NumberStyles.None, CultureInfo.InvariantCulture);
        var name = values.GetValueOrDefault("hostname") ?? "";
        var context = new GuestContext(datacenter, new GuestSummary
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = vmId, Type = GuestType.Lxc, Name = name, Node = node
        });
        if ((await maintenances.UnavailableTargetsAsync(datacenter, "", ct, needsKvm: false)).TryGetValue(node, out var maintenance))
        {
            throw await RefusedAsync(context, user, AuditActions.VmCreate, ApiException.InvalidState(NodeKvmRules.TargetRefusal(node, maintenance)));
        }

        // Password and keys never logged.
        var details = $"nœud={node}; " + string.Join("; ", values.Where(kv => kv.Key is not ("vmid" or "hostname" or "password" or "ssh-public-keys"))
            .Select(kv => $"{kv.Key}={kv.Value}"));
        var created = await ExecuteAsync(context, user, AuditActions.VmCreate, $"Créer {name}", details,
            client => client.PostAsync($"nodes/{Uri.EscapeDataString(node)}/lxc", values, ct), ct: ct);
        Reborn(datacenter.Id, vmId);
        return created;
    }

    public async Task<OperationResult> RestoreToNewAsync(string datacenterId, string node, GuestType type, int vmId, string volId, string label,
        string source, bool startAfter, string? name, string? storage, bool linkDown, AppUser user, CancellationToken ct, bool isCopy = true, bool regenerateMac = false,
        bool liveRestore = false, int? bwlimitMbps = null, RestoreExtras? extras = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        name = TextRules.NullIfBlank(name);
        storage = string.IsNullOrWhiteSpace(storage) ? null : storage;
        // The machine does not exist yet: audit and follow-up in the name of the one about to be born (new number, chosen name, otherwise that of the backup).
        var context = new GuestContext(datacenter, new GuestSummary
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = vmId, Type = type, Name = name ?? label, Node = node
        });
        if ((await maintenances.UnavailableTargetsAsync(datacenter, "", ct, needsKvm: type != GuestType.Lxc)).TryGetValue(node, out var maintenance))
        {
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(NodeKvmRules.TargetRefusal(node, maintenance)));
        }

        var qemu = type == GuestType.Qemu;
        // Start during the copy, bandwidth limit: rechecked here; "start afterwards" no longer makes sense with live-restore.
        if (RestoreOptionsRules.Refusal(liveRestore, bwlimitMbps, qemu, volId) is { } optionsError)
            throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.Validation(optionsError));
        startAfter = startAfter && !liveRestore;
        var form = new Dictionary<string, string?>
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            [qemu ? "archive" : "ostemplate"] = volId,
            ["restore"] = qemu ? null : "1",
            // Original MACs always kept, unless "Regenerate MAC addresses" is ticked: new MACs make the system
            // (netplan or name tied to the MAC, Windows) see new NICs, without their IP.
            ["unique"] = regenerateMac ? "1" : null,
            ["start"] = startAfter ? "1" : null,
            [qemu ? "name" : "hostname"] = name,
            ["storage"] = storage
        };
        // Container "on the original storages": that of the backup's rootfs if it accepts containers on this node (without a storage,
        // Proxmox would take "local"), otherwise refusal before anything: the user chooses one.
        if (storage is null && !qemu)
        {
            form["storage"] = await ContainerStorageAsync(context, null, volId, ct)
                              ?? throw await RefusedAsync(context, user, AuditActions.Restore, ApiException.InvalidState(
                                  string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_NoContainerStorage, name ?? label)));
        }
        // A copy, not the original: new MACs (unique), no autostart, no client tags, no pool (no "pool" sent).
        if (isCopy)
            foreach (var (key, value) in PbsRestoreRules.CopyOverrides(string.Format(CultureInfo.CurrentCulture, Messages.PbsRestore_CopyNote, source)))
                form[key] = value;
        // Network cards disconnected (ticked by default): the copy does not take the original's IP; unreadable configuration: nothing changed.
        var configText = linkDown || (qemu && form["storage"] is null) ? await BackupConfigTextAsync(datacenter, node, volId, ct) : null;
        var nets = linkDown ? PbsRestoreRules.LinkDownNets(configText, qemu, keepMac: !regenerateMac) : new Dictionary<string, string>();
        foreach (var (key, value) in nets)
            form[key] = value;
        RestoreOptionsRules.Apply(form, liveRestore, bwlimitMbps);
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Task_RestoreNew, source, vmId, name ?? label);
        Task<OperationResult> Restore(CancellationToken token) => ExecuteAsync(context, user, AuditActions.Restore, title,
            $"archive={volId}; nouvelle machine={vmId}; nœud={node}; nom={name ?? "sauvegarde"}; stockage={storage ?? "origine"}; start={startAfter}"
            + (nets.Count > 0 ? $"; réseau débranché={string.Join(",", nets.Keys)}" : "")
            + (RestoreOptionsRules.Detail(liveRestore, bwlimitMbps) is { } optionsText ? $"; {optionsText}" : ""),
            client => client.PostAsync($"nodes/{Uri.EscapeDataString(node)}/{(qemu ? "qemu" : "lxc")}", form, token), ct: token);

        // Restore queue: only one at a time per target storage and per node (Proxmox storage lock).
        var ticket = restoreLine.Enter(datacenter.Id, node,
            form["storage"] is { } target ? [target] : qemu && configText is not null ? [.. RestoreAccessRules.ParseConfig(configText).Storages] : []);
        try
        {
            var rank = restoreLine.Rank(ticket);
            if (rank.IsTurn && extras is not { NeedsJob: true })
            {
                var direct = await Restore(ct);
                restoreLine.ReleaseWhenTaskEnds(ticket, direct.Upid);
                // Machine left half-done if the task fails: followed in the background, cleaned up under the person's arming.
                if (extras is { CleanHalf: true } && direct.Upid is { } restoreUpid)
                    _ = CleanHalfWhenFailedAsync(datacenter, node, type, vmId, restoreUpid, user);
                return direct;
            }

            // Someone ahead: a job whose first step waits for its turn (yellow, rank), then the restore starts on its own. Its origin is the
            // page of the VM being born: the "VM deleted" page of this number recognizes the pending restore there (GuestGoneRestoreRules.Queued).
            // Temporary storage without a key: set before, removed after, always; the half-done machine is cleaned up on failure.
            var steps = new List<JobStep>();
            if (!rank.IsTurn)
            {
                steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.RestoreQueue_WaitStep, ticket.Where),
                    (step, token) => restoreLine.WaitTurnAsync(ticket, step, token)) { Guard = true });
            }

            steps.AddRange(extras?.Before ?? []);
            // Task of the last attempt: null as long as Proxmox accepted none, the machine under the number is then another one.
            string? restoring = null;
            steps.Add(new JobStep(title, async token =>
            {
                restoring = null;
                return restoring = (await Restore(token)).Upid;
            })
            {
                Guard = true,
                Explain = extras is { CleanHalf: true }
                    ? (message, token) => CleanHalfRestoredAsync(datacenter, node, type, vmId, restoring, user, message, token) : null
            });
            steps.AddRange(extras?.After ?? []);
            var job = await jobs.StartAsync(ToolIds.GuestRestore, title, datacenter, user, steps, 1, origin: AppLinks.Guest(datacenter.Id, vmId));
            restoreLine.ReleaseWhenJobEnds(ticket, job.Id);
            return new OperationResult
            {
                Job = job, OperationNumber = job.OperationNumber,
                Waiting = rank.IsTurn ? null : string.Format(CultureInfo.CurrentCulture, Messages.RestoreQueue_Queued, ticket.Where, rank.Rank, rank.Total)
            };
        }
        catch
        {
            restoreLine.Release(ticket);
            throw;
        }
    }

    public async Task<OperationResult> DestroyAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct, Func<CancellationToken, Task<string?>>? refusal = null)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        // Disks of the configuration destroyed (purge); no search for "unreferenced" disks: it lists each enabled
        // storage, and an RBD storage whose pool is missing makes the whole deletion fail ("rbd: listing images failed").
        // Pool kept in the log: the page of the deleted VM finds again the client page that carried it.
        var pool = string.IsNullOrEmpty(context.Guest.Pool) ? "" : $"; pool={context.Guest.Pool}";
        var result = await ExecuteAsync(context, user, AuditActions.Destroy, $"Supprimer {context.Guest.Name}", $"{context.DisplayName}; disques purgés{pool}",
            async client => refusal is not null && await refusal(ct) is { } reason
                ? throw ApiException.InvalidState(reason)
                : await client.DeleteAsync(context.Path, new Dictionary<string, string?> { ["purge"] = "1", ["destroy-unreferenced-disks"] = "0" }, ct), ct: ct);
        // VM evacuated then deleted: no more return expected for this number (Proxmox gives it again to the next VM).
        if (evacuations is not null)
            await evacuations.ForgetAsync(datacenterId, vmId, ct);
        // The Network report kept the IP "taken" by the deleted VM; re-read when the deletion task is finished.
        if (result.Upid is { } upid)
            _ = RefreshNetworkWhenDoneAsync(context.Datacenter, upid);
        return result;
    }

    public async Task<string?> GetKeptAfterStopAsync(string datacenterId, int vmId, string name, string? reason, CancellationToken ct) =>
        SaidIfOff(await StatusNowAsync(datacenterId, vmId, ct), Messages.GuestDelete_StoppedKept, name, reason);

    /// <summary>Restore started without a job (its turn had come): if its task fails, the half-done machine is cleaned up.</summary>
    private async Task CleanHalfWhenFailedAsync(DatacenterRecord datacenter, string node, GuestType type, int vmId, string upid, AppUser user)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromHours(Math.Max(1, settings.GetInteger(MaintenanceSettings.StepMaxHours))));
            var task = await tracker.WaitAsync(upid, limit.Token);
            if (task.State is TaskState.Ok or TaskState.Warning)
                return;
            if (await CleanHalfRestoredAsync(datacenter, node, type, vmId, upid, user, task.ExitStatus, limit.Token) is { } outcome)
            {
                // Told on the operation (log, My tasks, banner): deleted, or to be deleted in Proxmox (arming expired…).
                try
                {
                    await audit.CompleteTaskAsync(upid, task.State, outcome);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Nettoyage de {VmId} sur {Datacenter} non écrit à l'audit", vmId, datacenter.Name);
                }

                await notifier.TaskUpdatedAsync(task with { ExitStatus = outcome });
                logger.LogWarning("Restauration vers {VmId} sur {Datacenter} en échec : {Outcome}", vmId, datacenter.Name, outcome);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ApiException or InvalidOperationException)
        {
            logger.LogInformation("Restauration vers {VmId} sur {Datacenter} : nettoyage non fait ({Message})", vmId, datacenter.Name, ex.Message);
        }
    }

    /// <summary>
    ///     After the failure of a restore to a number free at launch: the machine that carries this number and stays locked "create"
    ///     (Proxmox "state is NOT cleaned up") is its own; lock removed through the SSH key, then deleted with its disks (veto,
    ///     audited). Its own is proven by the tasks of the number (<see cref="PbsRestoreRules.IsOwnRestore" />), then its identity is checked again
    ///     right before each of the two writes. Returns the task message completed with what was done, or null if there was nothing to clean up.
    /// </summary>
    private async Task<string?> CleanHalfRestoredAsync(DatacenterRecord datacenter, string node, GuestType type, int vmId, string? restoreUpid, AppUser user,
        string? message, CancellationToken ct)
    {
        string? configLock;
        try
        {
            // Lock read in the machine status ("lock", as in its configuration).
            var config = await clients.CreateReader(datacenter).GetAsync<JsonElement>(
                $"nodes/{Uri.EscapeDataString(node)}/{(type == GuestType.Lxc ? "lxc" : "qemu")}/{vmId.ToString(CultureInfo.InvariantCulture)}/status/current", ct: ct);
            configLock = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("lock", out var held) && held.ValueKind == JsonValueKind.String
                ? held.GetString()
                : null;
        }
        catch (ApiException)
        {
            // No more configuration: Proxmox removed everything, nothing to clean up.
            return null;
        }

        if (!PbsRestoreRules.IsHalfRestored(wasFree: true, restoreFailed: true, configLock))
            return null;
        string outcome;
        try
        {
            // Lock gone since: the restore thought lost has ended, its machine is whole and stays.
            if (await GetLockAsync(datacenter.Id, vmId, ct) is null)
                return null;
            // Identity taken before the proof: whatever takes the number afterwards differs from it.
            inventory.Invalidate(datacenter.Id);
            var identity = await CaptureIdentityAsync(datacenter.Id, vmId, ct);
            var own = PbsRestoreRules.IsOwnRestore(restoreUpid, (await ClusterTasksAsync(datacenter, vmId, ct))?.Select(t => (t.Type, t.Id, t.Upid)), vmId);
            if (own == false)
            {
                logger.LogWarning("VM {VmId} de {Datacenter} : numéro repris par une autre machine, rien n'est nettoyé", vmId, datacenter.Name);
                return null;
            }

            if (own is null)
                return Completed(string.Format(CultureInfo.CurrentCulture, Messages.PbsRestore_HalfVmKept, vmId));
            if (await EnsureSameGuestAsync(identity, ct) == GuestIdentityMatch.Gone)
                return null;
            // The passkey signed the restore, the deletion would be refused: the machine keeps its lock, its protection and the proof that it is half made.
            if (datacenter.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey))
                return Completed(string.Format(CultureInfo.CurrentCulture, Messages.PbsRestore_HalfVmLocked, vmId, type == GuestType.Lxc ? "pct" : "qm"));
            await services.GetRequiredService<IGuestLockWaiter>().UnlockAsync(datacenter.Id, vmId, user, ct);
            inventory.Invalidate(datacenter.Id);
            if (await EnsureSameGuestAsync(identity, ct) == GuestIdentityMatch.Gone)
                return null;
            var destroyed = await DestroyAsync(datacenter.Id, vmId, user, ct);
            if (destroyed.Upid is { } upid && (await tracker.WaitAsync(upid, ct)) is { State: not (TaskState.Ok or TaskState.Warning) } failed)
                throw ApiException.InvalidState(failed.ExitStatus ?? "");
            outcome = string.Format(CultureInfo.CurrentCulture, Messages.PbsRestore_HalfVmRemoved, vmId);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("VM {VmId} restée à moitié sur {Datacenter} non supprimée : {Message}", vmId, datacenter.Name, ex.Message);
            outcome = string.Format(CultureInfo.CurrentCulture, Messages.PbsRestore_HalfVmKept, vmId);
        }

        return Completed(outcome);

        string Completed(string text) => string.IsNullOrWhiteSpace(message) ? text : $"{message.TrimEnd()} {text}";
    }

    private async Task RefreshNetworkWhenDoneAsync(DatacenterRecord datacenter, string upid)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            if ((await tracker.WaitAsync(upid, limit.Token)).State is not (TaskState.Ok or TaskState.Warning))
                return;
            if (services.GetService<INetworkService>() is { } network)
                await network.RefreshDatacenterQuietlyAsync(datacenter);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ApiException or InvalidOperationException)
        {
            logger.LogDebug("Suppression de {Datacenter} : relecture du réseau non faite ({Message})", datacenter.Name, ex.Message);
        }
    }

    /// <summary>
    ///     Clone to <paramref name="vmId" /> (its task carries the number of the source, never seen under its own), New VM or new container
    ///     accepted: the creation, the maxima and everything wilco kept of the number (system, firewall profiles… those of an old VM) are forgotten.
    /// </summary>
    private void Reborn(string datacenterId, int vmId)
    {
        creations?.Forget(datacenterId, vmId);
        peaks?.ForgetGuest(datacenterId, vmId);
        _ = lives?.EndedAsync(datacenterId, vmId);
    }
}
