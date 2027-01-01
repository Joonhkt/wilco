using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Waiting for a condition in a job step (node coming back, healthy Ceph, migration driven by HA), shared by the maintenance
///     assistant and the tools.
/// </summary>
internal sealed class JobWaiter(ISettingsService settings, TimeProvider time, INodeReachability reach)
{
    /// <summary>Starting probe of a node, to take before sending its shutdown or reboot (see <see cref="NodeStopWatch" />).</summary>
    public Task<NodeStopWatch> WatchAsync(string address, CancellationToken ct) =>
        NodeStopWatch.StartAsync(reach, time, address, TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeTimeoutSeconds))),
            (int)settings.GetInteger(MaintenanceSettings.StopProofFailures), ct);

    /// <summary>
    ///     Waits for a node to be PROVEN stopped, before the "maintenance.noeud.delai-arret" delay (<see cref="NodeRebootRules" />): no more
    ///     answer to the probe several times in a row, or uptime re-read shorter than before. An "offline" from the cluster or a read
    ///     that is impossible are not enough; as long as it answers with the same uptime, the step says "not stopped yet (running since… )".
    /// </summary>
    public Task WaitStoppedAsync(JobStepContext context, string node, long uptimeBefore, NodeStopWatch watch, Func<CancellationToken, Task<NodeSummary?>> read,
        CancellationToken stepToken)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeDownMinutes));
        return WaitAsync(context, limit, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_WaitDown_Timeout, node, (int)limit.TotalMinutes), async t =>
        {
            var summary = await read(t);
            var verdict = await watch.ObserveAsync(summary, uptimeBefore, t);
            return (NodeRebootRules.IsConfirmed(verdict), StopMessage(node, verdict, summary, watch));
        }, stepToken);
    }

    /// <summary>Sentence of the step waiting for the stop: the proof once it is observed, otherwise what is seen of the node.</summary>
    internal static string StopMessage(string node, NodeStopVerdict verdict, NodeSummary? summary, NodeStopWatch watch)
    {
        var culture = CultureInfo.CurrentCulture;
        return verdict switch
        {
            NodeStopVerdict.Stopped => string.Format(culture, Messages.Maintenance_WaitDown_DoneProbe, node, watch.FailuresToConfirm),
            NodeStopVerdict.Restarted => string.Format(culture, Messages.Maintenance_WaitDown_DoneUptime, node, DisplayFormat.Uptime(summary?.UptimeSeconds ?? 0)),
            _ when summary is { Online: true } => string.Format(culture, Messages.Maintenance_WaitDown_StillUp, node, DisplayFormat.Uptime(summary.UptimeSeconds)),
            _ when watch.Reached => string.Format(culture, Messages.Maintenance_WaitDown_Replies, node),
            _ => string.Format(culture, Messages.Maintenance_WaitDown_Waiting, node)
        };
    }

    /// <summary>Failed read because Proxmox does not answer (node rebooting): to be retried, without alarm.</summary>
    internal static bool IsTransient(ApiException ex) =>
        EntryDoorRules.IsTransient(ex.Code == ApiErrorCodes.ProxmoxUnreachable, (ex as ProxmoxApiException)?.ProxmoxStatus);

    /// <summary>Waiting state "Proxmox unreachable for now (X rebooting?): new attempt in N s".</summary>
    internal string Waiting(string? node)
    {
        return WaitingText(node, Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds)));
    }

    internal static string WaitingText(string? node, long seconds) =>
        node is null
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Proxmox_WaitingAny, seconds)
            : string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Proxmox_Waiting, node, seconds);

    /// <summary>
    ///     Waits for a condition to be true, re-reading it at a configurable interval ("maintenance.attente.intervalle"); the progress is
    ///     shown on the step. A failed read (node rebooting…) counts as "not yet". Beyond the delay, the step fails;
    ///     an interruption of the job stops it at once (nothing is being written during a wait).
    /// </summary>
    public async Task WaitAsync(JobStepContext context, TimeSpan limit, string timeout, Func<CancellationToken, Task<(bool Done, string Message)>> probe,
        CancellationToken stepToken, bool reportDone = true, WaitDeadline? clock = null, string? node = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stepToken, context.Interrupted);
        var ct = linked.Token;
        clock ??= new WaitDeadline(time.GetUtcNow(), limit);
        var shown = "";
        while (true)
        {
            (bool Done, string Message) state;
            try
            {
                state = await probe(ct);
            }
            catch (ApiException ex) when (ex.StatusCode != StatusCodes.Status404NotFound)
            {
                // Proxmox silent during a reboot: a calm text on screen, the technical error in the step output.
                if (IsTransient(ex))
                {
                    state = (false, Waiting(node));
                    await context.AppendOutputAsync([string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Proxmox_Detail, ex.Message)]);
                }
                else
                    state = (false, ex.Message);
            }

            if (state.Done)
            {
                if (reportDone && state.Message.Length > 0)
                    await context.ReportAsync(state.Message);
                return;
            }

            if (state.Message.Length > 0 && state.Message != shown)
            {
                shown = state.Message;
                await context.ReportAsync(state.Message);
            }

            if (clock.IsExpired(time.GetUtcNow()))
                throw ApiException.InvalidState(timeout + (state.Message.Length > 0 ? $" ({state.Message})" : ""));
            await Task.Delay(settings.PollInterval(), time, ct);
        }
    }
}

/// <summary>Answer to "this VM cannot leave": the choice, and the host of "move it anyway".</summary>
/// <remarks><c>HaBack</c>: the VM was taken out of HA in order to leave (service in error); put back with these options after the migration.</remarks>
internal sealed record MoveStuckAnswer(MoveStuckChoice Choice, string? Target = null, HaResourceOptions? HaBack = null);

/// <summary>What the person chose for a VM that cannot leave (see <see cref="MaintenanceStuckRules" />).</summary>
internal enum MoveStuckChoice
{
    MoveAnyway,
    ShutDown,

    /// <summary>Ignored: the VM stays powered on on its node, nothing is migrated or noted for the return.</summary>
    Ignore,

    /// <summary>Another node has the room under the reserve: the migration goes there on its own, without a question.</summary>
    Elsewhere,

    /// <summary>HA service in error: the VM leaves HA, goes to the same target, then returns under HA with the same options.</summary>
    LeftHa,

    /// <summary>The snapshots that held it back are deleted: the same migration again, to the same target.</summary>
    SnapshotsDeleted
}

/// <summary>
///     Target re-read just before an evacuation migration (the plan is only an estimate): node retained and its reservation, released
///     at the end of the step; null: the planned target (its refusal leads to the next node then to the question, as before).
/// </summary>
internal delegate Task<EvacuationTarget?> RetargetAsync(GuestSummary guest, string planned, CancellationToken ct);

/// <summary>The machine under the number is still the one of the launch, checked just before a migration order; false: it is not, the step has said so.</summary>
internal delegate Task<bool> SameGuestAsync(JobStepContext context, CancellationToken ct);

/// <summary>Node retained by the re-read; Dispose releases its reservation (the VM's RAM is then read on its node).</summary>
internal sealed class EvacuationTarget(string node, Action release) : IDisposable
{
    public string Node { get; } = node;

    public void Dispose() => release();
}

/// <summary>
///     RAM refusal from a target: another node that has the room (<paramref name="tried" />: nodes already refused), otherwise the question (the current
///     step waits for the answer) and the choice carried out: moved anyway (target), or powered off; "stop" interrupts the job.
/// </summary>
/// <remarks><c>failed</c>: the migration failed after its attempts (<paramref name="tried" />: the target tried), always the question.</remarks>
internal delegate Task<MoveStuckAnswer> StuckAnswerAsync(JobStepContext context, GuestSummary guest, IReadOnlyCollection<string> tried, string refusal,
    bool failed, CancellationToken ct);

