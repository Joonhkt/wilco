using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     At startup then every N minutes (setting), deletes the Windows answer ISOs left on a storage: they carry the
///     administrator password (job cut by an API restart, before its last step).
/// </summary>
internal sealed class ReadyAnswerPurgeService(IReadyTemplateService templates, ISettingsService settings, TimeProvider time, ILogger<ReadyAnswerPurgeService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // First pass two minutes after startup: the datacenters have had time to answer.
        var wait = TimeSpan.FromMinutes(2);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(wait, time, stoppingToken);
                var purged = await templates.PurgeAnswerIsosAsync(stoppingToken);
                if (purged > 0)
                    logger.LogWarning("{Count} ISO de réponse restée(s) supprimée(s)", purged);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            // An exception escaping from here would stop the API.
            catch (Exception ex)
            {
                logger.LogError(ex, "Recherche des ISO de réponse restées impossible");
            }

            wait = TimeSpan.FromMinutes(Math.Max(10, settings.GetInteger(ModelesSettings.ReadyAnswerPurgeMinutes)));
        }
    }
}
