using System.Text.Json.Serialization;
using Entities.Localization;

namespace Entities.Models;

/// <summary>Reverse proxy whose sites are read by wilco (Reverse proxy page).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReverseProxyKind>))]
public enum ReverseProxyKind
{
    /// <summary>Traefik: its API (GET /api/http/routers and /api/http/services), without an account or with one (basic authentication).</summary>
    Traefik,

    /// <summary>HAProxy: no API, haproxy.cfg read over SSH with wilco's key on a read-only account.</summary>
    HaProxy
}

/// <summary>Outcome of the last read of a proxy.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReverseProxyReadState>))]
public enum ReverseProxyReadState
{
    /// <summary>Configuration read: its sites are up to date.</summary>
    Read,

    /// <summary>The proxy responds but refuses the read (account, key or right on the file): "unreadable configuration".</summary>
    NoAccess,

    /// <summary>Proxy unreachable, or read failed for another reason.</summary>
    Failed
}

/// <summary>Proxy declared in Integrations (without its secret: only <see cref="HasSecret" /> leaves the API).</summary>
public sealed record ReverseProxyDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public ReverseProxyKind Kind { get; init; }

    /// <summary>Traefik: URL of its API (http://192.0.2.10:8080); HAProxy: SSH host (10.0.42.201).</summary>
    public required string Address { get; init; }

    /// <summary>HAProxy : port SSH (null : 22).</summary>
    public int? Port { get; init; }

    /// <summary>HAProxy: read-only SSH account (wilco-ro); Traefik: API account, optional.</summary>
    public string? Username { get; init; }

    /// <summary>Traefik: an API password is stored, encrypted.</summary>
    public bool HasSecret { get; init; }

    /// <summary>HAProxy: configuration file read (/etc/haproxy/haproxy.cfg).</summary>
    public string? ConfigPath { get; init; }

    /// <summary>Free word shown next to the address ("public", "internal").</summary>
    public string? Note { get; init; }

    /// <summary>Traefik over HTTPS: do not verify the certificate (internal certificate).</summary>
    public bool SkipTlsVerification { get; init; }

    /// <summary>HAProxy: fingerprint of the SSH host key remembered at the first read, required afterwards.</summary>
    public string? HostKey { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
    public string UpdatedBy { get; init; } = "";
}

/// <summary>Adding or editing a proxy (Integrations).</summary>
public sealed record ReverseProxyRequest
{
    public string Name { get; init; } = "";
    public ReverseProxyKind Kind { get; init; }
    public string Address { get; init; } = "";
    public int? Port { get; init; }
    public string? Username { get; init; }

    /// <summary>Traefik: API password; empty: the stored one is kept (same address, same account).</summary>
    public string? Secret { get; init; }

    public string? ConfigPath { get; init; }
    public string? Note { get; init; }
    public bool SkipTlsVerification { get; init; }

    /// <summary>New HAProxy: the module that keeps it, see <see cref="PlaceOfferDto" />.</summary>
    public string? Module { get; init; }

    /// <summary>HAProxy kept by a module: the host key that it showed (<see cref="PlacePrintDto" />). Without a module, the first read gives it.</summary>
    public string? HostKey { get; init; }

    /// <summary>The person compared <see cref="HostKey" /> with the machine. Never taken from an API key.</summary>
    public bool HostKeyConfirmed { get; init; }

    /// <summary>The password is never displayed, not even in a log: only its presence.</summary>
    public override string ToString() =>
        $"{nameof(ReverseProxyRequest)} {{ Name = {Name}, Kind = {Kind}, Address = {Address}, Port = {Port}, Username = {Username}, " +
        $"Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")}, ConfigPath = {ConfigPath}, Note = {Note} }}";
}

/// <summary>
///     A site served by a proxy: requested name → destination server (IP:port), and the application. The sites of one application
///     (same server, similar names: api-terrakube, dex-terrakube) are grouped under the first, the others in <see cref="Others" />.
/// </summary>
public sealed record ReverseProxySiteDto
{
    /// <summary>Name of the site (git.example.org); empty: the default server (any unrecognized name).</summary>
    public string Host { get; init; } = "";

    /// <summary>Destination servers (10.0.42.54:3000), the first one shown.</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];

    /// <summary>Application inferred from the service (Traefik) or the backend (HAProxy): "Forgejo", "Uptime Kuma".</summary>
    public string Application { get; init; } = "";

    /// <summary>Other sites of the same application, named by what distinguishes them (api, dex, registry).</summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    /// <summary>Full names of the other sites, in the order of <see cref="Others" /> (tooltip).</summary>
    public IReadOnlyList<string> OtherHosts { get; init; } = [];

    /// <summary>The site responds over HTTPS (false: Traefik serves it through a router without TLS, the link is http://).</summary>
    public bool Tls { get; init; } = true;

    /// <summary>VM that has the IP of the first destination server (services read), null if none or several.</summary>
    public ReverseProxyTargetVmDto? TargetVm { get; init; }

    /// <summary>Other sites of the application, each with its server and its TLS, in the order of <see cref="Others" /> (list view, expanded group).</summary>
    public IReadOnlyList<ReverseProxyRouteDto> Members { get; init; } = [];

    /// <summary>Site written by wilco: its key ("status_example_com"), null for a site written by hand (read-only).</summary>
    public string? WilcoSite { get; init; }
}

/// <summary>A name grouped under an application: its server (same IP as the first, own port) and its TLS.</summary>
public sealed record ReverseProxyRouteDto
{
    public string Host { get; init; } = "";
    public IReadOnlyList<string> Targets { get; init; } = [];
    public bool Tls { get; init; } = true;

    /// <summary>Site written by wilco: its key; null otherwise.</summary>
    public string? WilcoSite { get; init; }
}

/// <summary>VM of a destination server: a click on the IP opens its page.</summary>
public sealed record ReverseProxyTargetVmDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>Reading of a proxy: its sites, or why nothing was read.</summary>
public sealed record ReverseProxyReadingDto
{
    public required ReverseProxyDto Proxy { get; init; }
    public ReverseProxyReadState State { get; init; }

    /// <summary>Reason of a failure, readable; on a proxy that is read, what is left to check there (null: nothing).</summary>
    public string? Error { get => ResourceTexts.InViewerLanguage(field); init; }

    public IReadOnlyList<ReverseProxySiteDto> Sites { get; init; } = [];

    /// <summary>Domains served (*.example.org), most frequent first.</summary>
    public IReadOnlyList<string> Domains { get; init; } = [];

    /// <summary>Traefik: certificates obtained by an ACME resolver (Let's Encrypt).</summary>
    public bool LetsEncrypt { get; init; }

    /// <summary>Traefik: the API responded without a password (to be closed).</summary>
    public bool ApiOpen { get; init; }

    /// <summary>Unreadable proxy: web ports that respond anyway (80, 443).</summary>
    public IReadOnlyList<int> OpenPorts { get; init; } = [];

    public DateTimeOffset? ReadAt { get; init; }
}

/// <summary>Reverse proxy page: each proxy read, and wilco's public key to install on an unreadable HAProxy.</summary>
public sealed record ReverseProxyPageDto
{
    public IReadOnlyList<ReverseProxyReadingDto> Proxies { get; init; } = [];

    /// <summary>wilco's SSH public key (OpenSSH line); null until it is created (Integrations › Proxmox nodes).</summary>
    public string? PublicKey { get; init; }

    /// <summary>Graphical view: beyond this number of sites on a proxy, its application groups are collapsed and the flow scrolls (Parameters).</summary>
    public int CollapseAbove { get; init; } = 12;
}
