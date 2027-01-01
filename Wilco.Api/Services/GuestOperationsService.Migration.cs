using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Migration of a VM and its disks: target nodes, plan, Proxmox constraints.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<IReadOnlyList<MigrationTargetNodeDto>> GetMigrationNodesAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // A limited account only sees its nodes (none without a member node), neither the name nor the RAM of the others.
        var infrastructure = services.GetRequiredService<IAccessContext>().Scope(Capabilities.Infrastructure);
        return (await inventory.GetNodesAsync(datacenter, ct))
            .Where(n => infrastructure.CoversNode(datacenterId, n.Name))
            .OrderBy(n => n.Name, StringComparer.Ordinal)
            .Select(n => new MigrationTargetNodeDto { Name = n.Name, Online = n.Online, MemUsed = n.MemUsed, MemTotal = n.MemTotal })
            .ToList();
    }

    public async Task<MigrationPlanDto> GetMigrationPlanAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return await BuildMigrationPlanAsync(context, ct);
    }

    public Task<OperationResult> MigrateAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct) =>
        MigrateAsync(datacenterId, vmId, request, user, returning: false, ct);

    public Task<OperationResult> ReturnToNodeAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct) =>
        MigrateAsync(datacenterId, vmId, request, user, returning: true, ct);

    /// <summary>Unknown target node: never echo the entered node to someone who does not read it (foreign = nonexistent: "another node").</summary>
    private ApiException UnknownTarget(string datacenterId, string node) =>
        ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_UnknownNode,
            ReadsNode(datacenterId, node) ? node : Messages.Maintenance_Hidden_Node));

    private bool ReadsNode(string datacenterId, string node) =>
        services.GetRequiredService<IAccessContext>().Scope(Capabilities.Infrastructure).CoversNode(datacenterId, node);

    /// <summary>
    ///     Target node refused (Proxmox, RAM): for someone who does not read it, the answer for an unknown node, word for word (no oracle); the audit
    ///     trail keeps the real reason.
    /// </summary>
    private async Task<ApiException> TargetRefusedAsync(GuestContext context, AppUser user, string node, MigrationCandidate candidate)
    {
        var refusal = string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_TargetRefused, node, string.Join(Words.Semicolon, candidate.Reasons));
        // Step of a job (maintenance of its node): the real reason (RAM question), the job masks its texts from whoever reads it partially.
        if (GuestLockWaiter.Step.Value is null && !ReadsNode(context.Datacenter.Id, node))
        {
            await RefusedAsync(context, user, AuditActions.Migrate, ApiException.InvalidState(refusal));
            return UnknownTarget(context.Datacenter.Id, node);
        }

        // Refusal for RAM only (the node is allowed): a maintenance can tell the person, who chooses (MigrationRamRefusedException).
        return await RefusedAsync(context, user, AuditActions.Migrate, candidate.Allowed ? new MigrationRamRefusedException(refusal) : ApiException.InvalidState(refusal));
    }

    /// <summary>
    ///     Single migration outside a job during a node removal: refused and audited like the bulk migration (same refusal); a
    ///     job step (the removal itself, a maintenance) goes through.
    /// </summary>
    private async Task RefuseDuringRemovalAsync(GuestContext context, AppUser user)
    {
        if (GuestLockWaiter.Step.Value is null && MassGestureRules.RemovalRunning(jobs.GetRecent(), context.Datacenter.Id) is { } removal)
            throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.Conflict(MassGestureRules.Refusal(removal)));
    }

    /// <summary>Limited account outside a job step: migrates only to its nodes, or "(auto)".</summary>
    private bool LimitedTarget(string datacenterId) =>
        GuestLockWaiter.Step.Value is null && !services.GetRequiredService<IAccessContext>().Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId);

    private async Task<OperationResult> MigrateAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, bool returning, CancellationToken ct)
    {
        if (request.TargetNode != ResourceScopeRules.AutoNodeAlias)
            return await MigrateToAsync(datacenterId, vmId, request, user, returning, false, ct);
        // "(auto)": the node taken here among those it may target; the answer does not name it to someone who does not read it.
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var plan = await BuildMigrationPlanAsync(context, ct, null, request.Reserve);
        var access = services.GetRequiredService<IAccessContext>();
        var (scope, infrastructure) = (access.Scope(Capabilities.VmMigrate), access.Scope(Capabilities.Infrastructure));
        var target = ResourceScopeRules.MigrationAutomaticNode(plan.Candidates, n => ResourceScopeRules.NodeAllowed(scope, infrastructure, datacenterId, n))
                     ?? throw ApiException.InvalidState(Messages.Error_Migration_NoAutoTarget);
        var mask = ReadsNode(datacenterId, target) ? GuestMask.None : GuestMask.Of([], [target]);
        try
        {
            var result = await MigrateToAsync(datacenterId, vmId, request with { TargetNode = target }, user, returning, true, ct);
            return mask.IsEmpty ? result : result with
            {
                Task = result.Task is { } task ? NodeMemberRules.TaskText(task, mask) : null,
                Job = result.Job is { } job ? job with { Title = mask.Text(job.Title) } : null,
                Waiting = mask.TextOrNull(result.Waiting), Arrival = mask.TextOrNull(result.Arrival)
            };
        }
        catch (GuestLockedException ex) when (!mask.IsEmpty)
        {
            // The error type is kept: the busy VM gets queued instead of a raw refusal.
            throw new GuestLockedException(mask.Text(ex.Message));
        }
        catch (MigrationRamRefusedException ex) when (!mask.IsEmpty)
        {
            throw new MigrationRamRefusedException(mask.Text(ex.Message));
        }
        catch (MigrationSnapshotsRefusedException ex) when (!mask.IsEmpty)
        {
            throw new MigrationSnapshotsRefusedException(mask.Text(ex.Message));
        }
        catch (ApiException ex) when (!mask.IsEmpty)
        {
            throw new ApiException(ex.Code, mask.Text(ex.Message), ex.StatusCode);
        }
    }

    /// <summary>A migration that passed every check: nothing is left to refuse on the wilco side.</summary>
    private sealed record PreparedMove(GuestContext Context, MigrationPlanDto Plan, MigrationCandidate Candidate, bool Running, bool SnapshotsBlock, string? TargetStorage,
        string? Arrival);

    /// <summary>
    ///     The check of a migration, made again just before something that cannot be undone (deletion of a snapshot): the same refusals as the migration,
    ///     and nothing is launched.
    /// </summary>
    public async Task CheckMigrationAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct) =>
        await PrepareMoveAsync(datacenterId, vmId, request, user, false, false, ct);

    /// <summary>Everything that can refuse a migration, in one place, before anything changes: node, RAM, storage, HA, lock, rights, room, replication.</summary>
    private async Task<PreparedMove> PrepareMoveAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, bool returning, bool picked,
        CancellationToken ct)
    {
        if (ProxmoxValidator.NodeName(request.TargetNode) is { } error)
            throw ApiException.Validation(error);
        if (!string.IsNullOrEmpty(request.TargetStorage) && ProxmoxValidator.StorageId(request.TargetStorage) is { } storageError)
            throw ApiException.Validation(storageError);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await RefuseDuringRemovalAsync(context, user);
        if (request.TargetNode == context.Guest.Node)
        {
            throw await RefusedAsync(context, user, AuditActions.Migrate,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_SameNode, context.Guest.Node)));
        }

        // A limited account only targets its nodes; another named node = unknown node, word for word.
        if (!picked && LimitedTarget(datacenterId) && !ReadsNode(datacenterId, request.TargetNode))
            throw UnknownTarget(datacenterId, request.TargetNode);

        // Step of a job: a locked VM is waited for (in yellow) before reading its constraints, which Proxmox then refuses ("VM is locked").
        if (GuestLockWaiter.Step.Value is not null)
            await EnsureNotLockedAsync(context, user, AuditActions.Migrate, ct);
        var plan = await BuildMigrationPlanAsync(context, ct, returning ? request.TargetNode : null, request.Reserve);
        var candidate = plan.Candidates.FirstOrDefault(c => c.Node == request.TargetNode)
                        ?? throw UnknownTarget(context.Datacenter.Id, request.TargetNode);

        // Same rule as the scripts: no migration to a node refused by Proxmox or without the RAM (reserve included).
        if (!candidate.Allowed || !candidate.Fits)
            throw await TargetRefusedAsync(context, user, request.TargetNode, candidate);

        if (plan.LocalResources.Count > 0)
        {
            throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture,
                Messages.Error_Migration_LocalResources, ObjectList.Block(plan.LocalResources))));
        }

        // Powered on or off re-read at the source: the cached inventory may lag by one read (hot migration, CT restart).
        var (_, liveStatus) = await ReadLockAsync(clients.CreateReader(context.Datacenter), context, ct);
        var running = string.Equals(liveStatus, "running", StringComparison.Ordinal);

        var snapshotsBlock = !candidate.KeepsSnapshots
                             && MigrationStorageRules.SnapshotsBlock(plan.Snapshots, running, plan.SnapshotsStuck);
        // Blocking snapshots that the request does not accept to delete: refused, nothing is touched.
        if (snapshotsBlock && !MigrationStorageRules.CoversSnapshots(plan.Snapshots, request.DeleteSnapshots))
        {
            throw await RefusedAsync(context, user, AuditActions.Migrate, new MigrationSnapshotsRefusedException(string.Format(CultureInfo.CurrentCulture,
                Messages.Error_Migration_Snapshots, ObjectList.Block(plan.Snapshots))));
        }

        // Destination storage validated BEFORE any snapshot deletion (irreversible): a refusal must not cost the snapshots.
        // Destination storage of the local disks: the one chosen in the window (one for all, or one per source storage), if it is
        // possible on the target; never an automatic choice when the source storage is missing on the target (refusal audited); evacuation:
        // the freest shared storage of the target, if there is one.
        string? targetStorage = null;
        if (plan.LocalStorages.Count > 0)
        {
            var missing = MigrationStorageRules.Missing(request.TargetNode, plan.LocalStorages, await inventory.GetStoragesAsync(context.Datacenter, ct));
            // Under HA the chosen storage would be ignored: said here, before any snapshot is deleted. An evacuation chose nothing by hand: the
            // disks keep their storage.
            var underHa = context.Guest.HaState is not null;
            if (underHa && MigrationStorageRules.HaIgnoresChoice(plan.LocalStorages, missing, request.SharedStorage ? null : request.TargetStorage, request.StorageMap))
            {
                throw await RefusedAsync(context, user, AuditActions.Migrate,
                    ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_HaStorage, context.Guest.Name)));
            }

            request = request with
            {
                TargetStorage = MigrationStorageRules.EvacuationArrival(request.TargetStorage, request.SharedStorage, candidate.TargetStorages, missing)
            };
            var requested = request.StorageMap is { Count: > 0 } map ? map.Values.ToList()
                : string.IsNullOrWhiteSpace(request.TargetStorage) ? [] : [request.TargetStorage];
            foreach (var storage in requested)
            {
                if (ProxmoxValidator.StorageId(storage) is { } mapError)
                    throw ApiException.Validation(mapError);
                if (!candidate.TargetStorages.Contains(storage, StringComparer.Ordinal))
                {
                    throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.Validation(string.Format(CultureInfo.CurrentCulture,
                        Messages.Error_Migration_TargetStorage, storage, request.TargetNode, ObjectList.Block(candidate.TargetStorages))));
                }
            }

            // Evacuation included: never the freest Ceph by default, the storage comes from the launch window.
            var (value, unchosen) = MigrationStorageRules.Arrival(plan.LocalStorages, missing, request.TargetStorage, request.StorageMap, null);
            if (unchosen)
            {
                throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.Validation(string.Format(CultureInfo.CurrentCulture,
                    Messages.Error_Migration_StorageRequired, ObjectList.Block(missing), request.TargetNode)));
            }

            targetStorage = underHa ? null : value;
        }

        // Snapshots will be deleted: the lock first (the job would only find it at its first step).
        if (snapshotsBlock)
            await EnsureNotLockedAsync(context, user, AuditActions.Migrate, ct);
        var check = await CheckMoveAsync(context, plan, request.TargetNode, targetStorage, running, snapshotsBlock, ct);
        if (check.Verdict == MoveVerdict.No)
        {
            string Shown(string node) => ReadsNode(datacenterId, node) ? node : Messages.Maintenance_Hidden_Node;
            var host = Shown(request.TargetNode);
            // The nodes named by the reasons (copy elsewhere): only to someone who reads them.
            check = check with { Reasons = [.. check.Reasons.Select(r => MoveTexts.WithHosts(r, Shown))] };
            throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.InvalidState(MoveTexts.Refusal(context.Guest.Name, host, check)));
        }

        return new PreparedMove(context, plan, candidate, running, snapshotsBlock, targetStorage, MigrationStorageRules.ArrivalText(targetStorage, plan.LocalStorages));
    }

    /// <summary>What Proxmox will say of this move, read now (<see cref="ProxmoxMoveRules" />). The rights are only read when they can cost something.</summary>
    private async Task<MoveCheck> CheckMoveAsync(GuestContext context, MigrationPlanDto plan, string target, string? targetStorage, bool running, bool deletes,
        CancellationToken ct)
    {
        var reader = clients.CreateReader(context.Datacenter);
        var reasons = new List<MoveReason>();
        if (deletes || targetStorage is not null)
        {
            try
            {
                var missing = await TokenPrivileges.MissingAsync(reader, ProxmoxMoveRules.Rights(context.Guest.VmId, targetStorage, plan.LocalStorages, deletes), ct);
                if (missing.Count > 0)
                    reasons.Add(ProxmoxMoveRules.No(MoveCodes.RightMissing, ("rights", RestoreAccessRules.Describe(missing))));
            }
            catch (ProxmoxApiException ex)
            {
                // Only a deletion waits for an answer: otherwise Proxmox decides, and a refusal costs nothing.
                if (deletes)
                    reasons.Add(ProxmoxMoveRules.No(MoveCodes.RightsUnread, ("error", ex.Message)));
            }
        }

        reasons.AddRange(ProxmoxMoveRules.Check(await ReadMoveFactsAsync(context, reader, running, ct), target, targetStorage, deletes));
        return new MoveCheck { Reasons = reasons };
    }

    private async Task<MoveFacts> ReadMoveFactsAsync(GuestContext context, ProxmoxClient reader, bool running, CancellationToken ct)
    {
        IReadOnlyList<PveLocalDisk> disks = [];
        if (context.Guest.Type == GuestType.Qemu)
            disks = (await reader.GetAsync<PveMigratePrecondition>($"{context.Path}/migrate", ct: ct)).LocalDisks ?? [];
        else
            (disks, _) = await ReadContainerAsync(context, reader, ct);
        return await ReadMoveFactsAsync(context, reader, running, disks, ct);
    }

    private async Task<(IReadOnlyList<PveLocalDisk> Disks, IReadOnlyList<string> Mounts)> ReadContainerAsync(GuestContext context, ProxmoxClient reader, CancellationToken ct) =>
        await ProxmoxMoveRules.ReadContainerAsync(reader, context.Path, context.Guest.Node, await inventory.GetStoragesAsync(context.Datacenter, ct), ct);

    private async Task<MoveFacts> ReadMoveFactsAsync(GuestContext context, ProxmoxClient reader, bool running, IReadOnlyList<PveLocalDisk> disks, CancellationToken ct)
    {
        var storages = await inventory.GetStoragesAsync(context.Datacenter, ct);
        // The state of a job is kept by the node that runs it: the one of the machine.
        var source = (await inventory.GetNodesAsync(context.Datacenter, ct)).Where(n => n.Name == context.Guest.Node).ToList();
        var replication = await ClusterFacts.ReadReplicationAsync(reader, source, ct);
        var jobs = replication.Jobs.Where(j => j.Guest == context.Guest.VmId).ToList();
        return new MoveFacts(context.Guest.Type, context.Guest.VmId, context.Guest.Node, running, disks, storages, replication.Error is null ? jobs : null,
            replication.Error?.ToString(), context.Guest.HaState is not null);
    }

    private async Task<OperationResult> MigrateToAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, bool returning, bool picked,
        CancellationToken ct)
    {
        var (context, plan, candidate, running, snapshotsBlock, targetStorage, arrival) =
            await PrepareMoveAsync(datacenterId, vmId, request, user, returning, picked, ct);
        // Blocking snapshots accepted for deletion (named and dated in the window): deleted first, the migration follows (job).
        if (snapshotsBlock)
            return new OperationResult { Job = await StartSnapshotsThenMigrateAsync(context, plan.Snapshots, request, user) };

        var form = new Dictionary<string, string?> { ["target"] = request.TargetNode };
        if (context.Guest.Type == GuestType.Qemu)
        {
            form["online"] = running && request.Online ? "1" : null;
            form["with-local-disks"] = request.WithLocalDisks || plan.LocalDisks.Count > 0 ? "1" : null;
            form["targetstorage"] = targetStorage;
        }
        else if (running)
        {
            // A container does not migrate live: it is stopped, moved, then restarted on the target.
            form["restart"] = "1";
        }

        // VM under HA: Proxmox only forwards the request to the HA manager (hamigrate task); the task is followed until
        // the VM is really running on the target.
        var followUp = context.Guest.HaState is not null
            ? new HaMigrationFollowUp(context.Guest.VmId, HaSid(context), context.Guest.Node, request.TargetNode)
            : null;
        return (await ExecuteAsync(context, user, AuditActions.Migrate,
            MigrationStorageRules.TaskLabel(context.Guest.Name, request.TargetNode, arrival),
            $"{NodePeakRules.MigrationFrom(context.Guest.Node)}{request.TargetNode}; online={form.GetValueOrDefault("online") == "1"}; " +
            $"localDisks={plan.LocalDisks.Count}; targetstorage={targetStorage}; RAM après={candidate.MemUsageAfter:P0}"
            + MigrationStorageRules.ReserveNote(request.Reserve, candidate.MemUsageAfter),
            client => client.PostAsync($"{context.Path}/migrate", form, ct), followUp: followUp, ct: ct)) with { Arrival = arrival };
    }

    /// <summary>
    ///     Snapshots that block a live migration: a job, each snapshot deleted (audited like a deletion), then the
    ///     migration as requested, with its own checks.
    /// </summary>
    private async Task<JobDto> StartSnapshotsThenMigrateAsync(GuestContext context, IReadOnlyList<string> snapshots, MigrateRequest request, AppUser user)
    {
        var (datacenterId, vmId, name) = (context.Datacenter.Id, context.Guest.VmId, context.Guest.Name);
        List<JobStep> steps =
        [
            .. snapshots.Select(snapshot => SnapshotBeforeMoveStep(context, snapshot, request, user)),
            new(string.Format(CultureInfo.CurrentCulture, Messages.Task_Migrate, name, request.TargetNode),
                async token => (await MigrateAsync(datacenterId, vmId, request with { DeleteSnapshots = [] }, user, token)).Upid) { Guard = true }
        ];
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Job_SnapshotsMigrate_Title, name, request.TargetNode);
        return await jobs.StartAsync(ToolIds.Migration, title, context.Datacenter, user, steps, 1,
            $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Deletion of a snapshot that blocks the migration: the whole check of the migration again, right before.</summary>
    private JobStep SnapshotBeforeMoveStep(GuestContext context, string snapshot, MigrateRequest request, AppUser user) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotDelete, context.Guest.Name, snapshot), async token =>
        {
            await CheckMigrationAsync(context.Datacenter.Id, context.Guest.VmId, request, user, token);
            return (await DeleteSnapshotAsync(context.Datacenter.Id, context.Guest.VmId, snapshot, context.Guest.Name, user, token)).Upid;
        }) { Guard = true };

    public async Task<JobDto> MigrateAndMoveDisksAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.NodeName(request.TargetNode) is { } nodeError)
            throw ApiException.Validation(nodeError);
        foreach (var move in request.MovesAfter)
        {
            if ((ProxmoxValidator.DiskKey(move.Disk) ?? ProxmoxValidator.StorageId(move.TargetStorage)) is { } error)
                throw ApiException.Validation(error);
        }

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await RefuseDuringRemovalAsync(context, user);
        if (LimitedTarget(datacenterId) && !ReadsNode(datacenterId, request.TargetNode))
            throw UnknownTarget(datacenterId, request.TargetNode);
        if (context.Guest.Type != GuestType.Qemu)
            throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.InvalidState(Messages.Error_Migration_MovesQemuOnly));
        if (context.Guest.HaState is not null)
        {
            throw await RefusedAsync(context, user, AuditActions.Migrate,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_MovesHa, context.DisplayName)));
        }

        var plan = await BuildMigrationPlanAsync(context, ct, null, request.Reserve);
        var candidate = plan.Candidates.FirstOrDefault(c => c.Node == request.TargetNode)
                        ?? throw UnknownTarget(context.Datacenter.Id, request.TargetNode);
        // Same refusals as MigrateAsync, BEFORE any snapshot deletion (irreversible): otherwise the job would lose the snapshots then see the migration refused.
        if (!candidate.Allowed || !candidate.Fits)
            throw await TargetRefusedAsync(context, user, request.TargetNode, candidate);

        if (plan.LocalResources.Count > 0)
        {
            throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture,
                Messages.Error_Migration_LocalResources, ObjectList.Block(plan.LocalResources))));
        }

        var config = GuestConfigParser.Parse(context.Guest.Type,
            await clients.RawConfigAsync(context, ct));
        var (_, liveStatus) = await ReadLockAsync(clients.CreateReader(context.Datacenter), context, ct);
        var running = string.Equals(liveStatus, "running", StringComparison.Ordinal);
        if (MigrationStorageRules.SharedMovesRefusal(config.Disks, plan.LocalStorages, request.TargetNode, candidate.TargetStorages, request.MovesAfter,
                candidate.StorageChoices, request.StorageMap, running) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.Migrate, ApiException.Validation(refusal));
        await EnsureNotLockedAsync(context, user, AuditActions.Migrate, ct);

        // Blocking snapshots accepted for deletion: deleted in THIS job, before the migration (otherwise the migration would start another job).
        IReadOnlyList<string> toDelete = !candidate.KeepsSnapshots && MigrationStorageRules.SnapshotsBlock(plan.Snapshots, running, plan.SnapshotsStuck)
                                         && MigrationStorageRules.CoversSnapshots(plan.Snapshots, request.DeleteSnapshots)
            ? plan.Snapshots
            : [];
        // Everything the migration would refuse, before the first deletion.
        if (toDelete.Count > 0)
            await CheckMigrationAsync(datacenterId, vmId, request with { MovesAfter = [] }, user, ct);

        // The migration alone first (its own checks, its audit); the shared disks afterwards, on the target node (inventory re-read).
        var name = context.Guest.Name;
        List<JobStep> steps =
        [
            .. toDelete.Select(snapshot => SnapshotBeforeMoveStep(context, snapshot, request with { MovesAfter = [] }, user)),
            new(string.Format(CultureInfo.CurrentCulture, Messages.Task_Migrate, name, request.TargetNode),
                async token => (await MigrateAsync(datacenterId, vmId, request with { MovesAfter = [], DeleteSnapshots = [] }, user, token)).Upid) { Guard = true },
            .. request.MovesAfter.Select(move => new JobStep($"{move.Disk} → {move.TargetStorage}", async token =>
            {
                inventory.Invalidate(datacenterId);
                return (await MoveDiskAsync(datacenterId, vmId, new MoveDiskRequest { Disk = move.Disk, TargetStorage = move.TargetStorage }, user, token)).Upid;
            }))
        ];
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Job_MigrateMoves_Title, name, request.TargetNode, request.MovesAfter.Count);
        return await jobs.StartAsync(ToolIds.Migration, title, context.Datacenter, user, steps, 1,
            $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}");
    }

    public async Task<IReadOnlyList<StorageSummary>> GetDiskTargetStoragesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return await ReadDiskStoragesAsync(context, ct);
    }

    public async Task<OperationResult> MoveDiskAsync(string datacenterId, int vmId, MoveDiskRequest request, AppUser user, CancellationToken ct)
    {
        if ((ProxmoxValidator.DiskKey(request.Disk) ?? ProxmoxValidator.StorageId(request.TargetStorage)) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var config = GuestConfigParser.Parse(context.Guest.Type,
            await clients.RawConfigAsync(context, ct));

        var disk = config.Disks.FirstOrDefault(d => d.Key == request.Disk)
                   ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotFound, request.Disk));
        if (!disk.Movable)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotMovable, request.Disk));
        if (disk.Storage == request.TargetStorage)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_SameStorage, request.Disk, disk.Storage));

        var targets = await ReadDiskStoragesAsync(context, ct);
        if (targets.All(s => s.Storage != request.TargetStorage))
        {
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_StorageUnavailable, request.TargetStorage,
                context.Guest.Node));
        }

        var qemu = context.Guest.Type == GuestType.Qemu;
        var delete = DiskMoveRules.DeleteSource(request.DeleteSource, config.HasSnapshots);
        var form = new Dictionary<string, string?>
        {
            [qemu ? "disk" : "volume"] = request.Disk, ["storage"] = request.TargetStorage, ["delete"] = delete ? "1" : "0"
        };

        // The requested deletion is brought back to 0 (VM with snapshots): the result says so, the caller shows it as a warning.
        var kept = DiskMoveRules.SourceKept(request.DeleteSource, config.HasSnapshots);
        var result = await ExecuteAsync(context, user, AuditActions.MoveDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_MoveDisk, context.Guest.Name, request.Disk, request.TargetStorage),
            $"{request.Disk}: {disk.Storage} → {request.TargetStorage}; delete={delete}",
            client => client.PostAsync($"{context.Path}/{(qemu ? "move_disk" : "move_volume")}", form, ct), ct: ct);
        return kept ? result with { Warning = result.Warning ?? Messages.Job_MoveDisks_SourceKept } : result;
    }

    public async Task<JobDto> MoveDisksAsync(string datacenterId, int vmId, MoveDisksRequest request, AppUser user, CancellationToken ct)
    {
        foreach (var move in request.Moves)
        {
            if ((ProxmoxValidator.DiskKey(move.Disk) ?? ProxmoxValidator.StorageId(move.TargetStorage)) is { } error)
                throw ApiException.Validation(error);
        }

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var configTask = reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct);
        var status = await reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        var raw = PveJson.TextMap(await configTask);
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        var running = (status.Status ?? context.Guest.Status) == "running";
        var storages = await ReadDiskStoragesAsync(context, ct);
        if (DiskMovePlanner.Refusal(context.Guest.Type, running, context.DisplayName, config.Disks, storages, request) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.MoveDisk, ApiException.InvalidState(refusal));
        // VM free first (a snapshot being taken finishes before the re-read below).
        await EnsureNotLockedAsync(context, user, AuditActions.MoveDisk, ct);
        // Snapshots to delete first (choice from the window), re-read right now, BEFORE any move: the source can then go. The
        // re-read list counts as much as the "parent" key of the configuration (a VM that still has one is treated as such).
        IReadOnlyList<string> current = request.DeleteSnapshots ? [.. (await ReadSnapshotsAsync(context, ct)).Select(s => s.Name)] : [];
        var hasSnapshots = config.HasSnapshots || current.Count > 0;
        // Snapshots deleted first: the VM name typed again, revalidated here (like Delete a snapshot), refusal audited.
        if (!DiskMoveRules.SnapshotsConfirmed(request.DeleteSnapshots, hasSnapshots, request.ConfirmName, context.Guest.Name, context.Guest.VmId))
        {
            throw await RefusedAsync(context, user, AuditActions.MoveDisk,
                ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_ConfirmName, context.Guest.Name)));
        }

        // Container to stop: the moves can take hours, its number is checked again before it is started.
        var confirmed = request.StopAndRestart ? await IdentityOfAsync(context, vmId, raw, ct) : null;
        // One step per disk, one after the other; the stop (precondition) blocks the rest if it fails, the restart closes the job even
        // after a failed move or an interruption: a container stopped by this job does not stay off.
        var name = context.Guest.Name;
        var stopped = false;
        // Never a snapshot the person has not seen: the window's list must be that of the VM right now, no more, no less, before
        // any deletion and any move (refusal audited, nothing moves).
        if (!DiskMoveRules.SnapshotsSeen(request.DeleteSnapshots, request.Snapshots, current))
        {
            throw await RefusedAsync(context, user, AuditActions.MoveDisk,
                ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.Disk_MoveSnapshotsChanged, name)));
        }

        // Start refused, failed or its end lost: "still off" only if its status, read again, says so.
        async Task<string?> StillOffAsync(string? reason, CancellationToken token) =>
            SaidIfOff(await StatusNowAsync(datacenterId, vmId, token), Messages.Job_MoveDisks_StillOff, name, reason);

        IReadOnlyList<string> snapshots = DiskMoveRules.SnapshotsToDelete(request.DeleteSnapshots, hasSnapshots, current);
        var steps = DiskMovePlanner.Steps(context.Guest.Type, running, request).Select(step => step.Kind switch
        {
            DiskMoveStepKind.Stop => new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Job_MoveDisks_Stop, name), async (at, token) =>
            {
                stopped = true;
                if (await StopGuestAsync(context, user, Messages.Error_MoveDisks_StopFailed, at, token) is null)
                {
                    // Shut down by someone in the meantime: left off, as they chose.
                    stopped = false;
                    await StopSettledAsync(datacenterId, vmId);
                }

                return null;
            }) { Guard = true },
            DiskMoveStepKind.Start => new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Job_MoveDisks_Start, name), async token =>
            {
                if (!stopped)
                    throw new JobStepSkippedException(string.Format(CultureInfo.CurrentCulture, Messages.Job_MoveDisks_NotStopped, name));
                try
                {
                    if (await EnsureKnownGuestAsync(confirmed, renamed: true, stopped: true, token) == GuestIdentityMatch.Gone)
                        throw new GuestReplacedException(string.Format(CultureInfo.CurrentCulture, Messages.Lock_GuestGone, vmId, name));
                }
                // Another machine has the number, or none: nothing is started, and nothing recalls the container that was off.
                catch (GuestReplacedException)
                {
                    await StopSettledAsync(datacenterId, vmId);
                    throw;
                }
                catch (GuestIdentityUnprovenException ex)
                {
                    // Only the proof is missing: back to running, as after a refused restore.
                    logger.LogWarning("Déplacement des volumes de {Guest} : identité non prouvée, redémarrage quand même : {Message}", name, ex.Message);
                }

                if (!await OffNowAsync(datacenterId, vmId, name, token))
                    return null;
                try
                {
                    // The start waits for a copy still running on Proxmox (lock or task of the container), then says it if it lasts too long.
                    return await StartStoppedAsync(datacenterId, vmId, user, token);
                }
                catch (ApiException ex)
                {
                    throw ApiException.InvalidState(await StillOffAsync(ex.Message, token) ?? ex.Message);
                }
                // Interrupted job: the wait for a copy still running is not made, and nothing is started under it.
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Job_MoveDisks_StillOff, name, Messages.Container_StillBusy));
                }
            })
            {
                Closing = true, Always = true,
                Explain = StillOffAsync
            },
            _ => new JobStep($"{step.Disk} → {step.TargetStorage}", async (context, token) =>
            {
                var moved = await MoveDiskAsync(datacenterId, vmId,
                    new MoveDiskRequest { Disk = step.Disk!, TargetStorage = step.TargetStorage!, DeleteSource = request.DeleteSource }, user, token);
                // The requested deletion is brought back to 0 (VM with snapshots): say so.
                return context.Moved(moved);
            })
        }).ToList();
        steps.InsertRange(0, snapshots.Select(snapshot => new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotDelete, name, snapshot),
            async token => (await DeleteSnapshotAsync(datacenterId, vmId, snapshot, name, user, token)).Upid) { Guard = true }));
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Job_MoveDisks_Title, request.Moves.Count, name);
        return await jobs.StartAsync(ToolIds.DiskMove, title, context.Datacenter, user, steps, 1,
            $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Migration constraints of a VM read on Proxmox (GET …/migrate): allowed nodes and refusals, local disks and resources.</summary>
    private sealed record MigrationConstraints(PlacementConstraints Placement, IReadOnlyList<string> LocalDisks, IReadOnlyList<string> LocalResources, string? Raw,
        IReadOnlyList<string> LocalStorages, IReadOnlyList<string> Snapshots, MoveFacts Move, bool SnapshotsStuck = false, long LocalBytes = 0);

    private async Task<MigrationPlanDto> BuildMigrationPlanAsync(GuestContext context, CancellationToken ct, string? returningTo = null,
        MigrateReserve reserve = MigrateReserve.Placement)
    {
        var nodes = await inventory.GetNodesAsync(context.Datacenter, ct);
        var storages = await inventory.GetStoragesAsync(context.Datacenter, ct);
        var content = context.Guest.Type == GuestType.Lxc ? "rootdir" : "images";
        var (placement, localDisks, localResources, raw, localStorages, snapshots, move, snapshotsStuck, _) = await ReadMigrationConstraintsAsync(context, ct, returningTo);

        var reservePercent = reserve switch
        {
            MigrateReserve.Maintenance => settings.MaintenanceReserve(context.Datacenter),
            MigrateReserve.None => 0,
            MigrateReserve.GuardRail => EvacuationReeval.GuardReserve((int)settings.GetInteger(MaintenanceSettings.RamGuardPercent)),
            _ => settings.PlacementReserve(context.Datacenter)
        };
        var candidates = PlacementCalculator.Plan(
            context.Guest.Node,
            context.Guest.MemUsed,
            context.Guest.MemTotal,
            context.Guest.IsRunning,
            nodes.Select(n => new PlacementNode(n.Name, n.Online, n.MemUsed, n.MemTotal)),
            placement,
            reservePercent,
            context.Guest.Type == GuestType.Lxc);

        if (candidates.Any(c => c.Reasons.Contains(Messages.Placement_NotAllowed)))
        {
            logger.LogWarning("Migration de {Guest} sur {Datacenter} : refus sans raison de Proxmox. Réponse de .../migrate : {Precondition}",
                context.DisplayName, context.Datacenter.Name, raw);
        }

        // Running "host" VM: a target with a processor of another model is possible but not advised.
        var cpuHost = false;
        if (context.Guest is { Type: GuestType.Qemu, IsRunning: true })
        {
            // Running config (current=1): a CPU type change pending until the reboot does not change what the VM runs.
            var vmConfig = PveJson.TextMap(await clients.CreateReader(context.Datacenter)
                .GetAsync<JsonElement>($"{context.Path}/config", new Dictionary<string, string?> { ["current"] = "1" }, ct));
            if (CpuTypeRules.IsHost(CpuTypeRules.TypeOf(vmConfig.GetValueOrDefault("cpu"))))
            {
                cpuHost = true;
                var models = (await cpus.GetAsync(context.Datacenter, ct)).NodeModels;
                candidates = [.. candidates.Select(c => c with
                {
                    CpuDiffers = CpuTypeRules.HostModelDiffers(CpuTypeRules.Host, true, models.GetValueOrDefault(context.Guest.Node), models.GetValueOrDefault(c.Node))
                })];
                // The advised one takes the processor into account: a live-compatible target comes before one that requires a cold migration.
                candidates = [.. MemoryBudget.Rank(candidates)];
            }
        }

        // Stopped VM: offline copy, only to a storage of the same type as those of the local disks (MigrationStorageRules).
        var onlyTypes = context.Guest.IsRunning ? null : MigrationStorageRules.SourceTypes(localStorages, storages);
        return new MigrationPlanDto
        {
            SourceNode = context.Guest.Node,
            Running = context.Guest.IsRunning,
            HaManaged = context.Guest.HaState is not null,
            CpuHost = cpuHost,
            GuestMemUsed = context.Guest.MemUsed,
            GuestMemMax = context.Guest.MemTotal,
            ReservePercent = reservePercent,
            // Possible target storages of each node (local disks copied, or shared ones moved afterwards); local disks: the one taken
            // by default (the freest) if the source storage is missing there and nothing is chosen.
            Candidates = candidates.Select(c => c with
            {
                TargetStorages = MigrationStorageRules.Targets(c.Node, storages, content, onlyTypes),
                StorageChoices = MigrationStorageRules.Choices(c.Node, storages, content, onlyTypes),
                Move = new MoveCheck { Reasons = [.. ProxmoxMoveRules.Check(move, c.Node, null, deletes: false)] },
                KeepsSnapshots = ProxmoxMoveRules.KeepsSnapshots(move, c.Node),
                DefaultTargetStorage = localStorages.Count == 0 ? null
                    : MigrationStorageRules.DefaultTarget(c.Node, localStorages, storages, content, context.Guest.IsRunning)
            }).ToList(),
            LocalDisks = localDisks,
            LocalResources = localResources,
            LocalStorages = localStorages,
            Snapshots = snapshots,
            SnapshotsStuck = snapshotsStuck,
            ProxmoxPrecondition = raw is null ? null : raw.Length <= 4000 ? raw : raw[..4000] + "…",
            TargetStorages = storages.Where(s => s is { Shared: true, Active: true } && s.Accepts(content))
                .Select(s => s.Storage).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
        };
    }

    private async Task<MigrationConstraints> ReadMigrationConstraintsAsync(GuestContext context, CancellationToken ct, string? returningTo = null)
    {
        IReadOnlySet<string>? allowed = null;
        var refusals = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> localDisks = [];
        IReadOnlyList<string> localResources = [];
        IReadOnlyList<string> localStorages = [];
        long localBytes = 0;
        IReadOnlyList<string> snapshots = [];
        var snapshotsStuck = false;
        string? raw = null;
        var running = context.Guest.IsRunning;
        IReadOnlyList<PveLocalDisk> disks = [];

        if (context.Guest.Type == GuestType.Qemu)
        {
            var nodes = await inventory.GetNodesAsync(context.Datacenter, ct);
            var storages = await inventory.GetStoragesAsync(context.Datacenter, ct);
            var response = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/migrate", ct: ct);
            raw = response.GetRawText();
            var precondition = response.Deserialize<PveMigratePrecondition>(PveJson.Options)!;
            (allowed, var constraintRefusals) = Constraints(precondition, storages, nodes.Select(n => n.Name));
            foreach (var (node, reasons) in constraintRefusals)
                refusals[node] = reasons;
            localDisks = precondition.LocalDisks?
                .Where(d => d.IsUnused != 1 && d.Cdrom != 1 && d.VolId is not null)
                .Select(d => d.DriveName is null ? d.VolId! : $"{d.DriveName} ({d.VolId})")
                .ToList() ?? [];
            localResources = precondition.LocalResources ?? [];
            running = precondition.Running == 1;
            disks = precondition.LocalDisks ?? [];
            localStorages = MigrationStorageRules.LocalStorageIds(precondition.LocalDisks);
            localBytes = MigrationStorageRules.LocalBytes(precondition.LocalDisks);
            snapshots = MigrationStorageRules.Snapshots(precondition.LocalDisks);
            snapshotsStuck = MigrationStorageRules.SnapshotsStuck(precondition.LocalDisks, context.Guest.Node, storages);
        }
        else
        {
            (disks, localResources) = await ReadContainerAsync(context, clients.CreateReader(context.Datacenter), ct);
            // A container always stops to move: only the snapshots its storage cannot send hold it back.
            snapshotsStuck = MigrationStorageRules.SnapshotsStuck(disks, context.Guest.Node, await inventory.GetStoragesAsync(context.Datacenter, ct));
            snapshots = snapshotsStuck ? MigrationStorageRules.Snapshots(disks) : [];
        }

        // Node in maintenance (HA or application): never a target, with the reason (NodeReceiveRules).
        // Only exception: the return of the VMs to the node whose maintenance is ending (returningTo).
        // Node that no longer virtualizes (KVM unavailable): never a target for a VM, even on return; a container does not need it.
        foreach (var (node, reason) in await maintenances.UnavailableTargetsAsync(context.Datacenter, context.Guest.Node, ct, returningTo,
                     needsKvm: context.Guest.Type == GuestType.Qemu))
            refusals[node] = [.. refusals.GetValueOrDefault(node) ?? [], reason];

        // What closes a node as long as nothing changes (copy elsewhere, HA without the storage): said under the node, which is then never advised nor taken by "(auto)".
        var move = await ReadMoveFactsAsync(context, clients.CreateReader(context.Datacenter), running, disks, ct);
        foreach (var node in (await inventory.GetNodesAsync(context.Datacenter, ct)).Select(n => n.Name).Where(n => n != context.Guest.Node))
        {
            foreach (var reason in ProxmoxMoveRules.Closed(move, node))
            {
                refusals[node] = [.. refusals.GetValueOrDefault(node) ?? [],
                    MoveTexts.Sentence(MoveTexts.WithHosts(reason, n => ReadsNode(context.Datacenter.Id, n) ? n : Messages.Maintenance_Hidden_Node))];
            }
        }

        return new MigrationConstraints(new PlacementConstraints(allowed, refusals), localDisks, localResources, raw, localStorages, snapshots, move, snapshotsStuck,
            localBytes);
    }

    /// <summary>
    ///     Migration constraints of a VM from GET .../migrate (not_allowed_nodes : { "pve2": { "unavailable_storages":
    ///     ["local-zfs"] }, ... }). Proxmox only computes <c>allowed_nodes</c> and
    ///     <c>not_allowed_nodes</c> for a <b>stopped</b> VM: for a running VM, they come back empty, which does not
    ///     mean "no node allowed". In that case, the nodes without the storages of the local disks (local_disks) are
    ///     refused here, with the reason; local resources (PCI, USB) remain blocking besides. In both cases, a node
    ///     without the local storage of the source is not refused if it has a possible target storage (<c>targetstorage</c>, shared or local
    ///     to the node: <see cref="MigrationStorageRules" />): Proxmox, which does not know this choice yet, puts it in not_allowed_nodes
    ///     (Proxmox 9 also does it for a running VM).
    /// </summary>
    internal static (IReadOnlySet<string>? Allowed, IReadOnlyDictionary<string, IReadOnlyList<string>> Refusals) Constraints(
        PveMigratePrecondition precondition, IReadOnlyList<StorageSummary> storages, IEnumerable<string> nodes, string content = "images")
    {
        var refusals = ParseRefusals(precondition.NotAllowedNodes).ToDictionary(r => r.Node, r => r.Reasons, StringComparer.Ordinal);
        var localStorages = MigrationStorageRules.LocalStorageIds(precondition.LocalDisks);
        // "storage missing" refusal lifted by a possible target storage, VM stopped or running (Proxmox 9 also fills not_allowed_nodes
        // for a running VM: the local storage of the source missing on the target does not prevent copying the disks to the target's).
        // Stopped VM: offline copy, only to a storage of the same type as the source (a ZFS goes neither to NFS nor to RBD);
        // without one, the node stays refused, with a readable reason.
        var running = precondition.Running == 1;
        var storageOnly = StorageOnlyRefusals(precondition.NotAllowedNodes, localStorages).ToList();
        var lifted = storageOnly.Where(n => MigrationStorageRules.CanReceive(n, localStorages, storages, content, running)).ToList();
        foreach (var node in lifted)
            refusals.Remove(node);
        if (!running)
        {
            foreach (var node in storageOnly.Except(lifted))
            {
                refusals[node] = [string.Format(CultureInfo.CurrentCulture, Messages.Placement_StoppedLocalDisk,
                    ObjectList.Block(MigrationStorageRules.Missing(node, localStorages, storages)))];
            }

            var allowed = precondition.AllowedNodes?.ToHashSet(StringComparer.Ordinal);
            foreach (var node in lifted)
                allowed?.Add(node);
            return (allowed, refusals);
        }

        foreach (var node in nodes.Where(n => !refusals.ContainsKey(n)))
        {
            var missing = MigrationStorageRules.Missing(node, localStorages, storages);
            if (missing.Count > 0 && MigrationStorageRules.Targets(node, storages, content).Count == 0)
                refusals[node] = [string.Format(CultureInfo.CurrentCulture, Messages.Placement_StorageUnavailable, ObjectList.Block(missing))];
        }

        return (null, refusals);
    }

    /// <summary>
    ///     Nodes that Proxmox refuses for the sole reason "unavailable_storages", each being the storage of a local disk to copy:
    ///     a target storage (<c>targetstorage</c>) lifts this refusal.
    /// </summary>
    private static IEnumerable<string> StorageOnlyRefusals(JsonElement? notAllowed, IReadOnlyList<string> localStorages)
    {
        if (notAllowed is not { ValueKind: JsonValueKind.Object } element || localStorages.Count == 0)
            yield break;

        foreach (var node in element.EnumerateObject().Where(n => n.Value.ValueKind == JsonValueKind.Object))
        {
            var blocking = node.Value.EnumerateObject().Where(p => IsBlocking(p.Value)).ToList();
            if (blocking is [{ Name: "unavailable_storages", Value.ValueKind: JsonValueKind.Array } storagesProperty]
                && storagesProperty.Value.EnumerateArray().Select(v => PveJson.Text(v) ?? "").All(id => localStorages.Contains(id, StringComparer.Ordinal)))
                yield return node.Name;
        }
    }

    internal static IEnumerable<(string Node, IReadOnlyList<string> Reasons)> ParseRefusals(JsonElement? notAllowed)
    {
        if (notAllowed is not { ValueKind: JsonValueKind.Object } element)
            yield break;

        foreach (var node in element.EnumerateObject())
        {
            // Proxmox 9 lists every node, with an empty object when nothing blocks (the node is also in allowed_nodes):
            // only a filled-in reason (missing storage, missing resource...) is a refusal.
            var reasons = new List<string>();
            if (node.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in node.Value.EnumerateObject().Where(p => IsBlocking(p.Value)))
                {
                    var values = property.Value.ValueKind == JsonValueKind.Array
                        ? string.Join(", ", property.Value.EnumerateArray().Select(v => PveJson.Text(v) ?? v.GetRawText()))
                        : PveJson.Text(property.Value) ?? "";
                    reasons.Add(property.Name == "unavailable_storages"
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Placement_StorageUnavailable, ObjectList.Block(values))
                        : $"{property.Name} : {values}");
                }
            }
            else if (IsBlocking(node.Value))
                reasons.Add(Messages.Placement_NotAllowed);

            if (reasons.Count > 0)
                yield return (node.Name, reasons);
        }
    }

    /// <summary>Value that carries a reason: non-empty array or object, non-empty text, non-zero number, true.</summary>
    private static bool IsBlocking(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.GetArrayLength() > 0,
        JsonValueKind.Object => value.EnumerateObject().Any(),
        JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()) && value.GetString() != "0",
        JsonValueKind.Number => value.TryGetDouble(out var number) && number != 0,
        JsonValueKind.True => true,
        _ => false
    };
}
