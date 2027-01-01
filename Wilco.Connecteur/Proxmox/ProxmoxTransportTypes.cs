using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Connecteur.Proxmox;

/// <summary>Proxmox API paths (pure core, tested): check before any send and construction of the request.</summary>
public static partial class ProxmoxPaths
{
    /// <summary>
    ///     API path without a segment made of dots (".", "..", "%2E%2E"), nor "#", "\" or control character before the query:
    ///     the URL sent is indeed the one built (pure core, tested). An encoded slash, backslash or "%" outside the query
    ///     is refused (no. 40: "agent%2Fexec" would be a single segment for the judges that split then decode), except in three
    ///     identifiers in their place (closed list): a volume (<c>nodes/_/storage/_/content/{volume}</c>, "local%3Aiso%2Fa.iso") carries slashes
    ///     without a part made of dots; an IPSet address (segment following <c>ipset/{nom}</c>) is a CIDR, "172.22.0.0%2F24"; a UPID
    ///     (segment following <c>tasks</c>) keeps the "\" of PBS escaping ("store1\x3avm-100"), without slash or "%".
    ///     Query included, nothing <see cref="Uri" /> would remove or cut from the address (outer spaces, "#", control
    ///     characters): the address sent is the one judged.
    /// </summary>
    public static bool IsSafePath(string? path)
    {
        path ??= "";
        if (path.Any(c => c == '#' || char.IsControl(c)))
            return false;
        var bare = path.Split('?', 2)[0];
        // First segment with ":" ("http://hote/x"): the built URI would be absolute, and the token would go to another host.
        var first = bare.TrimStart('/').Split('/', 2)[0];
        if (first.Contains(':', StringComparison.Ordinal) || bare.Contains('\\', StringComparison.Ordinal))
            return false;
        var segments = bare.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var decoded = Uri.UnescapeDataString(segments[i]);
            if (decoded.Any(char.IsControl) || (decoded.Any(c => c is '/' or '\\' or '%') && !IdentifiantEncodePermis(segments, i, decoded)))
                return false;
            if (decoded.Split('/').Any(piece => piece.All(c => c == '.')))
                return false;
        }

        return SentAsJudged(path.TrimStart('/'));
    }

    private static readonly Uri _AnyBase = new("https://h/a/");

    /// <summary>True if the address .NET builds from this path still says the same thing, query included.</summary>
    private static bool SentAsJudged(string path) =>
        path.Length == 0 || (Uri.TryCreate(_AnyBase, path, out var sent)
                             && Uri.UnescapeDataString(sent.PathAndQuery) == "/a/" + Uri.UnescapeDataString(path));

    /// <summary>Identifier that carries, in its place only, an encoded slash or backslash (see <see cref="IsSafePath" />).</summary>
    private static bool IdentifiantEncodePermis(string[] segments, int i, string decoded) =>
        (i == 5 && segments[0] == "nodes" && segments[2] == "storage" && segments[4] == "content" && !decoded.Any(c => c is '\\' or '%'))
        || (i > 1 && segments[i - 2] == "ipset" && CidrRegex().IsMatch(decoded))
        || (i > 0 && segments[i - 1] == "tasks" && decoded.StartsWith("UPID:", StringComparison.Ordinal) && !decoded.Any(c => c is '/' or '%'));

    // IPSet entry: an address (CIDR) or a scoped alias ("dc/nom", "guest/nom", created on the Proxmox side), nothing else.
    [GeneratedRegex(@"^(?:[0-9A-Fa-f:.]+/[0-9]{1,3}|(?:dc|guest)/[A-Za-z][A-Za-z0-9_.-]{0,63})\z")]
    private static partial Regex CidrRegex();

    /// <summary>
    ///     Path or address for a log: the value of a secret parameter of the query ("password", "keyring": list of SMB
    ///     shares, GET imposed by Proxmox) replaced by "***".
    /// </summary>
    public static string ForLog(string? path) => path is null ? "" : SecretQueryRegex().Replace(path, "$1***");

    [GeneratedRegex(@"([?&](?:password|keyring)=)[^&#]*", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretQueryRegex();

    public static string WithQuery(string path, IReadOnlyDictionary<string, string?>? query)
    {
        if (query is null || query.Count == 0)
            return path;

        var builder = new StringBuilder(path).Append(path.Contains('?', StringComparison.Ordinal) ? '&' : '?');
        var first = true;
        foreach (var (key, value) in query)
        {
            if (value is null)
                continue;
            if (!first)
                builder.Append('&');
            builder.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
            first = false;
        }

        return builder.ToString().TrimEnd('?', '&');
    }
}

/// <summary>Result of the check of an entry node: <see cref="Error" /> null if it answers, within <see cref="Latency" />.</summary>
public sealed record EntryPointProbe(string Url, int Index, string? Error, TimeSpan? Latency = null)
{
    /// <summary>Why it did not answer (<see cref="ProbeFailure.None" /> if it answered).</summary>
    public ProbeFailure Failure { get; init; }

    /// <summary>Date header of its response (server clock, to the second), if it sends it.</summary>
    public DateTimeOffset? ServerDate { get; init; }

    /// <summary>Announced version ("version" field of GET /version), if readable.</summary>
    public string? Version { get; init; }

    /// <summary>Read by the module that serves this server: what the client of the core knew of its addresses does not count.</summary>
    public bool ByModule { get; init; }
}

internal enum TransportFailureKind
{
    /// <summary>Connection impossible: name not found, refusal, network unreachable, connection timeout.</summary>
    Connection,

    /// <summary>Certificate refused during the handshake (before the request and the token are sent).</summary>
    Tls,

    /// <summary>Call timeout elapsed: the request may have left, and may have been executed.</summary>
    Timeout,

    /// <summary>Connexion coupee apres l'envoi (reponse interrompue).</summary>
    Transport
}

/// <summary>
///     Failure of a send, classified for the failover (pure core): could the request have left (<see cref="BeforeSend" />, the only case where a
///     modification is replayed elsewhere)? Is the entry node at fault (<see cref="EntryDown" />)? A response timeout does not put it
///     at fault: it may come from a heavy read or a long operation, not from a fallen node.
/// </summary>
internal sealed record TransportFailure(string Url, TransportFailureKind Kind, bool BeforeSend, bool EntryDown, string Reason, Exception Exception)
{
    public static TransportFailure From(string url, Exception exception, bool deadlineExpired) => exception switch
    {
        OperationCanceledException when deadlineExpired =>
            new(url, TransportFailureKind.Timeout, false, false, Messages.PointsEntree_Reason_Timeout, exception),
        // Connection timeout of SocketsHttpHandler (ConnectTimeout): the connection did not succeed, nothing left.
        OperationCanceledException { InnerException: TimeoutException } =>
            new(url, TransportFailureKind.Connection, true, true, Messages.PointsEntree_Reason_ConnectTimeout, exception),
        OperationCanceledException =>
            new(url, TransportFailureKind.Timeout, false, false, Messages.PointsEntree_Reason_Timeout, exception),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } or HttpRequestException { InnerException: AuthenticationException } =>
            new(url, TransportFailureKind.Tls, true, true, Messages.PointsEntree_Reason_Tls, exception),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } =>
            new(url, TransportFailureKind.Connection, true, true, Messages.PointsEntree_Reason_Dns, exception),
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.ProxyTunnelError } =>
            new(url, TransportFailureKind.Connection, true, true, Messages.PointsEntree_Reason_Connection, exception),
        _ => new(url, TransportFailureKind.Transport, false, true, Messages.PointsEntree_Reason_Interrupted, exception)
    };
}

