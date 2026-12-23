using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Automatic refresh of the cloud-init templates: on the configured day and time (Sunday 04:00 by default), once per
///     slot, caught up when the API restarts within the configured delay. Test datacenters only
///     (<see cref="ICloudModelService.RunScheduleAsync" />).
/// </summary>
internal sealed class CloudModelScheduler(ICloudModelService models, ISettingsService settings, TimeProvider time, ILogger<CloudModelScheduler> logger)
    : BackgroundService
{
    /// <summary>Interval of the due date checks (the slot itself is set in the Settings).</summary>
    private static readonly TimeSpan _Tick = TimeSpan.FromMinutes(1);

    /// <summary>Last slot passed: a refresh does not start again in the same slot (redoing it would change nothing: nothing is late any more).</summary>
    private DateTime? _LastSlot;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_Tick, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (!settings.GetBoolean(ModelesSettings.AutoRefresh))
                    continue;
                var now = time.GetLocalNow().DateTime;
                var window = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(ModelesSettings.CatchUpHours)));
                if (CloudModelRules.DueSlot(now, CloudModelRules.Day(settings.GetText(ModelesSettings.Day)), (int)settings.GetInteger(ModelesSettings.Hour),
                        window) is not { } slot || slot == _LastSlot)
                    continue;
                _LastSlot = slot;
                var started = await models.RunScheduleAsync(stoppingToken);
                logger.LogInformation("Modèles cloud-init : rafraîchissement du {Slot:dd/MM HH:mm}, {Count} job(s) lancé(s)", slot, started);
            }
            // Any error (database, unreachable datacenter): an exception escaping from here would stop the API.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Rafraîchissement des modèles cloud-init en échec");
            }
        }
    }
}
