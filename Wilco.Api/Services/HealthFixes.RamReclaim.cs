using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Balloons inflated by "Free the RAM" and not given back: those of a job still running are held by it; a VM that is stopped (the
///     balloon goes with QEMU), deleted or renamed (number reused) has nothing left to give back and its note is forgotten.
/// </summary>
internal static class RamReclaimInflations
{
    public static async Task<IReadOnlyList<(RamReclaimInflation Note, GuestSummary Guest)>> PendingAsync(IRamReclaimInflationStore store, IInventoryService inventory,
        IJobRunner jobs, string datacenterId, CancellationToken ct)
    {
        var notes = (await store.ListAsync(datacenterId, ct)).Where(n => jobs.Get(n.JobId) is not { IsFinished: false }).ToList();
        if (notes.Count == 0)
            return [];
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct);
        var pending = new List<(RamReclaimInflation, GuestSummary)>();
        foreach (var note in notes)
        {
            var guest = guests.FirstOrDefault(g => g.VmId == note.VmId && g.Type == GuestType.Qemu);
            if (guest is { IsRunning: true } && string.Equals(guest.Name, note.Name, StringComparison.Ordinal))
                pending.Add((note, guest));
            else
                await store.RemoveAsync(datacenterId, note.VmId, CancellationToken.None);
        }

        return pending;
    }
}

/// <summary>Health item "Balloon left inflated": one per datacenter, each VM with the date and the author of the inflation.</summary>
internal sealed class RamReclaimInflatedHealthContribution(IRamReclaimInflationStore store, IInventoryService inventory, IJobRunner jobs) : IHealthContribution
{
    public string Name => Messages.Sante_Check_RamReclaimInflated;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        var pending = await RamReclaimInflations.PendingAsync(store, inventory, jobs, dc.Id, ct);
        if (pending.Count == 0)
            return;
        add(new HealthService.AlertId(HealthCheckIds.RamReclaimInflated), HealthSeverity.Warning, () => Messages.Sante_Category_Vm,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Health_RamReclaimInflated, pending.Count), () => Messages.Health_RamReclaimInflated_Detail,
            AppLinks.RamReclaim(dc.Id),
            () => [.. pending.Select(p => new HealthItemDto
            {
                Label = p.Guest.Name, Link = AppLinks.Guest(dc.Id, p.Guest.VmId),
                Note = string.Format(CultureInfo.CurrentCulture, Messages.Health_RamReclaimInflated_Item,
                    DisplayFormat.DateTimeMinutes(p.Note.CreatedAt), p.Note.UserEmail)
            })]);
    }
}

/// <summary>
///     ram-reclaim-inflated: "Give the balloons back": each balloon given back to the assigned RAM read again now, through
///     <c>GuestOperationsService.RamReclaimBalloonAsync</c> (arming veto: the person's arming required, no exemption; "Balloon
///     forced" audit), the note erased after giving back. Never done on its own.
/// </summary>
internal sealed class RamReclaimInflatedFix(IRamReclaimInflationStore store, IInventoryService inventory, IJobRunner jobs, IGuestOperationsService guests) : IHealthFix
{
    /// <summary>Right to run "Free the RAM" (Tools).</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ApplyTools, Capabilities.Tools);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.RamReclaimInflated];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private static string Names(IEnumerable<(RamReclaimInflation Note, GuestSummary Guest)> pending) =>
        ObjectList.Lines(pending.Select(p => $"{p.Guest.Name} ({p.Guest.VmId})"));

    private static string Shown(IEnumerable<(RamReclaimInflation Note, GuestSummary Guest)> pending) => HealthFixShown.Guests(pending.Select(p => p.Guest.VmId));

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var pending = await RamReclaimInflations.PendingAsync(store, inventory, jobs, context.TargetId, ct);
        if (pending.Count == 0)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_RamReclaimInflated_None);
        return new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_RamReclaimInflated_Cause, ObjectList.Block(Names(pending))),
            Messages.Sante_Fix_RamReclaimInflated_Gesture, "bi-arrow-counterclockwise", Names(pending), Shown: Shown(pending));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var pending = await RamReclaimInflations.PendingAsync(store, inventory, jobs, context.TargetId, ct);
        if (pending.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Fix_RamReclaimInflated_None);
        HealthFixShown.Ensure(context, new HealthFixDiagnosis(Messages.Sante_Fix_RamReclaimInflated_Gesture, Shown: Shown(pending)));
        return await HealthFixRuns.EachAsync(pending, p => p.Guest.Name, async p =>
        {
            var result = await guests.RamReclaimBalloonAsync(context.TargetId, p.Guest.VmId, 0, true, context.User, ct);
            await store.RemoveAsync(context.TargetId, p.Guest.VmId, CancellationToken.None);
            return result;
        });
    }
}
