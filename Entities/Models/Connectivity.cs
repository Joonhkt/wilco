using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Connection state of an infrastructure (Proxmox VE datacenter or PBS server) as seen by the API.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InfraState>))]
public enum InfraState
{
    /// <summary>Not checked yet (API startup, infrastructure just added).</summary>
    Unknown,

    /// <summary>Reachable, fast, quorum and nodes in order.</summary>
    Up,

    /// <summary>
    ///     Reachable but not in order: slow, intermittent responses, quorum lost, node offline, fallback URL in use, clock skew, incomplete
    ///     token rights, different versions, isolated failure.
    /// </summary>
    Degraded,

    /// <summary>Unreachable for several checks in a row, or token / certificate refused.</summary>
    Down
}

/// <summary>Why the check of an entry node failed (classification by the Proxmox client, for the badges).</summary>
public enum ProbeFailure
{
    /// <summary>It responded.</summary>
    None,

    /// <summary>Connection impossible or cut (refusal, name not found, connection timeout, response interrupted).</summary>
    Connection,

    /// <summary>Response timeout elapsed.</summary>
    Timeout,

    /// <summary>Certificate refused during the handshake (fingerprint changed, pinned CA that did not sign it).</summary>
    Certificate,

    /// <summary>Token refused (401, 403).</summary>
    Token,

    /// <summary>Response that is not from a Proxmox API (HTTP error, unreadable body).</summary>
    BadAnswer,

    /// <summary>The module that serves this server was not read: nothing is known of the server itself.</summary>
    Module
}

/// <summary>
///     Problem found by a connection check. The order is that of severity, worst first: it sorts the problems of an infrastructure and
///     picks the one the badge shows.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConnectivityIssueKind>))]
public enum ConnectivityIssueKind
{
    /// <summary>Token refused: red right away (another check will not change anything).</summary>
    TokenRefused,

    /// <summary>Certificate refused: red right away.</summary>
    CertificateRefused,

    /// <summary>No entry node has responded for the configured number of checks.</summary>
    Unreachable,

    /// <summary>The module that serves it has not answered for the configured number of checks: nothing is known of the server itself.</summary>
    ModuleUnreachable,

    /// <summary>Responds, but not like a Proxmox API, for the configured number of checks.</summary>
    BadAnswer,

    /// <summary>Last check failed, not enough yet for red.</summary>
    FailedOnce,

    QuorumLost,
    NodesOffline,

    /// <summary>A fallback URL serves the requests (the main URL does not respond).</summary>
    Fallback,

    /// <summary>A fallback entry node does not respond (the active URL does).</summary>
    EntriesDown,

    /// <summary>Failed checks among the last ones: intermittent responses, packet loss.</summary>
    Intermittent,

    Slow,
    ClockSkew,

    /// <summary>The token responds but does not see everything: cluster state refused (PVE), no visible datastore (PBS).</summary>
    RightsIncomplete,

    /// <summary>Entry nodes that do not have the same version.</summary>
    VersionMismatch
}

/// <summary>A problem of an infrastructure: its severity, a short text (badge) and its detail (infrastructure team).</summary>
public sealed record ConnectivityIssueDto
{
    public ConnectivityIssueKind Kind { get; init; }

    /// <summary><see cref="InfraState.Down" /> (blocking, red) or <see cref="InfraState.Degraded" /> (orange).</summary>
    public InfraState Severity { get; init; }

    /// <summary>Short text, after the name in the badge label and in the list: "unreachable", "slow: 1450 ms".</summary>
    public required string Text { get; init; }

    /// <summary>Detail (technical reason, threshold), null outside the infrastructure team: it may mention an internal address.</summary>
    public string? Detail { get; init; }
}

/// <summary>Measurement of an entry node (GET /version on its URL).</summary>
public sealed record EntryPingDto
{
    public required string Url { get; init; }

    /// <summary>Short name for the card: node name, otherwise start of the DNS name (empty: the screen derives it from the URL).</summary>
    public string Name { get; init; } = "";

    /// <summary>URL currently serving the requests.</summary>
    public bool Active { get; init; }

    public long? LatencyMs { get; init; }

    /// <summary>Reason for the failure, null if it responded.</summary>
    public string? Error { get; init; }

    /// <summary>Version announced by the node (GET /version), if readable.</summary>
    public string? Version { get; init; }
}

/// <summary>
///     Connection state of an infrastructure (header badges): state, problems, ping (last and average), recent losses, active URL, cluster,
///     quorum, online nodes. The URLs and the detail of the problems are only given to the infrastructure team.
/// </summary>
public sealed record InfraStatusDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public EndpointKind Kind { get; init; }
    public DatacenterProtection Protection { get; init; }
    public InfraState State { get; init; }

    /// <summary>Problems found, worst first; empty if all is well.</summary>
    public IReadOnlyList<ConnectivityIssueDto> Issues { get; init; } = [];

    /// <summary>Detail of all the problems, null if all is well or outside the infrastructure team.</summary>
    public string? Reason { get; init; }

    /// <summary>Response time of the last successful check (active URL).</summary>
    public long? LatencyMs { get; init; }

    /// <summary>Average response time over the configured period (5 min by default).</summary>
    public long? AverageLatencyMs { get; init; }

    /// <summary>Period of the average, in minutes.</summary>
    public int AverageMinutes { get; init; }

    /// <summary>Checks considered for the losses (at most the configured window), including this one.</summary>
    public int RecentChecks { get; init; }

    /// <summary>Losses among <see cref="RecentChecks" />: isolated failed checks, excluding a clear outage (red).</summary>
    public int RecentFailures { get; init; }

    public string? ActiveUrl { get; init; }

    /// <summary>A fallback URL serves the requests (the main URL does not respond).</summary>
    public bool FallbackInUse { get; init; }

    public string? ClusterName { get; init; }
    public bool? Quorate { get; init; }
    public int NodesOnline { get; init; }
    public int NodesTotal { get; init; }

    /// <summary>Cluster nodes offline at the last check (named in the connection list).</summary>
    public IReadOnlyList<string> NodesOffline { get; init; } = [];

    /// <summary>Highest ping over the configured period (24 h by default), null without a measurement.</summary>
    public long? MaxLatencyMs { get; init; }

    /// <summary>Period of the maximum ping, in hours.</summary>
    public int MaxHours { get; init; }

    /// <summary>Version announced by the URL that responded (GET /version: "8.4.1"), null if nothing responded.</summary>
    public string? Version { get; init; }

    /// <summary>PBS: datastores visible to the token at the last check (null: PVE, or unreadable list).</summary>
    public int? DatastoreCount { get; init; }

    /// <summary>How far the server clock is ahead of (positive) or behind the application's, in seconds, if the Date header is readable.</summary>
    public int? ClockSkewSeconds { get; init; }

    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>Failed checks in a row.</summary>
    public int Failures { get; init; }

    /// <summary>Each entry node, when there are several.</summary>
    public IReadOnlyList<EntryPingDto> Entries { get; init; } = [];

    /// <summary>Configured "slow ping" threshold, in ms (0: ignored): colours the ping badge of each entry node.</summary>
    public long SlowMs { get; init; }

    /// <summary>Page of the infrastructure (null if the person cannot read the infrastructure).</summary>
    public string? Link { get; init; }

    /// <summary>State only (Lab account without rights on the infrastructure): no name, no ping, no nodes; a green or red dot.</summary>
    public bool StateOnly { get; init; }
}
