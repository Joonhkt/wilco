using Entities.Localization;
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
///     "Back up the host" step of a maintenance, just before "Update": the verdict of
///     <see cref="MaintenanceHostBackupRules" /> (copy made, or "not needed" and why), then the copy through the only path of the
///     host backup (<see cref="IHostBackupService.BackupAsync" />: maintenance key, audit, PBS secret on standard input).
///     A failed copy asks the question "Retry" or "Continue without backup" (audited): never a silent pass or block.
/// </summary>
internal sealed class MaintenanceHostBackupStep(IHostBackupService backups, ISettingsService settings, IAuditService audit, TimeProvider time)
{
    /// <summary>The setting "Sauvegarder l'hôte avant la mise à jour" is on.</summary>
    public bool Enabled => settings.GetBoolean(MaintenanceSettings.HostBackupBeforeUpdate);

    private TimeSpan Fresh => TimeSpan.FromHours(Math.Max(1, settings.GetInteger(MaintenanceSettings.HostBackupFreshHours)));

    /// <summary>
    ///     Verdict of the step (preview, then re-read when the step starts) from the packages to install (null: unreadable); the PBS map
    ///     is only read if there are packages.
    /// </summary>
    public async Task<MaintenanceHostBackupDto> VerdictAsync(string datacenterId, string node, int? packages, CancellationToken ct)
    {
        HostBackupDto? card = null;
        if (MaintenanceHostBackupRules.NeedsCard(packages))
            try
            {
                card = await backups.GetAsync(datacenterId, node, ct);
            }
            catch (ApiException)
            {
                // Unreadable map: the copy is attempted, its failure asks the question.
            }

        return MaintenanceHostBackupRules.Verdict(packages, card?.Problem, card?.PbsName, card?.Copies is [var last, ..] ? last.Time : null, time.GetUtcNow(), Fresh,
            time.LocalTimeZone);
    }

    /// <summary>
    ///     The job step: "not needed" (successful, the reason), copy made, or the question after a failure; the packages are re-read when it
    ///     starts (null: unreadable).
    /// </summary>
    public JobStep Step(DatacenterRecord datacenter, string node, AppUser user, Func<CancellationToken, Task<int?>> packages) =>
        new(Messages.Maintenance_Op_BackupHost, async (context, token) =>
        {
            var verdict = await VerdictAsync(datacenter.Id, node, await packages(token), token);
            // Not needed: the step succeeds with its reason (never "skipped by choice": a subtask skipped that way would count as to be redone
            // on resuming a maintenance, and the already processed server would be processed again).
            if (!verdict.Needed)
            {
                await context.ReportAsync(MaintenanceHostBackupRules.Line(verdict));
                return null;
            }

            while (true)
            {
                await context.ReportAsync(F(Messages.MaintenanceHostBackup_Running, node, verdict.Reason));
                string error;
                try
                {
                    var done = await backups.BackupAsync(datacenter.Id, node, user, token);
                    var said = F(Messages.MaintenanceHostBackup_Done, done.PbsName ?? "PBS");
                    await context.ReportAsync(said);
                    if (done.PruneError is { } prune)
                        context.Warn($"{said}. {prune}");
                    return null;
                }
                catch (ApiException ex)
                {
                    error = ex.Message;
                    if (ex.TechnicalDetails is { Length: > 0 } tail)
                        await context.AppendOutputAsync(tail.Split('\n'));
                }

                if (await context.AskAsync(new JobManualAction(MaintenanceHostBackupRules.Instruction(node, error)) { Choices = MaintenanceHostBackupRules.Choices() })
                    == MaintenanceHostBackupRules.Retry)
                    continue;
                // Giving up in the name of the person who answered (not always the starter: scheduled maintenance, another admin of the job).
                var who = context.AnsweredBy ?? user;
                await audit.LogAsync(who, AuditActions.NodeHostBackupWaived, AuditEntityTypes.Node, node, new AuditContext
                {
                    EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.MaintenanceHostBackup_AuditWaived), node, error)
                });
                context.Warn(F(Messages.MaintenanceHostBackup_Waived, who.Email, error));
                return null;
            }
        });
}
