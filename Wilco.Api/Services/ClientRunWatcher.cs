using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Background tracking of the Semaphore tasks launched for clients: at the configured interval (Settings), reads again those that are not
///     finished
///     and records their end (in the name of the person who launched them), activates the record of a deployed client, marks as destroyed that of a
///     destroyed client, even if no one is watching the page. Nothing to do while no task is running.
/// </summary>
internal sealed class ClientRunWatcher(IClientOperationsService operations, ISettingsService settings, TimeProvider time, ILogger<ClientRunWatcher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Interval read again at each pass: a change in the Settings applies from the next pass.
            var interval = TimeSpan.FromSeconds(Math.Max(2, settings.GetInteger(ClientsSettings.RunWatchSeconds)));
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
                var finished = await operations.WatchRunsAsync(stoppingToken);
                if (finished > 0)
                    logger.LogDebug("Suivi des tâches des clients : {Count} terminée(s)", finished);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Passe du suivi des tâches des clients en échec");
            }
        }
    }
}
