using Entities.Localization;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Scheduler of the Capacity, Updates, Ceph and Backups reports: all datacenters read as soon as the API is ready (without delaying
///     startup), then read again at the set interval ("Reports re-read"), counted from the start of the previous read. A
///     changed interval wakes the wait. The pages and the Reports home serve the last read: they never wait for Proxmox.
/// </summary>
internal sealed class ReportsScheduler(IReportsService reports, IBackupsReportService backups, IJobRunner jobs, ISettingsService settings, IHostApplicationLifetime lifetime,
    TimeProvider time, ILogger<ReportsScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, RapportsSettings.RefreshSeconds, seconds => TimeSpan.FromSeconds(Math.Max(60, seconds)),
        "Rapports : relecture en fond en échec, nouvel essai dans {Interval}")
{
    protected override async Task ReadAsync(CancellationToken stoppingToken)
    {
        // One "System" job per reread, seen in Tasks: the three reports, then the backups, even if the first ones fail.
        // Job texts in French, whatever the server's language (like Health).
        using var french = new LanguageScope(Languages.French);
        await jobs.RunReadAsync(Messages.ReportRead_Reports, AppUser.System,
        [
            (Messages.ReportRead_ReportsStep, reports.RefreshAllAsync),
            (Messages.ReportRead_BackupsStep, token => backups.RefreshAsync(false, token))
        ], stoppingToken);
    }
}
