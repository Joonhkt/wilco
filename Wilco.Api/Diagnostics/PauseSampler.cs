using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Diagnostics;

/// <summary>
///     Watch for API pauses: a timer that wakes up late says that the whole process stopped
///     (garbage collector) or that all threads are busy; one warning line per delay, without route or secret.
/// </summary>
/// <remarks>
///     On a dedicated thread, outside the pool (a pool pause must not silence the reading); at each interval, a witness
///     work item is queued to the pool: its wait (all threads busy) and the delay of the dedicated thread itself (process stopped, garbage collector)
///     make up the measured delay (<see cref="PauseSample.LagOf" />). A halt that does not delay scheduling (lock, database) is not a pause.
/// </remarks>
internal sealed class PauseSampler(ISettingsService settings, ILogger<PauseSampler> logger) : BackgroundService
{
    /// <summary>Watch stopped: the setting is read again at this pace.</summary>
    private static readonly TimeSpan _Idle = TimeSpan.FromSeconds(30);

    /// <summary>Witness not run yet at the end of the interval: checked again at this pace, at most <see cref="_MaxWait" />.</summary>
    private static readonly TimeSpan _Poll = TimeSpan.FromMilliseconds(20);

    private static readonly TimeSpan _MaxWait = TimeSpan.FromSeconds(60);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var thread = new Thread(() => Run(stoppingToken)) { IsBackground = true, Name = "wilco-guet-pauses" };
        thread.Start();
        return Task.CompletedTask;
    }

    /// <summary>Witness work item queued to the pool: the time a thread picked it up.</summary>
    private sealed class PoolProbe
    {
        public long RanAt;

        public void Ran() => Volatile.Write(ref RanAt, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    private void Run(CancellationToken stoppingToken)
    {
        var gcPause = GC.GetTotalPauseDuration();
        var gen2 = GC.CollectionCount(2);
        while (!stoppingToken.IsCancellationRequested)
        {
            var seconds = settings.GetInteger(PerformanceSettings.PauseSampleSeconds);
            if (seconds <= 0)
            {
                if (stoppingToken.WaitHandle.WaitOne(_Idle))
                    return;
                continue;
            }

            var period = TimeSpan.FromSeconds(seconds);
            var probe = new PoolProbe();
            var queued = System.Diagnostics.Stopwatch.GetTimestamp();
            ThreadPool.UnsafeQueueUserWorkItem(static p => p.Ran(), probe, preferLocal: false);
            if (stoppingToken.WaitHandle.WaitOne(period))
                return;
            var slept = System.Diagnostics.Stopwatch.GetElapsedTime(queued);
            while (Volatile.Read(ref probe.RanAt) == 0 && System.Diagnostics.Stopwatch.GetElapsedTime(queued) < _MaxWait)
                if (stoppingToken.WaitHandle.WaitOne(_Poll))
                    return;
            var ranAt = Volatile.Read(ref probe.RanAt);
            var poolDelay = ranAt == 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(queued) : System.Diagnostics.Stopwatch.GetElapsedTime(queued, ranAt);
            var lag = PauseSample.LagOf(slept, period, poolDelay);
            var gcPauseNow = GC.GetTotalPauseDuration();
            var gen2Now = GC.CollectionCount(2);
            var sample = new PauseSample(lag, gcPauseNow - gcPause, gen2Now - gen2, ThreadPool.PendingWorkItemCount, poolDelay);
            (gcPause, gen2) = (gcPauseNow, gen2Now);
            if (!sample.IsPause(settings.GetInteger(PerformanceSettings.PauseThresholdMilliseconds)))
                continue;
            var last = GC.GetGCMemoryInfo(GCKind.Any);
            logger.LogWarning(
                "Pause de l'API : retard de {LagMs} ms, cause {Cause} ; ramasse-miettes {GcPauseMs} ms sur la période, {Gen2} gen2, dernier : gen {Generation} compacté {Compacted} concurrent {Concurrent} pause {LastPauseMs} ms ; tas {HeapMb} Mo, charge {LoadMb} sur {LimitMb} Mo ; fils {Threads}, travail en attente {Pending}",
                (long)lag.TotalMilliseconds, sample.Cause, (long)sample.GcPause.TotalMilliseconds, sample.Gen2, last.Generation, last.Compacted, last.Concurrent,
                (long)last.PauseDurations[0].TotalMilliseconds, last.HeapSizeBytes >> 20, last.MemoryLoadBytes >> 20, last.TotalAvailableMemoryBytes >> 20,
                ThreadPool.ThreadCount, sample.Pending);
        }
    }
}

/// <summary>A measurement of the watch: timer delay, garbage collector pauses and gen2 collections over the period, pending work.</summary>
internal readonly record struct PauseSample(TimeSpan Lag, TimeSpan GcPause, int Gen2, long Pending, TimeSpan PoolDelay = default)
{
    public bool IsPause(long thresholdMilliseconds) => Lag.TotalMilliseconds > thresholdMilliseconds;

    /// <summary>
    ///     "gc" if the garbage collector stopped the process for at least half of the delay, "fils" if work was waiting for a thread (the witness
    ///     included).
    /// </summary>
    public string Cause => GcPause >= Lag / 2 ? "gc" : Pending > 0 || (PoolDelay > TimeSpan.Zero && PoolDelay >= Lag / 2) ? "fils" : "inconnue";

    /// <summary>
    ///     Delay of an interval: the larger of the delay of the dedicated thread (slept <paramref name="slept" /> for <paramref name="period" />,
    ///     process stopped) and the wait of the witness in the pool queue (<paramref name="poolDelay" />, all threads busy); never negative.
    /// </summary>
    public static TimeSpan LagOf(TimeSpan slept, TimeSpan period, TimeSpan poolDelay) =>
        TimeSpan.FromTicks(Math.Max(0, Math.Max((slept - period).Ticks, poolDelay.Ticks)));
}
