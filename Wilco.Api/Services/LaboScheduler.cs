using LaboCatalog = Entities.Settings.LaboSettings;

namespace Wilco.Api.Services;

/// <summary>
///     Lab scheduler: at startup, resumption of the environments left "being created" or "being removed"; then a pass at
///     the configured interval (Settings), at the container's local time (TZ=Europe/Paris).
/// </summary>
internal sealed class LaboScheduler(ILaboService labo, ISettingsService settings, TimeProvider time, ILogger<LaboScheduler> logger) : BackgroundService
{
    /// <summary>Startup of this process: an environment "being created" recorded before can only be that of a stopped process.</summary>
    private readonly DateTimeOffset _StartedAt = time.GetUtcNow();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var recovered = await labo.RecoverInterruptedAsync(_StartedAt, stoppingToken);
            if (recovered > 0)
                logger.LogWarning("Labo : {Count} environnement(s) interrompu(s) par le redémarrage, passé(s) en échec", recovered);
        }
        // Timeout exceeded (OperationCanceledException outside shutdown) included: an exception escaping from here would stop the API.
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            // Database not ready yet, for example: the resumption does not prevent the scheduler from running.
            logger.LogError(ex, "Reprise des environnements du labo interrompus en échec");
        }

        // As a background task: it reads each VM one after another (20 s timeout per call if the datacenter does not respond) and must not delay the
        // first pass.
        _ = RefreshNotesAtStartAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            // Interval read again at each pass: a change in the Settings applies from the next pass.
            var interval = TimeSpan.FromSeconds(Math.Max(15, settings.GetInteger(LaboCatalog.SchedulerSeconds)));
            try
            {
                await Task.Delay(interval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await labo.RunScheduleAsync(time.GetLocalNow(), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Passe du planificateur du labo en échec");
            }
        }
    }

    private async Task RefreshNotesAtStartAsync(CancellationToken ct)
    {
        try
        {
            await labo.RefreshNotesAtStartAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // API shutdown.
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Mise à jour des notes des VM du labo au démarrage en échec");
        }
    }
}
