using System.Text.Json.Serialization;

namespace Entities.Models;

// Probes: what wilco monitors at a customer's, written in YAML for Gatus (pure core: Entities.Services.GatusConfigRules).

/// <summary>Gatus probe types (all covered).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProbeType>))]
public enum ProbeType
{
    Http,
    Tcp,
    Udp,
    Icmp,
    Dns,
    Ssh,
    StartTls,
    Tls,
    Grpc,
    WebSocket,

    /// <summary>SCTP (sctp://host:port), connection only.</summary>
    Sctp,

    /// <summary>Domain name expiry (condition [DOMAIN_EXPIRATION]).</summary>
    DomainExpiration,

    /// <summary>Certificate expiry (condition [CERTIFICATE_EXPIRATION]).</summary>
    CertificateExpiration,

    /// <summary>External endpoint: the monitored service itself sends its heartbeat to Gatus (token in an environment variable).</summary>
    External
}

/// <summary>Fields specific to some probe types (all optional).</summary>
public sealed record ProbeOptions
{
    /// <summary>HTTP: method (GET by default).</summary>
    public string? Method { get; init; }

    /// <summary>HTTP, WebSocket: body sent.</summary>
    public string? Body { get; init; }

    /// <summary>HTTP: "Name: value" headers, never a secret.</summary>
    public IReadOnlyList<string> Headers { get; init; } = [];

    /// <summary>HTTP, TLS, encrypted gRPC: do not verify the certificate (client.insecure).</summary>
    public bool Insecure { get; init; }

    /// <summary>gRPC: encrypted server, URL in grpcs:// (otherwise grpc://).</summary>
    public bool GrpcTls { get; init; }

    /// <summary>DNS: name queried.</summary>
    public string? DnsQueryName { get; init; }

    /// <summary>DNS: record type (A by default).</summary>
    public string? DnsQueryType { get; init; }

    /// <summary>SSH: account; the password is a Gatus environment variable, never in the file.</summary>
    public string? SshUsername { get; init; }
}

/// <summary>A probe, as stored and shown.</summary>
public sealed record ProbeDto
{
    public int Id { get; init; }

    /// <summary>Customer code (the Gatus group).</summary>
    public required string ClientCode { get; init; }

    /// <summary>VM concerned (optional).</summary>
    public string? DatacenterId { get; init; }

    public int? VmId { get; init; }
    public required string Name { get; init; }
    public ProbeType Type { get; init; }

    /// <summary>Target: address (HTTP, WebSocket, gRPC), "host:port" (TCP, UDP, SSH, STARTTLS, TLS), host (ICMP, DNS), domain.</summary>
    public required string Target { get; init; }

    /// <summary>Gatus conditions: "[STATUS] == 200", "[RESPONSE_TIME] &lt; 500", "[CERTIFICATE_EXPIRATION] &gt; 240h", "[BODY].x == y"…</summary>
    public IReadOnlyList<string> Conditions { get; init; } = [];

    public int IntervalSeconds { get; init; } = 60;

    /// <summary>0: no alert; otherwise notify after N failures.</summary>
    public int AlertAfterFailures { get; init; }

    public ProbeOptions Options { get; init; } = new();

    /// <summary>Paused: "enabled: false" in wilco.yaml.</summary>
    public bool Paused { get; init; }
}

/// <summary>Input of a probe (the identifier comes from the address).</summary>
public sealed record ProbeRequest
{
    public string ClientCode { get; init; } = "";
    public string? DatacenterId { get; init; }
    public int? VmId { get; init; }
    public string Name { get; init; } = "";
    public ProbeType Type { get; init; }
    public string Target { get; init; } = "";
    public IReadOnlyList<string> Conditions { get; init; } = [];
    public int IntervalSeconds { get; init; } = 60;
    public int AlertAfterFailures { get; init; }
    public ProbeOptions Options { get; init; } = new();
}

/// <summary>Alerts of a customer (the group): where the alert of its probes is sent. Secrets (webhook, SMTP) stay on the Gatus side, in variables.</summary>
public sealed record ProbeClientAlerts
{
    public required string ClientCode { get; init; }
    public bool Teams { get; init; }

    /// <summary>Address that receives the alert email; empty: no email.</summary>
    public string? EmailTo { get; init; }

    public bool Webhook { get; init; }
}

/// <summary>The generated file, and where it is (written on the host or to be copied).</summary>
public sealed record GatusConfigDto
{
    public required string Yaml { get; init; }

    /// <summary>Environment variables to set on the Gatus side (names only).</summary>
    public IReadOnlyList<string> Variables { get; init; } = [];

    /// <summary>The location is set: "Write" is possible; otherwise the text is to be copied.</summary>
    public bool CanWrite { get; init; }

    public string? Path { get; init; }
    public string Sha256 { get; init; } = "";
}

/// <summary>State of a probe read from the Gatus API.</summary>
public sealed record GatusEndpointDto
{
    /// <summary>Gatus key ("group_name", special characters replaced with "-").</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }
    public string Group { get; init; } = "";
    public bool Healthy { get; init; }
    public DateTimeOffset? LastCheck { get; init; }
    public long LastDurationMs { get; init; }

    /// <summary>Availability over 30 days (0 to 1); null: unknown.</summary>
    public double? Uptime30d { get; init; }

    /// <summary>Days before the presented certificate expires ("certificateExpiration" of the last result); null without HTTPS.</summary>
    public int? CertificateDays { get; init; }

    /// <summary>Start of the current outage (first failure of the series of failures ending at the last result); null if the probe responds.</summary>
    public DateTimeOffset? DownSince { get; init; }

    /// <summary>True: all the results read are failures, the outage started at <see cref="DownSince"/> at the latest ("for at least").</summary>
    public bool DownSinceAtLeast { get; init; }

    /// <summary>Failed condition of the last result ("[STATUS] == 200"), or failing that the first error; null if the probe responds.</summary>
    public string? FailedCondition { get; init; }
}

/// <summary>An Uptime Kuma probe as seen for the migration: ready (type and target inferred) or left in Uptime Kuma.</summary>
public sealed record ProbeMigrationItem
{
    public int MonitorId { get; init; }
    public required string Name { get; init; }

    /// <summary>False: no Gatus equivalent (push, docker, group…), left in Uptime Kuma.</summary>
    public bool Ready { get; init; }

    public ProbeType Type { get; init; }
    public string Target { get; init; } = "";

    /// <summary>Inferred customer ("client" tag or group); empty: to be chosen.</summary>
    public string? ClientCode { get; init; }

    public string? Reason { get; init; }
}

public sealed record ProbeMigrationPreview
{
    public IReadOnlyList<ProbeMigrationItem> Items { get; init; } = [];
    public bool CanWrite { get; init; }
    public string? Path { get; init; }
}

/// <summary>Probes to write to Gatus: the Uptime Kuma identifier and the chosen customer.</summary>
public sealed record ProbeMigrationRequest
{
    public IReadOnlyList<ProbeMigrationChoice> Items { get; init; } = [];
}

public sealed record ProbeMigrationChoice(int MonitorId, string ClientCode);
