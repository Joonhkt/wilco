using Entities.Localization;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Scheduler of the Network report: all datacenters and all PBS read as soon as the API is ready (without delaying startup),
///     then read again at the set interval ("Network report re-read"), counted from the start of the previous reading. A changed
///     interval wakes up the wait. The page always serves the last reading: it never waits for Proxmox.
/// </summary>
internal sealed class NetworkScheduler(INetworkService network, IJobRunner jobs, ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<NetworkScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, ReseauSettings.RefreshSeconds, seconds => TimeSpan.FromSeconds(Math.Max(60, seconds)),
        "Rapport Réseau : relecture en fond en échec, nouvel essai dans {Interval}")
{
    protected override async Task ReadAsync(CancellationToken stoppingToken)
    {
        // A "System" job per re-read, seen in Tasks by whoever reads the whole infrastructure.
        // Job texts in French, whatever the server language (like Health).
        using var french = new LanguageScope(Languages.French);
        await jobs.RunReadAsync(Messages.ReportRead_Network, AppUser.System, [(Messages.ReportRead_NetworkStep, network.RefreshAllAsync)], stoppingToken);
    }
}
