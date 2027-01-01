using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Part of the wilco State diagram.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EtatPieceKind>))]
public enum EtatPieceKind
{
    /// <summary>Browsers of the signed-in people (HTTPS 443).</summary>
    Admins,

    /// <summary>The core (API and web).</summary>
    Core,

    /// <summary>The PostgreSQL database.</summary>
    Database,

    /// <summary>The client portal, in the DMZ (/sync link, 7424).</summary>
    Portal,

    /// <summary>A zone connector (remote through the 7424 tunnel, or local in the core).</summary>
    Connector
}

/// <summary>Health of a part or a line: blue, orange (slow), dotted red (cut).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EtatNiveau>))]
public enum EtatNiveau
{
    Ok,
    Slow,
    Down
}

/// <summary>Alert at the top of the page, with the action that settles it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EtatAlerteKind>))]
public enum EtatAlerteKind
{
    /// <summary>Production datacenters served by the connector of the core's stack.</summary>
    ProdWithoutIsolation,

    /// <summary>Connector whose tunnel has been cut for longer than the threshold.</summary>
    ConnectorSilent,

    /// <summary>Link certificate (connector, portal) close to its expiry.</summary>
    CertificateExpiring,

    /// <summary>The audit chain can no longer be verified.</summary>
    AuditChainBroken,

    /// <summary>Portal view too large: clients trimmed (warning) or left out (critical), named in the subject.</summary>
    PortalPushTooBig,

    /// <summary>Portal without a successful exchange (view pushed then acknowledged) for longer than the threshold: its people keep an ageing view.</summary>
    PortalSilent,

    /// <summary>Signed audit lines that can no longer be verified with the current vault key (key lost or replaced).</summary>
    AuditKeyChanged,

    /// <summary>Startup option: administrator outbound calls allowed towards the loopback (test stack).</summary>
    OutboundLoopbackAllowed,

    /// <summary>A line of the audit log could not be written since the startup.</summary>
    AuditNotWritten
}

/// <summary>Nature of a break in the audit chain.</summary>
public enum AuditChainBreak
{
    /// <summary>Line content changed (recomputed hash is different).</summary>
    Modified,

    /// <summary>The line does not follow the previous one (line deleted or inserted just before).</summary>
    Link,

    /// <summary>Line without a hash after the start of the chain (inserted outside the log).</summary>
    Unchained,

    /// <summary>The head kept outside the database is no longer in the chain (end deleted or chain rebuilt).</summary>
    KnownHeadMissing,

    /// <summary>Consecutive lines, signed before any line verified by the current key: vault key lost or replaced.</summary>
    KeyChanged
}

/// <summary>A break in the audit chain, shown by the State page: table, nature, first line, its date, lines covered.</summary>
public sealed record EtatRuptureDto
{
    /// <summary>True: table of task outcomes; false: log.</summary>
    public bool Outcomes { get; init; }

    public AuditChainBreak Kind { get; init; }

    /// <summary>First line concerned; null: head kept in the vault missing from the chain.</summary>
    public long? Line { get; init; }

    public DateTimeOffset? At { get; init; }

    /// <summary>Lines covered by the break (run of lines not verified or without a hash).</summary>
    public long Count { get; init; } = 1;
}

/// <summary>A part of the diagram and what its panel shows. Unknown fields stay null ("—").</summary>
public sealed record EtatPieceDto
{
    public required string Id { get; init; }
    public required EtatPieceKind Kind { get; init; }

    /// <summary>Short name ("Core", "Database", "Portal", "Connector prod-1").</summary>
    public required string Name { get; init; }

    public EtatNiveau Level { get; init; } = EtatNiveau.Ok;
    public string? Version { get; init; }
    public long? PingMs { get; init; }

    /// <summary>Since startup (core, database) or since the link was opened (portal, connector).</summary>
    public long? UptimeSeconds { get; init; }

    public DateTimeOffset? LastContact { get; init; }
    public DateTimeOffset? CertificateExpires { get; init; }
    public string? Address { get; init; }

    /// <summary>Open sessions (browsers) for <see cref="EtatPieceKind.Admins" />.</summary>
    public int? Sessions { get; init; }

    /// <summary>Connector that runs in the core (all-in-one), without a tunnel.</summary>
    public bool Local { get; init; }

    /// <summary>Datacenters served by this connector (empty for the other parts and for the local connector).</summary>
    public IReadOnlyList<string> Datacenters { get; init; } = [];

    /// <summary>Update of a remote connector, null if it does not have the tool or never reported it.</summary>
    public EtatMiseAJourDto? Update { get; init; }
}

/// <summary>Update of a connector: window configured on it, pending request, last run of its tool (never a key).</summary>
public sealed record EtatMiseAJourDto
{
    /// <summary>Maintenance window ("dim 02:00-04:00"), null without a setting.</summary>
    public string? Window { get; init; }

    /// <summary>Requested version pending.</summary>
    public string? Pending { get; init; }

    /// <summary>Dernier passage : ok, refus, retour-arriere, attente.</summary>
    public string? LastIssue { get; init; }

    /// <summary>Short reason of the last run (signature-invalide, hors-fenetre…).</summary>
    public string? LastCode { get; init; }

    public string? LastVersion { get; init; }
    public DateTimeOffset? LastAt { get; init; }
}

/// <summary>State alert (same rules as Health).</summary>
public sealed record EtatAlerteDto
{
    public required EtatAlerteKind Kind { get; init; }
    public required HealthSeverity Severity { get; init; }

    /// <summary>Part concerned (null: several or none).</summary>
    public string? PieceId { get; init; }

    /// <summary>Readable name of the part, or list of datacenters for "Prod without isolation".</summary>
    public string? Subject { get; init; }

    /// <summary>Minutes of silence, days before expiry or broken line, depending on the kind.</summary>
    public long? Value { get; init; }

    /// <summary>Last contact (silent) or expiry (certificate).</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>State of wilco: the diagram, its alerts, the refresh rate.</summary>
public sealed record EtatWilcoDto
{
    public required DateTimeOffset At { get; init; }
    public required IReadOnlyList<EtatPieceDto> Pieces { get; init; }
    public required IReadOnlyList<EtatAlerteDto> Alerts { get; init; }

    /// <summary>A portal is configured (the diagram then shows the DMZ).</summary>
    public bool PortalConfigured { get; init; }

    /// <summary>Refresh interval of the page (Settings).</summary>
    public int RefreshSeconds { get; init; } = 10;

    /// <summary>Last verification of the audit chain, null if never done or unreadable.</summary>
    public DateTimeOffset? ChainCheckedAt { get; init; }

    /// <summary>Breaks in the audit chain, in line order (at most the configured number); empty if intact or not read.</summary>
    public IReadOnlyList<EtatRuptureDto> ChainBreaks { get; init; } = [];

    /// <summary>All the breaks, listed or not: beyond the list, "and N others".</summary>
    public long ChainBreakCount { get; init; }

    /// <summary>Application address in force (setting, otherwise PUBLIC_URL), null if none.</summary>
    public string? PublicUrl { get; init; }

    /// <summary>The 10 slowest API routes since startup (95th percentile), empty as long as none has enough measurements.</summary>
    public IReadOnlyList<EtatRouteLenteDto> SlowRoutes { get; init; } = [];
}

/// <summary>An API route (pattern, never the actual address): number of measurements kept, median and 95th percentile in ms.</summary>
public sealed record EtatRouteLenteDto
{
    public required string Route { get; init; }
    public int Count { get; init; }
    public long P50 { get; init; }
    public long P95 { get; init; }
}
