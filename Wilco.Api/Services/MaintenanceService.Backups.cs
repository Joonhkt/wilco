using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Backups and maintenance: at "Prepare", those limited to the node that are due soon are disabled (a VM being
///     backed up is locked and does not migrate) and noted in the database; those of the whole cluster are only announced. At
///     "Check", as soon as the node is online, those noted for this node are re-enabled, including those left by an interrupted
///     maintenance. A forgotten pause stays visible in Health (backup disabled); its missed runs do not count as "not started".
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>Pause step, only if the setting asks for it and "Check" follows (which resumes them).</summary>
    private JobStep? PauseBackupsStep(MaintenanceRun run)
    {
        if (!settings.GetBoolean(MaintenanceSettings.PauseBackups) || !run.Operations.HasFlag(MaintenanceOperations.Control))
            return null;
        return new JobStep(Messages.Maintenance_Step_BackupsPause, async (context, token) =>
        {
            var hours = (int)settings.GetInteger(MaintenanceSettings.PauseBackupsHours);
            var read = await config.GetBackupJobsAsync(run.Datacenter.Id, token);
            var guests = (await inventory.GetGuestsAsync(run.Datacenter, token)).Where(g => g.Node == run.Node).Select(g => (g.VmId, g.Pool)).ToList();
            var soon = MaintenanceBackupRules.Soon(read.Jobs, guests, run.Node, time.GetUtcNow(), TimeSpan.FromHours(hours), time.LocalTimeZone);
            var paused = soon.Where(j => j.Node == run.Node).ToList();
            // Backups of the whole cluster: not cut (the other nodes depend on them), announced.
            var kept = soon.Where(j => j.Node != run.Node).ToList();
            if (kept.Count > 0)
                await context.ReportAsync(F(Messages.Maintenance_BackupsKept, ObjectList.Block(kept.Select(BackupPlannerRules.Name))));
            if (paused.Count == 0)
            {
                if (kept.Count == 0)
                    await context.ReportAsync(F(Messages.Maintenance_BackupsNone, run.Node, hours));
                return null;
            }

            // Noted before writing: a resume after an interruption finds them again, even if the write did not finish.
            List<BackupPauseRow> added;
            await using (var db = await contexts.CreateDbContextAsync(token))
            {
                var known = await db.BackupPauses.Where(p => p.DatacenterId == run.Datacenter.Id && p.ResumedAt == null).Select(p => p.JobId).ToListAsync(token);
                added =
                [
                    .. paused.Where(j => !known.Contains(j.Id)).Select(j => new BackupPauseRow
                    {
                        DatacenterId = run.Datacenter.Id, Node = run.Node, JobId = j.Id, MaintenanceJobId = context.JobId, PausedAt = time.GetUtcNow()
                    })
                ];
                db.BackupPauses.AddRange(added);
                await db.SaveChangesAsync(token);
            }

            var names = string.Join(", ", paused.Select(BackupPlannerRules.Name));
            try
            {
                await config.ChangeBackupJobsAsync(run.Datacenter.Id,
                    new BackupJobsChangeRequest { Change = BackupJobsChange.Disable, JobIds = [.. paused.Select(j => j.Id)] }, run.User, token);
            }
            // Refusal (token without Sys.Modify on /…): the maintenance continues, the backups stay enabled and are listed.
            catch (ApiException ex)
            {
                // Written one by one: those already disabled keep their row (resumed at the check), the others lose it. State unreadable:
                // all keep it, the check resumes those it finds disabled.
                var disabled = await DisabledAsync(run, CancellationToken.None);
                var ids = disabled is null ? [] : added.Where(r => !disabled.Contains(r.JobId)).Select(r => r.Id).ToList();
                await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None))
                    await db.BackupPauses.Where(p => ids.Contains(p.Id)).ExecuteDeleteAsync(CancellationToken.None);
                var warning = F(Messages.Maintenance_BackupsNotPaused, names, ex.Message);
                context.Warn(warning);
                await context.ReportAsync(warning);
                return null;
            }

            await context.ReportAsync(F(Messages.Maintenance_BackupsPaused, names));
            return null;
        });
    }

    /// <summary>Resume step, if there are backups paused on this node (by this maintenance or a previous one).</summary>
    private async Task<JobStep?> ResumeBackupsStepAsync(MaintenanceRun run, CancellationToken ct)
    {
        if ((await PausedAsync(run, ct)).Count == 0)
            return null;
        return new JobStep(Messages.Maintenance_Step_BackupsResume, async (context, token) =>
        {
            var rows = await PausedAsync(run, token);
            var waiting = await ResumeRetriedAsync(run, rows, context, token);
            await using (var db = await contexts.CreateDbContextAsync(token))
            {
                var ids = rows.Select(r => r.Id).ToList();
                var now = time.GetUtcNow();
                await db.BackupPauses.Where(p => ids.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.ResumedAt, now), token);
            }

            await context.ReportAsync(waiting.Count == 0
                ? Messages.Maintenance_BackupsAlreadyOn
                : F(Messages.Maintenance_BackupsResumed, ObjectList.Block(waiting.Select(BackupPlannerRules.Name))));
            return null;
        }) { GivesBack = true };
    }

    /// <summary>
    ///     Turns back on those of <paramref name="rows" /> that are still off, tried again like the removal of noout; the last failure names them. Their
    ///     rows stay then: the subtask, or the next maintenance of the node, resumes them.
    /// </summary>
    private async Task<IReadOnlyList<BackupJobDto>> ResumeRetriedAsync(MaintenanceRun run, IReadOnlyList<BackupPauseRow> rows, JobStepContext context, CancellationToken ct)
    {
        var attempts = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.NooutUnsetAttempts));
        var first = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.NooutUnsetRetrySeconds));
        List<BackupJobDto>? waiting = null;
        for (var attempt = 1;; attempt++)
        {
            string reason;
            try
            {
                var read = await config.GetBackupJobsAsync(run.Datacenter.Id, ct);
                // Nothing read is not "nothing left to resume".
                if (read.Error is { } unreadable)
                    throw ApiException.InvalidState(F(Messages.Maintenance_BackupsUnreadable, unreadable));
                var off = read.Jobs.Where(j => !j.Enabled && rows.Any(r => r.JobId == j.Id)).ToList();
                waiting ??= off;
                if (off.Count > 0)
                    await config.ChangeBackupJobsAsync(run.Datacenter.Id, new BackupJobsChangeRequest { Change = BackupJobsChange.Enable, JobIds = [.. off.Select(j => j.Id)] },
                        run.User, ct);
                return waiting;
            }
            catch (ApiException ex)
            {
                reason = ex.Message;
            }

            if (MaintenanceFrictionRules.RetryGap(attempt, attempts, first) is not { } gap)
                throw ApiException.InvalidState(F(Messages.Maintenance_BackupsStillOff,
                    ObjectList.Block(waiting?.Select(BackupPlannerRules.Name) ?? rows.Select(r => r.JobId)), reason));
            await context.ReportAsync(F(Messages.Maintenance_BackupsResumeRetry, reason, attempt + 1, attempts, (int)gap.TotalSeconds));
            await Task.Delay(gap, time, ct);
        }
    }

    /// <summary>Backups disabled right now (re-read after a refusal during a write); null: unreadable.</summary>
    private async Task<HashSet<string>?> DisabledAsync(MaintenanceRun run, CancellationToken ct)
    {
        string? error;
        try
        {
            var read = await config.GetBackupJobsAsync(run.Datacenter.Id, ct);
            if (read.Error is null)
                return [.. read.Jobs.Where(j => !j.Enabled).Select(j => j.Id)];
            error = read.Error;
        }
        catch (ApiException ex)
        {
            error = ex.Message;
        }

        logger.LogWarning("Maintenance de {Node} : sauvegardes illisibles après un refus : {Message}", run.Node, error);
        return null;
    }

    private async Task<List<BackupPauseRow>> PausedAsync(MaintenanceRun run, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.BackupPauses.AsNoTracking().Where(p => p.DatacenterId == run.Datacenter.Id && p.Node == run.Node && p.ResumedAt == null).ToListAsync(ct);
    }
}
