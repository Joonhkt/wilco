using Entities.Settings;

namespace Wilco.Api.Services.Scheduling;

/// <summary>Startup wait, shared by the background reads.</summary>
internal static class HostLifetimeExtensions
{
    /// <summary>Waits for the application to be ready (migrations, parameters, demo in place), without delaying its startup.</summary>
    public static async Task WaitStartedAsync(this IHostApplicationLifetime lifetime, CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        await started.Task;
    }
}

/// <summary>Wake-up of a wait (interval changed): only one pending wake-up at a time, no effect once released.</summary>
internal sealed class WakeSignal : IDisposable
{
    private readonly SemaphoreSlim _Semaphore = new(0, 1);

    /// <summary>Waits for the wake-up or the end of the delay.</summary>
    public Task<bool> WaitAsync(TimeSpan delay, CancellationToken ct) => _Semaphore.WaitAsync(delay, ct);

    public void Wake()
    {
        try
        {
            if (_Semaphore.CurrentCount == 0)
                _Semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already woken up.
        }
        catch (ObjectDisposedException)
        {
            // Shutdown in progress.
        }
    }

    public void Dispose() => _Semaphore.Dispose();
}

/// <summary>Pure rule of the due time of a periodic read.</summary>
internal static class PeriodicRules
{
    /// <summary>
    ///     Remaining wait: the interval is counted from the start of the previous read, but a minimum pause is always left after
    ///     its end (a read longer than the interval is not restarted at once). Zero or less: read again.
    /// </summary>
    public static TimeSpan NextDelay(TimeSpan interval, DateTimeOffset startedAt, DateTimeOffset finishedAt, DateTimeOffset now, TimeSpan minPause)
    {
        var fromStart = interval - (now - startedAt);
        var fromEnd = minPause - (now - finishedAt);
        return fromStart > fromEnd ? fromStart : fromEnd;
    }
}

/// <summary>
///     Background read: as soon as the API is ready (without delaying startup), then at the set interval, counted from the start of the previous
///     read, with a minimum pause after the end of each one (parameter). A changed interval wakes the wait and the due time is recomputed.
///     A failed read is logged and redone at the next interval: an exception escaping from here would stop the API.
/// </summary>
/// <param name="settings">Parameters (interval read on each wait).</param>
/// <param name="lifetime">API startup, awaited before the first read.</param>
/// <param name="time">Clock.</param>
/// <param name="logger">Logger of the subclass.</param>
/// <param name="intervalSetting">Interval parameter, whose change wakes the wait.</param>
/// <param name="interval">Parameter value → interval (unit and floor specific to each read).</param>
/// <param name="failureLog">Failure log template, with <c>{Interval}</c>.</param>
internal abstract class PeriodicReader(ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time, ILogger logger,
    SettingDefinition intervalSetting, Func<long, TimeSpan> interval, string failureLog) : BackgroundService
{
    private readonly WakeSignal _Wake = new();

    /// <summary>One read.</summary>
    protected abstract Task ReadAsync(CancellationToken stoppingToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnSettingChanged;
        try
        {
            await lifetime.WaitStartedAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var started = time.GetUtcNow();
                await RunOnceAsync(stoppingToken);
                var finished = time.GetUtcNow();
                // Wake-up (interval changed) or due time reached: the due time is recomputed from the start of the read, with the minimum pause from its end.
                while (PeriodicRules.NextDelay(Interval(), started, finished, time.GetUtcNow(), MinPause()) is var delay && delay > TimeSpan.Zero)
                    await _Wake.WaitAsync(delay, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
        finally
        {
            settings.Changed -= OnSettingChanged;
        }
    }

    public override void Dispose()
    {
        _Wake.Dispose();
        base.Dispose();
    }

    private TimeSpan MinPause() => TimeSpan.FromSeconds(settings.GetInteger(TasksSettings.BackgroundMinPauseSeconds));

    private TimeSpan Interval() => interval(settings.GetInteger(intervalSetting));

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await ReadAsync(stoppingToken);
        }
        // Any error (database unavailable…): an exception escaping from here would stop the API; new attempt at the next interval.
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, failureLog, Interval());
        }
    }

    private void OnSettingChanged(SettingDefinition definition)
    {
        if (definition.Key == intervalSetting.Key)
            _Wake.Wake();
    }
}