/// <summary>
///     Step that moves a VM (evacuation of a node, return to its node), shared by the maintenance assistant and the Evacuate and
///     Reintegrate tools: without duplicate (<see cref="GuestMoveRules" />), migration audited by <see cref="IGuestOperationsService" />, evacuation
///     noted for the return.
/// </summary>
internal sealed class GuestMoveSteps(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IEvacuationRepository evacuations,
    ISettingsService settings,
    JobWaiter waiter,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    TimeProvider time)
{
    /// <summary>Gates of the migrations with local disks, one per drained node (datacenter|node): N copies at once, one less at each failure.</summary>
    private readonly AdaptiveGates _LocalDiskGates = new();

    /// <summary>
    ///     Move of a VM, without duplicate: already gone (evacuation) or already back (return) → nothing to do; a migration that HA
    ///     is already driving (HA maintenance, return to its preferred node) is waited for; otherwise, audited migration, followed to its real end.
    /// </summary>
    /// <param name="datacenter">Datacenter.</param>
    /// <param name="user">Requester.</param>
    /// <param name="node">Node drained (evacuation) or reintegrated (return).</param>
    /// <param name="vmId">VM.</param>
    /// <param name="label">Step label.</param>
    /// <param name="target">Planned destination node.</param>
    /// <param name="evacuate">Evacuation (otherwise return).</param>
    /// <param name="remember">Evacuation noted for the return (false: node removed from the cluster, nothing will come back).</param>
    /// <param name="moveAnyway">Evacuation or return: the person chose to move this VM anyway, the target's RAM reserve is ignored, never the
    /// safeguard ("maintenance.ram.garde-fou").</param>
    /// <param name="whenStuck">
    ///     Evacuation: the migration is refused for the target's RAM only; the question asked to the person (maintenance of a node). Without
    ///     it, the refusal makes the step fail.
    /// </param>
    /// <param name="localDiskParallelism">
    ///     Evacuation: number of migrations that copy local disks from this node at the same time at the start (0: no gate; the
    ///     others keep the parallelism of the subtask). One less at each failure due to load, down to 1.
    /// </param>
    /// <param name="silent">
    ///     Receives "name (VMID)" of each running VM that does not answer after its migration, for the job summary; null: only
    ///     told in the step.
    /// </param>
    /// <param name="arrivals">Evacuation: destination storage of the local disks per target node, chosen in the launch window.</param>
    /// <param name="refusal">
    ///     Reason why the preview was leaving it (VM taken back at launch): told in the title until the migration is sent, cleared as soon
    ///     as it starts (never "does not fit on any node" next to "answers on pve-demo3").
    /// </param>
    /// <param name="retarget">
    ///     Evacuation of a maintenance: target re-read just before the migration (node RAM read at that instant); not for a VM moved
    ///     anyway nor for a VM with local disks (their destination storage was chosen for the target of the plan).
    /// </param>
    /// <param name="sameGuest">Identity gate passed again just before each migration order; false: another machine under the number, left where it is.</param>
    public JobStep Move(DatacenterRecord datacenter, AppUser user, string node, int vmId, string label, string target, bool evacuate, bool remember = true,
        bool moveAnyway = false, StuckAnswerAsync? whenStuck = null, int localDiskParallelism = 0, System.Collections.Concurrent.ConcurrentBag<string>? silent = null,
        IReadOnlyDictionary<string, string>? arrivals = null, string? refusal = null, RetargetAsync? retarget = null, SameGuestAsync? sameGuest = null)
    {
        var shutDownInstead = false;
        // VM running at the start: after its migration, the step checks that it answers (a stopped VM has nothing to answer).
        var verify = false;
        // Evacuation noted: original storage of each local disk, read just before the migration ("Bring back" sends it back there).
        IReadOnlyList<EvacuatedDisk> local = [];
        return new JobStep(GuestMoveRules.Labeled(label, refusal), async (context, token) =>
        {
            var guest = await SettledGuestAsync(datacenter, vmId, context, token);
            if (GuestMoveRules.Decide(guest, node, evacuate) == GuestMoveDecision.AlreadyDone)
            {
                await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_AlreadyMoved, guest.Node));
                // Evacuation resumed after the switchover: the HA options left pending by leaving HA are put back, never silently.
                if (evacuate)
                {
                    using var pendingHeld = guests.HoldPutBack(datacenter.Id, vmId);
                    if (await guests.PendingPutBackAsync(datacenter.Id, vmId, token) is { } pending)
                        await PutBackAsync(datacenter, user, vmId, guest, pending, null, context);
                }

                return null;
            }

            // Return: the VM with the number must be the evacuated one, and its local disks must fit on the storage of the destination node; otherwise
            // it stays where it is, told as a warning, never migrated.
            if (!evacuate && await ReturnRefusalAsync(datacenter, node, vmId, guest, target, token) is { } refused)
            {
                shutDownInstead = true;
                context.Warn(refused);
                return null;
            }

            verify = guest.IsRunning;
            if (evacuate && guest.Type == GuestType.Qemu)
                local = EvacuationDiskRules.Local(await DisksAsync(datacenter, vmId, token), guest.Node, await inventory.GetStoragesAsync(datacenter, token));

            // Return to the reintegrated node: its maintenance (which brings it back) does not refuse it as a target. Evacuation: local disks sent
            // to a shared storage of the target.
            // Evacuation: the maintenance reserve (that of the plan), or none for a VM moved anyway.
            // Target re-read right now (reserved until the end of the step): the plan is only an estimate.
            using var picked = evacuate && !moveAnyway && local.Count == 0 && retarget is not null ? await retarget(guest, target, token) : null;
            var to = picked?.Node ?? target;
            var request = new MigrateRequest
            {
                TargetNode = to, Online = true, SharedStorage = evacuate, TargetStorage = evacuate ? arrivals?.GetValueOrDefault(to) : null,
                Reserve = moveAnyway ? MigrateReserve.GuardRail : !evacuate ? MigrateReserve.Placement : MigrateReserve.Maintenance
            };
            var oneAtATime = EvacuationRetry.OneAtATime(evacuate, local.Count);
            // Tools, without a local disk: the task is followed by the job, as before.
            if (!oneAtATime && whenStuck is null)
            {
                var (upid, sent, _) = await MigrateAsync(datacenter, user, vmId, guest, request, evacuate, whenStuck, context, token, arrivals, sameGuest);
                shutDownInstead = sent is null;
                return upid;
            }

            // Local disks copied: N migrations at once at the start, one less at each failure due to load (mirroring several VMs
            // saturates the disks, QEMU "got timeout"), down to 1.
            using var localDiskGate = oneAtATime && localDiskParallelism > 0 ? _LocalDiskGates.Join($"{datacenter.Id}|{node}", localDiskParallelism) : null;
            async Task EnterGateAsync()
            {
                if (localDiskGate is null || localDiskGate.TryEnter())
                    return;
                await context.ReportAsync(Messages.Maintenance_LocalDisks_Waiting);
                await localDiskGate.EnterAsync(token);
            }

            // Question to the person: the lock is released while they answer (the other copies of the node go through), then taken again.
            StuckAnswerAsync? ask = whenStuck is null
                ? null
                : async (c, g, tried, refusal, failed, ct) =>
                {
                    localDiskGate?.Exit();
                    try
                    {
                        return await whenStuck(c, g, tried, refusal, failed, ct);
                    }
                    finally
                    {
                        await EnterGateAsync();
                    }
                };
            await EnterGateAsync();
            // HA service in error: Proxmox would refuse the migration; the question right away, without an attempt doomed to fail.
            // Exit from HA already done (job resumed after a stop or a restart): options re-read from the database, migration then put back, without a question.
            using var held = guests.HoldPutBack(datacenter.Id, vmId);
            var haBack = await guests.PendingPutBackAsync(datacenter.Id, vmId, token);
            var asked = haBack is not null;
            string? lastUpid = null;
            if (!asked && ask is not null && HaRepairRules.InError(guest.HaState))
            {
                asked = true;
                var first = await ask(context, guest, [to], HaRepairRules.Reason, true, token);
                if (first.Choice is MoveStuckChoice.ShutDown or MoveStuckChoice.Ignore)
                {
                    shutDownInstead = true;
                    return null;
                }

                haBack = first.HaBack;
            }

            try
            {
                // Maintenance: a failed task is run again up to the number of attempts (except certain refusal), then the question, once.
                var attempts = whenStuck is null ? 1 : Math.Max(1, settings.GetInteger(MaintenanceSettings.MigrationAttempts));
                for (var attempt = 1;; attempt++)
                {
                    // Backup started during the evacuation: its end is awaited, same target, without a useless attempt elsewhere.
                    if (evacuate)
                        await WaitBackupLockAsync(datacenter, vmId, $"{guest.Name} ({vmId})", request.TargetNode, context, token);
                    var (upid, sent, arrival) = await MigrateAsync(datacenter, user, vmId, guest, request, evacuate, ask, context, token, arrivals, sameGuest);
                    lastUpid = upid ?? lastUpid;
                    if (upid is null || sent is null)
                    {
                        shutDownInstead = sent is null;
                        return upid;
                    }

                    if (sent.TargetNode != target || refusal is not null)
                    {
                        await context.RenameAsync(label.Replace($"→ {target}", $"→ {sent.TargetNode}", StringComparison.Ordinal)
                                                  + (arrival is null ? "" : string.Format(CultureInfo.CurrentCulture, Messages.Migration_DisksOn, arrival)));
                    }

                    // VM under HA: Proxmox has the migration carried out by HA (root@pam); it is indeed the one requested here.
                    if (HaEvacuationRules.Managed(guest))
                        await context.ReportAsync(Messages.Maintenance_Migrate_ByHa);
                    await context.FollowAsync(upid);
                    var task = await tracker.WaitAsync(upid, token);
                    // Skipped during the migration: the stopped task is neither a failed attempt nor run again.
                    context.ThrowIfPassed();
                    if (task.State != TaskState.Error)
                    {
                        if (attempt > 1)
                            await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Migrate_Succeeded, attempt));
                        return upid;
                    }

                    var reason = task.ExitStatus ?? "";
                    var retry = EvacuationRetry.Retry(task.State, reason, attempt, attempts);
                    if (retry && localDiskGate is not null && EvacuationRetry.LowersParallelism(reason))
                    {
                        // Failure due to load, new attempt: one slot less for the following ones, the VM takes its turn again.
                        var before = localDiskGate.Capacity;
                        var capacity = localDiskGate.Lower();
                        if (capacity != before)
                            await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_Lowered, capacity, guest.Name,
                                EvacuationRetry.Short(reason, 60)));
                        localDiskGate.Exit();
                        await EnterGateAsync();
                    }

                    if (retry)
                    {
                        await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Migrate_Attempt, attempt + 1, attempts,
                            EvacuationRetry.Short(reason)));
                    }
                    else
                    {
                        // Last attempt, or certain refusal: the question with three choices (once); without it, the step fails with the Proxmox reason.
                        // Without a question: the step returns the failed task, the job follow-up ends it like the others (Proxmox reason,
                        // "Retry" of a lost task).
                        if (ask is null || asked)
                            return upid;
                        asked = true;
                        var answer = await ask(context, guest, [sent.TargetNode], reason, true, token);
                        if (answer.Choice is MoveStuckChoice.ShutDown or MoveStuckChoice.Ignore)
                        {
                            shutDownInstead = true;
                            return null;
                        }

                        haBack ??= answer.HaBack;
                        // Another node chosen: the destination storage is that node's, never that of the previous node.
                        sent = answer.Choice is MoveStuckChoice.LeftHa or MoveStuckChoice.SnapshotsDeleted
                            ? sent
                            : sent with
                            {
                                TargetNode = answer.Target ?? sent.TargetNode, Reserve = MigrateReserve.GuardRail,
                                TargetStorage = answer.Target is { } other && sent.SharedStorage ? arrivals?.GetValueOrDefault(other) : sent.TargetStorage
                            };
                    }

                    // Time for Proxmox to clean up: the VM back on the source, without a migration lock.
                    if (await SettledOnSourceAsync(datacenter, vmId, node, context, token) is { } elsewhere)
                    {
                        await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_AlreadyMoved, elsewhere));
                        return null;
                    }

                    request = sent;
                }
            }
            finally
            {
                // Exit from HA in order to leave: put back AFTER the migration (successful or not), on the node where the VM is, same options; a failed
                // put-back makes the step fail with the recovery command (the VM is no longer under HA, never silently).
                if (haBack is not null)
                    await PutBackAsync(datacenter, user, vmId, guest, haBack, lastUpid, context);
            }
        }, NotedAsync)
        {
            Pass = GuestPass(datacenter, vmId, label, (where, ct) => GuestMoveRules.Arrived(where, node, evacuate) ? NotedAsync(ct) : Task.CompletedTask),
            Verify = (context, token) => verify && !shutDownInstead ? RespondsAsync(datacenter, vmId, silent, context, token) : Task.CompletedTask
        };

        // Evacuation noted (or return observed): after the migration, or when a "skipped" migration still went through.
        async Task NotedAsync(CancellationToken token)
        {
            if (shutDownInstead)
                return;
            if (!evacuate)
            {
                await evacuations.MarkReturnedAsync(datacenter.Id, vmId, token);
                return;
            }

            if (!remember)
                return;

            // Noted for the return, with the node where it really is (HA may have placed it elsewhere than planned), and the local disks
            // copied onto another storage.
            // Name and creation of the VM noted too: on return, a number taken over by another VM is never migrated.
            inventory.Invalidate(datacenter.Id);
            var current = (await inventory.GetGuestsAsync(datacenter, token)).FirstOrDefault(g => g.VmId == vmId);
            var now = current?.Node ?? target;
            var moved = local.Count > 0 ? EvacuationDiskRules.Moved(local, await DisksAsync(datacenter, vmId, token)) : [];
            var identity = current is null ? null : new EvacuatedIdentity(current.Name, await guests.GetCreatedAtAsync(datacenter.Id, vmId, token));
            await evacuations.AddAsync(datacenter.Id, node, vmId, now, user.Email, token, moved, identity);
        }
    }

    /// <summary>
    ///     VM locked by a backup: wait for its end (inventory read, at the polling pace), at most
    ///     "maintenance.migration.attente-sauvegarde"; told in one line, then the migration starts (even beyond it: it follows its attempts).
    /// </summary>
    private async Task WaitBackupLockAsync(DatacenterRecord datacenter, int vmId, string name, string target, JobStepContext context, CancellationToken ct)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.BackupLockWaitMinutes));
        var pause = settings.PollInterval();
        var started = time.GetUtcNow();
        var waited = false;
        while (true)
        {
            inventory.Invalidate(datacenter.Id);
            var lockName = (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == vmId)?.Lock;
            var elapsed = time.GetUtcNow() - started;
            switch (MaintenanceFrictionRules.BackupLock(lockName, elapsed, limit))
            {
                case BackupLockStep.Migrate:
                    if (waited)
                        await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_BackupLock_Waited, name, Durations.Format(elapsed), target));
                    return;
                case BackupLockStep.GiveUp:
                    await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_BackupLock_TooLong, name, Durations.Format(elapsed)));
                    return;
            }

            if (!waited)
                await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_BackupLock_Waiting, name));
            waited = true;
            await Task.Delay(pause, time, ct);
        }
    }

    /// <summary>
    ///     After a migration: the VM is seen running on its new node (status/current, read-only), wait bounded by
    ///     "maintenance.migration.verification". It answers: the step says so; otherwise it ends "with warning" and the VM is noted in
    ///     <paramref name="silent" />.
    /// </summary>
    private async Task RespondsAsync(DatacenterRecord datacenter, int vmId, System.Collections.Concurrent.ConcurrentBag<string>? silent, JobStepContext context,
        CancellationToken ct)
    {
        var limit = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.AfterMoveWaitSeconds));
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.LogRefreshSeconds)));
        var started = time.GetUtcNow();
        string name = vmId.ToString(CultureInfo.InvariantCulture), where = "";
        string? seen = null;
        while (true)
        {
            try
            {
                inventory.Invalidate(datacenter.Id);
                var guest = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
                (name, where) = ($"{guest.Guest.Name} ({vmId})", guest.Guest.Node);
                var status = await clients.CreateReader(datacenter).GetAsync<PveGuestStatus>($"{guest.Path}/status/current", ct: ct);
                seen = status.QmpStatus is { Length: > 0 } qmp && status.Status == "running" ? qmp : status.Status;
                if (GuestMoveRules.Responds(status.Status, status.QmpStatus))
                {
                    await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Migrate_Responds, name, where));
                    return;
                }
            }
            catch (ApiException ex) when (ex.Code != ApiErrorCodes.DatacenterLocked)
            {
                seen = null;
            }

            if (time.GetUtcNow() - started >= limit)
                break;
            await Task.Delay(pause, time, ct);
        }

        silent?.Add(name);
        // Cleared if a following check sees it running (final check of the return): no "with warnings" end for nothing.
        context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Migrate_Silent, name, string.IsNullOrEmpty(where) ? "?" : where,
            seen is null ? Messages.Maintenance_State_Unknown : string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_State_Known, seen)), JobRules.GuestSilentKind(vmId));
    }

    // --- "Skip": the VM or the disk stays where it is (JobPassRules)

    /// <summary>"Skip" a migration: pending, nothing is run; in progress, the task is stopped and the VM waited for, settled on its source;
    ///     <c>settled</c> receives the node where it is settled (a migration stopped too late may have gone through).
    /// </summary>
    public JobStepPass GuestPass(DatacenterRecord datacenter, int vmId, string label, Func<string, CancellationToken, Task>? settled = null) =>
        new(JobPassKind.Guest, async ct =>
        {
            try
            {
                inventory.Invalidate(datacenter.Id);
                var guest = (await inventory.FindGuestAsync(datacenter.Id, vmId, ct)).Guest;
                return new JobPassPlace(guest.Name, guest.Node);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new JobPassPlace(label, Messages.Jobs_Pass_Unknown);
            }
        })
        {
            Stop = (upid, pass, ct) => StopTaskAsync(datacenter, upid, pass, ct),
            Cleaned = (upid, ct) => CleanedAsync(datacenter, upid, ct),
            Settle = async (pass, ct) =>
            {
                inventory.Invalidate(datacenter.Id);
                var guest = (await inventory.FindGuestAsync(datacenter.Id, vmId, ct)).Guest;
                var source = guest.Node;
                // Migration driven by HA: if HA still holds the VM in "migrate", the reverse request brings it back to its source.
                if (HaEvacuationRules.Managed(guest) && guest.HaState is "migrate" or "relocate")
                    await HaBackAsync(datacenter, guest, source, pass, ct);
                var where = await SettledOnSourceAsync(datacenter, vmId, source, pass.Step, ct) ?? source;
                if (settled is not null)
                    await settled(where, ct);
                return new JobPassPlace(guest.Name, where);
            }
        };

    /// <summary>"Skip" the move of a disk: in progress, the task is stopped and the disk waited for, settled (without lock) on its storage.</summary>
    public JobStepPass DiskPass(DatacenterRecord datacenter, int vmId, string name, string diskKey) =>
        new(JobPassKind.Disk, ct => DiskPlaceAsync(datacenter, vmId, name, diskKey, ct))
        {
            Stop = (upid, pass, ct) => StopTaskAsync(datacenter, upid, pass, ct),
            Cleaned = (upid, ct) => CleanedAsync(datacenter, upid, ct),
            Settle = async (pass, ct) =>
            {
                var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.HaMoveMinutes));
                await waiter.WaitAsync(pass.Step, limit, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaMove_Timeout, vmId, (int)limit.TotalMinutes),
                    async t =>
                    {
                        inventory.Invalidate(datacenter.Id);
                        var guest = (await inventory.FindGuestAsync(datacenter.Id, vmId, t)).Guest;
                        return string.IsNullOrEmpty(guest.Lock) ? (true, "") : (false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Migrate_Settling, guest.Node));
                    }, ct, reportDone: false);
                return await DiskPlaceAsync(datacenter, vmId, name, diskKey, ct);
            }
        };

    private async Task<JobPassPlace> DiskPlaceAsync(DatacenterRecord datacenter, int vmId, string name, string diskKey, CancellationToken ct)
    {
        var subject = string.Format(CultureInfo.CurrentCulture, Messages.Jobs_Pass_DiskOf, diskKey, name);
        try
        {
            return new JobPassPlace(subject, (await DisksAsync(datacenter, vmId, ct)).FirstOrDefault(d => d.Key == diskKey)?.Storage ?? Messages.Jobs_Pass_Unknown);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new JobPassPlace(subject, Messages.Jobs_Pass_Unknown);
        }
    }

    /// <summary>
    ///     Stops the running Proxmox task (DELETE nodes/{nœud}/tasks/{upid}): write under the arming veto, in the name of the person who
    ///     skips, audited on success as on failure. A refusal is raised: nothing was skipped, the step continues.
    /// </summary>
    private async Task StopTaskAsync(DatacenterRecord datacenter, string upid, JobPassContext pass, CancellationToken ct)
    {
        if (!Upid.TryParse(upid, out var parsed))
            throw ApiException.InvalidState(Messages.Jobs_Pass_NotPassable);
        try
        {
            await clients.CreateWriter(datacenter, pass.By).DeleteAsync($"nodes/{Uri.EscapeDataString(parsed.Node)}/tasks/{Uri.EscapeDataString(upid)}", ct: ct);
            await pass.AuditAsync(AuditDetail.Of(nameof(Messages.AuditText_Job_PassStop), upid), true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await pass.AuditAsync(AuditDetail.Failure(AuditDetail.Of(nameof(Messages.AuditText_Job_PassStopFailed), upid), ex.Message), false);
            throw;
        }
    }

    /// <summary>Reverse HA request (migration to the source) for a VM that HA still holds in migration: without useful effect, never a failure.</summary>
    private async Task HaBackAsync(DatacenterRecord datacenter, GuestSummary guest, string source, JobPassContext pass, CancellationToken ct)
    {
        var sid = (guest.Type == GuestType.Lxc ? "ct:" : "vm:") + guest.VmId.ToString(CultureInfo.InvariantCulture);
        try
        {
            await clients.CreateWriter(datacenter, pass.By).PostAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}/migrate",
                [new KeyValuePair<string, string?>("node", source)], ct);
            await pass.AuditAsync(AuditDetail.Of(nameof(Messages.AuditText_Job_PassHaBack), sid, source), true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Network, refusal: audited, the skipped step continues (waiting for the VM to settle).
            await pass.AuditAsync(AuditDetail.Failure(AuditDetail.Of(nameof(Messages.AuditText_Job_PassHaBack), sid, source), ex.Message), false);
        }
    }

    /// <summary>Does the log of the stopped task say that Proxmox cleaned up the target? Read-only; unreadable: no.</summary>
    private async Task<bool> CleanedAsync(DatacenterRecord datacenter, string upid, CancellationToken ct)
    {
        if (!Upid.TryParse(upid, out var parsed))
            return false;
        try
        {
            var log = await clients.CreateReader(datacenter).GetAsync<List<PveTaskLogLine>>(
                $"nodes/{Uri.EscapeDataString(parsed.Node)}/tasks/{Uri.EscapeDataString(upid)}/log", new Dictionary<string, string?> { ["limit"] = settings.GetInteger(MaintenanceSettings.TaskLogLines).ToString(CultureInfo.InvariantCulture) }, ct);
            return JobPassRules.CleanupSignalled(log.Select(l => l.T ?? ""));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Put back under HA after a VM leaves: the same options, on the node where it is; with <paramref name="lastUpid" />, the migration
    ///     task and its lock are finished first (job stopped during the migration: otherwise HA takes the VM back on the source). A failed
    ///     put-back is told with its recovery command (the VM is no longer under HA, never silently).
    /// </summary>
    private async Task PutBackAsync(DatacenterRecord datacenter, AppUser user, int vmId, GuestSummary guest, HaResourceOptions options, string? lastUpid,
        JobStepContext context)
    {
        if (lastUpid is not null)
            await SettledBeforePutBackAsync(datacenter, vmId, lastUpid, context);
        var still = await guests.PutBackUnderHaAsync(datacenter.Id, vmId, options, user, CancellationToken.None);
        await context.ReportAsync(still ?? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaError_Back, $"{guest.Name} ({vmId})"));
    }

    /// <summary>
    ///     Before a put-back under HA: end of the migration task and no more lock, at most "HaMoveMinutes", without the token or the stop of the job
    ///     (<see cref="HaPutBackFlow.SettleAsync" />); delay passed or read failed: the put-back is attempted anyway (refused by the lock, it
    ///     gives the command and stays in Health).
    /// </summary>
    private async Task SettledBeforePutBackAsync(DatacenterRecord datacenter, int vmId, string upid, JobStepContext context)
    {
        var minutes = (int)settings.GetInteger(MaintenanceSettings.HaMoveMinutes);
        // Task unknown to this process (job resumed after a restart): no more waiting for its end, the VM lock tells it.
        await HaPutBackFlow.SettleAsync(async t =>
        {
            try
            {
                await tracker.WaitAsync(upid, t);
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                await context.ReportAsync(ex.Message);
            }
        }, async t =>
            {
                inventory.Invalidate(datacenter.Id);
                var guest = (await inventory.GetGuestsAsync(datacenter, t)).FirstOrDefault(g => g.VmId == vmId)
                            ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, vmId, datacenter.Name));
                return string.IsNullOrEmpty(guest.Lock) && !GuestMoveRules.Moving(guest);
            }, message => context.ReportAsync(EvacuationRetry.Short(message)),
            string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaMove_Timeout, vmId, minutes), TimeSpan.FromMinutes(minutes),
            (d, t) => Task.Delay(d, time, t), settings.PollInterval());
    }

    /// <summary>
    ///     Between two attempts: waits for the VM to be settled again (no lock, no HA migration in progress); returns its node if it is no longer
    ///     on <paramref name="source" /> (the migration ended up going through), null otherwise.
    /// </summary>
    private async Task<string?> SettledOnSourceAsync(DatacenterRecord datacenter, int vmId, string source, JobStepContext context, CancellationToken ct)
    {
        GuestSummary? guest = null;
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.HaMoveMinutes));
        await waiter.WaitAsync(context, limit, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaMove_Timeout, vmId, (int)limit.TotalMinutes), async t =>
        {
            inventory.Invalidate(datacenter.Id);
            guest = (await inventory.GetGuestsAsync(datacenter, t)).FirstOrDefault(g => g.VmId == vmId)
                    ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, vmId, datacenter.Name));
            return string.IsNullOrEmpty(guest.Lock) && !GuestMoveRules.Moving(guest)
                ? (true, "")
                : (false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Migrate_Settling, guest.Node));
        }, ct, reportDone: false);
        return guest!.Node == source ? null : guest.Node;
    }

    /// <summary>
    ///     Identity gate of moves that nothing else confirms (Tools, node removal): the machines of these numbers, taken now; another one at the
    ///     time of the order: the step fails, nothing is migrated.
    /// </summary>
    public async Task<Func<int, SameGuestAsync>> ConfirmAsync(DatacenterRecord datacenter, IReadOnlyCollection<int> vmIds, CancellationToken ct)
    {
        var targets = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => vmIds.Contains(g.VmId))
            .Select(g => new GuestTarget { DatacenterId = datacenter.Id, VmId = g.VmId, Name = g.Name }).ToDictionary(t => t.VmId);
        var gate = await guests.ConfirmShownAsync([.. targets.Values], ct, harmless: true);
        return vmId => async (_, token) =>
        {
            if (targets.TryGetValue(vmId, out var target))
                await gate.PassAsync(target, token);
            return true;
        };
    }

    /// <summary>
    ///     Migration (evacuation) or return, audited. Refusal for a target's RAM only during an evacuation: the next node that has the
    ///     room is used on its own (line "→ node (node refused: not enough RAM)"), otherwise the question. Returns the UPID and the request sent;
    ///     null request: the VM was powered off instead.
    /// </summary>
    private async Task<(string? Upid, MigrateRequest? Sent, string? Arrival)> MigrateAsync(DatacenterRecord datacenter, AppUser user, int vmId, GuestSummary guest,
        MigrateRequest request, bool evacuate, StuckAnswerAsync? whenStuck, JobStepContext context, CancellationToken ct,
        IReadOnlyDictionary<string, string>? arrivals = null, SameGuestAsync? sameGuest = null)
    {
        var tried = new List<string>();
        while (true)
        {
            // Before each order: hours may have gone by since the launch (question, other migrations), the number may be another machine's.
            if (sameGuest is not null && !await sameGuest(context, ct))
                return (null, null, null);
            try
            {
                var result = evacuate
                    ? await guests.MigrateAsync(datacenter.Id, vmId, request, user, ct)
                    : await guests.ReturnToNodeAsync(datacenter.Id, vmId, request, user, ct);
                if (result.Arrival is { } arrival)
                    await context.RenameAsync($"{guest.Name} ({vmId}) {guest.Node} → {request.TargetNode}"
                                              + string.Format(CultureInfo.CurrentCulture, Messages.Migration_DisksOn, arrival));
                return (result.Upid, request, result.Arrival);
            }
            catch (MigrationRamRefusedException) when (request.Reserve == MigrateReserve.GuardRail)
            {
                // Safeguard: even "anyway", nothing goes beyond it; told in the step, the VM is not moved.
                var stopped = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_GuardRail_Stopped,
                    settings.GetInteger(MaintenanceSettings.RamGuardPercent), request.TargetNode, $"{guest.Name} ({vmId})");
                await context.ReportAsync(stopped);
                throw new MaintenanceGuardRailException(stopped);
            }
            catch (ApiException refused) when (evacuate && whenStuck is not null
                                               && (refused is MigrationRamRefusedException && request.Reserve != MigrateReserve.None
                                                   || refused is MigrationSnapshotsRefusedException && !HaRepairRules.InError(guest.HaState)))
            {
                // No more room under the reserve although the plan announced some: another node that has it, otherwise the question from before the launch.
                // Snapshot taken since the checks: no other node would take it either, the question at once.
                if (!tried.Contains(request.TargetNode))
                    tried.Add(request.TargetNode);
                var answer = await whenStuck(context, guest, tried, refused.Message, refused is MigrationSnapshotsRefusedException, ct);
                switch (answer.Choice)
                {
                    case MoveStuckChoice.SnapshotsDeleted:
                        // The same migration again, to the same target.
                        break;
                    case MoveStuckChoice.ShutDown:
                    case MoveStuckChoice.Ignore:
                        // Powered off during the update (already done by the answer) or ignored: it does not leave, nothing is noted for the return.
                        return (null, null, null);
                    case MoveStuckChoice.Elsewhere:
                        request = request with { TargetNode = answer.Target!, TargetStorage = request.SharedStorage ? arrivals?.GetValueOrDefault(answer.Target!) : null };
                        break;
                    default:
                        request = request with
                        {
                            TargetNode = answer.Target ?? request.TargetNode, Reserve = MigrateReserve.GuardRail,
                            TargetStorage = answer.Target is { } other && request.SharedStorage ? arrivals?.GetValueOrDefault(other) : request.TargetStorage
                        };
                        break;
                }
            }
        }
    }

    /// <summary>
    ///     Return of a VM: reason not to migrate it, null if it goes. Number taken over by another VM since the evacuation
    ///     : the noted return is forgotten. Local disks without room on the storage of the same name on the target: the note stays,
    ///     the VM can come back once room has been made.
    /// </summary>
    private async Task<string?> ReturnRefusalAsync(DatacenterRecord datacenter, string node, int vmId, GuestSummary guest, string target, CancellationToken ct)
    {
        if ((await evacuations.PendingAsync(datacenter.Id, node, ct)).FirstOrDefault(r => r.VmId == vmId) is { } record && !await SameVmAsync(datacenter, record, guest, ct))
        {
            await evacuations.ForgetAsync(datacenter.Id, vmId, ct, throughId: record.Id);
            return string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Return_OtherVm, guest.Name, vmId, node);
        }

        if (guest.Type != GuestType.Qemu)
            return null;
        inventory.Invalidate(datacenter.Id);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var bytes = EvacuationDiskRules.LocalBytes(await DisksAsync(datacenter, vmId, ct), guest.Node, storages);
        return EvacuationDiskRules.ReturnRoom([(vmId, bytes)], target, storages).GetValueOrDefault(vmId) is { } missing
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Return_NoRoom, missing.Storage, target, DisplayFormat.Bytes(missing.Free),
                DisplayFormat.Bytes(missing.Needed), $"{guest.Name} ({vmId})", guest.Node)
            : null;
    }

    /// <summary>The VM carrying the number is indeed that of the evacuation note (name, creation re-read in its configuration).</summary>
    public async Task<bool> SameVmAsync(DatacenterRecord datacenter, EvacuationRecord record, GuestSummary guest, CancellationToken ct) =>
        record.SameVm(guest.Name, await guests.GetCreatedAtAsync(datacenter.Id, record.VmId, ct));

    /// <summary>Is the VM with the number the evacuated one, and if not is it proven (creation dates) or only assumed (name)?</summary>
    public async Task<(bool Same, bool ProvedOther)> IdentityAsync(DatacenterRecord datacenter, EvacuationRecord record, GuestSummary guest, CancellationToken ct)
    {
        var created = await guests.GetCreatedAtAsync(datacenter.Id, record.VmId, ct);
        return (record.SameVm(guest.Name, created), record.ProvedOther(created));
    }

    /// <summary>
    ///     What "Bring back" will do with the evacuated disks of a VM (plan shown before starting): sent back to its original storage on node
    ///     <paramref name="node" />, already back, or left with the reason. Configuration and storages re-read.
    /// </summary>
    public async Task<IReadOnlyList<EvacuatedDiskPlan>> ReturnDisksAsync(DatacenterRecord datacenter, string node, EvacuationRecord record, CancellationToken ct)
    {
        if (record.Disks.Count == 0)
            return [];
        var disks = await DisksAsync(datacenter, record.VmId, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        return record.Disks.Select(d => EvacuationDiskRules.Plan(d, disks, node, storages)).OfType<EvacuatedDiskPlan>().ToList();
    }

    /// <summary>
    ///     Closing step of "Bring back": the evacuated disk sent back to its original storage (audited move, source deleted),
    ///     once the VM is back on <paramref name="node" />. Storage absent, without room, or VM not back: the disk stays where it is,
    ///     the step says so as a warning, never a failure.
    /// </summary>
    public JobStep ReturnDisk(DatacenterRecord datacenter, AppUser user, string node, EvacuationRecord record, string name, EvacuatedDisk disk) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_DiskBack_Step, name, record.VmId, disk.Disk, disk.Storage), async (context, token) =>
        {
            var vmId = record.VmId;
            inventory.Invalidate(datacenter.Id);
            var guest = (await inventory.FindGuestAsync(datacenter.Id, vmId, token)).Guest;
            // Number taken over by another VM: never a disk of that one moved.
            if (!await SameVmAsync(datacenter, record, guest, token))
            {
                context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Return_OtherVm, guest.Name, vmId, node));
                return null;
            }

            var disks = await DisksAsync(datacenter, vmId, token);
            var from = disks.FirstOrDefault(d => d.Key == disk.Disk)?.Storage ?? "";
            if (guest.Node != node)
            {
                context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_DiskBack_NotBack, guest.Name, node, disk.Disk, from));
                return null;
            }

            switch (EvacuationDiskRules.Plan(disk, disks, node, await inventory.GetStoragesAsync(datacenter, token)))
            {
                case null:
                    return null;
                case { Verdict: EvacuatedDiskVerdict.Back } back:
                    await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_DiskBack_Already, back.Disk, back.To));
                    return null;
                case { Verdict: EvacuatedDiskVerdict.Leave } left:
                    context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_DiskBack_Left, left.Disk, left.From, left.Reason));
                    return null;
                default:
                    var moved = await guests.MoveDiskAsync(datacenter.Id, vmId, new MoveDiskRequest { Disk = disk.Disk, TargetStorage = disk.Storage }, user, token);
                    return context.Moved(moved);
            }
        }) { Closing = true, Pass = DiskPass(datacenter, record.VmId, name, disk.Disk) };

    /// <summary>
    ///     Maintenance of all nodes: the local disk of each chosen stopped VM (VM → shared storage) moved to that storage, one
    ///     disk per step (audited move, source deleted), before the first server. Re-read at the step: VM restarted since, disk
    ///     already moved, or storage without room (margin of <see cref="DiskMovePlanner.Fits" />): the disk stays where it is, as a warning,
    ///     never a failure (the VM then stays on its node, as if "Leave" had been chosen).
    /// </summary>
    public async Task<IReadOnlyList<JobStep>> LocalDiskMovesAsync(DatacenterRecord datacenter, AppUser user, IReadOnlyDictionary<int, string> targets,
        IReadOnlyList<GuestIdentity> confirmed, CancellationToken ct)
    {
        var steps = new List<JobStep>();
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var planned = new List<(int VmId, string Storage, GuestSummary Guest, IReadOnlyList<EvacuatedDisk> Local)>();
        foreach (var (vmId, storage) in targets.OrderBy(t => t.Key))
        {
            var guest = (await inventory.FindGuestAsync(datacenter.Id, vmId, ct)).Guest;
            planned.Add((vmId, storage, guest, EvacuationDiskRules.Local(await DisksAsync(datacenter, vmId, ct), guest.Node, storages)));
        }

        // Identity gate: each VM under the name seen at the validation of the assistant (markers kept with the job, resumption included), otherwise
        // that of the launch of the phase; rechecked just before the move of its disk (source deleted).
        var shown = confirmed.Where(c => c.DatacenterId == datacenter.Id).ToDictionary(c => c.VmId);
        var gate = await guests.ConfirmShownAsync([.. planned.Where(p => p.Local.Count > 0)
            .Select(p => new GuestTarget { DatacenterId = datacenter.Id, VmId = p.VmId, Name = shown.GetValueOrDefault(p.VmId)?.Name ?? p.Guest.Name })], ct);
        foreach (var (vmId, storage, guest, local) in planned)
            steps.AddRange(local.Select(disk => LocalDiskMove(datacenter, user, gate, shown.GetValueOrDefault(vmId), vmId, shown.GetValueOrDefault(vmId)?.Name ?? guest.Name,
                disk.Disk, storage)));
        return steps;
    }

    private JobStep LocalDiskMove(DatacenterRecord datacenter, AppUser user, IGuestGate gate, GuestIdentity? confirmed, int vmId, string name, string diskKey,
        string storage) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MoveStep, diskKey, name, storage), async (context, token) =>
        {
            inventory.Invalidate(datacenter.Id);
            try
            {
                // Markers from the validation of the assistant (creation included): a VM recreated under the number since, even after an API stop, is refused.
                if (await guests.EnsureSameGuestAsync(confirmed, token) == GuestIdentityMatch.Gone)
                {
                    await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MoveGone, name));
                    return null;
                }

                await gate.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = vmId, Name = name }, token);
            }
            catch (ApiException ex)
            {
                // Another machine under the number (or the VM gone): its disk is never moved; the VM stays on its node, as with "Leave".
                context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MoveOtherVm, name, vmId, ex.Message));
                return null;
            }

            var guest = (await inventory.FindGuestAsync(datacenter.Id, vmId, token)).Guest;
            if (guest.IsRunning)
            {
                context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MoveRunning, name));
                return null;
            }

            var disk = (await DisksAsync(datacenter, vmId, token)).FirstOrDefault(d => d.Key == diskKey);
            if (disk is not { Storage: { } from } || from == storage)
            {
                await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MoveGone, name));
                return null;
            }

            var target = (await inventory.GetStoragesAsync(datacenter, token)).FirstOrDefault(s => s.Node == guest.Node && s.Storage == storage && s.Active);
            var size = disk.SizeBytes ?? 0;
            if (target is null || !DiskMovePlanner.Fits(target, size))
            {
                context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MoveLeft, name, storage,
                    DisplayFormat.Bytes(target is null ? 0 : DiskMovePlanner.Free(target)), DisplayFormat.Bytes(size)));
                return null;
            }

            // Gate passed again just before the action (the reads and the storage room took time): same machine as at launch.
            await gate.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = vmId, Name = name }, token);
            var moved = await guests.MoveDiskAsync(datacenter.Id, vmId, new MoveDiskRequest { Disk = diskKey, TargetStorage = storage }, user, token);
            return context.Moved(moved);
        }) { Pass = DiskPass(datacenter, vmId, name, diskKey) };

    /// <summary>Disks of the VM, read from its configuration (node where it is).</summary>
    public async Task<IReadOnlyList<GuestDisk>> DisksAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
        var raw = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct);
        return GuestConfigParser.Parse(context.Guest.Type, PveJson.TextMap(raw)).Disks;
    }

    /// <summary>
    ///     VM re-read (cache invalidated); as long as HA is moving it, wait ("maintenance.ha.delai" delay), saying whether it is really migrating
    ///     (lock or migration task) or only waiting in the HA queue.
    /// </summary>
    private async Task<GuestSummary> SettledGuestAsync(DatacenterRecord datacenter, int vmId, JobStepContext context, CancellationToken ct)
    {
        GuestSummary? guest = null;
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.HaMoveMinutes));
        await waiter.WaitAsync(context, limit, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaMove_Timeout, vmId, (int)limit.TotalMinutes), async t =>
        {
            inventory.Invalidate(datacenter.Id);
            guest = (await inventory.GetGuestsAsync(datacenter, t)).FirstOrDefault(g => g.VmId == vmId)
                    ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, vmId, datacenter.Name));
            if (!GuestMoveRules.Moving(guest))
                return (true, "");
            var task = guest.Lock != "migrate" && await MigrationTaskAsync(datacenter, vmId, t);
            return (false, GuestMoveRules.Migrating(guest, task) ? Messages.Maintenance_HaMove_Waiting : Messages.Maintenance_HaMove_Queued);
        }, ct, reportDone: false);
        return guest!;
    }

    /// <summary>A migration task of the VM is running on the cluster (cluster/tasks, read only if the VM does not have the lock).</summary>
    private async Task<bool> MigrationTaskAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct) =>
        (await clients.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct))
        .Any(t => GuestMoveRules.MigrationTask(t.Type, t.Id, vmId, string.IsNullOrEmpty(t.Status) && t.EndTime is null or 0));
}

