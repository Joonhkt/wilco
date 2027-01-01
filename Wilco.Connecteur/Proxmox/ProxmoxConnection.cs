using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Connection settings to the API of a datacenter (saved or being entered). The token secret only comes out of it through
///     <see cref="AuthorizationHeader" /> (send): never in <see cref="ToString" /> nor a log. From a database record:
///     <c>ProxmoxConnection.From(DatacenterRecord)</c>, extension of the core.
/// </summary>
public sealed record ProxmoxConnection
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required string ApiUrl { get; init; }
    public required string TokenId { get; init; }
    public required string TokenSecret { get; init; }
    public bool VerifyTls { get; init; } = true;
    public string? TlsFingerprint { get; init; }
    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;

    /// <summary>Fallback URLs (other entry nodes), tried in order when the main one does not answer.</summary>
    public IReadOnlyList<string> FallbackUrls { get; init; } = [];

    /// <summary>
    ///     Learned fingerprints of the other cluster members (by address, see <see cref="EntryMembers" />): in "pinned fingerprint" mode,
    ///     the certificate of a member reached by its address is compared with its own, never with another node's.
    /// </summary>
    public IReadOnlyDictionary<string, string> MemberFingerprints { get; init; } = new Dictionary<string, string>();

    /// <summary>Pinned CA (PEM): takes priority over the fingerprint and over VerifyTls (see <see cref="ProxmoxHttpHandlerFactory" />).</summary>
    public string? TlsCaCertificate { get; init; }

    /// <summary>Proxmox VE or Proxmox Backup Server: only the token format differs.</summary>
    public EndpointKind Kind { get; init; } = EndpointKind.Pve;

    /// <summary>
    ///     Session of an account (ticket and anti-CSRF token from <c>POST access/ticket</c>) instead of the token: only for "wilco creates the
    ///     token" ("New datacenter" wizard), for the duration of that call; never saved or logged.
    /// </summary>
    public ProxmoxSession? Session { get; init; }

    /// <summary>
    ///     Authentication header: PVE "PVEAPIToken=id=secret", PBS "PBSAPIToken=id:secret"; with a <see cref="Session" />,
    ///     "PVEAuthCookie=ticket" (accepted by pveproxy in the Authorization header); empty without token or session (login of an account).
    /// </summary>
    public string AuthorizationHeader => Session is { } session ? "PVEAuthCookie=" + Uri.EscapeDataString(session.Ticket)
        : TokenId.Length == 0 ? ""
        : Kind == EndpointKind.Pbs ? $"PBSAPIToken={TokenId}:{TokenSecret}" : $"PVEAPIToken={TokenId}={TokenSecret}";

    /// <summary>Its token has no secret here (kept by a module alone, or not typed again yet): a request would only be refused over there.</summary>
    public bool LacksSecret => Session is null && TokenId.Length > 0 && TokenSecret.Length == 0;

    /// <summary>Node to put in task paths: a PBS designates itself as "localhost".</summary>
    public string TaskNode(string upidNode) => Kind == EndpointKind.Pbs ? "localhost" : upidNode;

    /// <summary>Key of the cached HTTP client: changes as soon as a connection setting changes.</summary>
    public string CacheKey { get; init; } = "";

    /// <summary>Entry URLs in attempt order: the main one, then the fallback URLs.</summary>
    public IReadOnlyList<string> EntryUrls => [ApiUrl, .. FallbackUrls];

    /// <summary>Addresses entered by a person: <see cref="EntryUrls" /> without the cluster members added by the connector.</summary>
    public IReadOnlyList<string> EnteredUrls
    {
        get => field ?? EntryUrls;
        init;
    }

    public Uri BaseAddress => BaseAddressOf(ApiUrl);

    /// <summary>API root (…/api2/json/) of an entry URL.</summary>
    public static Uri BaseAddressOf(string url) => new(url.TrimEnd('/') + "/api2/json/");

    /// <summary>Configuration being entered, normalized as on save (the CA replaces the fingerprint).</summary>
    public static ProxmoxConnection From(DatacenterUpsertRequest settings, string tokenSecret, string? datacenterId,
        EndpointKind kind = EndpointKind.Pve)
    {
        var ca = CaCertificatePem.Normalize(settings.TlsCaCertificate);
        return new ProxmoxConnection
        {
            DatacenterId = datacenterId ?? "test",
            DatacenterName = settings.Name,
            ApiUrl = ProxmoxValidator.NormalizeUrl(settings.ApiUrl),
            FallbackUrls = ProxmoxValidator.NormalizeFallbackUrls(settings.FallbackUrls),
            TokenId = settings.TokenId.Trim(),
            TokenSecret = tokenSecret,
            VerifyTls = ca is not null || settings.VerifyTls,
            TlsFingerprint = ca is null ? ProxmoxValidator.NormalizeFingerprint(settings.TlsFingerprint) : null,
            TlsCaCertificate = ca,
            Protection = settings.Protection,
            Kind = kind
        };
    }

    /// <summary>Never the secret in a log.</summary>
    public override string ToString() => $"{DatacenterName} ({ApiUrl})";
}

/// <summary>Ticket of a Proxmox account and its anti-CSRF token (required on a write): in memory for the duration of a call, never in a
/// log.</summary>
public sealed record ProxmoxSession(string Ticket, string Csrf)
{
    public override string ToString() => "ProxmoxSession { *** }";
}
