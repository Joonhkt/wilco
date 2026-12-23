using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Mail of backup runs: at the configured interval, each scheduled run finished (or not started) within the configured
///     window is processed only once (<c>backup_mails</c> table): mail from the Settings template if the setting asks for it, otherwise discarded.
///     wilco sends it itself: nothing is turned off on the Proxmox side.
/// </summary>
internal sealed class BackupMailService(
    IBackupRunReports reports,
    INotificationService notifications,
    INotificationEvents events,
    IIntegrationStore integrations,
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<BackupMailService> logger) : BackgroundService
{
    private TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(MailSauvegardeSettings.CheckMinutes)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await lifetime.WaitStartedAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                // One interval first: startup (inventory, preloaded planner) comes before the first round.
                await Task.Delay(Interval, time, stoppingToken);
                try
                {
                    // Mail turned off: the runs are read anyway, for the failure or missed run notifications.
                    await SendDueAsync(stoppingToken);
                }
                // Any error (database, unreachable datacenter): an exception escaping from here would stop the API; new attempt at the next round.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Mail de sauvegarde : tour en échec, nouvel essai dans {Interval}", Interval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }

    /// <summary>One round: runs to process, each reserved in the database before sending (never two mails for one run).</summary>
    internal async Task SendDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var window = TimeSpan.FromHours(settings.GetInteger(MailSauvegardeSettings.WindowHours));
        var keep = BackupMailRules.Retention(settings.GetInteger(PlanificateurSettings.HistoryDays), window);
        HashSet<string> handled;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await db.BackupMails.Where(m => m.HandledAt < now - keep).ExecuteDeleteAsync(ct);
            var since = now - window - window;
            handled = [.. await db.BackupMails.AsNoTracking().Where(m => m.HandledAt >= since).Select(m => m.RunKey).ToListAsync(ct)];
        }

        var plan = await reports.GetAllAsync(ct);
        // Datacenter with a node that did not answer: its runs could be incomplete, they wait for the next round.
        var unread = plan.Datacenters.Where(d => d.TasksUnread).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var run in BackupMailRules.Due(plan.Runs.Where(r => !unread.Contains(r.DatacenterId)), handled, now, window))
        {
            if (await ReserveAsync(run, now, ct) is not { } row)
                continue;
            string outcome;
            string? result = null;
            try
            {
                (outcome, result) = await SendAsync(run, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mail de sauvegarde : passage {Key} non envoyé", BackupMailRules.Key(run));
                outcome = "échec : " + ex.Message;
            }

            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.BackupMails.Where(m => m.Id == row).ExecuteUpdateAsync(s => s.SetProperty(m => m.Outcome, Cut(outcome)).SetProperty(m => m.Result, result), ct);
        }
    }

    /// <summary>Sends the mail of the run if the settings ask for it; outcome of the sending and of the run (for the report mail).</summary>
    private async Task<(string Outcome, string Result)> SendAsync(BackupRunDto run, CancellationToken ct)
    {
        var report = await reports.ReportAsync(run.DatacenterId, run, ct);
        // Link by the UPID of the first task: it stays valid if the backup's schedule changes afterwards.
        var url = BackupMailRules.FirstUpid(run) is { } upid
            ? AppLinks.BackupRun(run.DatacenterId, null, run.ScheduledAt, upid)
            : AppLinks.BackupRun(run.DatacenterId, run.JobId, run.ScheduledAt);
        var model = BackupMailRules.Model(report, NotificationFormat.AbsoluteLink(publicAddress.Url, url));
        // Subject and mail written in each recipient's language.
        var subject = new LocalText(() => BackupReportRules.Subject(model));
        var result = BackupMailRules.Result(model).ToString();
        var alertMailed = false;
        if (BackupMailRules.Event(model) is { } problem)
        {
            var alert = new NotificationOccurrence(problem, model.Datacenter, BackupMailRules.Key(run), null, new LocalText(() => BackupMailRules.AlertTitle(model)), url);
            alertMailed = (await events.TargetsAsync(alert, ct)).Contains(IntegrationType.Smtp);
            await events.RaiseAsync(alert);
        }
        // "Every run (summary)" webhooks: every run, whatever the mail settings.
        await events.RaiseWebhooksAsync(new NotificationOccurrence(NotificationCatalog.BackupEach, model.Datacenter, BackupMailRules.Key(run), null, subject, url));
        // Datacenter notifications turned off: no run mail either.
        if (await events.IsSilencedAsync(model.Datacenter, ct))
            return ("écarté (notifications coupées)", result);
        // The run mail is the "Every run (summary)" line of Settings › Notifications: unchecked, no more mail.
        if (!settings.GetBoolean(MailSauvegardeSettings.Enabled) || !(await events.ChosenAsync(NotificationCatalog.BackupEach, ct)).Contains(IntegrationType.Smtp))
            return ("écarté (mail coupé)", result);
        if (!BackupReportRules.ShouldSend(model, settings.GetText(MailSauvegardeSettings.Mode) == MailSauvegardeSettings.ModeProblems))
            return ("écarté (seulement les problèmes)", result);
        // One mail per person: those the alert has just warned (messaging recipients) do not get the summary twice.
        var covered = alertMailed && BackupMailRules.AlertCovers(model);
        var recipients = BackupMailRules.BilanRecipients(BackupMailRules.Recipients(settings.GetText(MailSauvegardeSettings.Recipients)),
            (await integrations.GetAsync(IntegrationType.Smtp, ct)).Options.ItRecipients, covered);
        if (covered && recipients.Count == 0)
            return ("écarté (déjà dit par l'alerte)", result);
        var zone = time.LocalTimeZone;
        var template = settings.GetText(MailSauvegardeSettings.Template);
        var sent = await notifications.SendReportAsync(recipients,
            () => new ReportMailContent(subject.ToString(), BackupReportRules.Html(template, model, zone), BackupReportRules.Text(model, zone)),
            new NotificationLink("backup-job", run.JobId, url), AppUser.System);
        return (sent.Status == NotificationStatus.Sent ? "envoyé" : $"{sent.Status} : {sent.Error}", result);
    }

    /// <summary>
    ///     Reserves the run (unique index on its key); null: already processed, by another round or another instance. Reserved before sending:
    ///     never two mails for one run, even if it means sending none (messaging outage, shutdown during sending: "failed" or
    ///     "running" in the mail log, without a new attempt).
    /// </summary>
    private async Task<long?> ReserveAsync(BackupRunDto run, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = new BackupMailRow
        {
            DatacenterId = run.DatacenterId, JobId = run.JobId, ScheduledAt = run.ScheduledAt.ToUniversalTime(), RunKey = BackupMailRules.Key(run),
            HandledAt = now.ToUniversalTime(), Outcome = "en cours"
        };
        db.BackupMails.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return row.Id;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }
    }

    private static string Cut(string text) => TextRules.Cut(text, 500);
}
