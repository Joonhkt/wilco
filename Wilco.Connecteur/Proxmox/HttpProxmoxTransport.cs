using System.Diagnostics;
using System.Net;
using Entities.Models;
using System.Text.Json;
using Entities.Localization;
using Entities.Resources;
using Microsoft.Extensions.Logging;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Direct HTTP transport of a <c>ProxmoxClient</c> (default implementation of <see cref="IProxmoxTransport" />).
///     <para>
///         Every modification (POST, PUT, DELETE) goes through the guard provided by the factory before each send: it is the only door
///         to Proxmox, so the arming veto is exhaustive there by construction. Never move it up into a service.
///     </para>
///     <para>
///         Several entry nodes: the request goes to the active URL (<see cref="EntryFailover" />) and, on a connection failure,
///         goes on to the next URL, always under the veto (evaluated before each send). A modification is only replayed if it
///         could not leave (DNS, connection refused, TLS, connection timeout), never after a send nor after a response timeout; the call's
///         timeout covers all attempts.
///     </para>
/// </summary>
internal sealed class HttpProxmoxTransport : IProxmoxTransport
{
    private static readonly HttpMethod[] _ReadMethods = [HttpMethod.Get, HttpMethod.Head];

    private readonly ProxmoxConnection _Connection;
    private readonly HttpClient _Http;
    private readonly EntryFailover _Entries;
    private readonly Func<ProxmoxWrite, CancellationToken, Task> _MutationGuard;
    private readonly ILogger _Logger;
    private readonly TimeSpan _SlowCall;

