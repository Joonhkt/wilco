using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Windows Update inside a Windows VM (Windows part): successive passes (search, download, installation KB by
///     KB); between two, the restart that Windows asks for, if the box is ticked, the bounded wait for the QEMU agent, then the resume. The
///     state is in the job (not in the VM): a restart of the VM does not lose it. Timeouts from the Settings: agent wait, restarts at most,
///     total duration.
/// </summary>
internal sealed partial class GuestPackagesService
{
    private int MaxReboots => (int)Math.Clamp(settings.GetInteger(PaquetsSettings.WindowsMaxReboots), 0, 10);

    private TimeSpan TotalTime => TimeSpan.FromHours(Math.Max(1, settings.GetInteger(PaquetsSettings.WindowsTotalHours)));

    /// <summary>
    ///     Steps of a Windows VM: snapshot, pass 1, then (box ticked) each allowed restart and its resume, winget, and the final check;
    ///     a step that became useless (Windows asks for nothing more) says so and passes.
    /// </summary>
    private List<JobStep> WindowsSteps(PackageRun run)
    {
        run.Deadline = time.GetUtcNow() + TotalTime;
        var steps = new List<JobStep>();
        if (run.Snapshot is { } name)
        {
            // Same step as on Linux: "kept" once the task has finished successfully, otherwise neither auto deletion nor "snapshot kept" in the summary.
            steps.Add(new JobStep(F(Messages.Packages_Step_Snapshot, name, run.Guest.Name), async (_, token) => await SnapshotAsync(run, name, token), _ =>
            {
                run.SnapshotTaken = true;
                return Task.CompletedTask;
            })
            {
                Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Snapshot, run.Guest.VmId, null),
                Explain = (message, _) => Task.FromResult(ExplainSnapshotFailure(message))
            });
        }

        var write = new TokenArmingWrite(TokenArmingRules.Packages, run.Guest.VmId, null);
        steps.Add(new JobStep(F(Messages.Packages_Win_StepPass, 1, ModeLabel(run.Request)), (context, token) => GuardedAsync(run, context, async () =>
        {
            await WithUpdateBarAsync(run, context, async () =>
            {
                await WindowsPassAsync(run, context, 1, token);
                return 0;
            });
            return null;
        })) { TokenWrite = write, MaxDuration = TotalTime });

        if (run.Request.Reboot)
        {
            for (var reboot = 1; reboot <= MaxReboots; reboot++)
            {
                var n = reboot;
                steps.Add(new JobStep(F(Messages.Packages_Win_StepReboot, n), (context, token) => GuardedAsync(run, context, async () =>
                {
                    if (!run.NeedsReboot || run.Reboots != n - 1)
                    {
                        await context.ReportAsync(Messages.Packages_Win_NotNeeded);
                        return null;
                    }

                    await RebootAndWaitAsync(run, context, n, token);
                    return null;
                })) { Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Reboot, run.Guest.VmId, null), MaxDuration = TotalTime });
                steps.Add(new JobStep(Messages.Packages_Win_StepResume, (context, token) => GuardedAsync(run, context, async () =>
                {
                    if (run.Reboots != n)
                    {
                        await context.ReportAsync(Messages.Packages_Win_NotNeeded);
                        return null;
                    }

                    await WithUpdateBarAsync(run, context, async () =>
                    {
                        await WindowsPassAsync(run, context, n + 1, token);
                        return 0;
                    });
                    return null;
                })) { TokenWrite = write, MaxDuration = TotalTime });
            }
        }

        if (run.Request.Winget)
        {
            steps.Add(new JobStep(Messages.Packages_Win_StepWinget, (context, token) => GuardedAsync(run, context, async () =>
            {
                await WingetAsync(run, context, token);
                return null;
            })) { TokenWrite = write, MaxDuration = TotalTime });
        }

        steps.Add(new JobStep(Messages.Packages_Win_StepCheck, async (context, token) =>
        {
            await CheckWindowsAsync(run, context, token);
            // Build and KBs read again after the restarts: the fixed vulnerability disappears right away.
            await RereadSoftwareAsync(run, token);
            return null;
        }) { Closing = true });
        AddAutoCheckStep(run, steps);
        return steps;
    }

    /// <summary>Named updates: the KBs of the "one package" mode (from a vulnerability), otherwise the ticked drivers or upgrades.</summary>
    private static IReadOnlyList<string> Wanted(GuestPackagesRequest request) => request.Mode == PackageUpdateMode.Package ? request.Packages : request.Include;

    /// <summary>A Windows VM of a bulk update: passes and restarts in its step; it keeps its place while it restarts.</summary>
    private async Task RunWindowsBulkAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        run.Deadline = time.GetUtcNow() + TotalTime;
        await WindowsPassAsync(run, context, 1, ct);
        while (run.NeedsReboot && run.Request.Reboot && run.Reboots < MaxReboots)
        {
            await RebootAndWaitAsync(run, context, run.Reboots + 1, ct);
            await WindowsPassAsync(run, context, run.Reboots + 1, ct);
        }

        if (run.Request.Winget && run.Guest.Winget == true)
            await WingetAsync(run, context, ct);
        var updated = F(run.Updated == 1 ? Messages.Packages_Win_KbOne : Messages.Packages_Win_KbMany, run.Updated);
        Record(run, context, true, run.NeedsReboot, run.End?.RebootReason);
        await RereadSoftwareAsync(run, ct);
        if (run.Warning is { } warning)
            context.Warn($"{updated} · {warning}");
        else if (run.NeedsReboot)
            context.Warn(F(Messages.Packages_Bulk_RebootNeeded, updated));
        else
            await context.ReportAsync(run.Reboots > 0 ? F(Messages.Packages_Win_DoneRebooted, updated, run.Reboots) : F(Messages.Packages_Bulk_NoReboot, updated));
    }

    /// <summary>One pass of Windows Update (search, download, installation KB by KB), followed to the end; failed KBs retained.</summary>
    private async Task WindowsPassAsync(PackageRun run, JobStepContext context, int pass, CancellationToken ct)
    {
        if (time.GetUtcNow() > run.Deadline)
            throw new InvalidOperationException(F(Messages.Packages_Win_TooLong, (int)TotalTime.TotalHours));
        var (mode, extra) = PackageUpdateRules.WindowsWire(run.Request.Mode, Wanted(run.Request));
        var runId = PackageUpdateRules.RunId(Guid.NewGuid());
        var argument = PackageUpdateRules.WindowsArgument(run.Guest.VmId, mode, runId, extra)
                       ?? throw ApiException.Validation(F(Messages.Packages_Invalid, NodeSshRules.PackagesMax));
        var (end, output, _) = await FollowAsync(run, context, argument, runId, ct);
        run.End = end;
        run.Updated += PackageUpdateRules.Updated(output);
        run.NeedsReboot = end.RebootRequired;
        run.Warning = PackageUpdateRules.WindowsWarning(output) ?? run.Warning;
        if (end.RebootRequired)
            store.MarkReboot(run.Guest.DatacenterId, run.Guest.VmId, end.RebootReason, time.GetUtcNow());
        Record(run, context, end.Code is 0 or 1, end.RebootRequired, end.RebootReason);
        var installed = PackageUpdateRules.Updated(output);
        var failures = PackageUpdateRules.WindowsFailures(output);
        // Windows Server out of support: a search that delivers nothing is not "up to date", the failure says so (after the summary and the reboot
        // indicator).
        if (PackageUpdateRules.WindowsOutOfSupportFailure(run.Guest.System, end.Code, run.Updated))
            throw new InvalidOperationException(F(Messages.Packages_Failed_WindowsEndOfSupport, run.Guest.System));
        // Code 2: the search itself failed (policy, service stopped); 1: at least one KB failed, the others installed.
        if (end.Code >= 2)
            throw new InvalidOperationException(PackageUpdateRules.FailureReason(output, end.Code));
        var said = F(Messages.Packages_Win_PassDone, installed, installed + failures.Count)
                   + (end.RebootRequired ? Words.Semicolon + F(Messages.Packages_Win_RebootAsked, end.RebootReason ?? "Windows") : "");
        if (run.Bulk)
            await context.ReportAsync($"{ModeLabel(run.Request, true)} · {said}");
        else if (failures.Count > 0)
            context.Warn(said + Words.Semicolon + PackageUpdateRules.WindowsWarning(output));
        else
            await context.ReportAsync(said);
        _ = pass;
    }

    /// <summary>
    ///     Restart requested by Windows: the VM restarts (Windows finishes installing), then wilco waits for the QEMU agent, at most the delay
    ///     of the Settings; beyond that, the step fails and says so (nothing is undone, the snapshot is kept).
    /// </summary>
    private async Task RebootAndWaitAsync(PackageRun run, JobStepContext context, int reboot, CancellationToken ct)
    {
        var guest = run.Guest;
        var wait = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(PaquetsSettings.WindowsAgentWaitMinutes)));
        await context.ReportAsync(F(Messages.Packages_Win_Rebooting, reboot, run.End?.RebootReason ?? "Windows"));
        await PassGateAsync(run, ct);
        var result = await guests.PowerAsync(guest.DatacenterId, guest.VmId, PowerAction.Reboot, run.User, ct);
        OwnStep(run, result.Upid);
        if (result.Upid is { } upid && await tracker.WaitAsync(upid, ct) is var task && !PackageUpdateRules.RebootSucceeded(task.State))
            throw new InvalidOperationException(F(Messages.Packages_Reboot_Failed, task.ExitStatus ?? task.State.ToString()));
        var started = time.GetUtcNow();
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.LogRefreshSeconds)));
        while (true)
        {
            await Task.Delay(pause, time, ct);
            var elapsed = time.GetUtcNow() - started;
            if (await AgentAnswersAsync(run, ct))
            {
                run.Reboots = reboot;
                run.NeedsReboot = false;
                store.ClearReboot(guest.DatacenterId, guest.VmId);
                Record(run, context, true, false, null);
                await context.ReportAsync((run.Bulk ? $"{ModeLabel(run.Request, true)} · " : "") + F(Messages.Packages_Win_AgentBack, JobRules.Elapsed(started, time.GetUtcNow(), time.GetUtcNow())));
                return;
            }

            if (elapsed > wait)
            {
                // Summary kept for the operation page: the "Resume tracking" card.
                (run.AgentLost, run.AgentWaitMinutes) = (reboot, (int)wait.TotalMinutes);
                Record(run, context, false, true, run.End?.RebootReason);
                throw new InvalidOperationException(F(Messages.Packages_Win_AgentLost, (int)wait.TotalMinutes, run.Snapshot ?? Messages.Packages_Audit_NoSnapshot));
            }

            await context.ReportAsync((run.Bulk ? $"{ModeLabel(run.Request, true)} · " : "")
                                      + F(Messages.Packages_Win_AgentWait, reboot, JobRules.Elapsed(started, time.GetUtcNow(), time.GetUtcNow()), (int)wait.TotalMinutes));
        }
    }

    /// <summary>The QEMU agent answers (agent/get-osinfo, read): the VM has restarted and Windows is ready.</summary>
    private async Task<bool> AgentAnswersAsync(PackageRun run, CancellationToken ct)
    {
        try
        {
            var node = (await inventory.FindGuestAsync(run.Guest.DatacenterId, run.Guest.VmId, ct)).Guest.Node;
            return await AgentAnswersAsync(run.Datacenter, node, run.Guest.VmId, TimeSpan.FromSeconds(10), ct);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>The QEMU agent of the VM answers a reading (agent/get-osinfo), within the given delay.</summary>
    private async Task<bool> AgentAnswersAsync(DatacenterRecord datacenter, string node, int vmId, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/qemu/{vmId}/agent/get-osinfo", null, timeout, ct);
            return true;
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException or ApiException)
        {
            return false;
        }
    }

    /// <summary>Programs through winget, after Windows Update; winget absent from the VM: said and skipped.</summary>
    private async Task WingetAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        if (run.Guest.Winget != true)
        {
            await context.ReportAsync(Messages.Packages_Win_NoWinget);
            return;
        }

        var runId = PackageUpdateRules.RunId(Guid.NewGuid());
        var argument = PackageUpdateRules.WindowsArgument(run.Guest.VmId, "winget", runId, []) ?? throw ApiException.Validation(Messages.Packages_NotStarted);
        var (end, _, _) = await FollowAsync(run, context, argument, runId, ct);
        var apps = run.Guest.WingetApps;
        var said = F(Messages.Packages_Win_WingetDone, apps.Count, ObjectList.Block(apps.Select(a => a.Name).Take(3)));
        if (end.Code != 0)
            context.Warn(F(Messages.Packages_Win_WingetFailed, end.Code));
        else if (run.Bulk)
            await context.ReportAsync($"{ModeLabel(run.Request, true)} · {said}");
        else
            await context.ReportAsync(said);
    }

    /// <summary>
    ///     Final check: nothing pending any more (read again), no restart outstanding; otherwise a warning that says what (restart
    ///     needed and its KB, KBs still offered).
    /// </summary>
    private async Task CheckWindowsAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        var pending = await ReadPendingAsync(run, ct);
        if (pending is not null && !pending.Failed)
            store.RecordPending(run.Guest.DatacenterId, pending, time.GetUtcNow());
        var left = pending?.Windows is { } windows
            ? PackageUpdateRules.Selected(windows.Updates, run.Request.Mode, Wanted(run.Request)).Select(u => u.Kb ?? u.Title).ToList()
            : [];
        var reboot = run.NeedsReboot || pending?.RebootRequired == true;
        Record(run, context, run.End?.Code is 0 or 1, reboot, run.End?.RebootReason);
        if (reboot)
            context.Warn(F(Messages.Packages_Win_RebootPending, run.End?.RebootReason ?? Messages.Packages_Check_YesUnknown));
        else if (left.Count > 0)
            context.Warn(F(Messages.Packages_Win_StillPending, left.Count, ObjectList.Block(left.Take(3))));
        else
            await context.ReportAsync(Messages.Packages_Win_CheckOk);
    }
}
