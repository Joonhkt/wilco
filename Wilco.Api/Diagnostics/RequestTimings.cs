using System.Collections.Concurrent;
using System.Diagnostics;
using Entities.Settings;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Diagnostics;

/// <summary>
///     Duration of each API request in the log ("Each request's duration in the log" setting): route template (never the actual
///     address, so neither VM name nor secret), status, duration, calls to Proxmox and their duration; kept for the per-route summary.
/// </summary>
internal sealed class RequestTimingMiddleware(RequestDelegate next, RequestTimings timings, ISettingsService settings, ILogger<RequestTimingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var all = settings.GetBoolean(PerformanceSettings.RequestTimingLog);
        var slow = settings.GetInteger(PerformanceSettings.SlowReadMilliseconds);
        var counter = ProxmoxCallMeter.Begin();
        var watch = Stopwatch.StartNew();
        // An exception that comes up here is rendered higher up (error handler): the response status is not set yet.
        int? failed = null;
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            failed = GlobalExceptionHandler.Describe(ex, "").Status;
            throw;
        }
        finally
        {
            var status = failed ?? context.Response.StatusCode;
            var route = RequestTimings.RouteOf(context);
            var elapsed = watch.ElapsedMilliseconds;
            // A hub connection lasts the whole session; neither slow read (864 false ones per hour) nor summary.
            var session = RequestTimings.IsSession(status, context.WebSockets.IsWebSocketRequest, context.Response.ContentType);
            // Slow read: the part of a page that keeps one waiting, logged even without the duration of each request.
            if (RequestTimings.IsSlowRead(context.Request.Method, status, elapsed, slow) && !session)
                logger.LogWarning("Lecture lente {Route} {Status} en {Elapsed} ms (seuil {Threshold} ms), Proxmox {ProxmoxCalls} appels {ProxmoxMs} ms",
                    route, status, elapsed, slow, counter.Calls, counter.Milliseconds);
            // wilco status: the table of slow routes is always kept (bounded sliding window), independently of the log.
            if (!session)
                timings.AddRecent(route, elapsed);
            if (all)
            {
                if (!session)
                    timings.Add(route, elapsed, counter.Milliseconds);
                logger.LogInformation("Durée {Method} {Route} {Status} en {Elapsed} ms, Proxmox {ProxmoxCalls} appels {ProxmoxMs} ms, lecture d'avance {PrefetchCalls} appels, {PrefetchServed} servies",
                    context.Request.Method, route, status, elapsed, counter.Calls, counter.Milliseconds, counter.PrefetchCalls,
                    counter.ServedCalls);
            }
        }
    }
}

/// <summary>Durations kept per route until the next summary.</summary>
internal sealed class RequestTimings
{
    /// <summary>Last durations kept per route for the wilco status, and maximum number of routes tracked (memory bounds).</summary>
    internal const int RecentPerRoute = 200;
    internal const int RecentRoutes = 300;

    private ConcurrentDictionary<string, ConcurrentQueue<(long Elapsed, long Proxmox)>> _Samples = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long[]> _Recent = new(StringComparer.Ordinal);

    /// <summary>Route template ("api/datacenters/{datacenterId}/guests/{vmId:int}"); without a known route, "(autre)".</summary>
    public static string RouteOf(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } raw } ? raw : "(autre)";

    /// <summary>Slow read: a GET above the threshold; a 101 (WebSocket) lasts as long as the connection, it is not a read.</summary>
    internal static bool IsSlowRead(string method, int status, long elapsed, long threshold) =>
        threshold > 0 && elapsed >= threshold && HttpMethods.IsGet(method) && status != StatusCodes.Status101SwitchingProtocols;
    /// <summary>
    ///     Connection that lasts the session (hub WebSocket, 101 response, event stream of the SignalR fallback): its duration is not that of a read.
    /// </summary>
    internal static bool IsSession(int status, bool webSocket, string? contentType) =>
        webSocket || status == StatusCodes.Status101SwitchingProtocols
                  || contentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true;

    public void Add(string route, long elapsed, long proxmox) =>
        _Samples.GetOrAdd(route, _ => new ConcurrentQueue<(long, long)>()).Enqueue((elapsed, proxmox));

    /// <summary>Duration of a request for the table of the wilco status: ring of <see cref="RecentPerRoute" /> durations per route.</summary>
    public void AddRecent(string route, long elapsed)
    {
        if (_Recent.Count >= RecentRoutes && !_Recent.ContainsKey(route))
            return;
        var ring = _Recent.GetOrAdd(route, _ => new long[RecentPerRoute + 1]);
        // Last slot = write counter; the ring is read on the fly, a half-written value only skews one point.
        lock (ring)
        {
            ring[ring[RecentPerRoute] % RecentPerRoute] = elapsed;
            ring[RecentPerRoute]++;
        }
    }

    /// <summary>The <paramref name="count" /> slowest routes (95th percentile), without reset; only those that have at least <paramref name="minimum" /> durations.</summary>
    public IReadOnlyList<RouteTiming> Slowest(int count, int minimum = 5)
    {
        var rows = new List<RouteTiming>();
        foreach (var (route, ring) in _Recent)
        {
            long[] values;
            lock (ring)
                values = [.. ring.Take((int)Math.Min(ring[RecentPerRoute], RecentPerRoute))];
            if (values.Length >= minimum)
                rows.Add(Summarize(route, [.. values.Select(v => (v, 0L))]));
        }

        return [.. rows.OrderByDescending(r => r.P95).ThenBy(r => r.Route, StringComparer.Ordinal).Take(count)];
    }

    /// <summary>Summary of the elapsed period (and reset): count, median, 95th percentile, 95th percentile of the time spent in Proxmox.</summary>
    public IReadOnlyList<RouteTiming> Drain()
    {
        var samples = Interlocked.Exchange(ref _Samples, new ConcurrentDictionary<string, ConcurrentQueue<(long, long)>>(StringComparer.Ordinal));
        return [.. samples.Select(s => Summarize(s.Key, [.. s.Value])).OrderByDescending(s => s.P95)];
    }

    internal static RouteTiming Summarize(string route, IReadOnlyList<(long Elapsed, long Proxmox)> samples)
    {
        var elapsed = samples.Select(s => s.Elapsed).Order().ToList();
        var proxmox = samples.Select(s => s.Proxmox).Order().ToList();
        return new RouteTiming(route, samples.Count, Percentile(elapsed, 0.50), Percentile(elapsed, 0.95), Percentile(proxmox, 0.95));
    }

    /// <summary>Nearest-rank percentile (sorted list).</summary>
    internal static long Percentile(IReadOnlyList<long> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
}

internal sealed record RouteTiming(string Route, int Count, long P50, long P95, long ProxmoxP95);

/// <summary>Summary of the durations per route written to the log at the "Duration summary" interval.</summary>
internal sealed class RequestTimingSummary(RequestTimings timings, ISettingsService settings, TimeProvider time, ILogger<RequestTimingSummary> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(PerformanceSettings.RequestTimingSummaryMinutes))), time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            foreach (var row in timings.Drain())
                logger.LogInformation("Synthèse des durées {Route} : {Count} requêtes, p50 {P50} ms, p95 {P95} ms, Proxmox p95 {ProxmoxP95} ms",
                    row.Route, row.Count, row.P50, row.P95, row.ProxmoxP95);
        }
    }
}
