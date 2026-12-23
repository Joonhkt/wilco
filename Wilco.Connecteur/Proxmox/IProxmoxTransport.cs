using System.Text.Json;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Sending of the requests of a <c>ProxmoxClient</c> (core) to its datacenter. <c>ProxmoxClient</c> remains the mandatory passage
///     (checked path, response reading); the transport carries the guard of the modifications and the send.
///     <para>
///         Every implementation evaluates the guard (arming veto) before each send of a modification, replays included, and refuses a
///         path that is not <see cref="ProxmoxPaths.IsSafePath" /> before the guard and before any send. Default implementation:
///         <see cref="HttpProxmoxTransport" /> (direct HTTP, with failover between entry nodes).
///     </para>
/// </summary>
internal interface IProxmoxTransport
{
    /// <summary>
    ///     Sends a request and returns the whole response ("{ data }" object, without extracting "data" from it). A Proxmox or
    ///     transport error propagates as <see cref="ProxmoxTransportException" />, which the core translates (a single place: <c>ProxmoxClient</c>).
    /// </summary>
    /// <param name="method">HTTP method; other than GET and HEAD, it is a modification, subject to the guard.</param>
    /// <param name="path">Path relative to /api2/json, query included.</param>
    /// <param name="form">Form fields (null values are omitted).</param>
    /// <param name="body">Streamed body (file upload), instead of the form; never replayed.</param>
    /// <param name="timeout">Timeout of the call, all attempts included.</param>
    /// <param name="ct">Cancellation.</param>
    Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct);

    /// <summary>Streamed download (read, GET) on the active entry node, without failover; <paramref name="timeout" /> up to the headers.</summary>
    Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct);

    /// <summary>Check of each entry node (GET version, without failover, in parallel).</summary>
    Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct);
}