/// <summary>
///     "HA maintenance of a node" steps, shared by the maintenance assistant (Put into maintenance, Exit maintenance) and the
///     Evacuate and Reintegrate tools: guided manual actions (Proxmox does not expose "ha-manager crm-command node-maintenance" in its
///     API), validated on their own as soon as the state of the node's HA agent (LRM) is re-read as wanted, or by "Done" / "Skip"; the
///     request and the answer are audited by the job runner. The read goes through the datacenter's reader: nothing is written.
/// </summary>
internal static class HaMaintenanceSteps
{
    /// <summary>Put the node into HA maintenance; <paramref name="onDone" /> after "Done" or the observation.</summary>
    /// <param name="node">Node.</param>
    /// <param name="detect">Observation of the state (see <see cref="Detector" />), null: "Done" only.</param>
    /// <param name="onDone">After "Done" or the observation.</param>
    public static JobStep Enable(string node, Func<CancellationToken, Task<bool>>? detect = null, Func<CancellationToken, Task>? onDone = null) =>
        JobStep.ManualAction(F(Messages.Maintenance_Step_HaEnable, node),
            new JobManualAction(F(Messages.Maintenance_Manual_HaEnable, node), $"ha-manager crm-command node-maintenance enable {node}") { Detect = detect },
            onDone);

