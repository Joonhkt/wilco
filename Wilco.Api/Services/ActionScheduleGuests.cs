using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Schedules and ended VMs (reused number, security): an action scheduled on a deleted VM would run on the new VM that
///     takes its number. When the life of a VM ends (<see cref="GuestLives" />), its number is removed from the ticked VMs of each schedule of the
///     datacenter that had chosen it before (audit line, read by the author's bell); a schedule with no VM left, or whose
///     Docker host is this VM, is disabled (never deleted) and says why ("Not run: …"). Nodes, cluster and datacenter: nothing,
///     their VMs are read again at each run. The run checks again on its side (<see cref="ActionPlanRunner.ReplacedAsync" />).
/// </summary>
internal sealed class ActionScheduleGuests(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IAuditService audit,
    GuestLives lives,
    TimeProvider time,
    ILogger<ActionScheduleGuests> logger) : IGuestStateKeeper
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        var ended = vmIds.ToHashSet();
        // Targets chosen after the end: the person targeted the new VM of the number (a deletion task read again at restart does not remove it).
        return ended.Count == 0 ? Task.CompletedTask : PruneAsync(datacenterId, (row, vmId) => ended.Contains(vmId) && (row.TargetsSetAt ?? row.CreatedAt) < before, ct);
    }

    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        return PruneAsync(datacenterId, (_, vmId) => GuestLifeRules.IsGuest(vmId) && !alive.Contains(vmId), ct);
    }

    private async Task PruneAsync(string datacenterId, Func<ActionScheduleRow, int, bool> ended, CancellationToken ct)
    {
        var done = new List<(ActionScheduleRow Row, string Action, AuditDetail Detail)>();
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var rows = await db.ActionSchedules
                .Where(s => s.DatacenterId == datacenterId && (s.TargetKind == PlanTargetKind.Vm || s.TargetKind == PlanTargetKind.Docker)).OrderBy(s => s.Id)
                .ToListAsync(ct);
            foreach (var row in rows)
            {
                if (row.TargetKind == PlanTargetKind.Docker)
                {
                    // The Docker host is a VM: without it, nothing left to launch; already paused, nothing more (the run checks again on resume).
                    if (!row.Active || !int.TryParse(row.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var host) || !ended(row, host))
                        continue;
                    Disable(row, now, F(Messages.ActionPlanner_Disabled_HostGone, Label(host)));
                    done.Add((row, AuditActions.ActionSchedulePause, AuditDetail.Of(nameof(Messages.ActionPlanner_Audit_HostGone), row.Name, Label(host))));
                    continue;
                }

                var (kept, removed) = GuestLifeRules.Without(JsonSerializer.Deserialize<List<int>>(row.VmIdsJson, _Json) ?? [], vmId => ended(row, vmId));
                if (removed.Count == 0)
                    continue;
                row.VmIdsJson = JsonSerializer.Serialize(kept, _Json);
                // A run read before this removal does not leave with the old list (reservation on UpdatedAt); it leaves again at the next read.
                row.UpdatedAt = now;
                done.AddRange(removed.Select(vmId =>
                    (row, AuditActions.ActionScheduleUpdate, AuditDetail.Of(nameof(Messages.ActionPlanner_Audit_GuestRemoved), Label(vmId), row.Name))));
                if (kept.Count > 0)
                    continue;
                Disable(row, now, Messages.ActionPlanner_Disabled_NoVm);
                done.Add((row, AuditActions.ActionSchedulePause, AuditDetail.Of(nameof(Messages.ActionPlanner_Audit_Emptied), row.Name)));
            }

            if (done.Count == 0)
                return;
            await db.SaveChangesAsync(ct);
        }

        var datacenter = await datacenters.GetAsync(datacenterId, ct);
        foreach (var (row, action, detail) in done)
        {
            logger.LogWarning("Programmation {Id} ({Name}) de {Datacenter} : {Detail}", row.Id, row.Name, datacenterId, detail.ToString());
            // On behalf of the author, "system" origin: their bell tells them (BellService), the log says nobody did it by hand.
            await audit.LogAsync(new AppUser(row.UserId, row.UserEmail, [], null, null) { Automated = true, AuditOrigin = AuditOrigins.System }, action,
                AuditEntityTypes.Datacenter, datacenterId, new AuditContext { EntityName = row.Name, Datacenter = datacenter, Detail = detail });
        }
    }

    /// <summary>Disabled, never deleted: the reason is shown on its line ("Not run: …") until a person fixes it.</summary>
    private static void Disable(ActionScheduleRow row, DateTimeOffset now, string reason)
    {
        row.Active = false;
        row.NextRunAt = null;
        row.UpdatedAt = now;
        // A refusal already noted (time passed…) stays readable: the new reason is added to it, without replacing it.
        row.LastMessage = row.LastOutcome == ActionRunOutcome.Refused && !string.IsNullOrWhiteSpace(row.LastMessage) && !row.LastMessage.Contains(reason, StringComparison.Ordinal)
            ? $"{row.LastMessage.TrimEnd()} {reason}"
            : reason;
        row.LastOutcome = ActionRunOutcome.Refused;
    }

    /// <summary>"name (number)", or the number alone if the name is not known (VM gone while wilco was stopped).</summary>
    private string Label(int vmId) =>
        lives.EndingName(vmId) is { Length: > 0 } name ? $"{name} ({vmId.ToString(CultureInfo.InvariantCulture)})" : vmId.ToString(CultureInfo.InvariantCulture);
}
