using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Settings;
using Wilco.Api.Auth;

namespace Wilco.Api.Services.Prefetch;

/// <summary>
///     Proxmox reads made ahead for the next click (raw "data", per datacenter and path): a single read at a time per
///     path, served only once and only for displaying a page (GET request), within the window of the "Read-ahead
///     kept" parameter; any write to the datacenter, any inventory invalidation forgets it. Never served to an action or to a task.
/// </summary>
internal sealed class PrefetchStore(ISettingsService settings, TimeProvider time, IHttpContextAccessor? http = null)
{
    private readonly ConcurrentDictionary<string, Warmed> _Reads = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _Generations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _SkipUntil = new(StringComparer.Ordinal);
    private long _NextSweep;

    internal TimeSpan Window => TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(PerformanceSettings.PrefetchWindowSeconds)));

    /// <summary>
    ///     Reads ahead if nothing is already read or in progress for this path (single read): true if the read starts. A read started
    ///     before an invalidation is not kept.
    /// </summary>
    public bool Warm(string datacenterId, string path, Func<Task<JsonElement>> read) => WarmRead(datacenterId, path, read).Started;

    /// <summary>
    ///     Like <see cref="Warm" />, and returns the read of this path (started here, or already in progress or kept: never removed) to await it;
    ///     null if read-ahead is off or the datacenter suspended.
    /// </summary>
    public (Task<JsonElement>? Read, bool Started) WarmRead(string datacenterId, string path, Func<Task<JsonElement>> read)
    {
        if (Window <= TimeSpan.Zero || Skipped(datacenterId))
            return (null, false);
        var key = Key(datacenterId, path);
        var now = time.GetUtcNow();
        Sweep(now);
        if (_Reads.TryGetValue(key, out var current) && current.Usable(now, Window))
            return (current.Read.Value, false);
        var generation = _Generations.GetValueOrDefault(datacenterId);
        var started = new Lazy<Task<JsonElement>>(read);
        var candidate = new Warmed(started, now, generation);
        var stored = _Reads.AddOrUpdate(key, candidate, (_, existing) => existing.Usable(now, Window) ? existing : candidate);
        if (!ReferenceEquals(stored, candidate))
            return (stored.Read.Value, false);
        _ = started.Value.ContinueWith(t =>
        {
            _ = t.Exception;
            if (!t.IsCompletedSuccessfully || _Generations.GetValueOrDefault(datacenterId) != generation)
                _Reads.TryRemove(new KeyValuePair<string, Warmed>(key, candidate));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return (started.Value, true);
    }

    /// <summary>Successful reads never served, out of the window: removed (at most one sweep per window), memory stays bounded.</summary>
    private void Sweep(DateTimeOffset now)
    {
        var next = Interlocked.Read(ref _NextSweep);
        if (now.UtcTicks < next || Interlocked.CompareExchange(ref _NextSweep, (now + Window).UtcTicks, next) != next)
            return;
        foreach (var (key, warmed) in _Reads)
            if (!warmed.Usable(now, Window))
                _Reads.TryRemove(new KeyValuePair<string, Warmed>(key, warmed));
        foreach (var (datacenterId, until) in _SkipUntil)
            if (until <= now)
                _SkipUntil.TryRemove(new KeyValuePair<string, DateTimeOffset>(datacenterId, until));
    }

    /// <summary>Read-ahead of this path for displaying a page (GET request only), removed when served; null otherwise.</summary>
    public Task<JsonElement>? Take(string datacenterId, string path)
    {
        if (!http.ReadLive(c => HttpMethods.IsGet(c.Request.Method)))
            return null;
        var key = Key(datacenterId, path);
        return _Reads.TryRemove(key, out var warmed) && warmed.Usable(time.GetUtcNow(), Window)
                                                     && warmed.Generation == _Generations.GetValueOrDefault(datacenterId)
            ? warmed.Read.Value
            : null;
    }

    /// <summary>Datacenter modified (write, inventory invalidation): its read-aheads forgotten, those in progress ignored.</summary>
    public void Forget(string datacenterId)
    {
        _Generations.AddOrUpdate(datacenterId, 1, (_, g) => g + 1);
        foreach (var key in _Reads.Keys.Where(k => k.StartsWith(datacenterId + "|", StringComparison.Ordinal)))
            _Reads.TryRemove(key, out _);
    }

    /// <summary>Datacenter slow or unreachable: no more read-ahead during the window.</summary>
    public void NoteSlow(string datacenterId) => _SkipUntil[datacenterId] = time.GetUtcNow() + Window;

    public bool Skipped(string datacenterId) => _SkipUntil.TryGetValue(datacenterId, out var until) && until > time.GetUtcNow();

    internal int Count => _Reads.Count;

    private static string Key(string datacenterId, string path) => datacenterId + "|" + path;

    private sealed record Warmed(Lazy<Task<JsonElement>> Read, DateTimeOffset At, long Generation)
    {
        /// <summary>In progress, or successful and still within the window.</summary>
        public bool Usable(DateTimeOffset now, TimeSpan window) =>
            !Read.Value.IsCompleted || (Read.Value.IsCompletedSuccessfully && At + window > now);
    }
}