    /// <param name="connection">Targeted datacenter.</param>
    /// <param name="http">HTTP client of the datacenter (without its own timeout: the timeout is set per call; absolute URLs).</param>
    /// <param name="entries">Choice of the entry node, shared by all the clients of the datacenter.</param>
    /// <param name="mutationGuard">
    ///     Veto of the modifications (arming), evaluated before each send of a modification; it receives the request, for the allowlist
    ///     of the writes exempt from arming (<see cref="ArmingExemptions" />).
    /// </param>
    /// <param name="logger">Log.</param>
    /// <param name="slowCall">Beyond it, the call is logged as a warning (<c>proxmox.journal.appel-lent</c> setting); zero: never.</param>
    public HttpProxmoxTransport(ProxmoxConnection connection, HttpClient http, EntryFailover entries,
        Func<ProxmoxWrite, CancellationToken, Task> mutationGuard, ILogger logger, TimeSpan slowCall = default)
    {
        _SlowCall = slowCall;
        _Connection = connection;
        _Http = http;
        _Entries = entries;
        _MutationGuard = mutationGuard;
        _Logger = logger;
    }

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        // A "." or ".." segment (even encoded: Uri.EscapeDataString leaves the dots) would be resolved by Uri and would target another
        // API path than the one checked (rights, veto, exemptions): refused before any send, reads included.
        if (!ProxmoxPaths.IsSafePath(path))
            throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);
        if (!_ReadMethods.Contains(method))
            await _MutationGuard(new ProxmoxWrite(method, path, form) { StreamedBody = body is not null }, ct);
        if (_Connection.LacksSecret)
            throw ProxmoxErrors.NoSecret(_Connection);
        // A streamed body (file) is not replayed: the active URL only.
        var plan = _Entries.Plan();
        return await SendOverEntriesAsync(method, path, form, body is null ? plan : [plan[0]], timeout, ct, body);
    }

    public async Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct)
    {
        var full = ProxmoxPaths.WithQuery(path, query);
        if (!ProxmoxPaths.IsSafePath(full))
            throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);
        if (_Connection.LacksSecret)
            throw ProxmoxErrors.NoSecret(_Connection);
        var index = _Entries.Plan()[0];
        var url = _Entries.Urls[index];
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ProxmoxConnection.BaseAddressOf(url), full.TrimStart('/')));
        request.Headers.TryAddWithoutValidation("Authorization", _Connection.AuthorizationHeader);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        HttpResponseMessage response;
        try
        {
            response = await _Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            request.Dispose();
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
        {
            request.Dispose();
            throw ProxmoxErrors.FromFailures(_Connection, [Failed(index, url, ex, deadline)]);
        }

        if (!response.IsSuccessStatusCode)
        {
            using (request)
            using (response)
                throw ProxmoxErrors.FromErrorResponse(_Connection, response, await response.Content.ReadAsStringAsync(ct));
        }

        // The access has answered: its failover state is cleared right away, not at the next request.
        _Entries.Succeeded(index);
        _Logger.LogDebug("Proxmox {Datacenter} GET {Path} -> flux {Type}", _Connection.DatacenterName, ProxmoxPaths.ForLog(path), response.Content.Headers.ContentType?.MediaType);
        return new ProxmoxDownload(request, response, await response.Content.ReadAsStreamAsync(ct));
    }

    public async Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
        await Task.WhenAll(_Entries.Urls.Select((url, index) => ProbeAsync(url, index, timeout, ct)));

    /// <summary>Send with failover: one attempt per URL of the plan, as long as the failure allows it (see <see cref="TransportFailure" />).</summary>
    private async Task<JsonElement> SendOverEntriesAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form,
        IReadOnlyList<int> plan, TimeSpan timeout, CancellationToken ct, Func<HttpContent>? body = null)
    {
        var readOnly = _ReadMethods.Contains(method);
        var fields = form?.Where(kv => kv.Value is not null).Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value!)).ToList();
        var stopwatch = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);

        var failures = new List<TransportFailure>();
        for (var attempt = 0; attempt < plan.Count; attempt++)
        {
            // Veto evaluated again before each new send: the arming may expire between two attempts.
            if (attempt > 0 && !readOnly)
                await _MutationGuard(new ProxmoxWrite(method, path, form) { StreamedBody = body is not null }, ct);

            var (response, failure) = await AttemptAsync(method, plan[attempt], path, fields, deadline, ct, body);
            if (response is not null)
            {
                using (response)
                    return await ReadAsync(response, method, path, stopwatch, ct);
            }

            failures.Add(failure!);
            // Replay on the next URL: the request did not leave, or it is a read cut along the way (safe to replay).
            var retry = attempt + 1 < plan.Count && !deadline.IsCancellationRequested && (failure!.BeforeSend || (readOnly && failure.EntryDown));
            if (!retry)
                break;
            _Logger.LogInformation("Proxmox {Datacenter} {Method} {Path} : {Url} injoignable ({Reason}), nouvel essai sur {Next}",
                _Connection.DatacenterName, method, ProxmoxPaths.ForLog(path), ProxmoxPaths.ForLog(failure!.Url), failure.Reason, _Entries.Urls[plan[attempt + 1]]);
        }

        // Duration of each call (response: ReadAsync; here, no response) to measure slow pages; the path only, never the header.
        _Logger.LogDebug("Proxmox {Datacenter} {Method} {Path} -> sans réponse en {Elapsed} ms", _Connection.DatacenterName, method, ProxmoxPaths.ForLog(path),
            stopwatch.ElapsedMilliseconds);
        throw ProxmoxErrors.FromFailures(_Connection, failures);
    }

    /// <summary>A send to an entry URL: the response, or the transport failure (the URL state is updated in both cases).</summary>
    private async Task<(HttpResponseMessage? Response, TransportFailure? Failure)> AttemptAsync(HttpMethod method, int index, string path,
        IReadOnlyList<KeyValuePair<string, string>>? fields, CancellationTokenSource deadline, CancellationToken ct, Func<HttpContent>? body = null)
    {
        var url = _Entries.Urls[index];
        using var request = new HttpRequestMessage(method, new Uri(ProxmoxConnection.BaseAddressOf(url), path.TrimStart('/')));
        if (_Connection.AuthorizationHeader is { Length: > 0 } authorization)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        // Session of an account ("wilco creates the token"): Proxmox requires the anti-CSRF token on every write.
        if (_Connection.Session is { } session && !_ReadMethods.Contains(method))
            request.Headers.TryAddWithoutValidation("CSRFPreventionToken", session.Csrf);
        if (body is not null)
            request.Content = body();
        else if (fields is not null)
            request.Content = new FormUrlEncodedContent(fields);

        try
        {
            var response = await _Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token);
            if (_Entries.Succeeded(index))
                _Logger.LogWarning("Proxmox {Datacenter} : requêtes servies désormais par {Url}", _Connection.DatacenterName, url);
            return (response, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            return (null, Failed(index, url, ex, deadline));
        }
        catch (HttpRequestException ex)
        {
            return (null, Failed(index, url, ex, deadline));
        }
    }

    private TransportFailure Failed(int index, string url, Exception exception, CancellationTokenSource deadline)
    {
        var failure = TransportFailure.From(url, exception, deadline.IsCancellationRequested);
        if (failure.EntryDown && _Entries.Failed(index, failure.Reason))
        {
            _Logger.LogWarning("Proxmox {Datacenter} : nœud d'entrée {Url} injoignable ({Reason}) : {Details}", _Connection.DatacenterName, url,
                failure.Reason, ProxmoxErrors.Describe(exception));
        }

        return failure;
    }

    private async Task<EntryPointProbe> ProbeAsync(string url, int index, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var stopwatch = Stopwatch.StartNew();
        var (response, failure) = await AttemptAsync(HttpMethod.Get, index, "version", null, deadline, ct);
        if (response is null)
        {
            return new EntryPointProbe(url, index, failure!.Reason)
            {
                Failure = failure.Kind switch
                {
                    TransportFailureKind.Tls => ProbeFailure.Certificate,
                    TransportFailureKind.Timeout => ProbeFailure.Timeout,
                    _ => ProbeFailure.Connection
                }
            };
        }

        using (response)
        {
            try
            {
                var data = HttpProxmoxTransport.DataOf(await ReadAsync(response, HttpMethod.Get, "version", stopwatch, ct));
                // Full response time (connection, response, read): the "ping" of the connection badges in the header. The Date header
                // (server clock) and the announced version serve the same badges (clock offset, different versions).
                return new EntryPointProbe(url, index, null, stopwatch.Elapsed)
                {
                    ServerDate = response.Headers.Date,
                    Version = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
                        ? version.GetString()
                        : null
                };
            }
            catch (ProxmoxTransportException ex)
            {
                // The node answers, but not as it should (token refused, another service on this port): to report too.
                return new EntryPointProbe(url, index, ex.Message)
                {
                    Failure = ex.ProxmoxStatus is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden ? ProbeFailure.Token : ProbeFailure.BadAnswer
                };
            }
        }
    }

    /// <summary>Response read: the whole "{ data }" object, or the Proxmox error.</summary>
    private async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpMethod method, string path, Stopwatch stopwatch, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        // Slow call named (otherwise a slow call only leaves a Debug line).
        _Logger.Log(_SlowCall > TimeSpan.Zero && stopwatch.Elapsed >= _SlowCall ? LogLevel.Warning : LogLevel.Debug,
            "Proxmox {Datacenter} {Method} {Path} -> {Status} en {Elapsed} ms (entrée {Entry})",
            _Connection.DatacenterName, method, ProxmoxPaths.ForLog(path), (int)response.StatusCode, stopwatch.ElapsedMilliseconds,
            response.RequestMessage?.RequestUri?.GetLeftPart(UriPartial.Authority));

        if (!response.IsSuccessStatusCode)
            throw ProxmoxErrors.FromErrorResponse(_Connection, response, body);

        JsonElement envelope;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            // Proxmox always answers with a "{ data }" object: a list, a text or null (proxy, another service) is unreadable.
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException($"Objet « {{ data }} » attendu, {document.RootElement.ValueKind} reçu.");
            envelope = document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw ProxmoxErrors.Error(_Connection, ApiErrorCodes.ProxmoxError,
                LocalText.Format(() => Messages.Error_Proxmox_InvalidResponse, _Connection.DatacenterName),
                502, (int)response.StatusCode, ProxmoxErrors.ProxmoxBody(body) + "\n" + ex.Message);
        }

        if (method == HttpMethod.Get && _Entries.Observer is { } observer)
        {
            try
            {
                observer(path, envelope);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Learning the members is a bonus: never at the cost of the read.
                _Logger.LogDebug(ex, "Proxmox {Datacenter} : membres du cluster non lus dans {Path}", _Connection.DatacenterName, path);
            }
        }

        return envelope;
    }

    /// <summary>"data" field of a whole response (<see cref="JsonValueKind.Undefined" /> if it is missing).</summary>
    internal static JsonElement DataOf(JsonElement envelope) =>
        envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var data) ? data : default;
}
