using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     End of return check ("Bring back"): run after all the migrations of the return, on the re-read state (inventory
///     invalidated). A VM that left again after its return is brought back once in the same job (same return step, same arming), unless an
///     HA rule prefers it elsewhere: the check names it with its preferred node and the link to the HA rules. Never a loop.
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>Check; <c>expected</c>: VMs expected at the start (return preview, without those left where they are).</summary>
    private async Task<string?> CheckReturnAsync(MaintenanceRun run, IReadOnlyList<ToolItemDto> expected, JobStepContext context, CancellationToken ct)
    {
        var (held, loose) = await AwayAsync(run, expected, ct);
        // Only the VMs whose return was planned (not those the plan left for lack of room): one new attempt each.
        var gone = loose.Where(i => i.Applicable).ToList();
        if (gone.Count > 0)
        {
            var again = new List<string>();
            foreach (var item in gone)
            {
                var name = $"{item.Name} ({item.VmId})";
                try
                {
                    // Same path as the return step: waits for the VM to be free (HA migration in progress finished), then migrates it.
                    var step = MoveStep(run, item.VmId, $"{name} → {run.Node}", run.Node, evacuate: false);
                    var upid = await step.Run!(context, ct);
                    var task = upid is null ? null : await tracker.WaitAsync(upid, ct);
                    if (!GuestMoveRules.RetryMoved(task?.State))
                        continue;
                    if (step.OnSuccess is not null)
                        await step.OnSuccess(ct);
                    again.Add(name);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // New attempt impossible: the VM stays "missing" in the summary, the job continues.
                    logger.LogWarning(ex, "Récupérer {Node} : {Guest} repartie, nouvelle migration impossible", run.Node, name);
                }
            }

            if (again.Count > 0)
                await context.ReportAsync(F(Messages.Maintenance_ReturnCheck_Again, ObjectList.Block(again)));
            (held, loose) = await AwayAsync(run, expected, ct);
        }

        // Back and running: the "does not answer" warning set when the wait expired is lifted.
        var ids = expected.Select(i => i.VmId).ToHashSet();
        foreach (var guest in MaintenanceFrictionRules.Responding(await inventory.GetGuestsAsync(run.Datacenter, ct), run.Node, ids))
            await context.LiftWarningsAsync(JobRules.GuestSilentKind(guest.VmId), F(Messages.Maintenance_Migrate_Responds, $"{guest.Name} ({guest.VmId})", run.Node));

        var (message, warn) = MaintenanceReturnCheck.Summary(expected.Count, [.. loose.Select(i => $"{i.Name} ({i.VmId})")], run.Node, held);
        if (held.Count > 0)
            await context.LinkAsync(new JobLinkDto(Messages.Maintenance_ReturnCheck_OpenHa, AppLinks.Datacenter(run.Datacenter.Id, "ha")));
        if (warn)
            context.Warn(message);
        else
            await context.ReportAsync(message);
        return null;
    }

    /// <summary>
    ///     VMs expected back that are still away from the node, read fresh (cache invalidated) after the running migrations end ("migrate" lock, HA in
    ///     "migrate" / "relocate", wait bounded by "maintenance.migration.verification"): a VM recorded as returned that HA moved
    ///     afterwards counts too. Split in two: those an HA rule prefers elsewhere (rule, preferred node), and the others.
    ///     VM deleted in the meantime: no longer expected. HA unreadable: none is held back by a rule.
    /// </summary>
    private async Task<(IReadOnlyList<ReturnHeld> Held, IReadOnlyList<ToolItemDto> Loose)> AwayAsync(MaintenanceRun run, IReadOnlyList<ToolItemDto> expected,
        CancellationToken ct)
    {
        var limit = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.AfterMoveWaitSeconds));
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.LogRefreshSeconds)));
        var ids = expected.Select(i => i.VmId).ToHashSet();
        Dictionary<int, GuestSummary> now;
        while (true)
        {
            inventory.Invalidate(run.Datacenter.Id);
            now = (await inventory.GetGuestsAsync(run.Datacenter, ct)).Where(g => ids.Contains(g.VmId)).ToDictionary(g => g.VmId);
            if (!now.Values.Any(GuestMoveRules.Moving) || time.GetUtcNow() >= limit)
                break;
            await Task.Delay(pause, time, ct);
        }

        var away = expected.Where(i => now.TryGetValue(i.VmId, out var g) && g.Node != run.Node).ToList();
        if (away.Count == 0)
            return ([], []);
        var affinities = await ClusterFacts.ReadHaAffinityAsync(clients.CreateReader(run.Datacenter), ct);
        var held = new List<ReturnHeld>();
        var loose = new List<ToolItemDto>();
        foreach (var item in away)
        {
            var sid = $"{(item.Type == GuestType.Lxc ? "ct" : "vm")}:{item.VmId}";
            if (affinities.TryGetValue(sid, out var affinity) && HaAffinityRules.SendsAwayFrom(affinity, run.Node) is { } preferred)
                held.Add(new ReturnHeld($"{item.Name} ({item.VmId})", affinity.Label, preferred));
            else
                loose.Add(item);
        }

        return (held, loose);
    }
}
