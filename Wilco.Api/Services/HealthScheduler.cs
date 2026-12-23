using Entities.Models;
using Entities.Settings;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Health scheduler: all checks as soon as the API is ready ("Check at startup" setting, without delaying
///     startup), then at the configured interval ("Automatic checks interval"), counted from the start of the last
///     complete run, and at the "Check time" if it is given. A changed setting or a complete manual run
///     wakes the wait: the deadline is recomputed at once.
/// </summary>
/// <remarks>
///     A finished maintenance does not go through here: <see cref="HealthAfterChange.AfterJob" /> already checks its datacenter again (a single
///     rerun, which never joins a run that started before the end of the maintenance).
/// </remarks>
internal sealed class HealthScheduler(IHealthService health, ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<HealthScheduler> logger) : BackgroundService
{
    /// <summary>Longest single wait (SemaphoreSlim limit): beyond it, the deadline is simply read again.</summary>
    private static readonly TimeSpan _MaxWait = TimeSpan.FromMilliseconds(int.MaxValue - 1);

    private readonly WakeSignal _Wake = new();

    /// <summary>Failed automatic run (database unavailable…): no new try before one interval.</summary>
    private DateTimeOffset? _RetryAfter;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnSettingChanged;
        health.ResultChanged += Wake;
        try
        {
            await lifetime.WaitStartedAsync(stoppingToken);
            await health.InitializeAsync(stoppingToken);
            if (settings.GetBoolean(HealthSettings.RunOnStartup))
                await RunAsync(HealthTrigger.Startup, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var next = health.GetStatus().NextRunAt ?? time.GetUtcNow();
                if (_RetryAfter is { } retry && retry > next)
                    next = retry;
                var delay = HealthSchedule.Delay(time.GetUtcNow(), next);
                if (delay > TimeSpan.Zero)
                {
                    // Wake-up (interval changed, complete run finished) or deadline reached: in both cases, the deadline is read again.
                    await _Wake.WaitAsync(delay < _MaxWait ? delay : _MaxWait, stoppingToken);
                    continue;
                }

                await RunAsync(HealthTrigger.Scheduled, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
        finally
        {
            settings.Changed -= OnSettingChanged;
            health.ResultChanged -= Wake;
        }
    }

    public override void Dispose()
    {
        _Wake.Dispose();
        base.Dispose();
    }

    private async Task RunAsync(HealthTrigger trigger, CancellationToken stoppingToken)
    {
        try
        {
            await health.RunAutomaticAsync(trigger, stoppingToken);
            _RetryAfter = null;
        }
        // Any error, cancellation included if the API is not stopping (timeout exceeded): an exception that got out of here would stop the API.
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _RetryAfter = time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(HealthSettings.IntervalHours)));
            logger.LogError(ex, "Santé : vérification automatique ({Trigger}) en échec, prochain essai le {RetryAfter}", trigger, _RetryAfter);
        }
    }

    private void OnSettingChanged(SettingDefinition definition)
    {
        if (definition.Key == HealthSettings.IntervalHours.Key || definition.Key == HealthSettings.CheckTime.Key)
            Wake();
    }

    private void Wake() => _Wake.Wake();
}
