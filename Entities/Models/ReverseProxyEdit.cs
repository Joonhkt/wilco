using System.Text.Json.Serialization;
using Entities.Services;

namespace Entities.Models;

/// <summary>Action on a reverse proxy site: add, edit, remove.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReverseProxySiteChange>))]
public enum ReverseProxySiteChange
{
    Add,
    Edit,
    Remove
}

/// <summary>Certificate of a site written by wilco.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReverseProxySiteTls>))]
public enum ReverseProxySiteTls
{
    /// <summary>Traefik: an ACME resolver of the proxy (Let's Encrypt), named in <see cref="ReverseProxySiteRequest.CertResolver" />.</summary>
    Resolver,

    /// <summary>Traefik: the default certificate of the proxy; HAProxy: that of the chosen HTTPS frontend.</summary>
    ProxyCertificate,

    /// <summary>Without TLS (http://).</summary>
    None
}

/// <summary>
///     Input of the "Add a site" / "Edit" / "Remove" window (and of the MCP tools): shared by the interface and the API, which
///     revalidates everything (<see cref="Validation.ReverseProxySiteValidator" />) and only accepts the values read from the proxy.
/// </summary>
public sealed record ReverseProxySiteRequest
{
    public ReverseProxySiteChange Change { get; init; }

    /// <summary>Edit, Remove: key of the site written by wilco ("status_example_com").</summary>
    public string? Site { get; init; }

    /// <summary>Names of the site (status.example.com), the first gives the key of a new site.</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];

    /// <summary>Serveur de destination, IPv4:port (172.21.0.42:3001).</summary>
    public string Target { get; init; } = "";

    /// <summary>The destination server responds over HTTPS.</summary>
    public bool TargetHttps { get; init; }

    public ReverseProxySiteTls Tls { get; init; } = ReverseProxySiteTls.Resolver;

    /// <summary>Traefik: ACME resolver (letsencrypt).</summary>
    public string? CertResolver { get; init; }

    /// <summary>Traefik: entry point (websecure); HAProxy: frontend (https_in).</summary>
    public string? EntryPoint { get; init; }

    /// <summary>Traefik: middlewares the proxy already has (secure-headers@file).</summary>
    public IReadOnlyList<string> Middlewares { get; init; } = [];
}

/// <summary>What the window offers for a proxy: its entry points, resolvers, middlewares, and the site to edit as it is written.</summary>
public sealed record ReverseProxyEditOptionsDto
{
    /// <summary>The proxy can be edited by wilco (read, write account set); otherwise <see cref="WhyNot" />.</summary>
    public bool Writable { get; init; }

    public string? WhyNot { get; init; }

    /// <summary>The write account refuses the key or sudo: "Install the write account" (guest agent of the proxy's VM) is offered.</summary>
    public bool OfferAccountInstall { get; init; }

    /// <summary>Entry points (Traefik) or frontends (HAProxy), the most common one for HTTPS first.</summary>
    public IReadOnlyList<string> EntryPoints { get; init; } = [];

    /// <summary>Traefik: ACME resolvers seen on its routers.</summary>
    public IReadOnlyList<string> Resolvers { get; init; } = [];

    /// <summary>Traefik: middlewares the proxy already has.</summary>
    public IReadOnlyList<string> Middlewares { get; init; } = [];

    /// <summary>Name through which wilco is opened (public address, otherwise that of the page): editing or removing it requires typing it.</summary>
    public string? WilcoHost { get; init; }

    /// <summary>Edit: the site as wilco wrote it.</summary>
    public ReverseProxySiteRequest? Current { get; init; }
}

/// <summary>Preview of a change: the files affected and their lines, before any write; <see cref="PreviewId" /> applies it as is.</summary>
public sealed record ReverseProxySitePreviewDto
{
    public required string PreviewId { get; init; }

    /// <summary>Files written on the proxy: one per site on Traefik, haproxy.cfg alone on HAProxy.</summary>
    public IReadOnlyList<ReverseProxySiteFileDto> Files { get; init; } = [];

    /// <summary>First name of each site affected, one per line in the window.</summary>
    public IReadOnlyList<string> Sites { get; init; } = [];

    /// <summary>Name to type to confirm (a site serves wilco), otherwise null.</summary>
    public string? ConfirmName { get; init; }
}

/// <summary>A file of the preview: its path, whether it is created or removed, its added, removed and neighboring lines.</summary>
public sealed record ReverseProxySiteFileDto
{
    /// <summary>File written on the proxy (/etc/traefik/dynamic/wilco-site-status_example_com.yml).</summary>
    public required string File { get; init; }

