﻿using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Subtasks of a maintenance: checks, prepare, HA maintenance, evacuate, update, restart, shut down, check, bring back.</summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     Job subtasks, in order: checks, then each retained operation; a "by hand" operation waits for a green light
    ///     before computing its steps. The same at start and at resume.
    /// </summary>
    private List<JobPhase> Phases(MaintenanceRun run, Func<MaintenanceOperations, string?> description)
    {
        var phases = new List<JobPhase>
        {
            new(Messages.Maintenance_Op_Checks, token => PlanChecksAsync(run, token), Description: Messages.Maintenance_Plan_Checks)
        };
        foreach (var operation in MaintenancePlanner.Order.Where(o => run.Planned.HasFlag(o)))
        {
            var phase = Phase(run, operation, description(operation)) with { SkipIf = _ => LeftAloneSkips(run, operation) };
            phases.Add(run.Request.ManualOperations.HasFlag(operation)
                ? phase with
                {
                    // "Skip" on the green light of "Update" only: the rest continues without installing, without
                    // interrupting the operation; the skip is audited like any answer. With Evacuate skipped, the restart would find the node full.
                    Gate = new JobManualAction(F(Messages.Maintenance_Gate_Instruction, MaintenancePlanner.Label(operation)),
                        CanSkip: operation == MaintenanceOperations.Update)
                }
                : phase);
        }

        // "Bring back" not planned: kept for a VM shut down on an answer, which the maintenance must start again.
        if (run.RestartPhase)
            phases.Add(Phase(run, MaintenanceOperations.Return, Messages.Maintenance_Plan_RestartOnly) with
            {
                SkipIf = _ => !run.Operations.HasFlag(MaintenanceOperations.Return)
            });
        return phases;
    }

    /// <summary>"Do not touch this node": no update, restart or shutdown; the check, leaving HA maintenance and the VMs return take place.</summary>
    private static bool LeftAloneSkips(MaintenanceRun run, MaintenanceOperations operation) =>
        run.LeftAlone && operation is MaintenanceOperations.BackupHost or MaintenanceOperations.Update or MaintenanceOperations.Reboot or MaintenanceOperations.Shutdown;

    private JobPhase Phase(MaintenanceRun run, MaintenanceOperations operation, string? description)
    {
        return operation switch
        {
            MaintenanceOperations.Prepare => new JobPhase(MaintenancePlanner.Label(operation), _ => Task.FromResult(PlanPrepare(run)), Description: description),
            MaintenanceOperations.HaMaintenance => new JobPhase(MaintenancePlanner.Label(operation), token => PlanHaMaintenanceAsync(run, token),
                Description: description),
            // Blocking only if an update or a restart follows: "Evacuate only" ends like the former tool (partial failures).
            MaintenanceOperations.Evacuate => new JobPhase(MaintenancePlanner.Label(operation), token => PlanEvacuateAsync(run, token), run.Parallelism,
                MaintenancePlanner.Blocking(operation, run.Operations), description) { GuestMoves = run.ExpectedMoves },
            // Just before the update, only when it is useful; on failure, the question (never blocking without a choice).
            MaintenanceOperations.BackupHost => new JobPhase(MaintenancePlanner.Label(operation),
                _ => Task.FromResult<IReadOnlyList<JobStep>>([hostBackups.Step(run.Datacenter, run.Node, run.User, token => PendingPackagesAsync(run, token))]),
                Description: description),
            MaintenanceOperations.Update => new JobPhase(MaintenancePlanner.Label(operation), token => PlanUpdateAsync(run, token), Description: description),
            MaintenanceOperations.Reboot => new JobPhase(MaintenancePlanner.Label(operation), token => PlanRebootAsync(run, token), Description: description),
            MaintenanceOperations.Shutdown => new JobPhase(MaintenancePlanner.Label(operation), _ => Task.FromResult(PlanShutdown(run)), Description: description),
            MaintenanceOperations.Control => new JobPhase(MaintenancePlanner.Label(operation), token => PlanControlAsync(run, token), Description: description),
            MaintenanceOperations.HaExit => new JobPhase(MaintenancePlanner.Label(operation), token => PlanHaExitAsync(run, token), Description: description),
            // Last subtask: a VM that does not come back does not prevent the others from coming back.
            _ => new JobPhase(MaintenancePlanner.Label(operation), token => PlanReturnAsync(run, token), run.Parallelism,
                MaintenancePlanner.Blocking(operation, run.Operations), description) { GuestMoves = run.ExpectedReturns }
        };
    }

    /// <summary>Packages pending on the node, re-read when "Back up the host" starts; null if they are unreadable.</summary>
    private async Task<int?> PendingPackagesAsync(MaintenanceRun run, CancellationToken ct)
    {
        try
        {
            return (await tools.UpdatesAsync(run.Datacenter.Id, ct)).FirstOrDefault(u => u.Node == run.Node) is { Online: true, Error: null } updates
                ? updates.Packages.Count
                : null;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>Checks redone at job start (the state may have changed since the preview): one step per check.</summary>
    private async Task<IReadOnlyList<JobStep>> PlanChecksAsync(MaintenanceRun run, CancellationToken ct)
    {
        MaintenanceSurvey survey;
        try
        {
            survey = await SurveyAsync(run.Datacenter, run.Node, run.Request, ct, firmware: run.Firmware is not null, ownJob: true, limit: run.Limit);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && run.SurveyCeph is { } atLaunch)
        {
            // Job reading impossible (cluster unreadable for a moment): the subtask fails as before, but Ceph is noted as the
            // reading at start read it. Otherwise "continue anyway" believed it "missing" (initial value): no more noout, no more
            // Ceph in the guard before the shutdown, no more "Ceph healthy". Unreadable at start too: guards due, the person decides.
            run.SeeCeph(atLaunch);
            if (atLaunch.Installed)
                run.CephBaseline = MaintenancePlanner.Baseline(CephStatusParser.Checks(atLaunch.Status));
            throw;
        }

        return ChecksSteps(run, WithShutDown(run, survey));
    }

    /// <summary>Job reading, with the VMs already shut down by this run (resume) in addition to those noted on the node, still stopped.</summary>
    private static MaintenanceSurvey WithShutDown(MaintenanceRun run, MaintenanceSurvey survey)
    {
        var stopped = survey.All.Where(g => !g.IsRunning).Select(g => g.VmId).ToHashSet();
        return survey with
        {
            AlreadyShutDown = MaintenancePlanner.AlreadyShutDown([.. survey.AlreadyShutDown.Select(v => (v.Key, v.Value)), .. run.ShutDown.Select(v => (v.Key, v.Value))], stopped)
        };
    }

    /// <summary>
    ///     Steps of the checks on what has just been read (Ceph present and its earlier alerts noted for later). A backup
    ///     running on the node is awaited (at most "attente-sauvegarde"), said in one line, then the state re-read; "Retry" re-reads
    ///     the state too, never the reading taken at start.
    /// </summary>
    private List<JobStep> ChecksSteps(MaintenanceRun run, MaintenanceSurvey survey)
    {
        run.SeeCeph(survey.Ceph);
        if (survey.Ceph.Installed)
            run.CephBaseline = run.Resumed
                ? MaintenanceResume.Baseline(MaintenancePlanner.Baseline(CephStatusParser.Checks(survey.Ceph.Status)))
                : MaintenancePlanner.Baseline(CephStatusParser.Checks(survey.Ceph.Status));
        // Reading shared by the steps: re-read by one (wait, retry), the following ones rely on it.
        var current = survey;
        var checks = Checks(survey with { Operations = run.Operations });

        async Task RefreshAsync(CancellationToken token)
        {
            current = WithShutDown(run, await SurveyAsync(run.Datacenter, run.Node, run.Request, token, firmware: run.Firmware is not null, ownJob: true, limit: run.Limit));
            checks = Checks(current with { Operations = run.Operations });
        }

        MaintenanceCheckDto Find(MaintenanceCheckDto planned) =>
            checks.FirstOrDefault(c => c.Code == planned.Code && c.Label == planned.Label) ?? checks.FirstOrDefault(c => c.Code == planned.Code) ?? planned;

        return checks.Select(planned =>
        {
            var attempts = 0;
            return new JobStep(planned.Label, async (context, token) =>
            {
                if (attempts++ > 0)
                    await RefreshAsync(token);
                var check = Find(planned);
                string? waited = null;
                if (WaitsForBackup(current, check))
                {
                    var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.BackupLockWaitMinutes));
                    var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds)));
                    var started = time.GetUtcNow();
                    await context.ReportAsync(F(Messages.Maintenance_Checks_BackupWaiting, run.Node, ObjectList.Block(current.Backups), Durations.Format(limit)));
                    // Light polling (cluster tasks) until the node's backups end; then everything is re-read.
                    while (time.GetUtcNow() - started < limit
                           && (await RunningTasksAsync(run.Datacenter, clients.CreateReader(run.Datacenter), run.Node, [], token)).Backups.Count > 0)
                        await Task.Delay(pause, time, token);
                    await RefreshAsync(token);
                    check = Find(planned);
                    waited = F(Messages.Maintenance_Checks_BackupWaited, Durations.Format(time.GetUtcNow() - started));
                }

                string Said(string message) => waited is null ? message : $"{waited} {message}";
                switch (check.Status)
                {
                    // Unreadable Ceph: re-read, then the question; never taken for "no Ceph".
                    case not MaintenanceCheckStatus.Blocking when check.Code == "ceph" && run.Ceph == CephPresence.Unreadable:
                        await CephUnreadableAsync(run, context, current.Ceph.Error, token);
                        break;
                    // VMs that cannot leave (lock left, RAM, local disk): the three-choice question, not a silent failure.
                    case MaintenanceCheckStatus.Blocking when check.Code == MaintenancePlanner.NonMigratableCode && StuckItems(current) is { Count: > 0 } stuck:
                        await AnswerStuckAsync(run, context, stuck);
                        break;
                    case MaintenanceCheckStatus.Blocking:
                        throw ApiException.InvalidState(Said(MaintenancePlanner.CheckText(check)));
                    // "Will stay on the node": a forecast that the evacuation disproves by placing the VM there; lifted when the node is empty.
                    case MaintenanceCheckStatus.Warning when check.LiftsWhenEmpty:
                        context.Warn(Said(MaintenancePlanner.CheckText(check)), JobRules.NodeNotEmptyKind(run.Node));
                        break;
                    case MaintenanceCheckStatus.Warning:
                        context.Warn(Said(MaintenancePlanner.CheckText(check)));
                        break;
                    default:
                        await context.ReportAsync(Said(MaintenancePlanner.CheckText(check)));
                        break;
                }

                return null;
            });
        }).ToList();
    }

    /// <summary>Check blocked only by a backup running on the node (<see cref="MaintenanceFrictionRules.WaitsForBackup" />).</summary>
    private static bool WaitsForBackup(MaintenanceSurvey survey, MaintenanceCheckDto check) =>
        MaintenanceFrictionRules.WaitsForBackup(check, survey.Backups.Count,
            [.. StuckItems(survey).Select(i => survey.OnNode.FirstOrDefault(g => g.VmId == i.VmId)?.Lock)]);

    /// <summary>
    ///     Unreadable Ceph at the initial check: re-read (settings "Ceph readings" and "interval"), then the question
    ///     "Retry / Continue without the Ceph guards / Stop the maintenance"; never a silent pass. Re-read: its check.
    /// </summary>
    private async Task CephUnreadableAsync(MaintenanceRun run, JobStepContext context, string? error, CancellationToken ct)
    {
        var attempts = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.CephReadAttempts));
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.CephReadRetrySeconds)));
        // The reading of the check counts as the first one.
        var left = attempts - 1;
        while (true)
        {
            for (; left > 0; left--)
            {
                await context.ReportAsync(CephPresenceRules.Line(error));
                await Task.Delay(pause, time, ct);
                var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), await inventory.GetNodesAsync(run.Datacenter, ct), CephParts.Status, ct);
                run.SeeCeph(ceph);
                error = ceph.Error;
                if (ceph.Installed)
                {
                    run.CephBaseline = MaintenancePlanner.Baseline(CephStatusParser.Checks(ceph.Status));
                    var (status, message) = MaintenancePlanner.CephPrecheck(CephStatusParser.Health(ceph.Status), CephStatusParser.Checks(ceph.Status),
                        CephStatusParser.Pgs(ceph.Status), CephStatusParser.Osds(ceph.Status), MaintenancePlanner.NeedsEmptyNode(run.Operations));
                    if (status == MaintenanceCheckStatus.Blocking)
                        throw ApiException.InvalidState(message);
                    if (status == MaintenanceCheckStatus.Warning)
                        context.Warn(message);
                    else
                        await context.ReportAsync(message);
                    return;
                }

                if (run.Ceph == CephPresence.Absent)
                {
                    await context.ReportAsync(Messages.Maintenance_Plan_NooutNoCeph);
                    return;
                }
            }

            var answer = await context.AskAsync(new JobManualAction(CephPresenceRules.Instruction(attempts, error)) { Choices = CephPresenceRules.Choices() });
            switch (answer)
            {
                case CephPresenceRules.Retry:
                    left = attempts;
                    continue;
                case CephPresenceRules.Continue:
                    run.CephWaived = true;
                    context.Warn(F(Messages.Maintenance_CephAsk_Waived, CephPresenceRules.Line(error)));
                    return;
                default:
                    await jobs.CancelAsync(context.JobId, run.User);
                    throw ApiException.InvalidState(F(Messages.Maintenance_CephAsk_Stopped, CephPresenceRules.Line(error)));
            }
        }
    }

    /// <summary>Running VMs that the evacuation would not move off (nor shut down by choice): those for which the question is asked.</summary>
    private static List<ToolItemDto> StuckItems(MaintenanceSurvey survey) =>
        [.. (survey.Evacuation?.Items ?? []).Where(i => GuestStatuses.IsRunning(i.Status) && !Leaves(i, survey.Request) && !ChosenToStop(i, survey.Request) && !KeptRunning(i, survey.Request))];

    /// <summary>
    ///     "VMs that cannot migrate" check blocking during the job: for each VM, the wizard's question ("Continue and move it
    ///     anyway", "Continue and shut it down during the update", "Stop the update"). The choice is noted in the maintenance
    ///     request, then read by the evacuation (moved anyway: its migration will wait for its lock; shut down: "Bring back" starts it again);
    ///     "stop" interrupts the job, nothing is updated or restarted.
    /// </summary>
    private async Task AnswerStuckAsync(MaintenanceRun run, JobStepContext context, IReadOnlyList<ToolItemDto> stuck)
    {
        var said = new List<string>();
        var withUpdate = run.Operations.HasFlag(MaintenanceOperations.Update);
        foreach (var item in stuck)
        {
            var name = $"{item.Name} ({item.VmId})";
            var force = item.ForceTarget;
            // A CD held too: the snapshots alone would be deleted for nothing.
            var snapshots = HeldBySnapshots(item) && !CdBlocks(item, run.Request);
            var answer = await context.AskAsync(StuckQuestion(name, run.Node, Sentence(item.Reason), force, withUpdate, snapshots));
            switch (answer)
            {
                case MaintenanceBlockerRules.DeleteSnapshots when snapshots:
                    // Only those the question named; the evacuation deletes them then moves it.
                    run.UpdateRequest(r => MaintenanceSnapshotRules.With(r, item.VmId, item.Snapshots));
                    said.Add(F(Messages.Maintenance_Stuck_AnsweredSnapshots, name, item.Argument));
                    break;
                case MaintenanceStuckRules.Move when force is not null:
                    run.UpdateRequest(r => r with { MoveAnywayVmIds = [.. r.MoveAnywayVmIds, item.VmId] });
                    said.Add(F(Messages.Maintenance_Stuck_AnsweredMove, name, force));
                    break;
                case MaintenanceStuckRules.Ignore:
                    run.UpdateRequest(r => r with { RunningStayVmIds = [.. r.RunningStayVmIds, item.VmId] });
                    run.Stays[item.VmId] = name;
                    said.Add(F(Messages.Maintenance_Stuck_AnsweredIgnore, name, run.Node));
                    break;
                case MaintenanceStuckRules.Shutdown:
                    run.UpdateRequest(r => r with { ShutdownVmIds = [.. r.ShutdownVmIds, item.VmId] });
                    run.Operations |= MaintenanceOperations.Return;
                    said.Add(F(withUpdate ? Messages.Maintenance_Stuck_AnsweredShutdown : Messages.Maintenance_Stuck_AnsweredShutdownNoUpdate, name));
                    break;
                default:
                    await jobs.CancelAsync(context.JobId, run.User);
                    throw ApiException.InvalidState(MaintenanceStuckRules.StoppedText(item.Name, run.Node, withUpdate));
            }
        }

        await context.ReportAsync(string.Join(" ", said));
    }

    /// <summary>The question about a VM that cannot leave; deleting its snapshots is kept to those who have the right to.</summary>
    private static JobManualAction StuckQuestion(string name, string node, string reason, string? force, bool withUpdate, bool snapshots) =>
        new(MaintenanceStuckRules.Instruction(name, node, reason))
        {
            Choices = MaintenanceStuckRules.Choices(force, withUpdate, snapshots),
            ChoiceRoles = snapshots ? new Dictionary<string, string>(StringComparer.Ordinal) { [MaintenanceBlockerRules.DeleteSnapshots] = UserRoles.DeleteSnapshotVm } : null
        };

    /// <summary>Reason ended with a period, to chain with "What to do?".</summary>
    private static string Sentence(string? reason)
    {
        var text = reason?.Trim() ?? "";
        return text.Length == 0 || text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    /// <summary>Prepare: noout on Ceph (HA maintenance, "Put in maintenance", follows the evacuation).</summary>
    private IReadOnlyList<JobStep> PlanPrepare(MaintenanceRun run)
    {
        // Backups that would run during the maintenance: paused until "Check".
        JobStep[] backups = PauseBackupsStep(run) is { } pause ? [pause] : [];
        if (!run.CephGuarded)
        {
            return [Info(Messages.Maintenance_Step_NooutSet, run.Ceph == CephPresence.Absent ? Messages.Maintenance_Plan_NooutNoCeph : Messages.Maintenance_Plan_NooutWaived),
                .. backups];
        }

        // "Done" on the fallback manual action (token without Sys.Modify on /): noout set by this maintenance, to remove at the check.
        return
        [
            new JobStep(Messages.Maintenance_Step_NooutSet, (context, token) => SetNooutAsync(run, context, token), _ =>
            {
                if (run.NooutByHand)
                    run.NooutSetByUs = true;
                return Task.CompletedTask;
            }),
            .. backups
        ];
    }

    /// <summary>
    ///     Put in maintenance (after the evacuation): already in HA maintenance → an information (it is left so at the end); VMs under HA,
    ///     on the node or evacuated from it → the guided command, validated on its own as soon as the node's HA agent is seen in maintenance (or with
    ///     "Done"); otherwise, useless.
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanHaMaintenanceAsync(MaintenanceRun run, CancellationToken ct)
    {
        var node = run.Node;
        if (ToolHaMaintenance.Seen(await ClusterFacts.ReadLrmStatesAsync(clients.CreateReader(run.Datacenter), ct), node, maintenance: true))
        {
            // Set by this maintenance before its interruption (subtask replayed by the resume): its own, hence lifted at the end.
            if (run.HaEnabledBefore)
            {
                run.HaMaintenance = true;
                return
                [
                    Info(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_HaEnable, node),
                        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaOnByUs, node)),
                    .. HaEmptied(run)
                ];
            }

            run.HaMaintenanceKept = true;
            return
            [
                Info(F(Messages.Maintenance_Step_HaEnable, node),
                    F(Messages.Maintenance_HaAlreadyOn, node)),
                .. HaEmptied(run)
            ];
        }

        // Evacuate, then HA: the node is already empty, the decision also covers the VMs under HA that have left it (noted for their return).
        inventory.Invalidate(run.Datacenter.Id);
        var evacuated = (await evacuations.PendingAsync(run.Datacenter.Id, node, ct)).Select(p => p.VmId).ToHashSet();
        var all = await inventory.GetGuestsAsync(run.Datacenter, ct);
        if (!HaEvacuationRules.Needed(all, node, evacuated))
            return [HaMaintenanceSteps.NotNeeded(node)];
        Task Done(CancellationToken _)
        {
            run.HaMaintenance = true;
            return Task.CompletedTask;
        }

        // With the application's SSH key, the command goes through it; otherwise (or if it fails), guided manual action. Then the
        // empty node check: HA moves there the VMs it brought back or that the plan left.
        // After an evacuation, never HA maintenance with a running VM under HA on the node: wilco first moves it
        // itself, then the guard re-reads it. HA maintenance alone (without "Evacuate"): HA empties the node, as before.
        JobStep[] first = run.Operations.HasFlag(MaintenanceOperations.Evacuate) ? [.. await HaLeftMovesAsync(run, all, ct), HaLeftGuard(run)] : [];
        return
        [
            .. first,
            await ssh.IsReadyAsync(ct)
                ? HaMaintenanceSteps.Ssh(ssh, waiter, settings, clients, run.Datacenter, run.User, node, enable: true, Done)
                : HaMaintenanceSteps.Enable(node, HaMaintenanceSteps.Detector(clients, run.Datacenter, node, maintenance: true), Done),
            .. HaEmptied(run)
        ];
    }

    /// <summary>
    ///     VMs under HA still running on the node when HA maintenance arrives (failed migration, question left unanswered): wilco
    ///     moves them itself to the node that has the room; none under the reserve: to the freest one, whose refusal asks the question.
    /// </summary>
    private async Task<List<JobStep>> HaLeftMovesAsync(MaintenanceRun run, IEnumerable<GuestSummary> all, CancellationToken ct)
    {
        var steps = new List<JobStep>();
        foreach (var guest in HaLeftRules.ToMove(all, run.Node, LeftByChoice(run), new HashSet<int>()))
        {
            var target = await NextTargetAsync(run, guest, [], ct) ?? await MostFreeTargetAsync(run, guest, ct);
            if (target is not null)
                steps.Add(MoveStep(run, guest.VmId, $"{guest.Name} ({guest.VmId}) {run.Node} → {target}", target, evacuate: true));
            else
                run.LeftToHa[guest.VmId] = guest.Name;
        }

        return steps;
    }

    /// <summary>Freest allowed node for the VM, reserve ignored (its migration refused for RAM asks the question); null: none.</summary>
    private async Task<string?> MostFreeTargetAsync(MaintenanceRun run, GuestSummary guest, CancellationToken ct)
    {
        var plan = await guests.GetMigrationPlanAsync(run.Datacenter.Id, guest.VmId, ct);
        var unavailable = MaintenancePlanner.WithExcluded(await maintenances.UnavailableTargetsAsync(run.Datacenter, run.Node, ct), run.Request.ExcludedNodes,
            run.Node);
        return EvacuationRetry.NextTarget(plan.Candidates, plan.SourceNode, [], [.. unavailable.Keys], 0, 0);
    }

    /// <summary>Guard in front of HA maintenance: a running VM under HA on the node prevents it (HA would move it according to its own choices).</summary>
    private JobStep HaLeftGuard(MaintenanceRun run) =>
        new(F(Messages.Maintenance_HaLeft_Label, run.Node), async (context, token) =>
        {
            inventory.Invalidate(run.Datacenter.Id);
            var all = await inventory.GetGuestsAsync(run.Datacenter, token);
            var (choice, toHa) = (LeftByChoice(run), run.LeftToHa.Keys.ToHashSet());
            var left = HaLeftRules.ToMove(all, run.Node, choice, toHa);
            if (left.Count > 0)
                throw ApiException.InvalidState(MaintenanceCountTexts.HaStillRunning(left.Count, run.Node, Names(left)));
            // Left by choice or without a node allowed for wilco: HA maintenance takes them.
            var handed = HaLeftRules.LeftToHa(all, run.Node, choice, toHa);
            await context.ReportAsync(handed.Count > 0
                ? F(Messages.Maintenance_HaLeft_ToHa, handed.Count, run.Node, Names(handed))
                : F(Messages.Maintenance_HaLeft_None, run.Node));
            return null;
        }) { Guard = true };

    /// <summary>VMs left on the node by choice: running because it could not stop, kept on its local disk, move skipped.</summary>
    private static HashSet<int> LeftByChoice(MaintenanceRun run) => [.. run.LeftRunning.Keys, .. run.Stays.Keys];

    /// <summary>
    ///     Empty node check after HA maintenance, when it follows an evacuation (VMs brought back by HA, or left by the plan);
    ///     without an evacuation, the node is guarded by "{0} empty?" of the subtasks that bring it down, as before.
    /// </summary>
    private JobStep[] HaEmptied(MaintenanceRun run) =>
        run.Operations.HasFlag(MaintenanceOperations.Evacuate)
            ? [HaMaintenanceSteps.Emptied(waiter, settings, inventory, run.Datacenter, run.Node), HaMaintenanceSteps.Placed(inventory, evacuations, run.Datacenter, run.Node)]
            : [];

    /// <summary>
    ///     Leave maintenance: the guided command, validated on its own as soon as the node's HA agent is no longer seen in maintenance, when the node
    ///     is in it (set by this maintenance, or left by a previous one: "Bring back" preset after a shutdown), or when HA is
    ///     unreadable after a confirmed putting into maintenance. HA maintenance found in place by "Put in maintenance" is left.
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanHaExitAsync(MaintenanceRun run, CancellationToken ct)
    {
        string F(string format) => string.Format(CultureInfo.CurrentCulture, format, run.Node);
        Task Exited(CancellationToken _)
        {
            run.HaExited = true;
            return Task.CompletedTask;
        }

        if (run.HaMaintenanceKept)
            return [Info(F(Messages.Maintenance_Step_HaDisable), F(Messages.Maintenance_Plan_HaKept))];
        var lrm = await ClusterFacts.ReadLrmStatesAsync(clients.CreateReader(run.Datacenter), ct);
        if (ToolHaMaintenance.Seen(lrm, run.Node, maintenance: true) || (lrm is null && run.HaMaintenance))
            return
            [
                await ssh.IsReadyAsync(ct)
                    ? HaMaintenanceSteps.Ssh(ssh, waiter, settings, clients, run.Datacenter, run.User, run.Node, enable: false, Exited)
                    : HaMaintenanceSteps.Disable(run.Node, HaMaintenanceSteps.Detector(clients, run.Datacenter, run.Node, maintenance: false), Exited)
            ];
        return [Info(F(Messages.Maintenance_Step_HaDisable), F(Messages.Maintenance_Plan_HaNotIn))];
    }

    /// <summary>
    ///     VM that leaves: migratable, or blocked by a snapshot on a local disk that the request has deleted ("Delete the snapshots"); never when
    ///     one of its snapshots was not seen by the person (<see cref="MaintenanceSnapshotRules" />).
    /// </summary>
    private static bool Leaves(ToolItemDto item, MaintenanceRequest request) =>
        !request.ShutdownVmIds.Contains(item.VmId) && !LeftOnLocalDisk(item, request) && !StoppedStays(item, request) && !RunningStays(item, request)
        && (item.Applicable || (DeletesSnapshots(item, request) && item.Argument is not null))
        && !CdBlocks(item, request);

    /// <summary>The snapshots that hold back this VM are deleted: asked, and each one seen by the person.</summary>
    private static bool DeletesSnapshots(ToolItemDto item, MaintenanceRequest request) =>
        MaintenanceSnapshotRules.MayDelete(AsksDeletion(item, request), item.VmId, item.Snapshots, request.SnapshotsSeen);

    private static bool AsksDeletion(ToolItemDto item, MaintenanceRequest request) =>
        MaintenanceSnapshotRules.Asked(request.DeleteSnapshots, request.DeleteSnapshotVmIds, item.VmId);

    /// <summary>Held by its snapshots alone: a node would take it once they are deleted.</summary>
    private static bool HeldBySnapshots(ToolItemDto item) =>
        item is { Applicable: false, Argument: not null, Snapshots.Count: > 0, Locked: false, LocalResources.Count: 0 };

    /// <summary>Local ISO mounted without "Remove the CD then migrate": Proxmox would refuse the migration, the VM stays.</summary>
    private static bool CdBlocks(ToolItemDto? item, MaintenanceRequest request) =>
        item is not null && MaintenanceBlockerRules.CdBlocks(item.LocalCds, request.EjectCdVmIds.Contains(item.VmId));

    /// <summary>
    ///     Why a VM does not leave, never empty: local ISO mounted, otherwise the plan's reason, otherwise the raw Proxmox
    ///     constraints (<see cref="MaintenancePlanner.ReasonOrRaw" />); for a person limited to some nodes, a reason Proxmox does not give is
    ///     the absence of another node in their groups (<paramref name="limited" />). The VM on local disk left by the person's choice says so too.
    /// </summary>
    private static string StuckReason(ToolItemDto item, MaintenanceRequest request, bool limited = false) =>
        CdBlocks(item, request) ? F(Messages.Maintenance_Blocker_CdReason, ObjectList.Block(item.LocalCds))
        : LeftOnLocalDisk(item, request) ? F(Messages.Maintenance_Reason_LeftOnLocalDisk, ObjectList.Block(item.LocalStorages))
        : MaintenanceSnapshotRules.UnseenReason(AsksDeletion(item, request), item.VmId, item.Snapshots, request.SnapshotsSeen) is { } unseen ? unseen
        : MaintenancePlanner.ReasonOrRaw(item.Reason, item.LocalResources, item.LocalStorages, item.Locked, item.Snapshots) is var reason
          && limited && reason == Messages.Maintenance_Reason_Unknown ? Messages.Maintenance_Reason_NoGroupNode
        : reason;

    /// <summary>
    ///     HA could not move it: <see cref="MaintenancePlanner.HaBlocked" />, nor a VM with a local device or disk (like the cluster
    ///     plan, <c>ClusterMigrationPlanner</c>): it is never left to HA, "shut them down" shuts it down.
    /// </summary>
    private static bool HaBlocked(ToolItemDto? item, MaintenanceRequest request) =>
        item is not null && (MaintenancePlanner.HaBlocked(item.Snapshots.Count, item.LocalCds, request.EjectCdVmIds.Contains(item.VmId))
                             || item.LocalResources.Count > 0 || item.LocalStorages.Count > 0);

    /// <summary>
    ///     Running VM that the maintenance will shut down: chosen one by one, or non-migratable with "VMs that cannot migrate: shut them down" (like
    ///     the plan).
    ///     Never a VM that HA maintenance moves (<paramref name="haTaken" />): the table says "moved by HA", the evacuation
    ///     check leaves it to HA (otherwise the evacuation would shut down the HA VMs the plan leaves to HA).
    /// </summary>
    private static bool WillStop(ToolItemDto item, MaintenanceRequest request, IReadOnlySet<int> haTaken) =>
        GuestStatuses.IsRunning(item.Status) && !Leaves(item, request) && !KeptRunning(item, request) && !haTaken.Contains(item.VmId)
        && (ChosenToStop(item, request) || request.NonMigratable == MaintenanceNonMigratable.Shutdown);

    private static bool ChosenToStop(ToolItemDto item, MaintenanceRequest request) =>
        GuestStatuses.IsRunning(item.Status) && !KeptRunning(item, request) && (request.ShutdownVmIds.Contains(item.VmId) || LeftOnLocalDisk(item, request));

    /// <summary>
    ///     Running VM on local disk left in place by a maintenance where the server stays on ("Move only"): neither
    ///     gone, nor shut down, nor any question.
    /// </summary>
    private static bool KeptRunning(ToolItemDto item, MaintenanceRequest request) =>
        RunningStays(item, request)
        || MaintenanceLocalDiskRules.KeptRunning(LeftOnLocalDisk(item, request), GuestStatuses.IsRunning(item.Status), request.Operations);

    /// <summary>Running VM left on on the node by the person ("Leave it running on the node"): neither gone, nor shut down, nor any question.</summary>
    private static bool RunningStays(ToolItemDto item, MaintenanceRequest request) =>
        GuestStatuses.IsRunning(item.Status) && request.RunningStayVmIds.Contains(item.VmId);

    /// <summary>Stopped VM or container left on the node by the person ("Leave on the node"): it does not leave, nothing else to do.</summary>
    private static bool StoppedStays(ToolItemDto item, MaintenanceRequest request) =>
        MaintenanceStoppedRules.Stays(GuestStatuses.IsRunning(item.Status), item.VmId, request.StoppedStayVmIds);

    /// <summary>VM on local disk left on its server ("Leave them and shut them down", maintenance of all nodes): no question.</summary>
    private static bool LeftOnLocalDisk(ToolItemDto item, MaintenanceRequest request) =>
        MaintenanceLocalDiskRules.Stays(item.LocalStorages.Count > 0, item.Locked,
            request.LocalDiskShutdownVmIds.Contains(item.VmId) ? MaintenanceLocalDisks.Shutdown : MaintenanceLocalDisks.Migrate);

    /// <summary>Running VM that stays on the node ("Load" check): see <see cref="MaintenancePlanner.StaysRunningOnNode" />.</summary>
    private static bool StaysRunning(MaintenanceSurvey survey, GuestSummary guest, IReadOnlyList<ToolItemDto> items)
    {
        var item = items.FirstOrDefault(i => i.VmId == guest.VmId);
        var leaves = item is not null && Leaves(item, survey.Request);
        return MaintenancePlanner.StaysRunningOnNode(guest.IsRunning, leaves, item is not null && WillStop(item, survey.Request, HaTaken(survey)),
            MaintenancePlanner.HaMoves(guest.HaState, leaves, survey.Operations, survey.HaMaintenanceAlready, blocked: HaBlocked(item, survey.Request)));
    }

    /// <summary>
    ///     Room on the other nodes: their RAM (a node in maintenance receives nothing), the running VMs that leave, the reserve beyond the
    ///     maintenance ceiling (above the Health threshold for the duration of the work).
    /// </summary>
    /// <summary>Stopped VMs that also leave at evacuation (no RAM to place).</summary>
    private static int StoppedLeaving(MaintenanceSurvey survey)
    {
        var items = survey.Evacuation?.Items ?? [];
        return MaintenanceStoppedRules.ToMove(survey.OnNode.Where(g => !g.IsPaused).Select(g => (g.VmId, g.IsRunning, items.Any(i => i.VmId == g.VmId && Leaves(i, survey.Request)))),
            survey.Request.StoppedStayVmIds, [.. survey.AlreadyShutDown.Keys]);
    }

    /// <summary>
    ///     The evacuation summary in one sentence: running and stopped VMs to move, RAM, free room; without "0 VM: 0 B" or
    ///     a second sentence for stopped VMs.
    /// </summary>
    internal static string LoadSentence(int running, int stopped, bool fits, string needed, string available, int reservePercent, int movedAnyway = 0)
    {
        var inv = CultureInfo.CurrentCulture;
        // VMs moved anyway are not counted in "running": the short sentence only holds without them.
        if (running == 0 && movedAnyway == 0)
        {
            return stopped == 0
                ? Messages.Maintenance_Check_LoadNothing
                : Words.Format(stopped, Messages.Maintenance_Check_LoadOnlyStopped_One, Messages.Maintenance_Check_LoadOnlyStopped_Many);
        }

        if (stopped == 0)
            return string.Format(inv, fits ? Messages.Maintenance_Check_LoadFits : Messages.Maintenance_Check_LoadTooHigh, running, needed, available, reservePercent);
        var stoppedPart = Words.Format(stopped, Messages.Maintenance_Check_StoppedNoRam_One, Messages.Maintenance_Check_StoppedNoRam_Many);
        return string.Format(inv, fits ? Messages.Maintenance_Check_LoadFitsStopped : Messages.Maintenance_Check_LoadTooHighStopped,
            running + stopped, running, needed, stoppedPart, available, reservePercent);
    }

    private (List<MaintenanceNodeLoad> Loads, List<GuestSummary> Moving, int Reserve) LoadPicture(MaintenanceSurvey survey)
    {
        var items = survey.Evacuation?.Items ?? [];
        // VMs moved anyway do not count in the room under the reserve: the person chose to exceed it (their host is checked by the plan).
        var moving = survey.OnNode.Where(g => g.HoldsMemory && !survey.Request.MoveAnywayVmIds.Contains(g.VmId) && items.Any(i => i.VmId == g.VmId && Leaves(i, survey.Request))).ToList();
        var loads = survey.Nodes.Select(n => new MaintenanceNodeLoad(n.Name, n.Online && !survey.Unavailable.ContainsKey(n.Name), n.MemUsed, n.MemTotal))
            .ToList();
        return (loads, moving, settings.MaintenanceReserve(survey.Datacenter));
    }

    private async Task<IReadOnlyList<JobStep>> PlanEvacuateAsync(MaintenanceRun run, CancellationToken ct)
    {
        var preview = await tools.PreviewEvacuationAsync(run.Datacenter.Id, run.Node, run.Request.ExcludedNodes, false, ct, run.Request.MoveAnywayVmIds);
        // RAM of the node before anything leaves: the return of a VM that fitted there is not questioned.
        if (run.MemUsedBefore == 0 && await NodeAsync(run, ct) is { MemUsed: > 0 } before)
            run.MemUsedBefore = before.MemUsed;
        var leaving = preview.Items.Where(i => Leaves(i, run.Request)).ToList();
        var steps = SnapshotSteps(run, leaving.Where(i => !i.Applicable).ToList());
        // "Remove the CD then migrate": the drive emptied by the "CD drive" action of the page (veto, audit), just before the migrations.
        steps.AddRange(leaving.Where(i => i.LocalCds.Count > 0 && run.Request.EjectCdVmIds.Contains(i.VmId)).Select(i =>
            new JobStep(F(Messages.Maintenance_Step_EjectCd, $"{i.Name} ({i.VmId})"), async (context, token) =>
            {
                if (!await StillOursAsync(run, i.VmId, evacuate: true, context, token))
                    return null;
                var result = await guests.SetCdromAsync(run.Datacenter.Id, i.VmId, new GuestCdromRequest(), run.User, token);
                return result.Upid;
            })));
        steps.AddRange(leaving.Select(i => MoveStep(run, i.VmId, $"{i.Name} ({i.VmId}) {run.Node} → {i.Argument}", i.Argument!, evacuate: true)));
        foreach (var kept in preview.Items.Where(i => KeptRunning(i, run.Request)))
            run.Stays[kept.VmId] = kept.Name;
        // Stopped VMs left on the node on request: a line names them.
        var stayed = preview.Items.Where(i => StoppedStays(i, run.Request)).Select(i => $"{i.Name} ({i.VmId})").ToList();
        if (stayed.Count > 0)
            steps.Add(Info(Messages.Maintenance_Stopped_Label, MaintenanceStoppedRules.Line(run.Node, stayed)));
        // Running VMs left on on request (partial maintenance): a line names them.
        var runningStayed = preview.Items.Where(i => RunningStays(i, run.Request)).Select(i => $"{i.Name} ({i.VmId})").ToList();
        if (runningStayed.Count > 0)
            steps.Add(Info(Messages.Maintenance_Running_Label, F(Messages.Maintenance_Running_Line, run.Node, ObjectList.Block(runningStayed))));
        // VMs shut down during the maintenance: those chosen (not enough room), and the non-migratable ones if the request says so.
        // The VMs that HA maintenance will move stay running for it (same rule as the preview, HaTaken).
        var ha = (await inventory.GetGuestsAsync(run.Datacenter, ct)).ToDictionary(g => g.VmId, g => g.HaState);
        var haTaken = preview.Items.Where(i => MaintenancePlanner.HaMoves(ha.GetValueOrDefault(i.VmId), Leaves(i, run.Request), run.Operations,
            haMaintenanceAlready: false, blocked: HaBlocked(i, run.Request))).Select(i => i.VmId).ToHashSet();
        // VMs the plan does not place under its reserve, without a choice from the person: tried at their turn, on the re-read RAM, after the
        // other migrations; beyond the question's ceiling, we ask (HA by default, otherwise the request choice).
        var retried = Retried(preview.Items, run.Request, haTaken);
        var stopping = preview.Items.Where(i => WillStop(i, run.Request, haTaken)).Except(retried).ToList();
        // VMs to shut down (right away or after the ceiling question) confirmed now: the gate is passed again before each stop.
        await ConfirmStopsAsync(run, [.. stopping, .. retried, .. leaving], ct);
        foreach (var item in stopping)
        {
            // A VM under HA: the "hastop" task only forwards the request, the VM stops afterwards; the step waits to see it stopped.
            steps.Add(new JobStep(F(Messages.Maintenance_Step_Shutdown, item.Name, item.VmId),
                (context, token) => ShutdownGuestAsync(run, item.VmId, item.Name, context, token),
                _ => run.NotOurs.ContainsKey(item.VmId) ? Task.CompletedTask : MarkShutDownAsync(run, item.VmId, item.Name)));
        }

        steps.AddRange(await LeftBehindStepsAsync(run, preview, ct));
        if (retried.Count > 0)
            steps.Add(ReevalStep(run, retried, haTaken));

        // Never an update or a restart if the evacuation is not complete: the check fails and the rest is suspended. A VM
        // under HA that stayed (brought back by HA, or left by the plan) is only mentioned when HA maintenance follows: it will move it,
        // and its check waits for it to be gone.
        steps.Add(new JobStep(F(Messages.Maintenance_EvacuationCheck_Label, run.Node), async (context, token) =>
        {
            var (left, forHa) = HaEvacuationRules.SplitLeft(await RunningOnNodeAsync(run, token), run.Operations.HasFlag(MaintenanceOperations.HaMaintenance));
            if (forHa.Count > 0)
                await context.ReportAsync(F(Messages.Maintenance_EvacuationCheck_HaLeft, forHa.Count, run.Node, Names(forHa)));
            if (left.Count == 0)
            {
                if (forHa.Count == 0)
                {
                    var empty = F(Messages.Maintenance_EvacuationCheck_Empty, run.Node);
                    await context.ReportAsync(empty);
                    await context.LiftWarningsAsync(JobRules.NodeNotEmptyKind(run.Node), empty);
                }

                return null;
            }

            var message = MaintenanceCountTexts.StillRunning(left.Count, run.Node, Names(left));
            // VM left on on request (it would not stop): said; the "empty node" check before the update or the
            // restart asks the question. Any other VM that stayed: the rest is suspended, as before.
            if (MaintenancePlanner.NeedsEmptyNode(run.Operations) && left.Any(g => !run.LeftRunning.ContainsKey(g.VmId) && !run.Stays.ContainsKey(g.VmId)))
                throw ApiException.InvalidState(message);
            context.Warn(message, JobRules.NodeNotEmptyKind(run.Node));
            return null;
        }) { Closing = true });
        return steps;
    }

    /// <summary>
    ///     VMs tried at their turn: running, that the plan does not place for lack of room under its reserve, without a choice from the person
    ///     (neither shut down, nor left, nor moved anyway); left to HA by the plan, or to be shut down because the request says "shut them down".
    /// </summary>
    private static List<ToolItemDto> Retried(IEnumerable<ToolItemDto> items, MaintenanceRequest request, IReadOnlySet<int> haTaken) =>
        [.. items.Where(i => IsRetried(i, request, haTaken))];

    /// <summary>
    ///     The single rule of "tried at its turn" (<see cref="Retried" />): the job step, the check, the badge, the step-by-step plan, the
    ///     simulation and the VM list say the same thing (a non-HA VM without room is no longer "stopped" by default, it is
    ///     tried at the right time and shut down only if there is no room).
    /// </summary>
    private static bool IsRetried(ToolItemDto item, MaintenanceRequest request, IReadOnlySet<int> haTaken) =>
        item.NoRoom && GuestStatuses.IsRunning(item.Status) && !Leaves(item, request) && !KeptRunning(item, request) && !ChosenToStop(item, request)
        && !request.MoveAnywayVmIds.Contains(item.VmId)
        && (haTaken.Contains(item.VmId) || request.NonMigratable == MaintenanceNonMigratable.Shutdown);

    /// <summary>
    ///     New attempt for the VMs the plan did not place (re-evaluated at each migration: migrate anyway, or ask
    ///     beyond the RAM threshold, or leave it to HA): started once the other migrations are finished, one VM after
    ///     another (the biggest first, like the plan) on the re-read RAM. A node holds it under the question's ceiling → migrated by
    ///     wilco (noted for the return); otherwise one question PER VM (so as not to break
    ///     anything): "Try anyway", "Leave it to HA" (default for an HA VM), "Shut down" (started again on return).
    /// </summary>
    private JobStep ReevalStep(MaintenanceRun run, IReadOnlyList<ToolItemDto> items, IReadOnlySet<int> haTaken) =>
        new(F(Messages.Maintenance_Reeval_Label, items.Count), async (context, token) =>
        {
            var ceiling = (int)settings.GetInteger(MaintenanceSettings.AskCeilingPercent);
            var guard = (int)settings.GetInteger(MaintenanceSettings.RamGuardPercent);
            // Nobody answered a question of this step: the following VMs take their default choice without waiting again.
            var unanswered = false;
            context.KeepsLabel = true;
            try
            {
                foreach (var item in items)
                    unanswered = await ReevalGuestAsync(run, context, item, haTaken.Contains(item.VmId), ceiling, guard, unanswered, token);
            }
            finally
            {
                context.KeepsLabel = false;
            }

            return null;
        }) { Closing = true };

    /// <summary>Decision for a VM at its turn, RAM re-read; null: it is no longer running on the node (gone, stopped).</summary>
    private async Task<ReevalDecision?> ReevalDecideAsync(MaintenanceRun run, int vmId, int ceiling, int guard, CancellationToken ct)
    {
        var guest = (await RunningOnNodeAsync(run, ct)).FirstOrDefault(g => g.VmId == vmId);
        if (guest is null)
            return null;
        var (plan, unavailable, need) = await FreshPlacementAsync(run, vmId, ct);
        lock (run.Arriving)
            return EvacuationReeval.Decide(plan.Candidates, plan.SourceNode, unavailable, ArrivingByNode(run, vmId), need, ceiling, guard);
    }

    /// <summary>
    ///     A VM at its turn: migrated if a node holds it under the ceiling; otherwise ITS question (name, least loaded node, its RAM after
    ///     arrival). "Try anyway" re-reads again: beyond the safeguard, wilco stops before, says so (step, audit) and asks again
    ///     for this VM without "Try anyway". Without an answer after "maintenance.question.attente": the default choice, audited.
    ///     Returns true if nobody answered (<paramref name="unanswered" /> already true: the default choice, without waiting).
    /// </summary>
    private async Task<bool> ReevalGuestAsync(MaintenanceRun run, JobStepContext context, ToolItemDto item, bool leftToHa, int ceiling, int guard,
        bool unanswered, CancellationToken ct)
    {
        var name = $"{item.Name} ({item.VmId})";
        if (await ReevalDecideAsync(run, item.VmId, ceiling, guard, ct) is not { } decision)
            return unanswered;
        if (decision.Verdict == ReevalVerdict.Migrate)
        {
            if (await ReevalMoveAsync(run, context, item, decision.Target!, guard, ct))
                return unanswered;
            // The RAM moved between the reading and the sending: stopped by the safeguard, we ask without "Try anyway".
            decision = decision with { Verdict = ReevalVerdict.Refused, Target = null };
        }

        var fallback = EvacuationReeval.Default(leftToHa);
        var minutes = Math.Max(1, settings.GetInteger(MaintenanceSettings.QuestionWaitMinutes));
        while (true)
        {
            var choices = EvacuationReeval.Choices(leftToHa, decision.Verdict == ReevalVerdict.Ask ? decision.Forced : null, decision.Percent);
            var fallbackLabel = choices.First(c => c.Id == fallback).Label;
            string answer;
            if (choices.Count == 1)
            {
                // Non-HA VM that no node takes under the safeguard: what the request said ("shut them down"), without a question.
                answer = choices[0].Id;
                await context.ReportAsync(F(Messages.Maintenance_Reeval_OnlyChoice, name, guard, choices[0].Label));
            }
            else if (unanswered)
            {
                answer = fallback;
                await context.ReportAsync(F(Messages.Maintenance_Reeval_DefaultNoWait, name, fallbackLabel));
                await audit.LogAsync(run.User, AuditActions.RunTool, AuditEntityTypes.VirtualMachine, item.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                {
                    EntityName = item.Name, Datacenter = run.Datacenter,
                    Detail = AuditDetail.Of(nameof(Messages.Maintenance_Reeval_DefaultNoWait), name, fallbackLabel)
                });
            }
            else
            {
                var instruction = decision.Verdict == ReevalVerdict.Ask
                    ? F(Messages.Maintenance_Reeval_Instruction, name, ceiling, decision.Node!, EvacuationReeval.Percent(decision.Percent), minutes, fallbackLabel)
                    : F(Messages.Maintenance_Reeval_InstructionRefused, name, guard,
                        decision.Node is null ? "" : F(Messages.Maintenance_Reeval_RefusedNode, decision.Node, EvacuationReeval.Percent(decision.Percent)), minutes,
                        fallbackLabel);
                var defaulted = false;
                answer = await context.AskAsync(new JobManualAction(instruction)
                {
                    Choices = choices, DefaultChoice = fallback, DefaultAfter = TimeSpan.FromMinutes(minutes), OnDefaulted = () => defaulted = true
                });
                unanswered = defaulted;
            }

            if (answer == EvacuationReeval.MoveAnyway)
            {
                // Re-read again, just before leaving: the safeguard holds even on "Try anyway".
                if (await ReevalDecideAsync(run, item.VmId, ceiling, guard, ct) is not { } fresh)
                    return unanswered;
                var target = fresh.Verdict == ReevalVerdict.Migrate ? fresh.Target : fresh.Forced;
                if (target is null)
                    await GuardRailStoppedAsync(run, context, item, fresh.Node, guard);
                else if (await ReevalMoveAsync(run, context, item, target, guard, ct))
                    return unanswered;
                decision = fresh with { Verdict = ReevalVerdict.Refused, Target = null, Forced = null };
                continue;
            }

            if (answer == EvacuationReeval.LeaveToHa)
            {
                await context.ReportAsync(F(Messages.Maintenance_Reeval_LeftToHa, name));
                return unanswered;
            }

            // Shut down during the maintenance like the VMs chosen before the start, noted; "Bring back" starts it again.
            run.Operations |= MaintenanceOperations.Return;
            await context.ReportAsync(F(Messages.Maintenance_Reeval_ShuttingDown, name));
            await ShutdownGuestAsync(run, item.VmId, item.Name, context, ct);
            if (!run.LeftRunning.ContainsKey(item.VmId) && !run.NotOurs.ContainsKey(item.VmId))
                await MarkShutDownAsync(run, item.VmId, item.Name);
            return unanswered;
        }
    }

    /// <summary>
    ///     Migration of a VM tried at its turn, without the plan's reserve (its room has just been re-read), never beyond the safeguard: same
    ///     steps, audits and attempts as the evacuation, noted for the return; a failure is said (the VM stays, the evacuation check
    ///     sees it). Returns false if the safeguard stopped it before leaving (said in the step and the audit): we ask again for this VM.
    /// </summary>
    private async Task<bool> ReevalMoveAsync(MaintenanceRun run, JobStepContext context, ToolItemDto item, string target, int guard, CancellationToken ct)
    {
        var name = $"{item.Name} ({item.VmId})";
        await context.ReportAsync(F(Messages.Maintenance_Reeval_Moving, name, target));
        var step = MoveStep(run, item.VmId, $"{name} {run.Node} → {target}", target, evacuate: true, anyway: true);
        string? upid;
        try
        {
            upid = await step.Run!(context, ct);
        }
        catch (MaintenanceGuardRailException)
        {
            // Already said in the step by the stopped migration; the audit keeps the sentence.
            await GuardRailStoppedAsync(run, context, item, target, guard, report: false);
            return false;
        }

        var task = upid is null ? null : await tracker.WaitAsync(upid, ct);
        if (upid is not null && !GuestMoveRules.RetryMoved(task?.State))
        {
            await context.ReportAsync(F(Messages.Maintenance_NodeBusy_RetryFailed, name, task?.ExitStatus ?? ""));
            return true;
        }

        if (upid is not null && step.OnSuccess is not null)
            await step.OnSuccess(ct);
        return true;
    }

    /// <summary>"Stopped before exceeding 99 % on pve2: VM not moved", in the step and the audit.</summary>
    private async Task GuardRailStoppedAsync(MaintenanceRun run, JobStepContext context, ToolItemDto item, string? node, int guard, bool report = true)
    {
        var name = $"{item.Name} ({item.VmId})";
        if (report)
            await context.ReportAsync(node is null ? F(Messages.Maintenance_GuardRail_NoNode, guard, name) : F(Messages.Maintenance_GuardRail_Stopped, guard, node, name));
        await audit.LogAsync(run.User, AuditActions.Migrate, AuditEntityTypes.VirtualMachine, item.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
        {
            EntityName = item.Name, Datacenter = run.Datacenter, Success = false,
            Detail = node is null
                ? AuditDetail.Of(nameof(Messages.Maintenance_GuardRail_NoNode), guard, name)
                : AuditDetail.Of(nameof(Messages.Maintenance_GuardRail_Stopped), guard, node, name)
        });
    }

    /// <summary>
    ///     Running VM that the start preview neither moves off, nor shuts down, nor leaves running: its own step, never a silent
    ///     absence (<see cref="MaintenanceStuckRules.LeftBehind" />); the preview's reason is on the step.
    /// </summary>
    private async Task<List<JobStep>> LeftBehindStepsAsync(MaintenanceRun run, ToolPreviewDto preview, CancellationToken ct)
    {
        var ha = (await inventory.GetGuestsAsync(run.Datacenter, ct)).ToDictionary(g => g.VmId, g => g.HaState);
        var steps = new List<JobStep>();
        foreach (var item in preview.Items)
        {
            var handled = Leaves(item, run.Request) || KeptRunning(item, run.Request) || ChosenToStop(item, run.Request)
                          || run.Request.NonMigratable == MaintenanceNonMigratable.Shutdown;
            var haMoves = MaintenancePlanner.HaMoves(ha.GetValueOrDefault(item.VmId), false, run.Operations, haMaintenanceAlready: false,
                blocked: HaBlocked(item, run.Request));
            var name = $"{item.Name} ({item.VmId})";
            var reason = string.IsNullOrWhiteSpace(item.Reason) ? Messages.Tool_Item_StaysPut : item.Reason;
            switch (MaintenanceStuckRules.LeftBehind(GuestStatuses.IsRunning(item.Status), handled, haMoves, item.ForceTarget))
            {
                case LeftBehindStep.Ask:
                    steps.Add(MoveStep(run, item.VmId, $"{name} {run.Node} → {item.ForceTarget}", item.ForceTarget!, evacuate: true, refusal: reason));
                    break;
                case LeftBehindStep.Refuse:
                    steps.Add(new JobStep(F(Messages.Maintenance_Step_LeftBehind, name, run.Node),
                        (_, _) => throw ApiException.InvalidState(F(Messages.Maintenance_Evacuate_CannotLeave, name,
                            run.Node, reason))));
                    break;
            }
        }

        return steps;
    }

    /// <summary>VM seen stopped (status re-read), at most for the "Clean shutdown of a VM" delay; false: it is still running.</summary>
    private async Task<bool> WaitStoppedAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds));
        while (true)
        {
            var guest = (await inventory.FindFreshGuestAsync(datacenterId, vmId, ct)).Guest;
            if (guest.IsStopped)
                return true;
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds))), time, ct);
        }
    }

    /// <summary>
    ///     Deletion of the snapshots blocking the VMs that leave: one step per VM (its snapshots one after the other, a VM locked
    ///     by a deletion refusing the next one), then a check run alone, once the deletions are finished, before the migrations. A
    ///     remaining snapshot is reported: its VM will not leave (Proxmox refuses its migration) and the evacuation check will say so.
    /// </summary>
    private List<JobStep> SnapshotSteps(MaintenanceRun run, IReadOnlyList<ToolItemDto> blocked)
    {
        if (blocked.Count == 0)
            return [];
        var steps = blocked.Select(i => new JobStep(
            F(Messages.Maintenance_Step_SnapshotDelete, i.Name, i.VmId, string.Join(", ", i.Snapshots)),
            token => DeleteBlockingSnapshotsAsync(run, i.VmId, i.Name, i.Snapshots, i.Argument!, token))).ToList();
        steps.Add(new JobStep(Messages.Maintenance_Step_SnapshotCheck, async (context, token) =>
        {
            var left = new List<string>();
            foreach (var item in blocked)
            {
                var names = (await guests.GetSnapshotsAsync(run.Datacenter.Id, item.VmId, token)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                left.AddRange(item.Snapshots.Where(names.Contains).Select(n => Words.Labeled(item.Name, n)));
            }

            if (left.Count > 0)
                context.Warn(F(Messages.Maintenance_SnapshotCheck_Left, ObjectList.Block(left)));
            else
                await context.ReportAsync(Messages.Maintenance_SnapshotCheck_Done);
            return null;
        }) { Guard = true });
        return steps;
    }

    /// <summary>The snapshots that hold back a VM, one after the other; the task of the last one is left to the caller to follow.</summary>
    private async Task<string?> DeleteBlockingSnapshotsAsync(MaintenanceRun run, int vmId, string vmName, IReadOnlyList<string> snapshots, string target, CancellationToken token)
    {
        // Identity gate: the VM seen at planning (name), confirmed at its step then passed again before each deletion (another machine
        // under the ID: refusal, no snapshot deleted).
        var shown = new GuestTarget { DatacenterId = run.Datacenter.Id, VmId = vmId, Name = vmName };
        var gate = await guests.ConfirmShownAsync([shown], token);
        foreach (var name in snapshots.SkipLast(1))
        {
            await gate.PassAsync(shown, token);
            await LeavesWithoutAsync(run, vmId, snapshots, target, token);
            var deleted = await guests.DeleteSnapshotAsync(run.Datacenter.Id, vmId, name, vmName, run.User, token);
            var task = await tracker.WaitAsync(deleted.Upid!, token);
            if (task.State != TaskState.Ok)
                throw ApiException.InvalidState(task.ExitStatus ?? name);
        }

        await gate.PassAsync(shown, token);
        await LeavesWithoutAsync(run, vmId, snapshots, target, token);
        return (await guests.DeleteSnapshotAsync(run.Datacenter.Id, vmId, snapshots[^1], vmName, run.User, token)).Upid;
    }

    /// <summary>
    ///     Before a deletion, everything else the migration would refuse (rights, storage, room, replication, lock): no snapshot lost for nothing. The
    ///     reserve is not counted here, the migration picks its node on the RAM of its turn.
    /// </summary>
    private Task LeavesWithoutAsync(MaintenanceRun run, int vmId, IReadOnlyList<string> snapshots, string target, CancellationToken token) =>
        guests.CheckMigrationAsync(run.Datacenter.Id, vmId, new MigrateRequest
        {
            TargetNode = target, Online = true, SharedStorage = true, TargetStorage = run.Request.ArrivalStorages.GetValueOrDefault(target),
            Reserve = MigrateReserve.None, DeleteSnapshots = snapshots
        }, run.User, token);

    private async Task<IReadOnlyList<JobStep>> PlanUpdateAsync(MaintenanceRun run, CancellationToken ct)
    {
        if (run.Firmware is { } firmware)
            return await PlanFirmwareAsync(run, firmware, ct);
        if (run.Major is { } major)
            return PlanMajor(run, major);
        var label = F(Messages.Maintenance_Step_Update, run.Node);
        var update = run.UpdateMode switch
        {
            // "Done" (update made by hand): something was installed; "Skip" leaves "nothing installed".
            MaintenanceUpdateMode.Ssh => new JobStep(label, (context, token) => SshUpgradeAsync(run, context, token), _ =>
            {
                run.NothingInstalled = false;
                return Task.CompletedTask;
            }),
            MaintenanceUpdateMode.Semaphore => new JobStep(label, (context, token) => upgrades.SemaphoreAsync(run.Datacenter, run.Node, run.User, context, token)),
            MaintenanceUpdateMode.Console => new JobStep(label, (context, token) => upgrades.ConsoleAsync(run.Datacenter, run.Node, run.User, context, token)),
            _ => JobStep.ManualAction(label, new JobManualAction(F(Messages.Maintenance_Manual_Update, run.Node),
                "apt update && apt full-upgrade"))
        };
        var only = run.Request.Packages;
        List<JobStep> steps =
        [
            // In place ("Update only"): the VMs stay, no "empty node" check.
            .. run.Request.UpdateInPlace ? Array.Empty<JobStep>() : [EmptyNodeStep(run, beforeUpdate: true)],
            new JobStep(Messages.Maintenance_Step_PackagesBefore, async (context, token) =>
            {
                var packages = await PackagesAsync(run, token);
                run.RestartPackage = packages.FirstOrDefault(p => PackageListRules.NeedsRestart(p.Package))?.Package;
                await context.ReportAsync(PackagesText(packages, before: true));
                return null;
            }),
            DownGuardStep(run),
            // Old kernels purged if /boot lacks space: through the SSH key only, never blocks.
            .. KernelsStep(run) is { } kernels ? [kernels] : Array.Empty<JobStep>(),
            update,
            new JobStep(Messages.Maintenance_Step_PackagesAfter, async (context, token) =>
            {
                var refreshed = await RefreshPackagesAsync(run, token);
                await RereadSoftwareAsync(run, token);
                var packages = await PackagesAsync(run, token);
                var text = (only.Count > 0 && packages.Count == 0 ? F(Messages.Maintenance_Packages_Only, ObjectList.Values(only)) : PackagesText(packages, before: false)) + (refreshed is null ? "" : " " + refreshed);
                if (packages.Count > 0)
                    context.Warn(text);
                else
                    await context.ReportAsync(text);
                return null;
            })
        ];

        // "No subscription" banner removed on this node (Tools › Subscription banner): the update of proxmox-widget-toolkit puts
        // it back, it is removed again through the SSH key. A failure blocks nothing: the step reports it.
        if (await ssh.IsReadyAsync(ct) && await tuning.WantsNagRemovalAsync(run.Datacenter.Id, run.Node, ct))
            steps.Add(new JobStep(F(Messages.Maintenance_Step_Nag, run.Node), (context, token) => ReapplyNagAsync(run, context, token)));
        // In place: the restart is not done; if it is needed (new kernel, needs-restart), the step says so.
        if (run.Request.UpdateInPlace)
            steps.Add(new JobStep(Messages.Maintenance_InPlace_RebootStep, async (context, token) =>
            {
                var updates = (await tools.UpdatesAsync(run.Datacenter.Id, token)).FirstOrDefault(u => u.Node == run.Node);
                // A kernel left pending on purpose (chosen packages alone) asks for nothing.
                if (updates is { RebootRequired: true } || (only.Count == 0 && updates is { KernelUpdatePending: true }))
                    context.Warn(F(Messages.Maintenance_InPlace_RebootNeeded, run.Node,
                        updates.InstalledKernel ?? updates.RunningKernel ?? Messages.Packages_Head_Reboot));
                // Microcode: Proxmox does not say that it waits for a restart.
                else if (run.RestartPackage is { } installed && updates is { Error: null } && updates.Packages.All(p => p.Package != installed))
                    context.Warn(F(Messages.Maintenance_InPlace_RebootNeeded, run.Node, installed));
                else
                    await context.ReportAsync(F(Messages.Maintenance_InPlace_NoReboot, run.Node));
                return null;
            }));
        return steps;
    }

    /// <summary>
    ///     Update, firmware side ("Empty then update"): re-read on the card right now; nothing left to do, the rest puts the
    ///     node back in service; otherwise empty node, quorum / Ceph guard, then one firmware at a time (those waiting for a restart are noted).
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanFirmwareAsync(MaintenanceRun run, FirmwareUpdateRequest request, CancellationToken ct)
    {
        var plan = await firmwares.PlanAsync(run.Datacenter, run.Node, request, ct);
        run.FirmwarePlan = plan;
        if (plan.Rows.Count == 0)
            return [Info(F(Messages.Hardware_Job_Title, run.Node),
                F(Messages.Hardware_Drain_NothingLeft, run.Node))];
        return [EmptyNodeStep(run), DownGuardStep(run), .. firmwares.UpdateSteps(plan, run.User, run.FirmwarePending)];
    }

    /// <summary>
    ///     Restart, firmware side: through the management card, only if a firmware is waiting for it (the return of the node is awaited by
    ///     "Check"); resume after an API shutdown: nothing is restarted (the wait is lost), a pending firmware will apply at the
    ///     next restart.
    /// </summary>
    private List<JobStep> PlanFirmwareRestart(MaintenanceRun run)
    {
        var label = F(Messages.Hardware_Step_Restart, run.Node);
        if (run.FirmwarePlan is not { } plan)
            return [Info(label, Messages.Hardware_Drain_ResumeRestart)];
        if (run.FirmwarePending.IsEmpty)
            return [Info(label, Messages.Hardware_NoRestart)];
        var restart = firmwares.RestartStep(plan, run.User, run.FirmwarePending, token => StopRefusalAsync(run, token),
            () => maintenances.CardStopSent(run.Datacenter.Id, run.Node));
        return
        [
            EmptyNodeStep(run), DownGuardStep(run, stops: true), .. MdsFailSteps(run), AfterGuard(run, restart) with { MaxDuration = restart.MaxDuration }
        ];
    }

    /// <summary>Removes the subscription banner again after the update; a failure is a step warning, nothing more.</summary>
    private async Task<string?> ReapplyNagAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        NodeSshRun result;
        try
        {
            result = await tuning.ReapplyNagAsync(run.Datacenter, run.Node, run.User, lines => context.AppendOutputAsync(lines), ct);
        }
        catch (ApiException ex)
        {
            // Arming dropped in the meantime: the rest of the maintenance does not depend on it.
            result = new NodeSshRun(false, ex.Message, null);
        }

        if (result.Success)
            await context.ReportAsync(F(Messages.Maintenance_Nag_Done, run.Node));
        else
            context.Warn(F(Messages.Maintenance_Nag_Failed, run.Node, result.Error));
        return null;
    }

    /// <summary>
    ///     Update through the SSH key: apt-get update then dist-upgrade through the node's restricted script, output copied into the step,
    ///     awaited at most "maintenance.mise-a-jour.delai". On timeout, apt is never cut in the middle (half-installed
    ///     packages): the command continues on the node, the step goes to a manual action (wait for it to end, then "Done"). Node
    ///     unreachable, key refused or error: manual action, with the output as evidence.
    /// </summary>
    private async Task<string?> SshUpgradeAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        // Repositories unreachable before any installation: retried, spaced further and further apart, then "Skip" allowed.
        var attempts = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.UpgradeAttempts));
        var first = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.UpgradeRetrySeconds));
        for (var attempt = 1;; attempt++)
        {
            var result = await SshUpgradeOnceAsync(run, context, ct);
            if (result.Success)
            {
                await context.ReportAsync(run.Request.Packages is { Count: > 0 } only
                    ? F(Messages.Maintenance_Packages_Only, ObjectList.Values(only))
                    : F(Messages.Maintenance_Ssh_UpgradeDone, run.Node));
                return null;
            }

            var unreachable = MaintenanceFrictionRules.UpgradeUnreachable(result.Output + "\n" + result.Tail + "\n" + result.Error);
            if (unreachable && attempt < attempts)
            {
                var wait = MaintenanceFrictionRules.UpgradeBackoff(attempt + 1, first);
                await context.ReportAsync(F(Messages.Maintenance_Ssh_UpgradeRetry, run.Node, attempt + 1, attempts, (int)wait.TotalSeconds));
                await Task.Delay(wait, time, ct);
                continue;
            }

            var manual = ManualUpgrade(run);
            var removals = run.Request.Packages.Count > 0 ? NodeSshRules.UpgradeOnlyRemovals(result.Output) : [];
            run.NothingInstalled = unreachable || removals.Count > 0;
            if (removals.Count > 0)
                throw new JobManualActionRequiredException(new JobManualAction(F(Messages.Maintenance_Packages_Removal, run.Node, ObjectList.Block(removals)),
                    manual, result.Tail, CanSkip: true));
            throw new JobManualActionRequiredException(unreachable
                ? new JobManualAction(F(Messages.Maintenance_Ssh_UpgradeUnreachable, run.Node, attempts, result.Error), manual, result.Tail, CanSkip: true)
                : new JobManualAction(F(Messages.Maintenance_Ssh_UpgradeFailed, run.Node, result.Error), manual, result.Tail, CanSkip: false));
        }
    }

    private static string ManualUpgrade(MaintenanceRun run) => run.Request.Packages is { Count: > 0 } only
        ? NodeSshRules.UpgradeOnlyManual(only)
        : NodeSshRules.ManualEquivalent(NodeSshCommand.Upgrade, run.Node);

    /// <summary>One apt run through the SSH key; on timeout, the manual action (apt is never cut).</summary>
    private async Task<NodeSshRun> SshUpgradeOnceAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        var minutes = settings.GetInteger(MaintenanceSettings.UpgradeMinutes);
        var manual = ManualUpgrade(run);
        var only = run.Request.Packages;
        // Output copied as long as the step is waiting for it; the command itself is never cancelled (neither on timeout nor on job cancellation).
        var forward = 1;
        var progress = NodeUpgradeRunner.ProgressReader(context);
        var upgrade = ssh.RunAsync(run.Datacenter, run.Node, only.Count > 0 ? NodeSshCommand.UpgradeOnly : NodeSshCommand.Upgrade, run.User,
            async lines =>
            {
                if (Volatile.Read(ref forward) != 1)
                    return;
                await context.AppendOutputAsync(lines);
                await progress(lines);
            }, CancellationToken.None, only.Count > 0 ? NodeSshRules.UpgradeOnlyArgument(only) ?? throw ApiException.Validation(Messages.Maintenance_Validation_Unknown) : null);
        var finished = false;
        try
        {
            finished = await BoundedWait.FinishedWithinAsync(upgrade, TimeSpan.FromMinutes(minutes), time, ct);
        }
        finally
        {
            if (!finished)
            {
                Interlocked.Exchange(ref forward, 0);
                _ = NoteLateUpgradeAsync(run, context, upgrade);
            }
        }

        if (!finished)
            throw new JobManualActionRequiredException(new JobManualAction(F(Messages.Maintenance_Ssh_UpgradeTimeout, run.Node, minutes), manual, CanSkip: false)
            {
                NotYet = () => AptStillRuns(upgrade, run.Node)
            });
        return await upgrade;
    }

    /// <summary>"Done" too early: the packages are still being installed, a restart now could leave a node that no longer starts.</summary>
    private static string? AptStillRuns(Task upgrade, string node) => upgrade.IsCompleted ? null : F(Messages.Maintenance_Ssh_UpgradeStillRunning, node);

    /// <summary>
    ///     apt finished after the wait timeout: its end is noted in the step output (otherwise it would only be in the
    ///     server log), successful or with the error and the last line, so that the person knows when to click "Done".
    /// </summary>
    private async Task NoteLateUpgradeAsync(MaintenanceRun run, JobStepContext context, Task<NodeSshRun> upgrade)
    {
        string line;
        try
        {
            var result = await upgrade;
            line = result.Success
                ? F(Messages.Maintenance_Ssh_UpgradeLateDone, run.Node)
                : F(Messages.Maintenance_Ssh_UpgradeLateFailed, run.Node, result.Error);
            logger.LogInformation("Mise à jour de {Node} par la clé SSH finie après l'attente : {Result}", run.Node, result.Error ?? "réussie");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Mise à jour de {Node} par la clé SSH finie en erreur après l'attente", run.Node);
            line = F(Messages.Maintenance_Ssh_UpgradeLateFailed, run.Node, ex.Message);
        }

        try
        {
            await context.AppendOutputAsync([line]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Fin d'apt de {Node} non notée dans l'étape (job terminé)", run.Node);
        }
    }

    private async Task<IReadOnlyList<JobStep>> PlanRebootAsync(MaintenanceRun run, CancellationToken ct) =>
        await RebootInsteadAsync(run, ct) ??
        [
            EmptyNodeStep(run),
            DownGuardStep(run, stops: true),
            .. MdsFailSteps(run),
            // Pin and restart: pinning then check, empty node and guards passed, just before the restart (rollback otherwise).
            .. NicPinSteps(run),
            AfterGuard(run, RebootStep(run)),
            WithScreen(run, WaitStoppedStep(run)),
            .. ReturnSteps(run),
            .. NicPinBackSteps(run)
        ];

    /// <summary>
    ///     Sending of the restart or shutdown of a single node, behind its guard. On failure, the guard is stale: replayed ("Fixed,
    ///     try again", sometimes much later, the cluster may have changed), it only goes again after the guard re-read right now, with the same
    ///     wait; if it does not pass, nothing is sent. As for a "Zone by zone" group (<see cref="ZoneRebootStep" />).
    /// </summary>
    private JobStep AfterGuard(MaintenanceRun run, JobStep send) =>
        new(send.Label, async (context, token) =>
        {
            if (run.GuardStale)
            {
                await GuardAsync(run, stops: true, context, token);
                run.GuardStale = false;
            }

            try
            {
                return await send.Run!(context, token);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or JobManualActionRequiredException))
            {
                run.GuardStale = true;
                throw;
            }
        }) { Guard = true };

    /// <summary>Node restart request (precondition: on failure, neither the stop nor the return is awaited).</summary>
    private JobStep RebootStep(MaintenanceRun run) =>
        new(F(Messages.Maintenance_Step_Reboot, run.Node), (context, token) => RebootAsync(run, context, token)) { Guard = true };

    /// <summary>
    ///     Restart decision for a node, the same for a single server and for a "Zone by zone" group: the steps to do
    ///     instead when it does not restart (firmwares, not requested, not required, nothing installed; resume after the sending: only its return is
    ///     awaited); null: it restarts.
    /// </summary>
    private async Task<IReadOnlyList<JobStep>?> RebootInsteadAsync(MaintenanceRun run, CancellationToken ct)
    {
        if (run.Firmware is not null)
            return PlanFirmwareRestart(run);
        if (run.Request.Reboot == MaintenanceRebootMode.Never)
            return [Info(Messages.Maintenance_Step_RebootDecision, Messages.Maintenance_RebootNotAsked)];
        // Resume after the restart was sent: it is not sent again, only the return of the node is awaited.
        if (run.PowerSentAt is not null)
            return [.. ReturnSteps(run), .. NicPinBackSteps(run)];

        // Update skipped after unreachable repositories: nothing installed, no restart unless one was already expected.
        if (run.NothingInstalled)
        {
            var pending = (await tools.UpdatesAsync(run.Datacenter.Id, ct)).FirstOrDefault(u => u.Node == run.Node);
            if (!MaintenanceFrictionRules.RebootAfterSkippedUpgrade(true, pending?.RebootRequired))
                return [Info(Messages.Maintenance_Step_RebootDecision, F(Messages.Maintenance_RebootNothingInstalled, run.Node))];
        }

        if (run.Request.Reboot == MaintenanceRebootMode.IfRequired)
        {
            var updates = (await tools.UpdatesAsync(run.Datacenter.Id, ct)).FirstOrDefault(u => u.Node == run.Node);
            if (updates is { RebootRequired: false })
            {
                return
                [
                    // List or kernels unreadable: no restart, and we say why (not "not required").
                    Info(Messages.Maintenance_Step_RebootDecision, (updates.KernelError ?? updates.Error) is { } unknown
                        ? F(Messages.Maintenance_RebootUnknown, unknown)
                        : F(Messages.Maintenance_RebootNotRequired, updates.RunningKernel ?? "?"))
                ];
            }
        }

        return null;
    }

    /// <summary>
    ///     Shut down: empty node, quorum / Ceph guard, clean shutdown (under the veto, audited; by hand without Sys.PowerMgmt), wait for it to be
    ///     offline, then the instruction: the job ends there, the node does not come back on its own (power on by hand, then the wizard with the
    ///     "Bring back" preset).
    /// </summary>
    private IReadOnlyList<JobStep> PlanShutdown(MaintenanceRun run)
    {
        // Resume after the shutdown was sent: it is not sent again; "Check" waits for the node to be powered on.
        if (run.PowerSentAt is { } sent)
            return [Info(F(Messages.Maintenance_Step_ShutdownSent, run.Node), F(Messages.Maintenance_ShutdownSent, run.Node, DisplayFormat.DateTime(sent)))];
        return
        [
            EmptyNodeStep(run),
            DownGuardStep(run, stops: true),
            .. MdsFailSteps(run),
            AfterGuard(run, new JobStep(F(Messages.Maintenance_Step_NodeShutdown, run.Node), (context, token) => ShutdownAsync(run, context, token)) { Guard = true }),
            WaitStoppedStep(run)
        ];
    }

    /// <summary>
    ///     Wait for the stop: observed by proof only (<see cref="NodeRebootRules" />): the node no longer answers the probe (twice in
    ///     a row) or it is re-read with a shorter uptime than before. An "offline" from the cluster or an impossible reading are not proof
    ///     (otherwise a stop would be declared in 0 s while the node is still running).
    /// </summary>
    private JobStep WaitStoppedStep(MaintenanceRun run) => new(F(Messages.Maintenance_Step_WaitDown, run.Node), async (context, token) =>
    {
        var watch = run.Watch ??= await waiter.WatchAsync(await AddressAsync(run, token), token);
        await waiter.WaitStoppedAsync(context, run.Node, run.UptimeBefore, watch, t => NodeAsync(run, t), token);
        run.StopConfirmed = true;
        return null;
    }) { Guard = true };

    private async Task<IReadOnlyList<JobStep>> PlanControlAsync(MaintenanceRun run, CancellationToken ct)
    {
        var steps = new List<JobStep>();
        // After "Shut down": the node is powered on by hand (IPMI, button); the step validates on its own as soon as it is seen online.
        if (run.Operations.HasFlag(MaintenanceOperations.Shutdown))
        {
            steps.Add(JobStep.ManualAction(F(Messages.Maintenance_Step_PowerOn, run.Node), new JobManualAction(F(Messages.Maintenance_NodeOff, run.Node), CanSkip: false)
            {
                Detect = async t => await NodeAsync(run, t) is { Online: true } node && (BeforeUptime(run) <= 0 || node.UptimeSeconds < BeforeUptime(run))
            }) with { Guard = true });
        }

        steps.AddRange(
        [
            new(F(Messages.Maintenance_Step_Online, run.Node), async (context, token) =>
            {
                var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeReturnMinutes));
                await OfferConsoleAsync(run, context, token);
                await WaitAsync(context, limit, F(Messages.Maintenance_WaitReturn_Timeout, run.Node, (int)limit.TotalMinutes), async t =>
                {
                    var node = await NodeAsync(run, t);
                    return node is { Online: true }
                        ? (true, F(Messages.Maintenance_Online, run.Node, DisplayFormat.Uptime(node.UptimeSeconds)))
                        : (false, F(Messages.Maintenance_WaitReturn_Waiting, run.Node));
                }, token);
                // Back, but it no longer virtualizes (motherboard changed, BIOS reset): re-read right
                // away, said as a warning; "Bring back" then holds back its VMs, the maintenance does not silently end "OK".
                if (NodeKvmRules.ReturnWarning(run.Node, (await maintenances.NoKvmNodesAsync(run.Datacenter, token, fresh: true)).Contains(run.Node)) is { } noKvm)
                    context.Warn(noKvm);
                return null;
            }) { Guard = true }
        ]);
        // Version upgrade: the target version re-read before anything else (backups, Ceph, return of the VMs).
        if (run.Major is { } major)
            steps.Add(MajorCheckStep(run, major));

        // Paused backups: resumed as soon as the node is online, before waiting for Ceph (a failure further on does not leave them cut).
        if (await ResumeBackupsStepAsync(run, ct) is { } resume)
            steps.Add(resume);

        // "Ceph healthy" is never skipped because a reading failed: only without Ceph (proven missing).
        if (run.Ceph != CephPresence.Absent)
        {
            steps.Add(new JobStep(Messages.Maintenance_Step_CephHealthy, async (context, token) =>
            {
                var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.CephHealthyMinutes));
                // New alerts for which "Wait" was chosen: the question is only asked again if they change.
                var waitingFor = "";
                // The time spent waiting for the answer does not count: "Wait" restarts a full timeout from the answer.
                var clock = new WaitDeadline(time.GetUtcNow(), limit);
                // Clock of a monitor not yet resynced after the restart: awaited alone, bounded, before any question.
                var stepStart = time.GetUtcNow();
                var skewLimit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.CephClockSkewMinutes));
                DateTimeOffset? skewSeen = null;
                await WaitAsync(context, limit, F(Messages.Maintenance_Ceph_Timeout, (int)limit.TotalMinutes), async t =>
                {
                    var reader = clients.CreateReader(run.Datacenter);
                    var ceph = await CephReader.ReadAsync(reader, await inventory.GetNodesAsync(run.Datacenter, t), CephParts.Status, t);
                    run.SeeCeph(ceph);
                    if (!ceph.Installed && run.CephWaived)
                    {
                        // Ceph guards set aside on request: said, without waiting until the deadline.
                        context.Warn(F(Messages.Maintenance_CephAsk_Waived, CephPresenceRules.Line(ceph.Error)));
                        return (true, CephPresenceRules.Line(ceph.Error));
                    }

                    if (!ceph.Installed)
                    {
                        // Silent Proxmox (the node is restarting): calm text, technical detail in the step output.
                        if (!ceph.Unreachable)
                            return (false, CephPresenceRules.Line(ceph.Error));
                        await context.AppendOutputAsync([F(Messages.Maintenance_Proxmox_Detail, CephPresenceRules.Line(ceph.Error))]);
                        return (false, ProxmoxWaiting(run.Node));
                    }

                    var pgs = CephStatusParser.Pgs(ceph.Status);
                    var osds = CephStatusParser.Osds(ceph.Status);
                    // Step bar: OSDs back, then PGs clean; the log keeps its lines.
                    await context.RecoveryAsync(new CephRecoveryDto(osds.Up, osds.Total, pgs.Clean, pgs.Total));
                    var checks = CephStatusParser.Checks(ceph.Status);
                    var settled = MaintenancePlanner.CephSettled(checks, pgs, osds, run.CephBaseline);
                    // Ceph clean but a new alert remains: waiting will not make it go away, the question is asked right away.
                    if (!settled.Healthy && CephNewAlertRules.OnlyNewAlertsRemain(checks, pgs, osds, run.CephBaseline) is { Count: > 0 } fresh
                        && CephNewAlertRules.Describe(fresh) is var described && described != waitingFor)
                    {
                        if (MaintenanceFrictionRules.WaitClockSkew([.. fresh.Select(f => f.Code)], run.StopConfirmed || run.PowerSentAt is not null,
                                time.GetUtcNow() - stepStart, skewLimit))
                        {
                            skewSeen ??= time.GetUtcNow();
                            return (false, F(Messages.Maintenance_Ceph_ClockSkewWaiting, run.Node, (int)skewLimit.TotalMinutes));
                        }

                        switch (await context.AskAsync(new JobManualAction(CephNewAlertRules.Instruction(fresh)) { Choices = CephNewAlertRules.Choices() }))
                        {
                            case CephNewAlertRules.Continue:
                                var left = F(Messages.Maintenance_CephNew_Waived, described);
                                context.Warn(left);
                                return (true, left);
                            case CephNewAlertRules.Wait:
                                waitingFor = described;
                                clock.Restart(time.GetUtcNow());
                                break;
                            default:
                                await jobs.CancelAsync(context.JobId, run.User);
                                throw ApiException.InvalidState(F(Messages.Maintenance_CephAsk_Stopped, described));
                        }
                    }

                    if (settled.Healthy && skewSeen is { } since)
                        await context.ReportAsync(F(Messages.Maintenance_Ceph_ClockSkewSettled, run.Node, (int)(time.GetUtcNow() - since).TotalSeconds));
                    return settled;
                }, token, clock: clock, node: run.Node);
                return null;
            }));
            if (run.Operations.HasFlag(MaintenanceOperations.Prepare))
                steps.Add(new JobStep(Messages.Maintenance_Step_NooutUnset, (context, token) => UnsetNooutAsync(run, context, token)) { GivesBack = true });
            else if (await LeftNooutAsync(run, ct) is { } previous)
            {
                // noout left by a previous maintenance of this node that remained unfinished (a shutdown, for example): removed here.
                steps.Add(new JobStep(Messages.Maintenance_Step_NooutUnset, async (context, token) =>
                {
                    if (!await UnsetNooutRetriedAsync(run, context, token))
                    {
                        throw new JobManualActionRequiredException(new JobManualAction(
                            F(Messages.Maintenance_Manual_Noout, run.Datacenter.Name, Messages.Maintenance_Manual_NooutUnset),
                            MaintenanceCleanup.NooutUnset));
                    }

                    await context.ReportAsync(F(Messages.Maintenance_NooutLeftoverUnset, run.Node, previous.Title));
                    return null;
                }) { GivesBack = true });
            }
        }

        return steps;
    }

    /// <summary>
    ///     Last finished maintenance of this node that handled noout, if it left it set (node shutdown, interruption before
    ///     "Check") and it still is: "Check" without "Prepare" ("Bring back" preset) removes it.
    /// </summary>
    private async Task<JobDto?> LeftNooutAsync(MaintenanceRun run, CancellationToken ct)
    {
        var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), await inventory.GetNodesAsync(run.Datacenter, ct), CephParts.Flags, ct);
        return NooutSet(ceph) ? await NooutLeftByAsync(run.Datacenter, run.Node, ct) : null;
    }

    /// <summary>
    ///     Finished maintenance of this node or of the whole cluster that set noout and did not remove it, according to the history. noout is one for
    ///     the cluster: the most recent maintenance that handled it, of any node, decides alone, the earlier ones have nothing left behind. Null: noout
    ///     does not belong to them (another node, someone else, or already taken back), it stays as is.
    /// </summary>
    private async Task<JobDto?> NooutLeftByAsync(Data.DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            var marked = pauseMarks is null ? null : await pauseMarks.NooutSetByWilcoAtAsync(datacenter.Id, ct);
            var page = await jobs.SearchAsync(new JobQuery { Tool = ToolIds.Maintenance, DatacenterId = datacenter.Id, PageSize = 50 }, ct);
            foreach (var summary in page.Items)
            {
                if (await jobs.GetAsync(summary.Id, ct) is not { IsFinished: true } job)
                    continue;
                // Cut between the order and its result: no message says it, the mark written just before the order does.
                if (MaintenanceResume.NooutOrdered(job, marked))
                    return MaintenanceCleanup.Covers(job, node) ? job : null;
                if (MaintenanceCleanup.HandledNoout(job))
                    return MaintenanceCleanup.LeftNoout(job) && MaintenanceCleanup.Covers(job, node) ? job : null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreadable history: noout is left as is (the cleanup of the previous maintenance still mentions it).
            logger.LogWarning(ex, "Maintenance de {Node} : historique des maintenances illisible, noout laissé tel quel", node);
        }

        return null;
    }

    /// <summary>
    ///     Return refused by the reserve: "Bring back anyway" migrates the VM with the reserve ignored (never beyond the physical RAM, Proxmox and the
    ///     veto decide); "Leave it where it is" notes it as returned (the banner forgets it) without touching it.
    /// </summary>
    private async Task<string?> AskReturnAnywayAsync(MaintenanceRun run, ToolItemDto planned, JobStepContext context, CancellationToken ct, bool ownStep = false,
        DateTimeOffset? since = null)
    {
        var name = $"{planned.Name} ({planned.VmId})";
        // Re-read after the other returns (closing step): the node's RAM is the one afterwards, no longer the one read during the parallel returns.
        inventory.Invalidate(run.Datacenter.Id);
        var fresh = (await tools.PreviewReturnAsync(run.Datacenter.Id, run.Node, [], ct)).Items.FirstOrDefault(i => i.VmId == planned.VmId);
        switch (MaintenanceFrictionRules.AfterReRead(fresh))
        {
            case ReturnReRead.Gone:
                await context.ReportAsync(F(Messages.Maintenance_ReturnAnyway_AlreadyBack, name, run.Node));
                return null;
            case ReturnReRead.Move:
                await context.ReportAsync(F(Messages.Maintenance_ReturnAnyway_FitsNow, name, run.Node));
                await BringBackAsync(run, fresh!, name, context, ct);
                return null;
        }

        var item = fresh!;
        // The node carried this VM before the maintenance, with more load than now: it comes back without a question, reserve
        // ignored like "Bring back anyway" (without that, the reserve refused it in 0 s and the step failed without a question). Refused
        // again: retried on its own for the bounded time (since <since> in "VMs that do not come back"), then the question; never a silent failure.
        if (run.MemUsedBefore > 0 && item.ForceTarget is not null && await NodeAsync(run, ct) is { MemUsed: > 0 } node
            && (await inventory.FindGuestAsync(run.Datacenter.Id, item.VmId, ct)).Guest is var guest
            && MaintenanceFrictionRules.ReturnsAsBefore(run.MemUsedBefore, node.MemUsed, guest.MemUsed, guest.MemTotal))
        {
            await context.ReportAsync(F(Messages.Maintenance_ReturnAnyway_AsBefore, name, run.Node));
            ReturnAnyway(run, item.VmId);
            var (limit, pause) = ReturnRamWindow();
            var (verdict, last) = await MaintenanceFrictionRules.RetryAsBeforeAsync(item,
                async current =>
                {
                    try
                    {
                        return await BringBackAsync(run, current, name, context, ct);
                    }
                    catch (MigrationRamRefusedException refused)
                    {
                        await context.ReportAsync(refused.Message);
                        return false;
                    }
                },
                async () =>
                {
                    inventory.Invalidate(run.Datacenter.Id);
                    return (await tools.PreviewReturnAsync(run.Datacenter.Id, run.Node, [], ct)).Items.FirstOrDefault(i => i.VmId == item.VmId);
                },
                async () => await context.ReportAsync(F(Messages.Maintenance_ReturnAsBefore_Waiting, name, run.Node, (int)limit.TotalMinutes)),
                time, since ?? time.GetUtcNow(), limit, pause, ct);
            switch (verdict)
            {
                case ReturnReRead.Move:
                    return null;
                case ReturnReRead.Gone:
                    await context.ReportAsync(F(Messages.Maintenance_ReturnAnyway_AlreadyBack, name, run.Node));
                    return null;
                case ReturnReRead.GiveUp:
                    context.Warn(F(Messages.Maintenance_ReturnAsBefore_Left, name, run.Node, last.Reason));
                    return null;
            }

            item = last;
        }

        // The step title is a question only while waiting for the answer, then says what was decided.
        if (ownStep)
            await context.RenameAsync(MaintenanceReturnRules.StepLabel(planned.Name, planned.VmId, asking: true));
        var answer = await context.AskAsync(new JobManualAction(F(Messages.Maintenance_ReturnAnyway_Instruction, name, run.Node, MaintenanceReturnRules.Clause(item.Reason), item.ForcePercent ?? 0))
        {
            Choices = MaintenanceReturnRules.AnywayChoices(item.ForcePercent ?? 0)
        });
        if (ownStep)
            await context.RenameAsync(MaintenanceReturnRules.StepLabel(planned.Name, planned.VmId, asking: false, answer));
        if (answer != MaintenanceReturnRules.BringBack)
        {
            // Left by choice: like "Leave it where it is" of the wizard, the return check does not count it as missing.
            run.UpdateRequest(r => r with { ReturnStayVmIds = [.. r.ReturnStayVmIds, item.VmId] });
            await evacuations.MarkReturnedAsync(run.Datacenter.Id, item.VmId, ct);
            await context.ReportAsync(F(Messages.Maintenance_ReturnAnyway_Left, name, item.Node));
            return null;
        }

        ReturnAnyway(run, item.VmId);
        await BringBackAsync(run, item, name, context, ct);
        return null;
    }

    /// <summary>VM brought back with the reserve ignored (only once in the request, even after the question following a refused "as before"
    /// return).</summary>
    private static void ReturnAnyway(MaintenanceRun run, int vmId) =>
        run.UpdateRequest(r => r.ReturnAnywayVmIds.Contains(vmId) ? r : r with { ReturnAnywayVmIds = [.. r.ReturnAnywayVmIds, vmId] });

    /// <summary>Bound and pause of the returns retried on their own (Settings: RAM wait for a return, time between two attempts).</summary>
    private (TimeSpan Limit, TimeSpan Pause) ReturnRamWindow() =>
        (TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.ReturnRamWaitMinutes)),
            TimeSpan.FromSeconds(Math.Max(5, settings.GetInteger(MaintenanceSettings.ReturnRamRetrySeconds))));

    /// <summary>
    ///     VMs that did not fit on the node in the return plan ("free: 0 B" on a node just emptied): re-read at intervals
    ///     for the bounded time, brought back as soon as there is room, the question if only the reserve refuses; the others stay, and it is said.
    /// </summary>
    private async Task<string?> RetryStuckReturnsAsync(MaintenanceRun run, IReadOnlyList<ToolItemDto> stuck, JobStepContext context, CancellationToken ct)
    {
        var (limit, pause) = ReturnRamWindow();
        var started = time.GetUtcNow();
        var left = stuck.ToDictionary(i => i.VmId);
        var (tries, back) = (1, 0);
        if (limit > TimeSpan.Zero)
            await context.ReportAsync(F(Messages.Maintenance_ReturnStuck_Waiting, left.Count, run.Node, (int)limit.TotalMinutes));
        while (true)
        {
            inventory.Invalidate(run.Datacenter.Id);
            var fresh = (await tools.PreviewReturnAsync(run.Datacenter.Id, run.Node, [], ct)).Items.ToDictionary(i => i.VmId);
            var waited = time.GetUtcNow() - started;
            foreach (var item in left.Values.ToList())
            {
                var now = fresh.GetValueOrDefault(item.VmId);
                var verdict = MaintenanceFrictionRules.StuckReturn(now, waited, limit);
                if (verdict == ReturnReRead.GiveUp)
                    left[item.VmId] = now!;
                if (verdict is ReturnReRead.Wait or ReturnReRead.GiveUp)
                    continue;
                left.Remove(item.VmId);
                if (verdict == ReturnReRead.Move)
                {
                    if (await BringBackAsync(run, now!, $"{now!.Name} ({now.VmId})", context, ct))
                        back++;
                }
                else if (verdict == ReturnReRead.Ask)
                    await AskReturnAnywayAsync(run, now!, context, ct, since: started);
            }

            if (left.Count == 0 || waited >= limit)
                break;
            await Task.Delay(pause, time, ct);
            tries++;
        }

        if (back > 0)
            await context.ReportAsync(F(Messages.Maintenance_ReturnStuck_Back, back, run.Node, tries));
        if (left.Count > 0)
            context.Warn(F(Messages.Maintenance_ReturnStuck, left.Count, run.Node, ObjectList.Block(left.Values.Select(i => $"{i.Name} ({i.VmId}) : {i.Reason}"))));
        return null;
    }

    /// <summary>Brings the VM back and follows its migration; true if it came back, false if the task failed (said, audited, return note kept).</summary>
    private async Task<bool> BringBackAsync(MaintenanceRun run, ToolItemDto item, string name, JobStepContext context, CancellationToken ct)
    {
        var step = MoveStep(run, item.VmId, $"{name} {item.Node} → {run.Node}", run.Node, evacuate: false);
        if (await MaintenanceReturnMove.RunAsync(step, tracker, context, ct) is not { } failed)
            return true;
        var reason = failed.ExitStatus ?? "";
        context.Warn(F(Messages.Maintenance_NodeBusy_RetryFailed, name, reason));
        await audit.LogAsync(run.User, AuditActions.Migrate, AuditEntityTypes.VirtualMachine, item.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
        {
            EntityName = item.Name, Datacenter = run.Datacenter, Success = false, Upid = failed.Upid,
            Detail = AuditDetail.Of(nameof(Messages.Maintenance_NodeBusy_RetryFailed), name, reason)
        });
        return false;
    }

    private async Task<IReadOnlyList<JobStep>> PlanReturnAsync(MaintenanceRun run, CancellationToken ct)
    {
        var preview = await tools.PreviewReturnAsync(run.Datacenter.Id, run.Node, run.Request.ReturnAnywayVmIds, ct);
        // Bringing the VMs back was not asked: only those that this maintenance shut down start again.
        if (!run.ReturnAsked)
            preview = preview with { Items = [] };
        // VMs left where they are: neither brought back nor awaited: noted as returned (the "to bring back" banner forgets them), said in the job.
        var left = preview.Items.Where(i => run.Request.ReturnStayVmIds.Contains(i.VmId)).ToList();
        preview = preview with { Items = [.. preview.Items.Where(i => !run.Request.ReturnStayVmIds.Contains(i.VmId))] };
        var steps = preview.Items.Where(i => i.Applicable)
            .Select(i => MoveStep(run, i.VmId, $"{i.Name} ({i.VmId}) {i.Node} → {run.Node}", run.Node, evacuate: false))
            .ToList();
        if (left.Count > 0)
        {
            steps.Insert(0, new JobStep(Messages.Maintenance_ReturnStay_Label, async (context, token) =>
            {
                foreach (var item in left)
                    await evacuations.MarkReturnedAsync(run.Datacenter.Id, item.VmId, token);
                await context.ReportAsync(F(Messages.Maintenance_ReturnStay_Line, run.Node,
                    ObjectList.Block(left.Select(i => F(Messages.Maintenance_GuestOnNode, i.Name, i.VmId, i.Node)))));
                return null;
            }));
        }
        // Local disks evacuated to another storage: sent back to their original storage once the VMs are back (closing, one by one).
        var pending = (await evacuations.PendingAsync(run.Datacenter.Id, run.Node, ct)).ToDictionary(p => p.VmId);
        steps.AddRange(preview.Items.Where(i => i.Applicable && pending.ContainsKey(i.VmId))
            .SelectMany(i => pending[i.VmId].Disks.Select(d => moves.ReturnDisk(run.Datacenter, run.User, run.Node, pending[i.VmId], i.Name, d))));
        // Refused by the reserve only: the question, "Bring back anyway" (reserve ignored, physical RAM respected) or "Leave it where it is".
        foreach (var item in preview.Items.Where(i => i is { Applicable: false, ForceTarget: not null }))
            // In closing: re-read after ALL the other returns (the "free" read during the parallel returns was wrong).
            steps.Add(new JobStep(MaintenanceReturnRules.StepLabel(item.Name, item.VmId, asking: false), (context, token) => AskReturnAnywayAsync(run, item, context, token, ownStep: true))
                { Closing = true });
        var stuck = preview.Items.Where(i => i is { Applicable: false, ForceTarget: null }).ToList();
        if (stuck.Count > 0)
        {
            // In closing: the node's RAM frees up after its return and the other returns; retried on its own, bounded.
            steps.Add(new JobStep(Messages.Maintenance_Step_ReturnStuck, (context, token) => RetryStuckReturnsAsync(run, stuck, context, token)) { Closing = true });
        }

        // End of return check: how many VMs came back, which are missing. In closing: after ALL the migrations of the
        // return (run along with them, it counted the last ones still in flight as "missing").
        if (preview.Items.Count > 0)
            steps.Add(new JobStep(Messages.Maintenance_Step_ReturnCheck, (context, token) =>
                CheckReturnAsync(run, [.. preview.Items.Where(i => !run.Request.ReturnStayVmIds.Contains(i.VmId))], context, token)) { Closing = true });

        // VMs shut down by a maintenance of this node interrupted before its return, noted on the node: started again here too.
        if (run.ReturnAsked)
            foreach (var noted in await shutdowns.PendingAsync(run.Datacenter.Id, run.Node, ct))
                run.ShutDown.TryAdd(noted.VmId, noted.Name);
        // Restarted in the meantime (by hand, or by a resume redoing this subtask): nothing to do, not a refused "Start".
        // In Proxmox startup order (groups by order, "up" delay before the next group), no longer in ID order.
        steps.AddRange(StartupOrderSteps.Flat(await RestartPlanAsync(run, ct), v => RestartStep(run, v.Key, v.Value), _ => null, time));

        if (steps.Count == 0)
            steps.Add(Info(Messages.Maintenance_Step_ReturnNothing, F(Messages.Maintenance_ReturnNothing, run.Node)));
        // HA maintenance exit done by this job: HA must see the node online before the migrations, which wilco runs itself.
        return HaReturnRules.WaitReady(run.Operations.HasFlag(MaintenanceOperations.HaExit), run.HaMaintenanceKept, preview.Items.Count(i => i.Applicable))
            ? [HaMaintenanceSteps.Ready(waiter, settings, clients, run.Datacenter, run.Node, () => run.HaExited), .. steps]
            : steps;
    }

    /// <summary>
    ///     VMs shut down by the maintenance, in startup groups ("startup" of each: one configuration reading per VM, in bounded
    ///     parallel; a single VM: nothing to read).
    /// </summary>
    private async Task<StartupPlan<KeyValuePair<int, string>>> RestartPlanAsync(MaintenanceRun run, CancellationToken ct)
    {
        var shut = run.ShutDown.OrderBy(v => v.Key).ToList();
        if (shut.Count <= 1)
            return StartupOrderRules.Start(shut, v => v.Key, _ => GuestStartup.None);
        var all = (await inventory.GetGuestsAsync(run.Datacenter, ct)).ToDictionary(g => g.VmId);
        var known = shut.Select(v => all.GetValueOrDefault(v.Key)).OfType<GuestSummary>().ToList();
        var read = await StartupOrderSteps.ReadAsync(clients.CreateReader(run.Datacenter), known,
            (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), logger, ct);
        var startups = known.Select((g, i) => (g.VmId, Startup: read[i])).ToDictionary(x => x.VmId, x => x.Startup);
        return StartupOrderRules.Start(shut, v => v.Key, v => startups.GetValueOrDefault(v.Key, GuestStartup.None));
    }

    /// <summary>Restart of a VM shut down by the maintenance; already running: nothing to do.</summary>
    private JobStep RestartStep(MaintenanceRun run, int vmId, string name)
    {
        // Left stopped without a proof of its identity: the step ends as a warning, which counts as a success for the note.
        var keepNote = false;
        return new JobStep(F(Messages.Maintenance_Step_Restart, name, vmId), async (context, token) =>
            {
                keepNote = false;
                GuestContext guest;
                try
                {
                    guest = await inventory.FindGuestAsync(run.Datacenter.Id, vmId, token);
                }
                catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
                {
                    // Deleted since it was shut down by the maintenance: nothing to restart, the note is closed.
                    await context.ReportAsync(F(Messages.Maintenance_RestartDeleted, name, vmId));
                    await shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None);
                    return null;
                }

                // Identity gate taken at planning (machine that this maintenance shut down), passed again before the start as before the stop:
                // ID destroyed, recreated or restored since (full history of the ID on each node): never started again, left as is.
                if (GateOf(run, vmId) is { } gate)
                {
                    try
                    {
                        await gate.PassAsync(Shown(run, vmId, name), token);
                    }
                    catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
                    {
                        await context.ReportAsync(F(Messages.Maintenance_RestartDeleted, name, vmId));
                        await shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None);
                        return null;
                    }
                    catch (GuestIdentityUnprovenException ex)
                    {
                        // Identity only not proven (history of a node unreadable): no start, the note stays for the next return.
                        keepNote = true;
                        var unproven = F(Messages.Maintenance_RestartUnproven, name, vmId, ex.Message);
                        await context.ReportAsync(unproven);
                        context.Warn(unproven);
                        return null;
                    }
                    catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
                    {
                        var notOurs = F(Messages.Maintenance_RestartNotOurs, name, vmId, ex.Message);
                        await context.ReportAsync(notOurs);
                        context.Warn(notOurs);
                        await shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None);
                        return null;
                    }
                }

                // Reused ID (safety): another VM carries the ID of the one the maintenance shut down; never started, the note is closed.
                // Only proof for a note without a gate (VM shut down by a previous job or before a resume).
                if (await ReplacedSinceShutDownAsync(run, guest, token))
                {
                    await context.ReportAsync(F(Messages.Maintenance_RestartReplaced, name, vmId));
                    await shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None);
                    return null;
                }

                var status = await clients.CreateReader(guest.Datacenter).GetAsync<PveGuestStatus>($"{guest.Path}/status/current", ct: token);
                if ((status.Status ?? guest.Guest.Status) == "running")
                {
                    await context.ReportAsync(F(Messages.Maintenance_RestartAlreadyRunning, name, vmId));
                    await shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None);
                    return null;
                }

                return (await guests.PowerAsync(run.Datacenter.Id, vmId, PowerAction.Start, run.User, token)).Upid;
            }, _ => keepNote ? Task.CompletedTask : shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None));
    }

    /// <summary>
    ///     Is the VM with this ID another one than the one noted as shut down by the maintenance (<see cref="GuestLifeRules.Replaced" />): born
    ///     after the note,
    ///     or with another name (doubt: no start)? Nothing noted for this ID (VM shut down then started elsewhere): no.
    /// </summary>
    private async Task<bool> ReplacedSinceShutDownAsync(MaintenanceRun run, GuestContext guest, CancellationToken ct)
    {
        var noted = (await shutdowns.PendingAsync(run.Datacenter.Id, run.Node, ct))?.FirstOrDefault(s => s.VmId == guest.Guest.VmId);
        if (noted is null)
            return false;
        var born = (await guests.GetCreationAsync(run.Datacenter.Id, guest.Guest.VmId, ct))?.Latest;
        return GuestLifeRules.Replaced(noted.CreatedAt, born, TimeSpan.FromSeconds(settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds)),
            noted.Name, guest.Guest.Name);
    }
}
