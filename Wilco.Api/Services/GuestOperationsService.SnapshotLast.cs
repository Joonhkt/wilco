using Entities.Settings;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>"Roll back to the last snapshot", "… and delete it", "Delete the last snapshot": one VM (page), or all the ticked VMs.</summary>
internal sealed partial class GuestOperationsService
{
    /// <summary>
    ///     Steps of an action on a snapshot: the rollback (never followed by a deletion if it fails), then the deletion. Each step goes
    ///     through the unit operation (refusals, waiting for a locked VM, audit no. 42 then 43); the VM name counts as confirmation, the
    ///     dialog input having already been checked.
    /// </summary>
    private List<JobStep> SnapshotLastSteps(string datacenterId, int vmId, string vmName, string snapshot, DateTimeOffset? created, bool startAfter, SnapshotLastAction action,
        AppUser user, IGuestGate gate)
    {
        var steps = new List<JobStep>();
        // Common identity gate right before each action (rerun included): another machine under the number, nothing is done.
        var shown = new GuestTarget { DatacenterId = datacenterId, VmId = vmId, Name = vmName };
        if (SnapshotLastRules.RollsBack(action))
        {
            steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotRollback, vmName, snapshot),
                async token =>
                {
                    await gate.PassAsync(shown, token);
                    // Machine confirmed just now: the configuration of the targeted snapshot (markers of that time) says what the rollback will put back.
                    if (await SnapshotIdentityAsync(datacenterId, vmId, snapshot, token) is { } then)
                        gate.Expect(shown, then);
                    var upid = (await RollbackSnapshotAsync(datacenterId, vmId, snapshot,
                        new SnapshotRollbackRequest { ConfirmName = vmName, StartAfter = startAfter, Created = created }, user, token)).Upid;
                    // The rollback by wilco puts back the snapshot config (name then, MAC then, new vmgenid): the deletion judges the VM from it.
                    gate.Own(shown, upid);
                    return upid;
                })
            {
                Guard = true,
                Explain = async (message, token) => startAfter
                    ? SaidIfOff(await StatusNowAsync(datacenterId, vmId, token), Messages.Error_SnapshotRollback_LeftOff, vmName, message)
                    : null
            });
        }

        if (SnapshotLastRules.Deletes(action))
        {
            steps.Add(new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotDelete, vmName, snapshot),
                async token => (await PassedAsync(gate, shown, token) ?? await DeleteSnapshotAsync(datacenterId, vmId, snapshot,
                    // After a rollback that puts back the name of then, the displayed name is no longer the VM's: the gate proved the identity, the number confirms.
                    vmId.ToString(CultureInfo.InvariantCulture), user, token, created)).Upid) { Guard = true });
        }

        return steps;
    }

    public async Task<BulkSnapshotLastPlanDto> PlanSnapshotLastAsync(IReadOnlyList<GuestTarget> requested, SnapshotLastAction action, CancellationToken ct)
    {
        var targets = CheckBulkTargets(requested);
        var datacenterId = SingleDatacenter(targets);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var guests = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var inputs = new List<SnapshotLastRules.Input>();
        // The snapshots of each VM, read a few at a time.
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
        var reads = targets.Where(t => guests.ContainsKey(t.VmId)).Select(async t =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var guest = guests[t.VmId];
                var context = await inventory.FindGuestAsync(datacenterId, t.VmId, ct);
                return new SnapshotLastRules.Input(datacenterId, t.VmId, guest.Name, guest.IsRunning, guest.IsTemplate, await ReadSnapshotsAsync(context, ct));
            }
            finally
            {
                gate.Release();
            }
        });
        inputs.AddRange(await Task.WhenAll(reads));
        return SnapshotLastRules.Plan(inputs, action);
    }

    public async Task<JobDto> BulkSnapshotLastJobAsync(BulkSnapshotLastRequest request, AppUser user, CancellationToken ct)
    {
        RequireShown(request.Targets);
        var plan = await PlanSnapshotLastAsync(request.Targets, request.Action, ct);
        if (plan.Items.Count == 0)
            throw ApiException.Validation(Messages.Snapshot_Last_NoneToDo);
        // VM read again under the number: the displayed name must be its own (number taken by another VM: nothing is sent).
        foreach (var item in plan.Items)
            if (request.Targets.FirstOrDefault(t => t.DatacenterId == item.DatacenterId && t.VmId == item.VmId) is { } shown && !string.Equals(shown.Name, item.Name, StringComparison.Ordinal))
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Changed, item.VmId, shown.Name, item.Name));
        // Destructive action: the VM name (or "revenir sur N VM") retyped, checked again here.
        var expected = SnapshotLastRules.ConfirmText([.. plan.Items.Select(i => i.Name)], request.Action);
        if (!SnapshotLastRules.Confirmed(request.Confirm, [.. plan.Items.Select(i => i.Name)], request.Action))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Snapshot_Last_Confirm, expected));
        // Never a snapshot the person has not seen: the last one of each VM must be that of the dialog, nothing is sent otherwise.
        if (!SnapshotLastRules.SameAsSeen(request.Seen, plan.Items))
            throw ApiException.ConfirmationRequired(Messages.Snapshot_Last_Changed);

        var datacenter = await inventory.GetDatacenterAsync(plan.Items[0].DatacenterId, ct);
        var gate = await ConfirmShownAsync(request.Targets, ct);
        // One subtask per VM: its rollback then its deletion; a failing VM does not stop the others.
        var phases = plan.Items.Select(i => JobPhase.Of(
            string.Format(CultureInfo.CurrentCulture, Messages.Snapshot_Last_Step, $"{i.Name} ({i.VmId})", i.Snapshot),
            SnapshotLastSteps(i.DatacenterId, i.VmId, i.Name, i.Snapshot, i.Created, i.Running && !i.IncludesRam, request.Action, user, gate),
            blocking: false)).ToList();
        var title = string.Format(CultureInfo.CurrentCulture, request.Action switch
        {
            SnapshotLastAction.Rollback => Messages.Job_BulkSnapshotLast_Rollback,
            SnapshotLastAction.RollbackDelete => Messages.Job_BulkSnapshotLast_RollbackDelete,
            _ => Messages.Job_BulkSnapshotLast_Delete
        }, plan.Items.Count);
        var tool = request.Action switch
        {
            SnapshotLastAction.Rollback => ToolIds.BulkSnapshotRollback,
            SnapshotLastAction.RollbackDelete => ToolIds.SnapshotRollbackDelete,
            _ => ToolIds.BulkSnapshotDelete
        };
        return await jobs.StartPhasesAsync(tool, title, datacenter, user, phases, $"/inventory?dc={Uri.EscapeDataString(datacenter.Id)}");
    }
}