    public bool NewFile { get; init; }

    public bool RemovedFile { get; init; }

    public IReadOnlyList<DiffLine> Lines { get; init; } = [];
}

/// <summary>Bulk action on checked wilco sites (list view): remove, or change the target (same IP:port for all).</summary>
public sealed record ReverseProxySiteBatchRequest
{
    /// <summary><see cref="ReverseProxySiteChange.Remove" /> or <see cref="ReverseProxySiteChange.Edit" /> (change the target).</summary>
    public ReverseProxySiteChange Change { get; init; }

    /// <summary>Keys of the checked wilco sites.</summary>
    public IReadOnlyList<string> Sites { get; init; } = [];

    /// <summary>Change the target: new server, IPv4:port.</summary>
    public string? Target { get; init; }

    public bool TargetHttps { get; init; }
}

/// <summary>Application of a preview: its identifier and, for a site that serves wilco, the typed name.</summary>
public sealed record ReverseProxySiteApplyRequest
{
    public string PreviewId { get; init; } = "";
    public string? ConfirmName { get; init; }
}

/// <summary>Outcome of a change: applied, or refused by the proxy and undone.</summary>
public sealed record ReverseProxySiteResultDto
{
    public bool Applied { get; init; }

    /// <summary>Refused by the proxy (router in error, haproxy -c, reload): the old file is put back.</summary>
    public bool RolledBack { get; init; }

    public string Message { get; init; } = "";

    /// <summary>Bulk action: one line per file (written, or refused and undone).</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
}

/// <summary>Action of "Connect" on a reverse proxy, run by the QEMU agent of its VM (or pasted as root).</summary>
public enum ReverseProxyAccountStep
{
    /// <summary>Write account only ("Install the write account", no. 4454).</summary>
    Write,

    /// <summary>Read-only: HAProxy, read account and key limited to cat (no. 4455); Traefik, nothing to install (its API).</summary>
    Read,

    /// <summary>Read and write: the read access, then the write account (no. 4456).</summary>
    ReadWrite,

    /// <summary>Remove write access: wilco's sudo rules and its key removed from the write account, account kept (no. 4457).</summary>
    RemoveWrite
}

/// <summary>Is "Install the write account" possible? The VM of the proxy's server, the exact command (passkey) or the reason of the refusal.</summary>
public sealed record ReverseProxyAccountProbeDto
{
    public bool Ready { get; init; }
    public string? Reason { get; init; }

    /// <summary>Geste lu.</summary>
    public ReverseProxyAccountStep Step { get; init; }

    /// <summary>Traefik read-only: it is read through its API, nothing is installed on the server (<see cref="Reason" /> says so).</summary>
    public bool ApiRead { get; init; }

    /// <summary>Read account of an HAProxy (wilco-ro), for read-only and for read and write.</summary>
    public string ReadUser { get; init; } = "";

    /// <summary>The refusal is due to a missing or silent QEMU agent (VM running): the only case where "install qemu-guest-agent" helps; not for a stopped VM or a container.</summary>
    public bool AgentMissing { get; init; }

    public string? DatacenterId { get; init; }
    public int VmId { get; init; }
    public string VmName { get; init; } = "";

    /// <summary>Write account ("Reverse proxy: write account" setting).</summary>
    public string User { get; init; } = "";

    /// <summary>
    ///     Without a guest agent (the reason is <see cref="Reason" />): the command to paste as root on the server, the same as the agent's
    ///     (account, group, public key, sudo rules checked by visudo); null if the agent can do it or if nothing can provide it.
    /// </summary>
    public string? ManualCommand { get; init; }

    /// <summary>Command run as root in the VM by the agent; the passkey signs its fingerprint.</summary>
    public string? Command { get; init; }

    /// <summary>VM shown, confirmed when read (stable markers): sent back at launch, judged again by the identity gate.</summary>
    public GuestIdentity? Identity { get; init; }
}

/// <summary>
///     Launch: the command read by the window, and the VM shown (datacenter, number, identity confirmed when read); refused if one of them
///     has changed since (other command, address held by another VM, other machine under the number).
/// </summary>
public sealed record ReverseProxyAccountRequest
{
    public string Command { get; init; } = "";
    public string? DatacenterId { get; init; }
    public int VmId { get; init; }
    public GuestIdentity? Identity { get; init; }
}

/// <summary>Outcome: <see cref="Error" /> the reason of a failure, otherwise <see cref="Message" />.</summary>
public sealed record ReverseProxyAccountResultDto
{
    public string? Error { get; init; }
    public string? Message { get; init; }
}