    /// <summary>Take the node out of HA maintenance.</summary>
    /// <param name="node">Node.</param>
    /// <param name="detect">Observation of the state (see <see cref="Detector" />), null: "Done" only.</param>
    /// <param name="onDone">After the observation or "Done" (never after "Skip").</param>
    public static JobStep Disable(string node, Func<CancellationToken, Task<bool>>? detect = null, Func<CancellationToken, Task>? onDone = null) =>
        JobStep.ManualAction(F(Messages.Maintenance_Step_HaDisable, node),
            new JobManualAction(F(Messages.Maintenance_Manual_HaDisable, node), $"ha-manager crm-command node-maintenance disable {node}") { Detect = detect },
            onDone);

    /// <summary>
    ///     Put the node into or out of HA maintenance through the application's SSH key, then wait to see the HA agent in the new state
    ///     ("maintenance.ssh.ha-delai" delay). Command impossible (no key, node unreachable, error) or state never seen: the same
    ///     guided manual action as without a key, with the reason, validated on its own as soon as the state is seen. <paramref name="onDone" /> after the
    ///     observation or "Done".
    /// </summary>
    public static JobStep Ssh(NodeSshService ssh, JobWaiter waiter, ISettingsService settings, IProxmoxClientFactory clients, DatacenterRecord datacenter,
        AppUser user, string node, bool enable, Func<CancellationToken, Task>? onDone = null)
    {
        var detect = Detector(clients, datacenter, node, enable);
        var label = F(enable ? Messages.Maintenance_Step_HaEnable : Messages.Maintenance_Step_HaDisable, node);
        var command = enable ? NodeSshCommand.HaEnable : NodeSshCommand.HaDisable;
        JobManualAction Manual(string reason) =>
            new(reason + " " + F(enable ? Messages.Maintenance_Manual_HaEnable : Messages.Maintenance_Manual_HaDisable, node),
                NodeSshRules.ManualEquivalent(command, node)) { Detect = detect };

        return new JobStep(label, async (context, token) =>
        {
            var run = await ssh.RunAsync(datacenter, node, command, user, lines => context.AppendOutputAsync(lines), token);
            if (!run.Success)
                throw new JobManualActionRequiredException(Manual(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ssh_HaFailed, run.Error)) with
                {
                    Context = run.Tail
                });

            await context.ReportAsync(F(Messages.Maintenance_Ssh_HaWaiting, node));
            var minutes = settings.GetInteger(MaintenanceSettings.SshHaMinutes);
            try
            {
                await waiter.WaitAsync(context, TimeSpan.FromMinutes(minutes), "", async t =>
                    await detect(t) ? (true, F(enable ? Messages.Maintenance_Ssh_HaOn : Messages.Maintenance_Ssh_HaOff, node)) : (false, ""), token);
            }
            catch (ApiException)
            {
                throw new JobManualActionRequiredException(Manual(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ssh_HaTimeout, node, minutes)));
            }

            return null;
        }, onDone) { GivesBack = !enable };
    }

    /// <summary>
    ///     Observation of the node's HA maintenance, re-read on the cluster (cluster/ha/status/current): in maintenance (<paramref name="maintenance" />)
    ///     or out (<see cref="ToolHaMaintenance.Seen" />).
    /// </summary>
    public static Func<CancellationToken, Task<bool>> Detector(IProxmoxClientFactory clients, DatacenterRecord datacenter, string node, bool maintenance) =>
        async ct => ToolHaMaintenance.Seen(await ClusterFacts.ReadLrmStatesAsync(clients.CreateReader(datacenter), ct), node, maintenance);

    /// <summary>
    ///     Check after HA maintenance (evacuate, then HA): wait for HA to have moved the VMs under HA still running on the node
    ///     (brought back by it, or left by the plan), at most for the "maintenance.ha.delai" delay; beyond it, the step fails. Run on its own,
    ///     after putting the node into HA maintenance.
    /// </summary>
    public static JobStep Emptied(JobWaiter waiter, ISettingsService settings, IInventoryService inventory, DatacenterRecord datacenter, string node)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.HaMoveMinutes));
        return new JobStep(F(Messages.Maintenance_EvacuationCheck_Label, node), async (context, token) =>
        {
            var timeout = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaEmpty_Timeout, node, (int)limit.TotalMinutes);
            var empty = false;
            await waiter.WaitAsync(context, limit, timeout, async t =>
            {
                inventory.Invalidate(datacenter.Id);
                var running = (await inventory.GetGuestsAsync(datacenter, t)).Where(g => g.Node == node && g is { IsRunning: true, IsTemplate: false }).ToList();
                var moving = running.Where(HaEvacuationRules.Managed).OrderBy(g => g.VmId).ToList();
                empty = running.Count == 0;
                return moving.Count == 0
                    ? (true, "")
                    : (false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaEmpty_Waiting, moving.Count,
                        ObjectList.Block(moving.Select(g => $"{g.Name} ({g.VmId})"))));
            }, token);
            if (empty)
                await context.ReportAsync(F(Messages.Maintenance_EvacuationCheck_Empty, node));
            return null;
        }) { Guard = true };
    }

    /// <summary>
    ///     After HA maintenance: is each evacuated VM on the node where the plan put it? Discrepancy (moved by HA): a
    ///     warning that names the VM, the planned node and the actual node, never a failure.
    /// </summary>
    public static JobStep Placed(IInventoryService inventory, IEvacuationRepository evacuations, DatacenterRecord datacenter, string node) =>
        new(Messages.Maintenance_Placed_Label, async (context, token) =>
        {
            inventory.Invalidate(datacenter.Id);
            var planned = (await evacuations.PendingAsync(datacenter.Id, node, token)).Select(r => (r.VmId, r.TargetNode));
            var moved = EvacuationRetry.Deviations(planned, await inventory.GetGuestsAsync(datacenter, token));
            if (moved.Count == 0)
            {
                await context.ReportAsync(Messages.Maintenance_Placed_Ok);
                return null;
            }

            context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Placed_Moved, string.Join(Words.Semicolon, moved.Select(d =>
                string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Placed_Item, d.Name, d.VmId, d.Expected, d.Actual)))));
            return null;
        });

    /// <summary>No VM of the node under HA: a step that says HA maintenance is unnecessary.</summary>
    /// <summary>
    ///     Before the VMs return, after exiting HA maintenance: wait for the HA manager to see the node online (otherwise it ignores the
    ///     migration requested towards it), at most for the "maintenance.ssh.ha-delai" delay; then wilco migrates the VMs itself. Run on its own.
    ///     Exit skipped (<paramref name="exited" /> false): no wait, the returns start as before.
    /// </summary>
    public static JobStep Ready(JobWaiter waiter, ISettingsService settings, IProxmoxClientFactory clients, DatacenterRecord datacenter, string node,
        Func<bool> exited)
    {
        var minutes = settings.GetInteger(MaintenanceSettings.SshHaMinutes);
        return new JobStep(F(Messages.Maintenance_HaReady_Label, node), async (context, token) =>
        {
            if (!exited())
            {
                await context.ReportAsync(F(Messages.Maintenance_HaReady_Skipped, node));
                return null;
            }

            await waiter.WaitAsync(context, TimeSpan.FromMinutes(minutes), string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaReady_Timeout, node, minutes),
                async t =>
                {
                    var reader = clients.CreateReader(datacenter);
                    return HaReturnRules.Ready(await ClusterFacts.ReadHaNodeStatusAsync(reader, t), await ClusterFacts.ReadLrmStatesAsync(reader, t), node)
                        ? (true, F(Messages.Maintenance_HaReady_Done, node))
                        : (false, F(Messages.Maintenance_HaReady_Waiting, node));
                }, token);
            return null;
        }) { Guard = true };
    }

    public static JobStep NotNeeded(string node) => Info(Messages.Maintenance_Step_HaNone, F(Messages.Maintenance_HaNone, node));

    /// <summary>Step that only says something (decision, nothing to do).</summary>
    public static JobStep Info(string label, string message) => new(label, async (context, _) =>
    {
        await context.ReportAsync(message);
        return null;
    });
}
