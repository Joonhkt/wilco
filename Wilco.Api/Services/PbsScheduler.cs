using Entities.Localization;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Scheduler of the PBS pages: all servers read as soon as the API is ready (without delaying startup), then read again at the set
///     interval ("PBS pages re-read"), counted from the start of the previous reading. A changed interval wakes up the wait. The
///     pages serve the last reading: they never wait for PBS.
/// </summary>
internal sealed class PbsScheduler(IPbsService pbs, IJobRunner jobs, ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<PbsScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, PbsSettings.RefreshMinutes, minutes => TimeSpan.FromMinutes(Math.Max(1, minutes)),
        "Pages PBS : relecture en fond en échec, nouvel essai dans {Interval}")
{
    protected override async Task ReadAsync(CancellationToken stoppingToken)
    {
        // A "System" job per re-read, seen in Tasks by whoever reads the whole infrastructure.
        // Job texts in French, whatever the server language (like Health).
        using var french = new LanguageScope(Languages.French);
        await jobs.RunReadAsync(Messages.ReportRead_Pbs, AppUser.System, [(Messages.ReportRead_PbsStep, pbs.RefreshAllAsync)], stoppingToken);
    }
}