/// <summary>Extraction of the Proxmox error message (HTTP reason + "message" / "errors" fields of the body).</summary>
internal static class ProxmoxErrorParser
{
    /// <summary>
    ///     Proxmox refuses a creation because the object already exists ("create pool failed: pool 'labo' already exists", "config file
    ///     already exists"): true, whatever the case.
    /// </summary>
    public static bool IsAlreadyExists(string? message) => message?.Contains("already exists", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    ///     Task that Proxmox no longer knows (log erased, old link): "no such task" error, or status and log
    ///     "unable to open file - No such file or directory"; true, whatever the case.
    /// </summary>
    public static bool IsMissingTask(string? message) =>
        message is not null && (message.Contains("no such task", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unable to open file", StringComparison.OrdinalIgnoreCase));

    public static string Message(string? reasonPhrase, string? body)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(reasonPhrase))
            parts.Add(reasonPhrase.Trim());

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                    {
                        var text = message.GetString()!.Trim();
                        if (!parts.Contains(text, StringComparer.Ordinal))
                            parts.Add(text);
                    }

                    if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                    {
                        parts.AddRange(errors.EnumerateObject()
                            .Select(e => $"{e.Name} : {(e.Value.ValueKind == JsonValueKind.String ? e.Value.GetString() : e.Value.GetRawText())}"
                                .Trim()));
                    }
                }
            }
            catch (JsonException)
            {
                // Non-JSON body (proxy, HTML page): the HTTP reason is enough.
            }
        }

        return parts.Count == 0 ? "?" : ErrorText.Short(string.Join(" — ", parts));
    }
}

/// <summary>Response read as a stream (<see cref="IProxmoxTransport.DownloadAsync" />): the body, its type and size if given; to dispose after
/// reading.</summary>
public sealed class ProxmoxDownload(HttpRequestMessage request, HttpResponseMessage response, Stream content) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public string ContentType => response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";

    public long? Length => response.Content.Headers.ContentLength;

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        response.Dispose();
        request.Dispose();
    }
}

/// <summary>Write subject to the veto: method, path and form (for the <see cref="ArmingExemptions" /> allowlist).</summary>
public sealed record ProxmoxWrite(HttpMethod Method, string Path, IEnumerable<KeyValuePair<string, string?>>? Form)
{
    /// <summary>A streamed body goes out in place of the form: the form judged is not what Proxmox reads.</summary>
    public bool StreamedBody { get; init; }

    /// <summary>What the guest of the path is for the operation, set by the connector.</summary>
    public OrigineInvite Origine { get; init; }

    /// <summary>The operation already sent an order of this kind (<see cref="JugeGestes.SorteUnique" />), set by the connector.</summary>
    public bool DejaEnvoyee { get; init; }
}

