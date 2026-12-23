using System.Diagnostics;

namespace Wilco.Api.Diagnostics;

/// <summary>Calls to Proxmox of an API request: number and cumulated duration (duration log), tracked per asynchronous context.</summary>
internal static class ProxmoxCallMeter
{
    private static readonly AsyncLocal<Counter?> _Current = new();
    private static readonly AsyncLocal<bool> _Prefetching = new();

    /// <summary>Counter of the current request (set by <see cref="RequestTimingMiddleware" />).</summary>
    public static Counter Begin() => _Current.Value = new Counter();

    /// <summary>Measures a call; without a tracked request (background task), nothing is counted.</summary>
    public static async Task<T> MeasureAsync<T>(Func<Task<T>> call)
    {
        if (_Current.Value is not { } counter)
            return await call();
        var watch = Stopwatch.StartNew();
        try
        {
            return await call();
        }
        finally
        {
            if (_Prefetching.Value)
                counter.AddPrefetch();
            else
                counter.Add(watch.ElapsedTicks);
        }
    }

    /// <summary>Read-ahead: its calls counted apart ("lecture d'avance : N appels"), not in the calls of the view.</summary>
    public static async Task<T> PrefetchAsync<T>(Func<Task<T>> read)
    {
        _Prefetching.Value = true;
        return await read();
    }

    /// <summary>Reading served in advance to the current request (counted apart: no call was made for it).</summary>
    public static void Served() => _Current.Value?.AddServed();

    internal sealed class Counter
    {
        private int _Calls;
        private int _PrefetchCalls;
        private int _Served;
        private long _Ticks;

        public int Calls => Volatile.Read(ref _Calls);

        /// <summary>Calls made for the read-ahead during the request.</summary>
        public int PrefetchCalls => Volatile.Read(ref _PrefetchCalls);

        /// <summary>Readings served in advance (without a call).</summary>
        public int ServedCalls => Volatile.Read(ref _Served);

        public long Milliseconds => Volatile.Read(ref _Ticks) * 1000 / Stopwatch.Frequency;

        public void Add(long ticks)
        {
            Interlocked.Increment(ref _Calls);
            Interlocked.Add(ref _Ticks, ticks);
        }

        public void AddPrefetch() => Interlocked.Increment(ref _PrefetchCalls);

        public void AddServed() => Interlocked.Increment(ref _Served);
    }
}
