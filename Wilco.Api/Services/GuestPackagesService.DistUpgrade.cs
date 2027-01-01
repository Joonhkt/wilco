using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Major release upgrade of a Debian VM through the maintenance SSH key: checks read
///     first ("dist-check", nothing is written), mandatory snapshot, upgrade detached inside the VM ("dist-upgrade", followed by
///     "pkg-status" with the package bar), restart through the lifecycle, check afterwards (version read again, failed units). One VM at a
///     time, each step a gatekeeper: the first failure stops everything, what to do next is said (<see cref="DistUpgradeSequence" />), the
///     snapshot remains. Same job as package updates (only one at a time per VM), under its own number (VM 69, bulk 97).
/// </summary>
internal sealed partial class GuestPackagesService
{
    public async Task<DistUpgradeOfferDto> GetDistOfferAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Qemu || context.Guest.IsTemplate)
            return new DistUpgradeOfferDto();
        var os = software.Get(datacenterId, vmId)?.Read?.Os;
        return DistUpgradeRules.ForGuest(os?.Id, os?.Version) is { } rule
            ? new DistUpgradeOfferDto { Offered = true, From = rule.FromLabel, To = rule.ToLabel }
            : new DistUpgradeOfferDto();
    }

    public async Task<DistUpgradeStateDto> GetDistUpgradeAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct) =>
        (await DistStateAsync(datacenterId, vmId, user, ct)).State;

    /// <summary>State of the dialog and what is needed to launch (rule, reading, VM described); nothing is written.</summary>
    private async Task<(DistUpgradeStateDto State, DistUpgradeRule? Rule, DistCheckRead? Read, GuestPackagesGuestDto? Guest)> DistStateAsync(
        string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        var state = new DistUpgradeStateDto { DatacenterId = datacenterId, VmId = vmId, Name = guest.Name, Node = guest.Node };
        if (guest.Type != GuestType.Qemu || guest.IsTemplate)
            return (state with { Blocked = Messages.Dist_Blocked_NotVm }, null, null, null);
        var os = software.Get(datacenterId, vmId)?.Read?.Os;
        if (DistUpgradeRules.ForGuest(os?.Id, os?.Version) is not { } rule)
            return (state with { Blocked = Messages.Dist_Blocked_NoRule }, null, null, null);
        state = state with { From = rule.FromLabel, To = rule.ToLabel, Snapshot = DistUpgradeRules.SnapshotName(rule, time.GetLocalNow()) };

        var described = await DescribeAsync(datacenterId, vmId, [], ct);
        if (described.Blocked is { } blocked)
            return (state with { Blocked = blocked }, rule, null, described);
        var read = await ReadDistAsync(context.Datacenter, guest.Node, vmId, user, ct);
        if (read is null)
            return (state with { Blocked = Messages.Dist_Blocked_Unread }, rule, null, described);
        var checks = DistUpgradeRules.GuestChecks(read, rule, described.SnapshotBlocked,
            settings.GetInteger(PaquetsSettings.DistMinFreeMb) * 1024, settings.GetInteger(PaquetsSettings.DistMinBootMb) * 1024);
        return (state with { Checks = checks, Repos = DistUpgradeRules.ThirdParty(read, rule), Blocked = DistUpgradeRules.Blocked(checks) }, rule, read, described);
    }

    /// <summary>"dist-check" inside the VM (read only, neither armed nor audited); null if the reading fails.</summary>
    private async Task<DistCheckRead?> ReadDistAsync(DatacenterRecord datacenter, string node, int vmId, AppUser user, CancellationToken ct)
    {
        var read = await ssh.RunAsync(datacenter, node, NodeSshCommand.DistCheck, user, static _ => Task.CompletedTask, ct, DistUpgradeRules.CheckArgument(vmId));
        if (!read.Success)
        {
            logger.LogInformation("Montée de version : lecture de {Vm} impossible ({Error})", vmId, read.Error ?? read.Stderr);
            return null;
        }

        var parsed = DistUpgradeRules.ParseCheck(read.Output.Split('\n'));
        return parsed.Os is null ? null : parsed;
    }

    public async Task<JobDto> StartDistUpgradeAsync(DistUpgradeRequest request, AppUser user, CancellationToken ct, AccessInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targets = guests.CheckLotTargets(request.Targets);
        var datacenterIds = targets.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        if (datacenterIds.Count != 1)
            throw ApiException.Validation(Messages.Packages_OneDatacenter);
        var datacenter = await inventory.GetDatacenterAsync(datacenterIds[0], ct);
        // Arming checked right away (clear refusal in the dialog), then by each command and each write of the job.
        await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.DistUpgrade, ct);

        var runs = new List<PackageRun>();
        var refused = new List<string>();
        var recent = jobs.GetRecent();
        var request0 = new GuestPackagesRequest { Targets = targets, Mode = PackageUpdateMode.All, Snapshot = true, AutoDelete = SnapshotAutoDelete.Manual, Reboot = true };
        foreach (var target in targets)
        {
            var (state, rule, read, described) = await DistStateAsync(target.DatacenterId, target.VmId, user, ct);
            if (state.Blocked is { } reason || rule is null || read is null || described is null)
                refused.Add(Words.Labeled(state.Name, state.Blocked ?? Messages.Dist_Blocked_Unread));
            else if (PackagesJobActions.RunningOn(recent, target.DatacenterId, target.VmId) is { } running)
                refused.Add(F(Messages.Lock_Busy, state.Name, running.Title));
            else if (DistUpgradeRules.Keep([.. request.KeepRepos.Where(k => state.Repos.Any(r => r.Name == k))], state.Repos) is not { } keep)
                throw ApiException.Validation(Messages.Dist_Invalid_Repos);
            else
                runs.Add(new PackageRun(datacenter, described, request0, user)
                {
                    Bulk = targets.Count > 1, Inputs = inputs, Dist = rule, Keep = keep, FailedBefore = read.FailedUnits,
                    Snapshot = state.Snapshot
                });
        }

        // A request that names a repository no VM has: refused (never a name sent to the script without having been read).
        if (request.KeepRepos.Any(k => !runs.Any(r => r.Keep.Contains(k, StringComparer.Ordinal))) && runs.Count > 0)
            throw ApiException.Validation(Messages.Dist_Invalid_Repos);
        if (runs.Count == 0)
            throw ApiException.Validation(string.Join(Words.Semicolon, refused));
        // Control input: the name of the VM (one), or the number of VMs launched (batch).
        var expected = runs.Count == 1 && targets.Count == 1 ? runs[0].Guest.Name : runs.Count.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(request.Confirm?.Trim(), expected, StringComparison.Ordinal))
            throw ApiException.Validation(F(Messages.Dist_Invalid_Confirm, expected));

        await ConfirmRunsAsync(runs, ct);
        if (runs.Count == 1 && targets.Count == 1)
        {
            var run = runs[0];
            run.JobTitle = F(Messages.Dist_Job_Title, run.Guest.Name, run.Dist!.ToLabel);
            return await jobs.StartAsync(ToolIds.GuestPackages, run.JobTitle, datacenter, user, DistSteps(run), 1,
                AppLinks.Guest(datacenter.Id, run.Guest.VmId), OperationCodes.GuestDistUpgrade);
        }

        // Batch: one VM at a time, each step a gatekeeper: the first failing one stops the following ones.
        var steps = runs.Select(run => new JobStep($"{run.Guest.Name} ({run.Guest.VmId})", (context, token) => DistWholeAsync(run, context, token))
        {
            Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Packages, run.Guest.VmId, null)
        }).ToList();
        return await jobs.StartAsync(ToolIds.BulkGuestPackages, F(Messages.Dist_Job_TitleMany, runs.Count), datacenter, user, steps, 1,
            AppLinks.Inventory(datacenter.Id), OperationCodes.GuestDistUpgrade);
    }

    /// <summary>A single VM: five gatekeeper steps (checks, snapshot, upgrade, restart, check afterwards).</summary>
    private List<JobStep> DistSteps(PackageRun run)
    {
        var name = run.Snapshot!;
        return
        [
            new JobStep(Messages.Dist_Step_Checks, async (context, token) =>
            {
                await DistChecksAsync(run, context, token);
                return null;
            }) { Guard = true },
            new JobStep(F(Messages.Packages_Step_Snapshot, name, run.Guest.Name), async (context, token) => await SnapshotAsync(run, name, token), _ =>
            {
                run.SnapshotTaken = true;
                return Task.CompletedTask;
            })
            {
                Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Snapshot, run.Guest.VmId, null),
                Explain = (message, _) => Task.FromResult(ExplainSnapshotFailure(message))
            },
            new JobStep(F(Messages.Dist_Step_Upgrade, run.Dist!.FromLabel, run.Dist.ToLabel), async (context, token) =>
            {
                await DistUpgradePhaseAsync(run, context, token);
                return null;
            }) { Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Packages, run.Guest.VmId, null) },
            new JobStep(Messages.Dist_Step_Reboot, async (context, token) =>
            {
                try
                {
                    return await RebootAsync(run, context, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw Stop(run, VmUpgradeStep.Reboot, ex.Message);
                }
            })
            {
                Guard = true, TokenWrite = new TokenArmingWrite(TokenArmingRules.Reboot, run.Guest.VmId, null),
                // Restart accepted then failed in Proxmox: what to do next is said too.
                Explain = (message, _) => Task.FromResult<string?>(Stop(run, VmUpgradeStep.Reboot, message ?? "").Message)
            },
            new JobStep(Messages.Dist_Step_After, async (context, token) =>
            {
                await DistAfterAsync(run, context, token);
                return null;
            }) { Guard = true }
        ];
    }

    /// <summary>A VM of a batch: everything in its step, each Proxmox awaited to the end before what follows.</summary>
    private async Task<string?> DistWholeAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        await DistChecksAsync(run, context, ct);
        await context.ReportAsync(F(Messages.Packages_Bulk_Snapshot, run.Dist!.ToLabel));
        if (await SnapshotAsync(run, run.Snapshot!, ct) is { } upid)
            await WaitTaskAsync(upid, VmUpgradeStep.Snapshot, run, context, ct);
        run.SnapshotTaken = true;
        await DistUpgradePhaseAsync(run, context, ct);
        try
        {
            if (await RebootAsync(run, context, ct) is { } reboot)
                await WaitTaskAsync(reboot, VmUpgradeStep.Reboot, run, context, ct);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or InvalidOperationException))
        {
            throw Stop(run, VmUpgradeStep.Reboot, ex.Message);
        }

        await DistAfterAsync(run, context, ct);
        return null;
    }

    private async Task WaitTaskAsync(string upid, VmUpgradeStep step, PackageRun run, JobStepContext context, CancellationToken ct)
    {
        var task = await tracker.WaitAsync(upid, ct);
        if (task.State is TaskState.Ok or TaskState.Warning)
            return;
        var log = await tracker.ReadLogTailAsync(upid, (int)settings.GetInteger(MaintenanceSettings.StepOutputMaxLines), ct);
        if (log.Count > 0)
            await context.AppendOutputAsync(log);
        throw Stop(run, step, step == VmUpgradeStep.Snapshot ? ExplainSnapshotFailure(task.ExitStatus) ?? task.ExitStatus ?? "" : task.ExitStatus ?? "");
    }

    /// <summary>Checks read again at launch (never those of the dialog): a single blocking one stops everything, nothing is touched.</summary>
    private async Task DistChecksAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        var (state, _, read, _) = await DistStateAsync(run.Guest.DatacenterId, run.Guest.VmId, run.User, ct);
        if (state.Blocked is { } blocked || read is null)
            throw Stop(run, VmUpgradeStep.Checks, state.Blocked ?? Messages.Dist_Blocked_Unread);
        run.FailedBefore = read.FailedUnits;
        foreach (var line in state.Checks)
            await context.AppendOutputAsync([$"{line.Label} : {line.Detail}"]);
        await context.ReportAsync(state.Repos.Count == 0 ? Messages.Dist_Checks_Ok : F(Messages.Dist_Checks_OkRepos, state.Repos.Count, run.Keep.Count));
    }

    /// <summary>"dist-upgrade" started inside the VM then followed to its end (package bar); a failed end stops everything, with what to do next.</summary>
    private async Task DistUpgradePhaseAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        var rule = run.Dist!;
        var runId = PackageUpdateRules.RunId(Guid.NewGuid());
        var argument = DistUpgradeRules.RunArgument(run.Guest.VmId, rule, runId, run.Keep) ?? throw ApiException.Validation(Messages.Dist_Invalid_Repos);
        run.RunId = runId;
        var (end, output) = await WithUpdateBarAsync(run, context, async () =>
        {
            var (finished, lines, _) = await FollowAsync(run, context, argument, runId, ct, NodeSshCommand.DistUpgrade,
                F(Messages.Dist_Audit, run.Guest.Name, run.Guest.VmId, rule.FromLabel, rule.ToLabel, run.Snapshot, ObjectList.Block(run.Keep.Count == 0 ? "-" : ObjectList.Lines(run.Keep))));
            if (finished.Code != 0)
            {
                var (reason, touched) = DistUpgradeRules.Failure(finished.Code);
                throw Stop(run, touched ? VmUpgradeStep.Upgrade : VmUpgradeStep.Checks, reason);
            }

            return (finished, lines);
        });
        run.End = end;
        run.Updated = PackageUpdateRules.Updated(output);
        if (DistUpgradeRules.RepoWarning(output) is { } off)
            context.Warn(off);
        Record(run, context, true, true, rule.ToLabel);
        await context.ReportAsync(F(run.Updated == 1 ? Messages.Packages_UpdatedOne : Messages.Packages_UpdatedMany, run.Updated));
    }

    /// <summary>After the restart: the agent awaited, the version read again; KO: "Keep", "Log" or "Roll back to the snapshot" (page).</summary>
    private async Task DistAfterAsync(PackageRun run, JobStepContext context, CancellationToken ct)
    {
        if (!await AgentPingsAsync(run, wait: true, ct))
            throw Stop(run, VmUpgradeStep.After, Messages.Dist_After_AgentSilent);
        var node = (await inventory.FindGuestAsync(run.Guest.DatacenterId, run.Guest.VmId, ct)).Guest.Node;
        var read = await ReadDistAsync(run.Datacenter, node, run.Guest.VmId, run.User, ct);
        if (read is null)
            throw Stop(run, VmUpgradeStep.After, Messages.Dist_Blocked_Unread);
        if (DistUpgradeRules.AfterCheck(read, run.Dist!, run.FailedBefore) is { } problem)
            throw Stop(run, VmUpgradeStep.After, problem);
        store.ClearReboot(run.Guest.DatacenterId, run.Guest.VmId);
        await RereadSoftwareAsync(run, ct);
        await context.ReportAsync(F(Messages.Dist_After_Ok, run.Dist!.ToLabel, run.Snapshot));
    }

    /// <summary>Stop of the upgrade at this step: the reason, what to do next and, if the VM may have changed, the snapshot to go back to.</summary>
    private static InvalidOperationException Stop(PackageRun run, VmUpgradeStep step, string reason)
    {
        var next = DistUpgradeSequence.NextSteps(step);
        var snapshot = run.SnapshotTaken && DistUpgradeSequence.Touched(step) ? " " + F(Messages.Dist_SnapshotToRollback, run.Snapshot) : "";
        return new InvalidOperationException($"{reason} {next}{snapshot}".Trim());
    }
}
