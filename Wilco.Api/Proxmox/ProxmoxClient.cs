using Wilco.Connecteur.Proxmox;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Client of the REST API of a Proxmox VE datacenter (/api2/json), authenticated by API token.
///     <para>
///         Every request goes through <see cref="SendAsync" /> (checked path, then <see cref="IProxmoxTransport" />): it is the only door
///         to Proxmox. The client has no <see cref="HttpClient" />: a change from a <c>CreateWriter</c> client goes as a
///         signed order to the connector, whose veto is evaluated before each send, replays on another entry node included; the veto
///         is therefore exhaustive there by construction. Never move it up into a service.
///     </para>
/// </summary>
public sealed class ProxmoxClient
{
    private readonly IProxmoxTransport _Transport;
    private readonly EntryFailover _Entries;
    private readonly ILogger _Logger;
    private readonly TimeSpan _Timeout;

    /// <param name="connection">Targeted datacenter.</param>
    /// <param name="transport">Sending of requests, change guard included.</param>
    /// <param name="entries">Choice of the entry node (active URL, for the console).</param>
    /// <param name="logger">Log.</param>
    /// <param name="timeout">Default timeout of a call ("proxmox.delai.appel" setting).</param>
    internal ProxmoxClient(ProxmoxConnection connection, IProxmoxTransport transport, EntryFailover entries, ILogger logger, TimeSpan timeout)
    {
        Connection = connection;
        _Transport = transport;
        _Entries = entries;
        _Logger = logger;
        _Timeout = timeout;
    }

    public ProxmoxConnection Connection { get; }

    /// <summary>Read done in advance for this path (next click, read client only), served once; null: read live.</summary>
    internal Func<string, Task<JsonElement>?>? Prefetched { get; init; }

    /// <summary>Called after any change sent (successful or not): the datacenter's prefetched reads are forgotten.</summary>
    internal Action? Written { get; init; }

    /// <summary>A change sent by this client was done, or may have been (answer lost); false: nothing sent, or all of it refused.</summary>
    internal bool HasWritten { get; private set; }

    /// <summary>Entry URL currently serving the requests (the primary one as long as it answers).</summary>
    public string ActiveUrl => _Entries.ActiveUrl;

    /// <summary>
    ///     Place of the module that reads and changes this PBS, with a token of its own; null: this client does it itself, with the token of
    ///     <see cref="Connection" />.
    /// </summary>
    internal Task<string?> PlaceAsync(CancellationToken ct) => _Transport is LinkedModules.PbsByModule module ? module.PlaceAsync(ct) : Task.FromResult<string?>(null);

    /// <summary>API root on the active entry node: the console opens its WebSocket there, where the requests go.</summary>
    public Uri ActiveBaseAddress => ProxmoxConnection.BaseAddressOf(ActiveUrl);

    /// <summary>GET, deserialises the "data" field of the response.</summary>
    public Task<T> GetAsync<T>(string path, IReadOnlyDictionary<string, string?>? query = null, CancellationToken ct = default) =>
        GetAsync<T>(path, query, _Timeout, ct);

    /// <summary>GET with its own timeout, for a heavy read (content of a backup storage).</summary>
    public async Task<T> GetAsync<T>(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct)
    {
        var full = WithQuery(path, query);
        var data = Prefetched?.Invoke(full) is { } warm ? await FromWarmAsync(warm, full, timeout, ct) : await SendAsync(HttpMethod.Get, full, null, ct, timeout);
        return Filled<T>(data, path);
    }

    private T Filled<T>(JsonElement data, string path) => data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        ? throw ProxmoxApiErrors.Error(Connection, ApiErrorCodes.ProxmoxError, LocalText.Format(() => Messages.Error_Proxmox_EmptyResponse,
            Connection.DatacenterName, path), 502, null, null)
        : Deserialize<T>(data, path);

