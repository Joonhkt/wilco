using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     VMs that a job stopped and did not start again (restart in the middle, start refused, failed job). Those of a job still running
///     are held by it; a VM running again, or another VM under the same number, has nothing left to start and its note is forgotten.
/// </summary>
internal static class GuestsLeftOff
{
    /// <summary>A note this recent is never forgotten: the inventory read may date from just before the stop.</summary>
    private static readonly TimeSpan _Fresh = TimeSpan.FromMinutes(5);

    public static async Task<IReadOnlyList<(GuestStopRecord Note, GuestSummary Guest)>> PendingAsync(IGuestStopStore store, IInventoryService inventory,
        IJobRunner jobs, TimeProvider time, string datacenterId, CancellationToken ct)
    {
        var notes = (await store.PendingAsync(ct)).Where(n => n.DatacenterId == datacenterId && (n.JobId is null || jobs.Get(n.JobId) is not { IsFinished: false })).ToList();
        if (notes.Count == 0)
            return [];
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct);
        var pending = new List<(GuestStopRecord, GuestSummary)>();
        foreach (var note in notes)
        {
            // Not listed: node silent or VM being restored, nothing can be said about it.
            if (guests.FirstOrDefault(g => g.VmId == note.VmId) is not { } guest)
                continue;
            var same = string.Equals(guest.Name, note.Name, StringComparison.Ordinal);
            if (same && guest.Status == GuestStatuses.Stopped)
                pending.Add((note, guest));
            else if ((!same || guest.IsRunning) && time.GetUtcNow() - note.CreatedAt > _Fresh)
                await store.CloseAsync(datacenterId, note.VmId, CancellationToken.None);
        }

        return pending;
    }

    /// <summary>"Restore no. 26C-42"; the title of the job without a number; null: job unknown.</summary>
    public static string? During(JobDto? job)
    {
        if (job is null)
            return null;
        return OperationNumber.TryParse(job.OperationNumber, out var number) && OperationCatalog.Name(number.Code) is { } name
            ? string.Format(CultureInfo.CurrentCulture, Messages.Health_GuestLeftOff_Job, name, number.Short)
            : job.Title;
    }
}

/// <summary>Health point "turned off by the application, not started again": one per VM.</summary>
internal sealed class GuestLeftOffHealthContribution(IGuestStopStore store, IInventoryService inventory, IJobRunner jobs, TimeProvider time, IServiceProvider services,
    ILogger<GuestLeftOffHealthContribution> logger) : IHealthContribution
{
    public string Name => Messages.Sante_Check_GuestLeftOff;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        foreach (var (note, guest) in await GuestsLeftOff.PendingAsync(store, inventory, jobs, time, dc.Id, ct))
        {
            var job = note.JobId is null ? null : await jobs.GetAsync(note.JobId, ct);
            var halfway = await RollbackHalfwayAsync(dc.Id, note.VmId, ct);
            add(new HealthService.AlertId(HealthCheckIds.GuestLeftOff, note.VmId.ToString(CultureInfo.InvariantCulture)), HealthSeverity.Warning, () => Messages.Sante_Category_Vm,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_GuestLeftOff, guest.Name),
                () => (GuestsLeftOff.During(job) is { } during
                          ? string.Format(CultureInfo.CurrentCulture, Messages.Health_GuestLeftOff_DetailJob, DisplayFormat.DateTimeMinutes(note.CreatedAt), during)
                          : string.Format(CultureInfo.CurrentCulture, Messages.Health_GuestLeftOff_Detail, DisplayFormat.DateTimeMinutes(note.CreatedAt)))
                      + (halfway ? " " + Messages.Guest_RollbackHalfway : ""),
                AppLinks.Guest(dc.Id, note.VmId, halfway ? "snapshots" : null));
        }
    }

    /// <summary>Tasks unreadable: the VM is recalled all the same, and "Start" reads them again.</summary>
    private async Task<bool> RollbackHalfwayAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            // Asked only here: the VM operations themselves request a new reading of Health.
            return GuestTaskHistory.RollbackHalfway(await services.GetRequiredService<IGuestOperationsService>().GetGuestTasksAsync(datacenterId, vmId, ct));
        }
        catch (ApiException ex)
        {
            logger.LogWarning("VM {VmId} : tâches illisibles, dernier retour à un snapshot non vérifié ({Message})", vmId, ex.Message);
            return false;
        }
    }
}

/// <summary>
///     guest-left-off: "Start": the VM read again as still off, then started like its own button (arming, lock, HA, audit). Never done on its
///     own: someone may have a reason to keep it off.
/// </summary>
internal sealed class GuestLeftOffFix(IGuestStopStore store, IInventoryService inventory, IJobRunner jobs, IGuestOperationsService guests, TimeProvider time) : IHealthFix
{
    public HealthFixRight Right { get; } = new(UserRoles.PowerVm, Capabilities.VmPower);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.GuestLeftOff];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<(GuestStopRecord Note, GuestSummary Guest)?> FindAsync(HealthFixContext context, CancellationToken ct)
    {
        var pending = await GuestsLeftOff.PendingAsync(store, inventory, jobs, time, context.TargetId, ct);
        return pending.Where(p => p.Note.VmId.ToString(CultureInfo.InvariantCulture) == context.Subject)
            .Select(p => ((GuestStopRecord, GuestSummary)?)p).FirstOrDefault();
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cause = HealthFixService.CauseOf(context.Finding);
        if (await FindAsync(context, ct) is not { } found)
            return new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_GuestLeftOff_Done);
        var job = found.Note.JobId is null ? null : await jobs.GetAsync(found.Note.JobId, ct);
        var halfway = GuestTaskHistory.RollbackHalfway(await guests.GetGuestTasksAsync(context.TargetId, found.Guest.VmId, ct));
        return new HealthFixDiagnosis(cause, Messages.Sante_Fix_GuestLeftOff_Gesture, "bi-play-fill", $"{found.Guest.Name} ({found.Guest.VmId})",
            LeftOff: new HealthFixLeftOffDto(found.Guest.Name, found.Note.CreatedAt, GuestsLeftOff.During(job), halfway));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await FindAsync(context, ct) is not { } found)
            throw ApiException.InvalidState(Messages.Sante_Fix_GuestLeftOff_Done);
        // Stopped by a move: its other VM may run, with the same addresses.
        await guests.EnsureNoTwinAsync(context.TargetId, found.Guest.VmId, context.User, ct);
        return await guests.PowerAsync(context.TargetId, found.Guest.VmId, PowerAction.Start, context.User, ct);
    }
}
