using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Move to" of the ISO page: one, some or all ISOs to another storage, as a job (one
///     step per ISO, smallest first; a failed ISO does not stop the following ones). Copy and verification (size, sha256) by the signed
///     verb "iso-move" on a node that sees both storages; ISO only on another node: downloaded again from its original
///     address. With "Move", and only after verification: CD drives holding it emptied (veto, audit), then the original
///     removed through the API. Only one move at a time per node.
/// </summary>
public interface IIsoMoveService
{
    Task<JobDto> MoveAsync(string datacenterId, IsoMoveRequest request, AppUser user, CancellationToken ct);
}

/// <summary>"iso-move" of the node script: test seam on top of <see cref="NodeSshService" /> (arming veto, audit under the action).</summary>
internal interface IIsoMoveShell
{
    Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, string argument, string auditDetails, string auditAction, AppUser user,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct);
}

internal sealed class IsoMoveShell(NodeSshService ssh) : IIsoMoveShell
{
    public Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, string argument, string auditDetails, string auditAction, AppUser user,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct) =>
        ssh.RunAsync(datacenter, node, NodeSshCommand.IsoMove, user, onLines, ct, argument, auditDetails: auditDetails, auditAction: auditAction);
}

internal sealed class IsoMoveService(
    IInventoryService inventory,
    IIsoService isos,
    IGuestOperationsService guests,
    IJobRunner jobs,
    IAccessContext access,
    IIsoMoveShell shell,
    ISettingsService settings) : IIsoMoveService, IDisposable
{
    /// <summary>Running move job per node ("datacenter|node"): only one at a time.</summary>
    private readonly Dictionary<string, string> _Running = new(StringComparer.Ordinal);

    private readonly SemaphoreSlim _Gate = new(1, 1);

    public void Dispose() => _Gate.Dispose();

    public async Task<JobDto> MoveAsync(string datacenterId, IsoMoveRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Items.Count == 0)
            throw ApiException.Validation(Messages.Iso_Move_Nothing);
        if (request.Items.Select(i => ProxmoxValidator.IsoVolume(i.VolId)).FirstOrDefault(e => e is not null) is { } invalid)
            throw ApiException.Validation(invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var library = await isos.GetLibraryAsync(datacenterId, ct);
        if (ProxmoxValidator.IsoMoveTarget(request.TargetStorage) is { } noTarget)
            throw ApiException.Validation(noTarget);
        var target = IsoMoveRules.FindTarget(library.Storages, request.TargetStorage, request.TargetNode)
                     ?? throw ApiException.Validation(F(Messages.Iso_Move_NoTarget, request.TargetStorage));
        var chosen = new List<IsoFileDto>();
        foreach (var item in request.Items.Distinct())
        {
            chosen.Add(library.Files.FirstOrDefault(f => f.VolId == item.VolId && (f.Shared || f.Node == item.Node))
                       ?? throw ApiException.NotFound(F(Messages.Iso_NotFound, item.VolId)));
        }

        chosen = [.. chosen.DistinctBy(f => (f.VolId, f.Node))];
        // "All": the target name typed again (redone here, the window can be bypassed).
        if (IsoMoveRules.NeedsRetype(chosen.Select(f => f.VolId).Distinct().Count(), library.Files.Select(f => f.VolId).Distinct().Count())
            && !IsoMoveRules.Retyped(request.Confirm, target))
            throw ApiException.Validation(F(Messages.Iso_Move_Retype, target.Storage));
        var plan = IsoMoveRules.Plan(chosen, library.Files, library.Storages, target, request.Copy, (int)settings.GetInteger(IsoSettings.MoveMarginPercent));
        if (plan.Running.Count == 0)
            throw ApiException.Validation(Messages.Iso_Move_Nothing);
        if (!plan.Fits)
            throw ApiException.Validation(F(Messages.Iso_Move_NoRoom, target.Storage, DisplayFormat.Bytes(plan.Missing)));
        // "Move": without Datastore.Allocate on the source, Proxmox would refuse removing the original; said before copying anything.
        if (!request.Copy && library.DeletableStorages is { } deletable
            && plan.Running.FirstOrDefault(s => !deletable.Contains(s.File.Storage, StringComparer.Ordinal)) is { } kept)
            throw ApiException.InvalidState(F(Messages.Iso_MissingDeleteRight, datacenter.Name, $"/storage/{kept.File.Storage}"));
        // Drives to empty: "Configuration" on each VM, like "Eject everywhere"; a VM outside the scope: nothing is started.
        if (plan.Ejects.Count > 0)
        {
            var scope = access.Scope(Capabilities.VmConfig);
            var pools = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId, g => g.Pool);
            if (plan.Ejects.FirstOrDefault(v => !pools.TryGetValue(v.VmId, out var pool) || !scope.CoversGuest(datacenter.Id, v.VmId, pool)) is { } denied)
                throw ApiException.Forbidden(F(Messages.Iso_Move_EjectNoRight, denied.Name));
        }

        var nodes = plan.Running.Select(s => Key(datacenter.Id, s.RunOn!)).Distinct(StringComparer.Ordinal).ToList();
        var steps = plan.Steps.Select(step => Step(datacenter, library, plan, step, user)).ToList();
        var title = request.Copy
            ? F(Messages.Iso_Move_JobCopy, plan.Running.Count, target.Storage)
            : F(Messages.Iso_Move_JobMove, plan.Running.Count, target.Storage);
        await _Gate.WaitAsync(ct);
        try
        {
            foreach (var key in nodes)
            {
                if (_Running.TryGetValue(key, out var id) && jobs.Get(id) is { IsFinished: false })
                    throw ApiException.InvalidState(F(Messages.Iso_Move_Busy, key[(key.IndexOf('|', StringComparison.Ordinal) + 1)..]));
            }

            var job = await jobs.StartAsync(ToolIds.IsoMove, title, datacenter, user, steps, 1, $"/isos?dc={Uri.EscapeDataString(datacenterId)}",
                request.Copy ? new OperationCode(OperationObjects.Iso, 72) : null);
            foreach (var key in nodes)
                _Running[key] = job.Id;
            return job;
        }
        finally
        {
            _Gate.Release();
        }
    }

    private static string Key(string datacenterId, string node) => $"{datacenterId}|{node}";

    private JobStep Step(DatacenterRecord datacenter, IsoLibraryDto library, IsoMovePlan plan, IsoMoveStep step, AppUser user)
    {
        var file = step.File;
        var label = file.Shared ? file.Name : $"{file.Name} ({file.Node})";
        return new JobStep(label, async (context, token) =>
        {
            switch (step.Route)
            {
                case IsoMoveRoute.Skipped:
                    context.Warn(step.Reason switch
                    {
                        IsoMoveReason.SameStorage => F(Messages.Iso_Move_SameStorage, plan.Target.Storage),
                        IsoMoveReason.SameBatch => F(Messages.Iso_Move_Planned, step.PlannedFrom),
                        _ => F(Messages.Iso_Move_Taken, plan.Target.Storage)
                    });
                    return null;
                case IsoMoveRoute.Refused:
                    var node = plan.Target.Node ?? library.Storages.Where(s => s.Storage == plan.Target.Storage).Select(s => s.Node).Order(StringComparer.Ordinal).FirstOrDefault() ?? "";
                    await context.AppendOutputAsync([.. IsoMoveRules.ManualCommand(file, plan.Target, node).Split('\n')]);
                    context.Warn(F(Messages.Iso_Move_Refused, file.Node, plan.Target.Storage));
                    return null;
            }

            var targetVolId = IsoRules.VolId(plan.Target.Storage, file.Name);
            var action = plan.Copy ? AuditActions.IsoCopy : AuditActions.IsoMove;
            // Before the copy and the drives emptied here: the original would stay anyway.
            if (!plan.Copy)
                await isos.EnsureUnusedElsewhereAsync(datacenter, file, token);
            if (step.Route == IsoMoveRoute.Script)
                await CopyAsync(datacenter, plan, step, action, user, context, token);
            else if (await isos.RefetchAsync(datacenter, file, plan.Target.Storage, step.RunOn!, action, user, token) is not (TaskState.Ok or TaskState.Warning) and var state)
                throw ApiException.InvalidState(F(Messages.Iso_Move_RefetchFailed, file.Name, state));

            if (plan.Copy)
            {
                await isos.CopySourceAsync(datacenter.Id, file.VolId, targetVolId, token);
                await context.ReportAsync(F(Messages.Iso_Move_Copied, plan.Target.Storage));
                return null;
            }

            // Verified: drives emptied (veto, "CD drive" audit of the VM), then the original removed through the API.
            foreach (var vm in step.Eject)
            {
                try
                {
                    await guests.SetCdromAsync(datacenter.Id, vm.VmId, new GuestCdromRequest { Only = file.VolId }, user, token);
                    await context.AppendOutputAsync([F(Messages.Iso_Move_Ejected, vm.Name)]);
                }
                catch (ApiException ex) when (ex.Message == Messages.Iso_NothingToEject)
                {
                    // Drive emptied in the meantime: nothing to do.
                }
            }

            // Usage re-read when removing the original (the plan dates from the start, copies take time): a VM that received the ISO in its
            // drive since, or whose configuration was unreadable at planning time, keeps the original (it would no longer boot).
            if (IsoMoveRules.StillUsedBy(await isos.GetLibraryAsync(datacenter.Id, token), file) is { Count: > 0 } users)
                throw ApiException.InvalidState(F(Messages.Iso_InUse, file.Name, ObjectList.Block(users)));
            var lastCopy = library.Files.Count(f => f.VolId == file.VolId) == 1;
            await isos.RemoveMovedAsync(datacenter, file, targetVolId, lastCopy, user, token);
            await context.ReportAsync(step.Eject.Count > 0
                ? F(Messages.Iso_Move_MovedEjected, plan.Target.Storage, ObjectList.Block(step.Eject.Select(v => v.Name)))
                : F(Messages.Iso_Move_Moved, plan.Target.Storage));
            return null;
        });
    }

    /// <summary>"iso-move" on the node: output to the step log, progress as message; on failure, the original stays (the script never touches
    /// it).</summary>
    private async Task CopyAsync(DatacenterRecord datacenter, IsoMovePlan plan, IsoMoveStep step, string action, AppUser user, JobStepContext context,
        CancellationToken ct)
    {
        var file = step.File;
        var argument = IsoMoveRules.Argument(file.Storage, file.Name, plan.Target.Storage) ?? throw ApiException.Validation(Messages.Validation_IsoFileName);
        var details = $"{file.VolId}{(file.Shared ? "" : $" ({file.Node})")} → {plan.Target.Storage}{(plan.Target.Shared ? "" : $" ({plan.Target.Node})")}";
        // Timeout specific to the move (copying and summing several GB): when cut off, the step fails and the script removes its .part (trap).
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(IsoSettings.MoveMinutes))));
        NodeSshRun run;
        try
        {
            run = await RunAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw ApiException.InvalidState(F(Messages.Iso_Move_TimedOut, file.Name, settings.GetInteger(IsoSettings.MoveMinutes)));
        }

        if (run.Success)
            return;
        var last = (run.Stderr.Length > 0 ? run.Stderr : run.Tail)?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        throw ApiException.InvalidState(IsoMoveRules.CopyFailed(file.Name, step.RunOn!, last ?? run.Error));

        Task<NodeSshRun> RunAsync(CancellationToken token) => shell.RunAsync(datacenter, step.RunOn!, argument, details, action, user, async lines =>
        {
            await context.AppendOutputAsync(lines);
            if (lines.Select(IsoMoveRules.Progress).LastOrDefault(p => p is not null) is { } progress)
                await context.ReportAsync(F(Messages.Iso_Move_Progress, DisplayFormat.Bytes(progress.Done), DisplayFormat.Bytes(progress.Total)));
            else if (lines.Contains("verify=sha256"))
                await context.ReportAsync(Messages.Iso_Move_Verifying);
        }, token);
    }
}