    /// <summary>
    ///     GET that returns the whole response ("data" and the attributes next to it, like "changes" of a node's network: pending changes).
    /// </summary>
    public async Task<JsonElement> GetEnvelopeAsync(string path, CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Get, path, null, ct, envelope: true);

    /// <summary>GET of a list that may not be whole: a module says so, a Proxmox never does (it gives what the token sees).</summary>
    public async Task<(T Data, bool IsPartial)> GetListAsync<T>(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan? timeout, CancellationToken ct)
    {
        var full = WithQuery(path, query);
        var answer = await SendAsync(HttpMethod.Get, full, null, ct, timeout, envelope: true);
        return (Filled<T>(HttpProxmoxTransport.DataOf(answer), path),
            answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("partial", out var partial) && partial.ValueKind == JsonValueKind.True);
    }

    /// <summary>POST (form), returns the text data (UPID of a task) or null.</summary>
    public async Task<string?> PostAsync(string path, IEnumerable<KeyValuePair<string, string?>>? form = null, CancellationToken ct = default) =>
        AsText(await SendAsync(HttpMethod.Post, path, form, ct));

    /// <summary>POST (form) whose response carries data (e.g. vncproxy → port and ticket).</summary>
    public Task<T> PostDataAsync<T>(string path, IEnumerable<KeyValuePair<string, string?>>? form = null, CancellationToken ct = default) =>
        PostDataAsync<T>(path, form, null, ct);

    /// <summary>
    ///     POST whose body travels beside the order (like a file upload): only <paramref name="form" /> and the path are signed
    ///     and judged by the veto; <paramref name="body" /> (null: the form) is what Proxmox receives. Used for the standard input of a
    ///     command of the SSH key played by the fake Proxmox (demo), which never travels in an order.
    /// </summary>
    internal async Task<T> PostDataAsync<T>(string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body, CancellationToken ct)
    {
        var data = await SendAsync(HttpMethod.Post, path, form, ct, body: body);
        return data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? throw ProxmoxApiErrors.Error(Connection, ApiErrorCodes.ProxmoxError, LocalText.Format(() => Messages.Error_Proxmox_EmptyResponse,
                Connection.DatacenterName, path), 502, null, null)
            : Deserialize<T>(data, path);
    }

    public async Task<string?> PutAsync(string path, IEnumerable<KeyValuePair<string, string?>>? form = null, CancellationToken ct = default) =>
        AsText(await SendAsync(HttpMethod.Put, path, form, ct));

    public async Task<string?> DeleteAsync(string path, IReadOnlyDictionary<string, string?>? query = null, CancellationToken ct = default) =>
        AsText(await SendAsync(HttpMethod.Delete, WithQuery(path, query), null, ct));

    /// <summary>
    ///     Multipart upload of a file (POST …/storage/{stockage}/upload): under the veto like any write, a single attempt on the active
    ///     URL (the stream cannot be read again), with its own timeout. Returns the UPID of the task.
    /// </summary>
    /// <param name="path">API path.</param>
    /// <param name="form">Form fields (content…).</param>
    /// <param name="fieldName">File field ("filename" for Proxmox).</param>
    /// <param name="fileName">File name.</param>
    /// <param name="content">File stream, read once.</param>
    /// <param name="length">File size (Proxmox requires the length of the request).</param>
    /// <param name="timeout">Upload timeout.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<string?> UploadAsync(string path, IReadOnlyList<KeyValuePair<string, string?>> form, string fieldName, string fileName, Stream content,
        long length, TimeSpan timeout, CancellationToken ct) =>
        AsText(await SendAsync(HttpMethod.Post, path, form, ct, timeout, () => UploadContent(form, fieldName, fileName, content, length)));

    /// <summary>
    ///     Streamed read (GET …/file-restore/download: a file of a backup, a folder as .zip): returned as soon as the headers arrive,
    ///     the body is read as it is sent to the browser, without being kept. Read-only, no veto; one attempt on the active URL,
    ///     <paramref name="timeout" /> up to the headers. A Proxmox refusal is raised as for any read.
    /// </summary>
    public async Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct)
    {
        if (!IsSafePath(WithQuery(path, query)))
            throw ApiException.Validation(Messages.Error_Validation_Data);
        try
        {
            return await _Transport.DownloadAsync(path, query, timeout, ct);
        }
        catch (ProxmoxTransportException ex)
        {
            throw ProxmoxApiErrors.From(ex);
        }
    }

    /// <summary>
    ///     Multipart body of an upload, in the format pveproxy can read: boundary without quotes, names and file name in quotes,
    ///     without "filename*", Content-Disposition right after the boundary (before Content-Type). The default .NET format (the reverse) is never recognised: pveproxy fills its buffer then cuts the
    ///     connection ("No space left on device").
    /// </summary>
    internal static MultipartFormDataContent UploadContent(IReadOnlyList<KeyValuePair<string, string?>> form, string fieldName, string fileName,
        Stream content, long length)
    {
        var boundary = $"wilco{Guid.NewGuid():N}";
        var multipart = new MultipartFormDataContent(boundary);
        multipart.Headers.ContentType!.Parameters.Single(p => p.Name == "boundary").Value = boundary;
        foreach (var (key, value) in form.Where(kv => kv.Value is not null))
        {
            var field = new StringContent(value!);
            field.Headers.ContentType = null;
            field.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("form-data") { Name = $"\"{key}\"" };
            multipart.Add(field);
        }

        var file = new KnownLengthStreamContent(content, length);
        file.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("form-data")
        {
            Name = $"\"{fieldName}\"", FileName = $"\"{fileName}\""
        };
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        multipart.Add(file);
        return multipart;
    }

    /// <summary>
    ///     Check of each entry node (GET version on each URL, without failover, in parallel): updates the state of the URLs
    ///     (datacenter page) and says which ones do not answer (Health page). Read-only. <paramref name="timeout" />: time given to
    ///     each URL ("sante.delai.noeud-entree" setting).
    /// </summary>
    public async Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
        await _Transport.ProbeEntryPointsAsync(timeout, ct);

    /// <summary>GET that returns "data" as is, without prefetch: what the prefetch keeps for the next click.</summary>
    internal Task<JsonElement> ReadRawAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    /// <summary>
    ///     Prefetch awaited at most for the caller's timeout (like a live read): timeout exceeded, the Proxmox timeout error,
    ///     without reading again; other failure, read again live (never an error specific to the prefetch).
    /// </summary>
    private async Task<JsonElement> FromWarmAsync(Task<JsonElement> warm, string path, TimeSpan timeout, CancellationToken ct)
    {
        Diagnostics.ProxmoxCallMeter.Served();
        try
        {
            return await warm.WaitAsync(timeout, ct);
        }
        catch (TimeoutException) when (!ct.IsCancellationRequested)
        {
            throw ProxmoxApiErrors.Error(Connection, ApiErrorCodes.ProxmoxUnreachable,
                LocalText.Format(() => Messages.Error_Proxmox_Timeout, Connection.DatacenterName), 504, null, path);
        }
        catch (Exception ex) when (ex is not ApiException { StatusCode: 504 } && !ct.IsCancellationRequested)
        {
            return await SendAsync(HttpMethod.Get, path, null, ct, timeout);
        }
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form,
        CancellationToken ct, TimeSpan? timeout = null, Func<HttpContent>? body = null, bool envelope = false)
    {
        // A "." or ".." segment (even encoded: Uri.EscapeDataString leaves the dots) would be resolved by Uri and target another
        // API path than the one checked (rights, veto, exemptions): refused before any send, reads included (the transport checks it again).
        if (!IsSafePath(path))
            throw ApiException.Validation(Messages.Error_Validation_Data);
        JsonElement response;
        var before = HasWritten;
        HasWritten |= method != HttpMethod.Get;
        try
        {
            try
            {
                response = await Diagnostics.ProxmoxCallMeter.MeasureAsync(() => _Transport.SendAsync(method, path, form, body, timeout ?? _Timeout, ct));
            }
            finally
            {
                if (method != HttpMethod.Get)
                    Written?.Invoke();
            }
        }
        catch (ProxmoxTransportException ex)
        {
            if (ex.PathRefused || ex.Tls || ex.ProxmoxStatus < 596)
                HasWritten = before;
            // Only place where a connector error becomes an API error (same code, message, details and status).
            throw ProxmoxApiErrors.From(ex);
        }

        return envelope ? response : HttpProxmoxTransport.DataOf(response);
    }

    /// <summary>
    ///     "data" field of a 200 response read into the expected type. An unexpected shape (object instead of a list, text instead of a
    ///     number: another Proxmox version, a proxy that rewrites the response) is an unreadable Proxmox response (502, PROXMOX_ERROR), never
    ///     a 500 error of the application: the reads that catch API errors ("Partial read" boxes) handle it like
    ///     a datacenter that answers badly. The details give the path and the SHAPE of the response (fields and types, never the values: a
    ///     response may carry a secret, created token or ticket).
    /// </summary>
    private T Deserialize<T>(JsonElement data, string path)
    {
        try
        {
            return data.Deserialize<T>(PveJson.Options)!;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            _Logger.LogWarning("Proxmox {Datacenter} {Path} : réponse d'une forme inattendue ({Type} attendu) : {Message}", Connection.DatacenterName, path,
                typeof(T).Name, ex.Message);
            throw ProxmoxApiErrors.Error(Connection, ApiErrorCodes.ProxmoxError,
                LocalText.Format(() => Messages.Error_Proxmox_InvalidResponse, Connection.DatacenterName),
                502, 200, $"{path}\n{ex.Message}\n{ProxmoxErrors.Truncate(Shape(data))}");
        }
    }

    /// <summary>Shape of a response without its values: "{"tokenid":number,"value":string}", lists reduced to their first item.</summary>
    internal static string Shape(JsonElement data, int depth = 0) => data.ValueKind switch
    {
        JsonValueKind.Object when depth < 4 => "{" + string.Join(",", data.EnumerateObject().Select(p => $"\"{p.Name}\":{Shape(p.Value, depth + 1)}")) + "}",
        JsonValueKind.Array when depth < 4 => "[" + (data.GetArrayLength() == 0 ? "" : Shape(data[0], depth + 1) + (data.GetArrayLength() > 1 ? ",…" : "")) + "]",
        JsonValueKind.Object => "{…}",
        JsonValueKind.Array => "[…]",
        _ => data.ValueKind.ToString().ToLowerInvariant()
    };

    private static string? AsText(JsonElement data) => data.ValueKind switch
    {
        JsonValueKind.String => data.GetString(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => data.GetRawText()
    };

    /// <inheritdoc cref="ProxmoxPaths.IsSafePath" />
    internal static bool IsSafePath(string? path) => ProxmoxPaths.IsSafePath(path);

    /// <inheritdoc cref="ProxmoxPaths.WithQuery" />
    internal static string WithQuery(string path, IReadOnlyDictionary<string, string?>? query) => ProxmoxPaths.WithQuery(path, query);
}

/// <summary>Stream of a file of known size: the request carries its length (the received stream cannot be measured), without copying it into memory.</summary>
internal sealed class KnownLengthStreamContent(Stream stream, long size) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream target, System.Net.TransportContext? context) => SerializeToStreamAsync(target, context, CancellationToken.None);

    protected override Task SerializeToStreamAsync(Stream target, System.Net.TransportContext? context, CancellationToken cancellationToken) =>
        stream.CopyToAsync(target, 81920, cancellationToken);

    protected override bool TryComputeLength(out long length)
    {
        length = size;
        return true;
    }
}
